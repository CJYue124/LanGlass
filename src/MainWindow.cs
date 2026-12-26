using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using QRCoder;

namespace LanGlass
{
    internal sealed partial class MainWindow : Form
    {
        private readonly Timer timer = new Timer { Interval = 180 };
        private readonly ToolTip tip = new ToolTip { InitialDelay = 300 };
        private readonly Preferences prefs = Preferences.Load();
        private FileLink.Job job;
        private bool choosingFile;
        private PhoneWindow phoneWindow;
        private bool hotkey, requesting, controlling, locked;
        private readonly float dpi;
        private readonly Icon logo;
        private List<LanAddress> networks = new List<LanAddress>();
        private LocalServer server;
        private Viewer viewer;
        private Phase? phase;
        private string code, info, problem, lastTransfer = "";
        private Bitmap qr;
        private int retryTicks, remaining;
        private bool discoveryFailed;

        [DllImport("user32.dll")]
        private static extern bool FlashWindow(IntPtr window, bool invert);
        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr window, int id);

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312 && m.WParam.ToInt32() == 74)
            {
                Decide(Phase.Ended);
                return;
            }
            base.WndProc(ref m);
        }

        public MainWindow()
        {
            Text = "局域网投屏   ·   LanGlass";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            logo = new Icon(Icon, 48, 48);
            DoubleBuffered = true;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Background;
            AutoScaleMode = AutoScaleMode.None;
            var area = Screen.FromControl(this).WorkingArea;
            using (var g = CreateGraphics())
                dpi = Math.Min(g.DpiX / 96f, Math.Min((area.Width - 28) / 712f,(area.Height - 68) / 478f));
            MinimumSize = SizeFromClientSize(new Size(Px(712), Px(478)));
            ClientSize = new Size(Math.Min(Px(prefs.Width), area.Width - Px(32)),
                Math.Min(Px(prefs.Height), area.Height - Px(54)));
            BuildControls();
            Arrange();
            if (prefs.Maximized) WindowState = FormWindowState.Maximized;

            Shown += delegate
            {
                NetworkChange.NetworkAddressChanged += NetworkChanged;
                SystemEvents.SessionSwitch += SessionChanged;
                SystemEvents.PowerModeChanged += PowerChanged;
                Connect(null);
                timer.Start();
            };
            timer.Tick += delegate
            {
                if (Program.RequestedActivation())
                {
                    if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                    Activate();
                }
                if (!locked && (server == null || server.Failed) && ++retryTicks >= 28) Connect(null);
                else UpdateState();
            };
        }

        private int Px(float n) { return (int)Math.Round(dpi * n); }

        private void ApplySettings()
        {
            if (server == null) return;
            server.DisplayName = prefs.Name;
            server.Pairing.Configure(prefs);
            discoveryFailed = !server.SetDiscovery(prefs.Discovery);
        }

        private void SaveSettings()
        {
            if (!prefs.Save()) Notice("设置仅本次有效，请检查目录权限");
            ApplySettings();
            UpdateState();
            Arrange();
        }

        private void Decide(Phase decision)
        {
            if (decision != Phase.Ended && viewer != null && viewer.State == Phase.Approved && viewer.ControlRequested)
                viewer.Grant(decision == Phase.Approved);
            else if (server != null) server.Pairing.Decide(viewer, decision);
            UpdateState();
        }

        private void ShowCertificate(object sender, EventArgs e)
        {
            if (server == null) return;
            var id = server.Identity;
            string lines = String.Join("\n", Enumerable.Range(0, 4).Select(i =>
                String.Join("  ", Enumerable.Range(i*4, 4).Select(j => id.Fingerprint.Substring(j*4, 4)))));
            MessageBox.Show(this, server.Url + "\n\n本机自签名证书的 SHA-256 指纹\n\n" + lines +
                "\n\n请在首次连接时与手机显示的指纹核对。\n指纹不一致时，请取消连接。\n" +
                (id.Saved ? "证书保存在当前 Windows 账户下。" : "本次使用临时证书，重启后需重新核对。"),
                "核对加密连接", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void CopyUrl(object sender, EventArgs e)
        {
            if (server == null) return;
            try { Clipboard.SetText(server.Url.Substring(8)); tip.Show("地址已复制", copy, 0, -Px(28), 1200); }
            catch (ExternalException) { tip.Show("剪贴板正忙，请重试", copy, 0, -Px(28), 1500); }
        }

        private void ChooseFiles(object sender, EventArgs e)
        {
            var peer = viewer;
            if (peer == null || choosingFile) return;
            choosingFile = true;
            try
            {
                using (var picker = new OpenFileDialog { Multiselect=true, RestoreDirectory=true,
                    Title="发送到 " + peer.Device + " · 可多选，每个文件不超过 128 MB" })
                    if (picker.ShowDialog(this) == DialogResult.OK && viewer == peer)
                        peer.Files.Offer(picker.FileNames);
            }
            finally { choosingFile = false; UpdateState(); }
        }

        private void SaveIncoming(object sender, EventArgs e)
        {
            var peer = viewer;
            var offer = job;
            if (peer == null || offer == null || choosingFile) return;
            choosingFile = true;
            try
            {
                using (var picker = new SaveFileDialog { FileName=offer.Name, OverwritePrompt=true,
                    InitialDirectory=Directory.Exists(prefs.Folder) ? prefs.Folder : "",
                    RestoreDirectory=true, AddExtension=false, Title="保存来自 " + peer.Device + " 的文件" })
                {
                    if (picker.ShowDialog(this) == DialogResult.OK && viewer == peer)
                        peer.Files.Accept(offer.Id, picker.FileName, File.Exists(picker.FileName));
                    else peer.Files.Cancel(offer.Id);
                }
            }
            finally { choosingFile = false; UpdateState(); }
        }

        private static string SizeText(long bytes)
        {
            return bytes < 1024 ? bytes + " B" : bytes < 1048576 ? (bytes/1024.0).ToString("0.0") + " KB" :
                (bytes/1048576.0).ToString("0.0") + " MB";
        }

        private void OnUi(Action action)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(action); }
            catch (InvalidOperationException) { }
        }

        private void NetworkChanged(object sender, EventArgs e) { OnUi(delegate { Connect(null); }); }
        private void SessionChanged(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock || e.Reason == SessionSwitchReason.ConsoleDisconnect ||
                e.Reason == SessionSwitchReason.RemoteDisconnect)
                OnUi(delegate { locked = true; Disconnect(); UpdateState(); });
            if (e.Reason == SessionSwitchReason.SessionUnlock || e.Reason == SessionSwitchReason.ConsoleConnect ||
                e.Reason == SessionSwitchReason.RemoteConnect)
                OnUi(delegate { locked = false; Connect(null); });
        }
        private void PowerChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend) OnUi(delegate { Disconnect(); UpdateState(); });
            if (e.Mode == PowerModes.Resume) OnUi(delegate { Connect(null); });
        }

        private void Disconnect()
        {
            if (server != null) { server.Dispose(); server = null; }
        }

        private void Connect(LanAddress selected)
        {
            if (locked) return;
            retryTicks = 0;
            try
            {
                networks = LanAddress.GetAll();
                if (selected == null && prefs.Adapter.Length > 0)
                    selected = networks.FirstOrDefault(a => a.Id == prefs.Adapter);
                var next = selected == null ? null : networks.FirstOrDefault(a =>
                    a.IP.Equals(selected.IP) && a.Mask.Equals(selected.Mask));
                if (next == null) next = networks.FirstOrDefault();
                if (server == null || server.Failed || next == null ||
                    !next.IP.Equals(server.Address.IP) || !next.Mask.Equals(server.Address.Mask))
                {
                    Disconnect();
                    if (next != null)
                    {
                        server = new LocalServer(next);
                        ApplySettings();
                    }
                }
                problem = "连接 Wi-Fi 或有线局域网后，将自动重试。";
            }
            catch (NetworkInformationException) { Disconnect(); problem = "无法读取网络信息，请检查网络连接。"; }
            catch (System.Security.Cryptography.CryptographicException) { Disconnect(); problem = "无法创建 TLS 证书，请检查 Windows 加密服务。"; }
            catch (SocketException) { Disconnect(); problem = "无法监听本地地址，请检查网络或端口占用。"; }
            FillNetworks();
            UpdateState();
            Arrange();
        }

        private void UpdateState()
        {
            var current = server == null ? null : server.Pairing.Active;
            Phase? state = current == null ? (Phase?)null : current.State;
            bool asks = current != null && current.ControlRequested;
            bool controls = current != null && current.ControlEnabled;
            bool filesOnly = current != null && current.Purpose == Purpose.Files;
            bool isCast = current != null && current.IsCast;
            var nextJob = state == Phase.Approved && !isCast ? current.Files.Status() : null;
            bool transfer = nextJob != null && nextJob.Id != null;
            bool incoming = transfer && nextJob.Incoming && !nextJob.Accepted;
            bool newFile = incoming && !asks && (requesting || job == null || job.Id != nextJob.Id);
            bool openedFiles = state == Phase.Approved && filesOnly && phase != Phase.Approved;
            string pin = server == null || current != null ? null : server.Pairing.Code;
            string detail = "";
            if (state == Phase.Pending)
                detail = "请核对设备，" + Math.Max(0, Pairing.RequestSeconds - (int)current.Waiting.Elapsed.TotalSeconds) + " 秒后请求失效";
            if (state == Phase.Approved)
                detail = current.Sharing.Elapsed.ToString(@"hh\:mm\:ss") +
                    (filesOnly ? "" : current.Height > 0 ? "     " + current.Width + " × " + current.Height +
                        (current.Fps > 0 ? "     " + current.Fps + " FPS" : "") : isCast ? "     等待手机画面…" : "     正在采集桌面…");
            if (nextJob != null && (filesOnly || transfer) && !asks)
                detail = !transfer ? nextJob.Summary :
                    nextJob.Accepted ? nextJob.Summary + "   " + SizeText(nextJob.Progress) + " / " + SizeText(nextJob.Length) :
                    SizeText(nextJob.Length) + (incoming ? "   ·   请确认保存位置" : "   ·   等待对方接收");
            string identity = pin == null ? null : server.Url + "/#code=" + pin;
            int seconds = pin == null ? 0 : server.Pairing.RemainingSeconds;
            bool changed = remaining != seconds || viewer != current || phase != state || code != identity || info != detail ||
                controlling != controls || requesting != asks || newFile ||
                (job != null && nextJob != null && (job.Id != nextJob.Id || job.Progress != nextJob.Progress));
            bool request = (viewer != current && state == Phase.Pending) || (asks && !requesting);
            if (viewer != current && phoneWindow != null)
            {
                if (!phoneWindow.IsDisposed) phoneWindow.Close();
                phoneWindow = null;
            }
            if (viewer != current)
            {
                if (current != null) showQr = false;
                lastTransfer = "";
            }
            remaining = seconds;
            if (nextJob != null && !transfer && nextJob.Summary != "请选择文件，或等待对方发送。")
                lastTransfer = nextJob.Summary;
            viewer = current;
            job = nextJob;
            requesting = asks;
            controlling = controls;
            phase = state;
            if (state == Phase.Approved && !hotkey && changed)
                hotkey = RegisterHotKey(Handle, 74, 3, (uint)Keys.F9);
            else if (state != Phase.Approved && hotkey)
            {
                UnregisterHotKey(Handle, 74);
                hotkey = false;
            }
            info = detail;
            if (code != identity)
            {
                code = identity;
                if (qr != null) { qr.Dispose(); qr = null; }
                if (code != null)
                {
                    using (var data = QRCodeGenerator.GenerateQrCode(code, QRCodeGenerator.ECCLevel.M))
                    using (var image = new QRCode(data))
                        qr = image.GetGraphic(Math.Max(1, Px(164) / data.ModuleMatrix.Count), Ink, Color.White, true);
                }
            }
            if (server != null && (changed || certificate.Text.Length == 0))
                certificate.Text = String.Join(" ", Enumerable.Range(0, 4)
                    .Select(i => server.Identity.Fingerprint.Substring(i * 4, 4))) + "   ›";
            bool controlRequest = state == Phase.Pending && current.Purpose == Purpose.Control && current.ControlAllowed;
            allow.Text = allow.AccessibleName = isCast ? (current.Purpose == Purpose.CastControl ? "接收并控制" : "接收投屏") :
                filesOnly ? "允许传文件" : controlRequest || asks ? "允许控制" : "允许查看";
            end.Text = end.AccessibleName = filesOnly || isCast ? "断开" : "结束共享";
            if (request) page = Page.Home;
            else if (newFile || openedFiles) page = Page.Files;
            if (isCast && state == Phase.Approved && phoneWindow == null)
            {
                phoneWindow = new PhoneWindow(current);
                phoneWindow.Show();
            }
            if (changed || request) Arrange();
            if (request || newFile)
            {
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                if (request) deny.Select();
                else cancelFile.Select();
                FlashWindow(Handle, true);
            }
            if (changed) Invalidate();
            CheckNotice();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            prefs.Maximized = WindowState == FormWindowState.Maximized ||
                (WindowState == FormWindowState.Minimized && prefs.Maximized);
            if (WindowState == FormWindowState.Normal)
            {
                prefs.Width = Units(ClientSize.Width);
                prefs.Height = Units(ClientSize.Height);
            }
            prefs.Save();
            NetworkChange.NetworkAddressChanged -= NetworkChanged;
            SystemEvents.SessionSwitch -= SessionChanged;
            SystemEvents.PowerModeChanged -= PowerChanged;
            timer.Dispose();
            tip.Dispose();
            Disconnect();
            if (phoneWindow != null && !phoneWindow.IsDisposed) phoneWindow.Close();
            if (qr != null) qr.Dispose();
            logo.Dispose();
            base.OnFormClosed(e);
        }
    }
}
