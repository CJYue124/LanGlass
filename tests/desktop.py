"""Windows GUI test helpers. Operate only on windows owned by our child process."""
import ctypes as c
import hashlib
import socket
import ssl
from urllib.parse import urlsplit
from ctypes import wintypes as w
import os
from pathlib import Path
import subprocess
import sys
import time

ROOT = Path(__file__).resolve().parent.parent
WORK = ROOT / ".work"
sys.path.insert(0, str(WORK / "py"))
import zxingcpp
from PIL import Image

user, gdi, kernel = c.windll.user32, c.windll.gdi32, c.windll.kernel32
user.SetProcessDPIAware()
CALLBACK = c.WINFUNCTYPE(w.BOOL, w.HWND, w.LPARAM)
for method in (user.GetDC, gdi.CreateCompatibleBitmap, gdi.CreateCompatibleDC, gdi.SelectObject):
    method.restype = w.HANDLE

def wait_for(read, seconds=8, poll=.035):
    end = time.perf_counter() + seconds
    while time.perf_counter() < end:
        value = read()
        if value:
            return value
        time.sleep(poll)
    raise TimeoutError(str(read))

def windows(pid, parent=None):
    found = {}
    @CALLBACK
    def visit(hwnd, _):
        owner = w.DWORD()
        user.GetWindowThreadProcessId(hwnd, c.byref(owner))
        if pid == owner.value and user.IsWindowVisible(hwnd):
            text = c.create_unicode_buffer(256)
            user.GetWindowTextW(hwnd, text, 256)
            found[text.value] = hwnd
        return True
    if parent:
        user.EnumChildWindows(parent, visit, 0)
    else:
        user.EnumWindows(visit, 0)
    return found

def snapshot(hwnd):
    rect = w.RECT()
    user.GetClientRect(hwnd, c.byref(rect))
    width, height = rect.right, rect.bottom
    dc = w.HDC(user.GetDC(hwnd))
    target = w.HDC(gdi.CreateCompatibleDC(dc))
    bmp = w.HBITMAP(gdi.CreateCompatibleBitmap(dc, width, height))
    old = w.HANDLE(gdi.SelectObject(target, bmp))
    try:
        assert user.PrintWindow(hwnd, target, 1)
        data = c.create_string_buffer(width * height * 4)
        assert gdi.GetBitmapBits(bmp, len(data), data) == len(data)
        return Image.frombytes('RGB', (width, height), data, 'raw', 'BGRX')
    finally:
        gdi.SelectObject(target, old)
        gdi.DeleteObject(bmp)
        gdi.DeleteDC(target)
        user.ReleaseDC(hwnd, dc)

class App:
    def __init__(self, path=None):
        self.start = time.perf_counter()
        self.process = subprocess.Popen([str(path or ROOT / 'dist' / 'LanGlass.exe')], cwd=WORK)
        self.pid = self.process.pid
        self.hwnd = None

    def __enter__(self):
        try:
            def ready():
                if self.process.poll() is not None:
                    raise RuntimeError('App exited, code ' + str(self.process.returncode))
                return next((h for title, h in windows(self.pid).items() if 'LanGlass' in title), None)
            self.hwnd = wait_for(ready)
            self.url = self.qr()
            print('Launch to readable QR (including poll/decode): %.0f ms' % ((time.perf_counter()-self.start)*1000))
            return self
        except BaseException:
            print(windows(self.pid))
            self.close()
            raise

    def qr(self, previous=None):
        def decode():
            labels = windows(self.pid, self.hwnd)
            if labels.get('二维码'):
                user.SendMessageW(labels['二维码'], 0xF5, 0, 0)
                return None
            result = zxingcpp.read_barcode(snapshot(self.hwnd))
            if result and result.text != previous:
                return result.text
        return wait_for(decode)

    def verify_tls(self):
        # Match the peer against the *local program window* before using its
        # self-signed certificate as the only trust anchor in this connection.
        url = urlsplit(self.url)
        assert url.scheme == 'https'
        addr = (url.hostname, url.port)
        pem = ssl.get_server_certificate(addr, timeout=5)
        fingerprint = hashlib.sha256(ssl.PEM_cert_to_DER_cert(pem)).hexdigest().upper()
        labels = windows(self.pid, self.hwnd)
        assert any(fingerprint[:16] in label.replace(' ', '') for label in labels), 'Wrong desktop certificate'
        ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
        ctx.load_verify_locations(cadata=pem)
        with socket.create_connection(addr, timeout=5) as conn:
            with ctx.wrap_socket(conn, server_hostname=url.hostname) as tls:
                assert tls.version() in ('TLSv1.2', 'TLSv1.3')
                print('Verified local certificate and IP address over', tls.version())
        return fingerprint

    def click(self, title):
        btn = wait_for(lambda: windows(self.pid, self.hwnd).get(title))
        user.SendMessageW(btn, 0xF5, 0, 0)  # BM_CLICK

    def check_pages(self):
        # Only exercise our own idle window. Leave user preferences unchanged.
        style = user.GetWindowLongW(self.hwnd, -16)
        assert style & 0x40000 and style & 0x10000, 'Resize or maximize missing'
        self.click('设置')
        self.click('连接与权限')
        assert {'保存', '允许发现', '允许控制请求'} <= windows(self.pid, self.hwnd).keys()
        self.click('画面与文件')
        self.click('接收位置')
        assert '更改位置' in windows(self.pid, self.hwnd)
        self.click('查看配对码')
        assert self.qr() == self.url
        user.ShowWindow(self.hwnd, 6)
        wait_for(lambda: user.IsIconic(self.hwnd))
        duplicate = subprocess.run(self.process.args, cwd=WORK, timeout=6)
        assert duplicate.returncode == 0 and self.process.poll() is None
        wait_for(lambda: not user.IsIconic(self.hwnd))
        assert self.qr() == self.url
        print('Resizable window, settings, files and single-instance session reuse OK')

    def close(self):
        if self.hwnd:
            user.PostMessageW(self.hwnd, 0x10, 0, 0)
        try:
            self.process.wait(timeout=2)
        except subprocess.TimeoutExpired:
            self.process.terminate()
            self.process.wait(timeout=3)

    def __exit__(self, *args):
        self.close()

if __name__ == '__main__':
    with App(Path(sys.argv[1]) if len(sys.argv) > 1 else None) as app:
        time.sleep(.3)
        snapshot(app.hwnd).save(WORK / "window.png")
        app.verify_tls()
        app.check_pages()
        print("Desktop QR OK")
