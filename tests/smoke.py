"""End-to-end Windows test. Only connect the local test browser to our own GUI.
Shows a small colored timing marker. Never saves desktop frames."""
import os
import sys
import statistics
import time
import tkinter
from pathlib import Path
from desktop import App, WORK, snapshot, wait_for, user
import psutil
from playwright.sync_api import sync_playwright

os.environ['PLAYWRIGHT_BROWSERS_PATH'] = str(WORK / 'browsers')
os.environ['TEMP'] = os.environ['TMP'] = str(WORK)
PORTRAIT = {'width': 390, 'height': 844}
LANDSCAPE = {'width': 844, 'height': 390}
BRIEF = '--brief' in sys.argv

def view(page):
    return page.evaluate("""() => {
        const s = document.querySelector('#screen'), r=s.getBoundingClientRect();
        return [r.x,r.y,r.right,r.bottom,s.width,s.height];
    }""")

def tap(page, selector):
    # Exercise a touchscreen on both engines. Only tap a visible button whose
    # centre passes hit testing at the current orientation and viewport size.
    def target():
        return page.evaluate("""selector => {
            const item = document.querySelector(selector);
            if (!item || item.disabled) return null;
            item.scrollIntoView({block:'nearest'});
            const r = item.getBoundingClientRect();
            const x=r.left+r.width/2, y=r.top+r.height/2;
            return r.width && r.height && item.contains(document.elementFromPoint(x,y)) ? [x,y] : null;
        }""", selector)
    page.touchscreen.tap(*wait_for(target))

def request_view(page, url):
    page.goto(url)
    tap(page, '[data-mode="view"]')
    tap(page, '#connect')

def pinch(page):
    cdp = page.context.new_cdp_session(page)
    def touch(event, points):
        cdp.send('Input.dispatchTouchEvent', {
            'type': event,
            'touchPoints': [dict(x=x, y=y, id=i) for i, (x, y) in enumerate(points)]
        })
        page.wait_for_timeout(60)
    # Pinch near the bottom right. Pan to the opposite edge with both fingers.
    touch('touchStart', [(330,488),(350,488)])
    touch('touchMove', [(75,488),(375,488)])
    touch('touchEnd', [])
    first = view(page)
    assert first[2]-first[0] >= 390 * 8, first
    def pan(direction, n):
        points = [[(20,70),(70,70)], [(315,650),(365,650)]][::direction]
        for _ in range(n):
            touch('touchStart', points[0])
            touch('touchMove', points[1])
            touch('touchEnd', [])
    pan(-1, 5)
    x,y,right,bottom,*_ = view(page)
    assert abs(right-390)<1 and abs(bottom-844)<1, view(page)
    pan(1, 16)
    x,y,*_ = view(page)
    assert abs(x)<1 and abs(y)<1, view(page)
    print('Two-finger pinch, bottom-right to top-left bounds OK')

def latency(page):
    marker = tkinter.Tk()
    marker.overrideredirect(True)
    marker.geometry('110x110+48+48')
    marker.attributes('-topmost', True)
    marker.update()
    values = []
    try:
        x = (marker.winfo_rootx()+55-user.GetSystemMetrics(76)) / user.GetSystemMetrics(78)
        y = (marker.winfo_rooty()+55-user.GetSystemMetrics(77)) / user.GetSystemMetrics(79)
        for red in [True, False]*(3 if BRIEF else 5):
            start = time.perf_counter()
            marker.configure(bg='#ee0033' if red else '#00ee55')
            marker.update()
            wait_for(lambda: page.evaluate("""([x,y,red]) => {
                const s=document.querySelector('#screen');
                const p=s.getContext('2d').getImageData(x*s.width,y*s.height,1,1).data;
                return red ? p[0]>190 && p[1]<40 : p[0]<40 && p[1]>190;
            }""", [x,y,red]), seconds=2.5, poll=.004)
            values.append(round((time.perf_counter()-start)*1000))
            page.wait_for_timeout(32 if BRIEF else 107)
    finally:
        marker.destroy()
    print("Marker change to canvas (ms)", values, "median", statistics.median(values))

def run(p, engine, exe):
    browser = (p.chromium.launch(channel='chrome', headless=True, args=['--no-proxy-server'])
               if engine=='chrome' else p.webkit.launch(headless=True))
    print(engine, browser.version)
    # Disposable test context. Only access the desktop whose local certificate
    # is verified below. Nothing is installed in Windows or a browser profile.
    context = browser.new_context(viewport=PORTRAIT, is_mobile=True, has_touch=True, ignore_https_errors=True,
        user_agent=('Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 Chrome/134 Mobile'
                    if engine=='chrome' else 'Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 Mobile/15E148 Safari/604.1'))
    page = context.new_page()
    page.set_default_timeout(6000)
    errors = []
    page.on('pageerror', lambda e: errors.append(str(e)))
    page.on('console', lambda m: print('browser', m.text) if m.type == 'error' else None)
    page.add_init_script("""(() => {
        window.metrics = {frames:0, bytes:0, start:0, last:0, png:0, avc:0};
        const draw = CanvasRenderingContext2D.prototype.drawImage;
        CanvasRenderingContext2D.prototype.drawImage = function(...args){
            const result = draw.apply(this,args), now=performance.now();
            if(!metrics.frames++) metrics.start = now;
            metrics.last = now;
            return result;
        };
        const WS = WebSocket;
        window.WebSocket = class extends WS {
            constructor(...args) {
                super(...args);
                this.addEventListener('message', e=>{
                    if(e.data instanceof ArrayBuffer) {
                        const b=new Uint8Array(e.data);
                        metrics.bytes += b.length;
                        if(b[0]===68 && b[5]===137)metrics.png++;
                        if(b[0]===86)metrics.avc++;
                    }
                });
            }
        }
    })()""")
    with App(exe) as app:
        base = app.url.split('#')[0]
        proc = psutil.Process(app.pid)
        assert base.split('/')[2].split(':')[0] in {
            a.address for addresses in psutil.net_if_addrs().values() for a in addresses}
        app.verify_tls()
        context.route('**/*', lambda route: route.continue_() if route.request.url.startswith(base) else route.abort())
        page.goto(base)
        page.wait_for_timeout(850)
        mem = proc.memory_info()
        print('Idle working set %.2f MiB, private %.2f MiB' % (mem.rss/2**20, mem.private/2**20))
        request_view(page, app.url)
        page.get_by_text('等待电脑确认',exact=True).wait_for()
        assert '#' not in page.url
        page.wait_for_timeout(350)
        assert page.evaluate('metrics.bytes') == 0
        snapshot(app.hwnd).save(WORK / 'pending.png')
        app.click('拒绝')
        page.locator('#status').filter(has_text='拒绝').wait_for()
        assert page.evaluate('metrics.bytes') == 0
        url = app.qr(app.url)
        request_view(page, app.url)
        page.locator('#status').filter(has_text='无效').wait_for()
        print("No frames before consent, denial and stale QR rejection OK")

        tap(page, '#code')
        page.keyboard.insert_text(url[-6:])
        tap(page, '#connect')
        page.get_by_text('等待电脑确认',exact=True).wait_for()
        other = context.new_page()
        request_view(other, url)
        other.locator('#status').filter(has_text='正忙').wait_for()
        other.close()
        assert page.evaluate('metrics.bytes') == 0
        start = time.perf_counter()
        app.click('允许查看')
        wait_for(lambda: page.evaluate("metrics.frames > 0"), poll=.005)
        print("Confirmed to first canvas frame %.0f ms" % ((time.perf_counter()-start)*1000))
        # A motionless desktop deliberately sends no duplicate frames.
        # Change the marker on every run instead of requiring idle frame traffic.
        latency(page)
        metrics = page.evaluate('metrics')
        assert metrics['frames'] >= 2, (metrics, page.locator('#status').inner_text(), errors)
        fps = (metrics['frames']-1)*1000/(metrics['last']-metrics['start'])
        print("Frame %.0fx%.0f, %.1f fps, %.1f KiB/frame" % (*view(page)[-2:],fps,metrics['bytes']/metrics['frames']/1024))
        print("Observed",metrics['png'],"lossless patches and",metrics['avc'],"AVC packets")
        if BRIEF:
            app.click('结束共享')
            page.locator('#status').filter(has_text='结束共享').wait_for()
            assert metrics['frames'] >= 6 and not errors
            browser.close()
            return
        assert metrics['frames'] >= 8
        snapshot(app.hwnd).save(WORK / 'sharing.png')
        if engine == 'chrome':
            pinch(page)
        page.set_viewport_size(LANDSCAPE)
        page.wait_for_timeout(250)
        tap(page, '#fit')
        x,y,right,bottom,w,h = view(page)
        assert abs(x+right-844)<1 and abs(y+bottom-390)<1 and abs((right-x)/(bottom-y)-w/h)<.01, view(page)
        assert abs(right-844)<1 or abs(bottom-390)<1
        page.set_viewport_size(PORTRAIT)
        page.wait_for_timeout(250)
        x,y,right,bottom,w,h = view(page)
        assert abs(x)<1 and abs(right-390)<1 and abs(y+bottom-844)<1, view(page)
        tap(page, '#disconnect')
        assert view(page)[-2:]==[0,0]
        again = app.qr(url)
        request_view(page, url)
        page.locator('#status').filter(has_text='无效').wait_for()
        request_view(page, again)
        page.get_by_text('等待电脑确认',exact=True).wait_for()
        app.click('允许查看')
        page.locator('#screen').wait_for()
        app.click('结束共享')
        page.locator('#status').filter(has_text='结束共享').wait_for()
        assert view(page)[-2:]==[0,0]
        newer = app.qr(again)
        request_view(page, again)
        page.locator('#status').filter(has_text='无效').wait_for()
        print('Orientation, fit, both sides disconnect, code renewal and manual entry OK')

        if engine == 'chrome':
            # Request, then stop responding to the host without closing the socket.
            page.evaluate("""pin=>{
                const ws = new WebSocket("wss://"+location.host+"/view");
                window.events=[];
                ws.onopen = ()=>ws.send("pair "+pin);
                ws.onmessage = ev => events.push(typeof ev.data=='string'?ev.data:'frame');
            }""",newer[-6:])
            wait_for(lambda: page.evaluate("events.includes('pending')"))
            app.click('允许查看')
            wait_for(lambda: page.evaluate("events.includes('ended')"), seconds=13.5)
            assert 1 <= page.evaluate("events.filter(x=>x==='frame').length") <= 2
            app.qr(newer)
            print("Silent peer timeout and two-frame backpressure OK")
        assert not errors, errors
    browser.close()

if __name__ == '__main__':
    with sync_playwright() as playwright:
        for name in [n for n in sys.argv[1:] if n != '--brief'] or ['chrome']:
            run(playwright, name, Path(os.environ['LANGLASS_TEST_EXE']) if 'LANGLASS_TEST_EXE' in os.environ else None)
