using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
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
    internal sealed class MainWindow : Form
    {
        private static readonly Color Ink = Color.FromArgb(18, 44, 62), Muted = Color.FromArgb(86, 108, 121),
            Teal = Color.FromArgb(0, 126, 118), Mint = Color.FromArgb(227, 246, 240),
            Line = Color.FromArgb(219, 231, 231), Red = Color.FromArgb(190, 64, 59);
        private readonly Timer timer = new Timer { Interval = 180 };
        private readonly ToolTip tip = new ToolTip { InitialDelay = 300 };
        private readonly Button copy, refresh, choose, allow, deny, end, retry, viewOnly, revoke;
        private readonly Button sendFiles, receiveFile, cancelFile, certificate;
        private FileLink.Job job;
        private bool choosingFile;
        private PhoneWindow phoneWindow;
        private bool hotkey;
        private bool requesting, controlling;
        private readonly float dpi;
        private readonly Icon logo;
        private List<LanAddress> networks = new List<LanAddress>();
        private LocalServer server;
        private Viewer viewer;
        private Phase? phase;
        private string code, info, problem;
        private Bitmap qr;
        private bool locked;
        private int retryTicks;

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
            BackColor = Color.FromArgb(243, 248, 248);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.None;
            using (var g = CreateGraphics()) dpi = g.DpiX / 96f;
            ClientSize = new Size(Px(668), Px(418));

            choose = ActionButton("", "切换局域网", 22, 367, 172, 33, BackColor, Muted, PickNetwork);
            certificate = ActionButton("", "查看 TLS 证书指纹", 281, 367, 365, 33, BackColor, Teal, ShowCertificate);
            copy = ActionButton("\uE8C8", "复制地址", 574, 193, 36, 34, Color.White, Teal, CopyUrl);
            refresh = ActionButton("\uE72C", "更换配对码", 574, 274, 36, 34, Color.White, Teal,
                delegate { if (server != null) server.Pairing.Renew(); UpdateState(); });
            deny = ActionButton("拒绝", "拒绝", 253, 263, 80, 44, BackColor, Ink, delegate { Decide(Phase.Denied); });
            viewOnly = ActionButton("仅观看", "仅观看", 342, 263, 100, 44, BackColor, Ink, delegate {
                if (server != null) server.Pairing.Decide(viewer, Phase.Approved, true);
                UpdateState();
            });
            allow = ActionButton("允许查看", "允许查看", 451, 263, 142, 44, Teal, Color.White, delegate { Decide(Phase.Approved); });
            end = ActionButton("结束共享", "结束共享", 253, 263, 108, 44, Red, Color.White, delegate { Decide(Phase.Ended); });
            revoke = ActionButton("停止控制", "停止控制", 371, 263, 108, 44, BackColor, Ink, delegate {
                if (viewer != null) viewer.Grant(false);
                UpdateState();
            });
            sendFiles = ActionButton("发送文件", "发送文件", 489, 263, 116, 44, Teal, Color.White, ChooseFiles);
            cancelFile = ActionButton("取消传输", "取消传输", 489, 263, 116, 44, BackColor, Ink, delegate {
                if (viewer != null && job != null) viewer.Files.Cancel(job.Id);
                UpdateState();
            });
            receiveFile = ActionButton("保存到…", "保存到…", 371, 263, 108, 44, Teal, Color.White, SaveIncoming);
            retry = ActionButton("重新检测", "重新检测", 253, 263, 145, 44, Teal, Color.White, delegate { Connect(null); });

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
                if (!locked && (server == null || server.Failed) && ++retryTicks >= 28) Connect(null);
                else UpdateState();
            };
        }

        private int Px(float n) { return (int)Math.Round(dpi * n); }

        private Button ActionButton(string title, string hint, int x, int y, int w, int h, Color bg, Color fg, EventHandler click)
        {
            bool glyph = title.Length == 1;
            var b = new RoundedButton
            {
                Bounds = new Rectangle(Px(x), Px(y), Px(w), Px(h)),
                BackColor = bg, ForeColor = fg, Text = title, AccessibleName = hint,
                Font = new Font(glyph ? "Segoe MDL2 Assets" : "Microsoft YaHei UI",
                    glyph ? 16 : h < 40 ? 13 : 15, glyph || h < 40 ? FontStyle.Regular : FontStyle.Bold, GraphicsUnit.Pixel),
                Cursor = Cursors.Hand, FlatStyle = FlatStyle.Flat, Visible = false
            };
            b.FlatAppearance.BorderSize = 0;
            b.Click += click;
            if (glyph) tip.SetToolTip(b, hint);
            Controls.Add(b);
            return b;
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
            try { Clipboard.SetText(server.Url); tip.Show("地址已复制", copy, 0, -Px(28), 1200); }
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

        private void PickNetwork(object sender, EventArgs e)
        {
            var menu = new ContextMenuStrip();
            foreach (var item in networks)
            {
                var option = new ToolStripMenuItem(item.ToString()) { Checked = server != null && item.IP.Equals(server.Address.IP) };
                option.Click += delegate { Connect(item); };
                menu.Items.Add(option);
            }
            menu.Closed += delegate { BeginInvoke((Action)menu.Dispose); };
            menu.Show(choose, new Point(0, choose.Height));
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
                if (selected == null && server != null && !server.Failed)
                    selected = server.Address;
                var next = selected == null ? null : networks.FirstOrDefault(a =>
                    a.IP.Equals(selected.IP) && a.Mask.Equals(selected.Mask));
                if (next == null) next = networks.FirstOrDefault();
                if (server == null || server.Failed || next == null ||
                    !next.IP.Equals(server.Address.IP) || !next.Mask.Equals(server.Address.Mask))
                {
                    Disconnect();
                    if (next != null) server = new LocalServer(next);
                }
                problem = "连接 Wi-Fi 或有线局域网后，将自动重试。";
            }
            catch (NetworkInformationException) { Disconnect(); problem = "无法读取网络信息，请检查网络连接。"; }
            catch (System.Security.Cryptography.CryptographicException) { Disconnect(); problem = "无法创建 TLS 证书，请检查 Windows 加密服务。"; }
            catch (SocketException) { Disconnect(); problem = "无法监听本地地址，请检查网络或端口占用。"; }
            UpdateState();
            Invalidate();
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
            bool newFile = incoming && (job == null || job.Id != nextJob.Id);
            string pin = server == null || current != null ? null : server.Pairing.Code;
            string detail = "";
            if (state == Phase.Pending)
                detail = "请核对设备，" + Math.Max(0, Pairing.RequestSeconds - (int)current.Waiting.Elapsed.TotalSeconds) + " 秒后请求失效";
            if (state == Phase.Approved)
                detail = current.Sharing.Elapsed.ToString(@"hh\:mm\:ss") +
                    (filesOnly || isCast ? "" : current.Height > 0 ? "     " + current.Width + " × " + current.Height +
                        (current.Fps > 0 ? "     " + current.Fps + " FPS" : "") : "     正在采集桌面…");
            if (nextJob != null && (filesOnly || transfer || nextJob.Summary != "请选择文件，或等待对方发送。"))
                detail = !transfer ? nextJob.Summary :
                    nextJob.Accepted ? nextJob.Summary + "   " + SizeText(nextJob.Progress) + " / " + SizeText(nextJob.Length) :
                    SizeText(nextJob.Length) + (incoming ? "   ·   请确认保存位置" : "   ·   等待对方接收");
            string identity = pin == null ? null : server.Url + "/#code=" + pin;
            bool changed = viewer != current || phase != state || code != identity || info != detail ||
                controlling != controls || requesting != asks || newFile ||
                (job != null && nextJob != null && (job.Id != nextJob.Id || job.Progress != nextJob.Progress));
            bool request = (viewer != current && state == Phase.Pending) || (asks && !requesting);
            if (viewer != current && phoneWindow != null)
            {
                if (!phoneWindow.IsDisposed) phoneWindow.Close();
                phoneWindow = null;
            }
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
                        qr = image.GetGraphic(Math.Max(1, Px(238) / data.ModuleMatrix.Count), Ink, Color.White, true);
                }
            }
            copy.Visible = refresh.Visible = code != null;
            certificate.Visible = server != null;
            if (server != null)
                certificate.Text = "TLS 加密   ·   指纹  " + String.Join(" ", Enumerable.Range(0, 4)
                    .Select(i => server.Identity.Fingerprint.Substring(i * 4, 4))) + "  ›";
            bool controlRequest = state == Phase.Pending && current.Purpose == Purpose.Control;
            allow.Visible = deny.Visible = state == Phase.Pending || asks;
            allow.Text = allow.AccessibleName = isCast ? (current.Purpose == Purpose.CastControl ? "接收并控制" : "接收投屏") :
                filesOnly ? "允许传文件" : controlRequest || asks ? "允许控制" : "允许查看";
            viewOnly.Visible = controlRequest || (isCast && state == Phase.Pending && current.Purpose == Purpose.CastControl);
            end.Visible = state == Phase.Approved && !asks;
            end.Text = end.AccessibleName = filesOnly || isCast ? "断开" : "结束共享";
            revoke.Visible = state == Phase.Approved && controls && !incoming;
            sendFiles.Visible = state == Phase.Approved && !isCast && !transfer && !asks;
            receiveFile.Visible = incoming && !asks;
            cancelFile.Visible = transfer && !asks;
            if (isCast && state == Phase.Approved && phoneWindow == null)
            {
                phoneWindow = new PhoneWindow(current);
                phoneWindow.Show(this);
            }
            retry.Visible = server == null && !locked;
            choose.Visible = server != null && networks.Count > 1 && current == null;
            if (choose.Visible) choose.Text = server.Address.Name + "  ˅";
            if (request || newFile)
            {
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                if (request) deny.Select();
                else cancelFile.Select();
                FlashWindow(Handle, true);
            }
            if (changed) Invalidate();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            NetworkChange.NetworkAddressChanged -= NetworkChanged;
            SystemEvents.SessionSwitch -= SessionChanged;
            SystemEvents.PowerModeChanged -= PowerChanged;
            timer.Dispose();
            tip.Dispose();
            Disconnect();
            if (qr != null) qr.Dispose();
            logo.Dispose();
            base.OnFormClosed(e);
        }

        private void Label(Graphics g, string value, int x, int y, int w, int h, int size, Color color,
            bool bold = false, string family = "Microsoft YaHei UI", bool right = false)
        {
            using (var font = new Font(family, size * dpi, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
            {
                TextRenderer.DrawText(g, value, font, new Rectangle(Px(x), Px(y), Px(w), Px(h)), color,
                    TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | (right ? TextFormatFlags.Right : TextFormatFlags.Left));
            }
        }

        private static GraphicsPath Round(Rectangle rect, int radius)
        {
            var path = new GraphicsPath();
            int d = 2 * radius;
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right-d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right-d, rect.Bottom-d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom-d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.DrawIcon(logo, new Rectangle(Px(28), Px(21), Px(38), Px(38)));
            Label(g, "局域网投屏", 77, 19, 132, 40, 23, Ink, true);
            Label(g, "v" + typeof(Program).Assembly.GetName().Version.ToString(3), 208, 23, 198, 36, 14, Muted, false, "Segoe UI");
            bool offline = server == null;
            string status = offline ? "未连接" : phase == Phase.Pending || requesting ? "等待确认" : controlling ? "控制中" :
                phase == Phase.Approved && viewer.Purpose == Purpose.Files ? "仅传文件" :
                phase == Phase.Approved && viewer.IsCast ? "接收投屏" :
                phase == Phase.Approved ? "正在共享" : phase != null ? "断开中" : "等待连接";
            Color accent = offline ? Muted : controlling ? Red : phase == Phase.Pending || requesting ? Color.FromArgb(167, 98, 0) : Teal;
            using (var pill = Round(new Rectangle(Px(533), Px(25), Px(108), Px(31)), Px(15)))
            using (var fill = new SolidBrush(offline ? Line : controlling ? Color.MistyRose :
                phase == Phase.Pending || requesting ? Color.FromArgb(255, 241, 210) : Mint))
            using (var dot = new SolidBrush(accent))
            {
                g.FillPath(fill, pill);
                g.FillEllipse(dot, Px(548), Px(37), Px(7), Px(7));
            }
            Label(g, status, 564, 24, 76, 32, 14, accent, true);
            using (var card = Round(new Rectangle(Px(24), Px(80), Px(620), Px(276)), Px(21)))
            using (var pen = new Pen(Line, dpi))
            {
                g.FillPath(Brushes.White, card);
                g.DrawPath(pen, card);
            }
            if (qr != null) DrawPairing(g);
            else DrawSession(g);

            if (!choose.Visible)
            {
                Label(g, "\uE701", 32, 366, 25, 35, 16, Muted, false, "Segoe MDL2 Assets");
                Label(g, offline ? "未连接局域网" : server.Address.Name, 57, 366, 217, 35, 13, Muted);
            }
        }

        private void DrawPairing(Graphics g)
        {
            g.DrawImageUnscaled(qr, Px(158) - qr.Width / 2, Px(218) - qr.Height / 2);
            using (var pen = new Pen(Line, dpi)) g.DrawLine(pen, Px(289), Px(113), Px(289), Px(323));
            Label(g, "用手机扫码连接", 321, 106, 291, 36, 23, Ink, true);
            Label(g, "同一局域网 · 首次连接请核对下方证书指纹", 322, 143, 306, 24, 14, Muted);
            Label(g, "浏览器地址", 322, 174, 278, 22, 13, Muted);
            Label(g, server.Url, 322, 195, 252, 30, server.Url.Length > 25 ? 16 : 18, Ink, true, "Segoe UI");
            using (var pen = new Pen(Line, dpi)) g.DrawLine(pen, Px(322), Px(238), Px(609), Px(238));
            Label(g, "临时配对码", 322, 251, 272, 22, 13, Muted);
            string pin = code.Substring(code.Length - 6);
            for (int i = 0; i < 6; i++)
                Label(g, pin[i].ToString(), 322 + 26 * i + (i >= 3 ? 12 : 0), 268, 30, 46, 35, Teal, true, "Consolas");
        }

        private void DrawSession(Graphics g)
        {
            bool sharing = phase == Phase.Approved, pending = phase == Phase.Pending;
            bool askControl = requesting || (pending && viewer.Purpose == Purpose.Control);
            bool filesOnly = viewer != null && viewer.Purpose == Purpose.Files;
            bool cast = viewer != null && viewer.IsCast;
            bool transfer = job != null && job.Id != null && !askControl;
            using (var circle = new SolidBrush(Mint)) g.FillEllipse(circle, Px(72), Px(147), Px(137), Px(137));
            string symbol = transfer || filesOnly ? "\uE8B7" : cast ? "\uE8EA" :
                sharing ? "\uE7F4" : pending ? "\uE8EA" : "\uE701";
            Label(g, symbol, 109, 171, 80, 88, 62, Teal, false, "Segoe MDL2 Assets");
            string title = cast ? (pending ? "接收手机画面吗？" : "正在查看手机画面") :
                askControl ? "允许对方操作电脑吗？" : filesOnly && pending ? "允许互传文件吗？" :
                transfer ? job.Incoming ? "来自手机的文件" : "发送到手机" :
                filesOnly ? "文件传输" : controlling ? "对方正在控制电脑" :
                sharing ? "正在共享完整桌面" : pending ? "允许查看完整桌面吗？" :
                viewer != null ? "正在断开…" : locked ? "电脑已锁定" : "等待局域网连接";
            Label(g, title, 252, 121, 378, 39, 23, Ink, true);
            if (viewer != null)
            {
                Label(g, viewer.Device + "   ·   " + viewer.Address, 253, 166, 370, 26, 17, Teal, true, "Segoe UI");
                string note = cast ? ((pending ? viewer.Purpose == Purpose.CastControl : viewer.Phone.Interactive) ?
                    "手机请求投屏，并允许电脑发送触控操作。" : "仅接收手机画面，不共享电脑桌面。") :
                    askControl ? "对方将看到完整桌面，并可使用鼠标和键盘。" :
                    transfer ? job.Name : filesOnly ? "不共享屏幕。每份文件由接收方确认保存。" :
                    controlling ? (hotkey ? "按 Ctrl + Alt + F9 可立即断开。" : "点击停止控制可切换为仅观看。") :
                    "对方可查看所有显示器的画面，无法操作电脑。";
                Label(g, note, 253, 201, 365, 24, 14, askControl || (controlling && !transfer) ? Red : Ink);
                Label(g, info, 253, 225, 370, 24, 14, Muted);
                if (transfer && job.Accepted)
                {
                    using (var track = new SolidBrush(Line)) g.FillRectangle(track, Px(253), Px(250), Px(352), Px(4));
                    float progress = job.Length == 0 ? 1 : job.Progress/(float)job.Length;
                    using (var fill = new SolidBrush(Teal)) g.FillRectangle(fill, Px(253), Px(250), Px(352*progress), Px(4));
                }
            }
            else Label(g, problem ?? "正在检测可用网络…", 253, 174, 374, 32, 15, Muted);
        }

        private sealed class RoundedButton : Button
        {
            private bool hover;
            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                var rect = ClientRectangle;
                float factor = g.DpiX / 96f;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Top > Parent.Height * .85 ? Parent.BackColor : Color.White);
                using (var shape = Round(rect, (int)(factor * 9)))
                using (var fill = new SolidBrush(BackColor))
                using (var shade = new SolidBrush(Color.FromArgb(hover ? 22 : 0, Teal)))
                {
                    g.FillPath(fill, shape);
                    g.FillPath(shade, shape);
                }
                using (var f = new Font(Font.FontFamily, Font.Size * factor, Font.Style, GraphicsUnit.Pixel))
                    TextRenderer.DrawText(g, Text, f, rect, ForeColor, TextFormatFlags.HorizontalCenter |
                        TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
                if (Focused && ShowFocusCues)
                    ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(rect, -5, -5));
            }
        }
    }
}
