using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace LanGlass
{
    internal sealed partial class MainWindow
    {
        private static readonly Color Ink = Color.FromArgb(23,43,63), Muted = Color.FromArgb(89,108,128),
            Teal = Color.FromArgb(0,117,108), Mint = Color.FromArgb(222,245,239), Navy = Color.FromArgb(17,48,65),
            Line = Color.FromArgb(222,231,236), Red = Color.FromArgb(182,56,54),
            Background = Color.FromArgb(243,247,249), Snow = Color.White;
        private enum Page { Home, Files, Settings }
        private Page page;
        private bool showQr, filling, building = true, picture;
        private int left, width, top, height, gap, side, block, rowHeight, rowTop;
        private DateTime noticeUntil;
        private string notice = "";
        private Tile home, files, settings, refresh, qrButton, copy, certificate, retry, saveName, directory, clearFolder;
        private Tile allow, viewOnly, deny, revoke, end, sendFiles, cancelFile, receiveFile;
        private Tile general, display, advertise, permits, defaults, folderLink, jump;
        private TextBox nameBox;
        private ComboBox adapters, lifetime, quality, rate;
        private readonly int[] minuteOptions = {2,5,10}, fpsOptions = {15,24,30};
        private readonly string[] qualityOptions = {"smooth","clear","native"};

        private int Units(int n) { return (int)Math.Round(n / dpi); }
        private int Clamp(int n, int min, int max) { return Math.Max(min, Math.Min(n, max)); }

        private void Notice(string text)
        {
            notice = text;
            noticeUntil = DateTime.UtcNow.AddSeconds(3);
            Invalidate();
        }

        private void CheckNotice()
        {
            if (notice != "" && DateTime.UtcNow >= noticeUntil) { notice = ""; Invalidate(); }
        }

        private void Navigate(Page next)
        {
            if (phase == Phase.Pending || requesting) return;
            page = next;
            notice = "";
            if (next == Page.Settings) { nameBox.Text = prefs.Name; FillNetworks(); }
            Arrange();
        }

        private void BuildControls()
        {
            home = Make("设备连接", delegate { Navigate(Page.Home); }, "devices");
            files = Make("文件传输", delegate { Navigate(Page.Files); }, "folder");
            settings = Make("设置", delegate { Navigate(Page.Settings); }, "\uE713");
            copy = Make("复制地址", CopyUrl);
            certificate = Make("", ShowCertificate);
            certificate.AccessibleName = "查看完整证书指纹";
            qrButton = Make("二维码", delegate { showQr = !showQr; Arrange(); });
            refresh = Make("换一个", delegate { if (server != null) server.Pairing.Renew(); UpdateState(); });
            refresh.AccessibleName = "更换配对码";
            deny = Make("拒绝", delegate { Decide(Phase.Denied); });
            viewOnly = Make("仅观看", delegate {
                if (server != null) server.Pairing.Decide(viewer, Phase.Approved, true);
                UpdateState();
            });
            allow = Make("允许查看", delegate { Decide(Phase.Approved); });
            end = Make("结束共享", delegate { Decide(Phase.Ended); });
            revoke = Make("停止控制", delegate {
                if (viewer != null) viewer.Grant(false);
                UpdateState();
            });
            sendFiles = Make("发送文件", ChooseFiles);
            cancelFile = Make("取消传输", delegate {
                if (viewer != null && job != null) viewer.Files.Cancel(job.Id);
                UpdateState();
            });
            receiveFile = Make("保存到…", SaveIncoming);
            retry = Make("重新检测", delegate { Connect(null); });
            jump = Make("查看配对码", delegate {
                picture = false;
                Navigate(server == null ? Page.Settings : Page.Home);
            });
            directory = Make("更改位置", delegate { PickFolder(); });
            clearFolder = Make("重置", delegate { prefs.Folder = ""; SaveSettings(); });
            general = Make("连接与权限", delegate { picture = false; Arrange(); });
            display = Make("画面与文件", delegate { picture = true; Arrange(); });
            defaults = Make("恢复默认", delegate { ResetSettings(); });
            saveName = Make("保存", delegate { ChangeName(); });
            nameBox = new TextBox { MaxLength=24, Font=UiFont(15), ForeColor=Ink, BorderStyle=BorderStyle.None,
                BackColor=Background, AccessibleName="电脑名称", Text=prefs.Name };
            nameBox.KeyDown += (s,e) => {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress=true; ChangeName(); }
                else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress=true; nameBox.Text=prefs.Name; }
            };
            Controls.Add(nameBox);
            adapters = Options("网络适配器");
            adapters.SelectionChangeCommitted += delegate {
                if (filling || viewer != null) return;
                int i = adapters.SelectedIndex - 1;
                if (i >= networks.Count) return;
                prefs.Adapter = i < 0 ? "" : networks[i].Id;
                Connect(i < 0 ? null : networks[i]);
                SaveSettings();
            };
            lifetime = Options("配对码有效期","2 分钟","5 分钟","10 分钟");
            lifetime.SelectionChangeCommitted += delegate { prefs.Minutes = minuteOptions[lifetime.SelectedIndex]; SaveSettings(); };
            quality = Options("默认桌面画质","流畅   ·   720p","高清   ·   1080p","精细   ·   最高 1600p");
            quality.SelectionChangeCommitted += delegate { prefs.Quality = qualityOptions[quality.SelectedIndex]; SaveSettings(); };
            rate = Options("桌面帧率上限","15 FPS","24 FPS","30 FPS");
            rate.SelectionChangeCommitted += delegate { prefs.Fps = fpsOptions[rate.SelectedIndex]; SaveSettings(); };
            advertise = Make("允许发现", delegate { prefs.Discovery = !prefs.Discovery; SaveSettings(); });
            permits = Make("允许控制请求", delegate { prefs.AllowControl = !prefs.AllowControl; SaveSettings(); });
            folderLink = Make("接收位置", delegate { Navigate(Page.Files); });
            AllowDrop = true;
            DragEnter += (s,e) => {
                if (CanSend() && e.Data.GetDataPresent(DataFormats.FileDrop) && (e.AllowedEffect & DragDropEffects.Copy) != 0)
                    e.Effect = DragDropEffects.Copy;
            };
            DragDrop += (s,e) => {
                if (!CanSend()) return;
                string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths == null || paths.Length == 0 || !paths.All(File.Exists))
                {
                    Notice("请拖入单个或多个文件，暂不支持文件夹");
                    return;
                }
                viewer.Files.Offer(paths);
                Navigate(Page.Files);
                UpdateState();
            };
            building = false;
        }

        private bool CanSend()
        {
            return viewer != null && !viewer.IsCast && viewer.State == Phase.Approved && !requesting &&
                !choosingFile && viewer.Files.Status().Id == null;
        }

        private void FillNetworks()
        {
            filling = true;
            adapters.BeginUpdate();
            try
            {
                adapters.Items.Clear();
                adapters.Items.Add("自动选择");
                foreach (var network in networks) adapters.Items.Add(network.ToString());
                adapters.SelectedIndex = networks.FindIndex(n => n.Id == prefs.Adapter) + 1;
                adapters.DropDownWidth = Px(324);
            }
            finally { adapters.EndUpdate(); filling = false; }
        }

        private void ChangeName()
        {
            string text = nameBox.Text.Trim();
            if (!Preferences.ValidName(text))
            {
                Notice("名称限 1 到 24 个普通字符");
                nameBox.SelectAll(); nameBox.Focus(); return;
            }
            prefs.Name = nameBox.Text = text;
            Notice("电脑名称已保存");
            SaveSettings();
        }

        private void PickFolder()
        {
            using (var picker = new FolderBrowserDialog { Description = "选择接收文件时默认打开的位置",
                SelectedPath = prefs.Folder, ShowNewFolderButton=true })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                if (!Directory.Exists(picker.SelectedPath) || picker.SelectedPath.StartsWith(@"\\"))
                {
                    Notice("请选择本地文件夹"); return;
                }
                prefs.Folder = picker.SelectedPath;
                SaveSettings();
            }
        }

        private void ResetSettings()
        {
            if (viewer != null) { Notice("断开连接后再恢复默认设置"); return; }
            if (MessageBox.Show(this, "恢复连接、权限、画面和接收目录的默认设置？\n恢复后会允许局域网内的 App 发现这台电脑。",
                "恢复默认设置", MessageBoxButtons.OKCancel, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.OK || viewer != null) return;
            var standard = new Preferences();
            nameBox.Text = prefs.Name = standard.Name;
            prefs.Adapter = prefs.Folder = "";
            prefs.Quality = standard.Quality;
            prefs.Fps = standard.Fps;
            prefs.Minutes = standard.Minutes;
            prefs.Discovery = prefs.AllowControl = true;
            Connect(null);
            SaveSettings();
        }

        private Font UiFont(int size)
        {
            return new Font("Microsoft YaHei UI", Px(size), FontStyle.Regular, GraphicsUnit.Pixel);
        }

        private ComboBox Options(string title, params string[] values)
        {
            var input = new ComboBox { AccessibleName=title, Font=UiFont(14), DropDownStyle=ComboBoxStyle.DropDownList,
                ForeColor=Ink, BackColor=Background, FlatStyle=FlatStyle.Flat, IntegralHeight=true };
            input.Items.AddRange(values);
            Controls.Add(input);
            return input;
        }

        private Tile Make(string title, EventHandler click, string glyph = "")
        {
            var button = new Tile { Text=title, AccessibleName=title, Glyph=glyph, Cursor=Cursors.Hand,
                FlatStyle=FlatStyle.Flat, UseVisualStyleBackColor=false, Visible=false, ScaleFactor=dpi };
            button.FlatAppearance.BorderSize=0;
            button.Click += click;
            Controls.Add(button);
            return button;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (!building && home != null && WindowState != FormWindowState.Minimized) Arrange();
        }

        private void Place(Control c, int x, int y, int w, int h)
        {
            c.Tag = true;
            c.SetBounds(Px(x), Px(y), Px(w), Px(h));
        }

        private void ButtonAt(Tile b, int x, int y, int w, int h, Color bg, Color fg, Color surround)
        {
            b.BackColor = bg;
            b.ForeColor = fg;
            b.Surround = surround;
            Place(b,x,y,w,h);
        }

        private void Nav(Tile b, int y, Page target)
        {
            b.Enabled = phase != Phase.Pending && !requesting;
            ButtonAt(b,12,y,side-24,46,target == page ? Mint : Snow,target == page ? Teal : Muted,Snow);
        }

        private void Arrange()
        {
            if (building || IsDisposed || WindowState == FormWindowState.Minimized) return;
            int w = Math.Max(712,Units(ClientSize.Width)), h = Math.Max(478,Units(ClientSize.Height));
            side = Clamp(w/5,140,210);
            gap = Clamp(w/30,18,42);
            width = Math.Min(1040,w-side-2*gap);
            left = side + (w-side-width)/2;
            top = Clamp(h/7,75,102);
            height = Math.Min(690,h-top-Clamp(h/22,16,40));
            block = Clamp((height-18)*56/100,196,326);
            rowTop = top + block + 16;
            rowHeight = (height-block-16)/2;
            SuspendLayout();
            foreach (Control c in Controls) c.Tag = null;
            Nav(home,top,Page.Home);
            Nav(files,top+53,Page.Files);
            Nav(settings,top+106,Page.Settings);
            int right = left + width;
            if (page == Page.Settings)
            {
                ButtonAt(general,left,top,120,39,picture ? Background : Mint,picture ? Muted : Teal,Background);
                ButtonAt(display,left+125,top,120,39,!picture ? Background : Mint,!picture ? Muted : Teal,Background);
                ButtonAt(defaults,right-100,top,100,39,Background,Muted,Background);
                rowTop = top+54;
                rowHeight = Math.Min(98,(height-54)/(picture ? 4 : 5));
                int span = Math.Min(301,width/2-14);
                int x = right-span-22, y = rowTop + rowHeight/2;
                if (picture)
                {
                    if (!quality.DroppedDown) quality.SelectedIndex=Array.IndexOf(qualityOptions,prefs.Quality);
                    if (!rate.DroppedDown) rate.SelectedIndex=Array.IndexOf(fpsOptions,prefs.Fps);
                    Place(quality,right-212,y-13,188,28);
                    Place(rate,right-212,y+rowHeight-13,188,28);
                    ButtonAt(folderLink,right-134,y+rowHeight*2-18,110,36,Mint,Teal,Snow);
                    if (server != null) ButtonAt(certificate,right-246,y+rowHeight*3-17,224,34,Background,Teal,Snow);
                }
                else
                {
                    Place(nameBox,x+10,y-11,span-94,25);
                    ButtonAt(saveName,right-86,y-17,64,34,Mint,Teal,Snow);
                    adapters.Enabled = viewer == null;
                    Place(adapters,x,y+rowHeight-13,span,28);
                    advertise.Toggle = prefs.Discovery;
                    permits.Toggle = prefs.AllowControl;
                    ButtonAt(advertise,right-92,y+rowHeight*2-20,72,40,Snow,Teal,Snow);
                    ButtonAt(permits,right-92,y+rowHeight*3-20,72,40,Snow,Teal,Snow);
                    if (!lifetime.DroppedDown) lifetime.SelectedIndex = Array.IndexOf(minuteOptions,prefs.Minutes);
                    Place(lifetime,right-148,y+rowHeight*4-13,124,28);
                    advertise.Invalidate(); permits.Invalidate();
                }
            }
            else if (page == Page.Home && code != null)
            {
                int pad = Clamp(width/21,22,41);
                int cy = top + block/2;
                int column = Math.Max(150,Math.Min(256,width/3));
                int codeX = left+pad;
                int size = CodeSize();
                ButtonAt(refresh,codeX+size*4+10,cy-15,74,34,Color.FromArgb(35,79,93),Snow,Navy);
                ButtonAt(qrButton,right-column/2-53,top+block-48,106,32,
                    Color.FromArgb(35,79,93),Snow,Navy);
                qrButton.Text = showQr ? "收起二维码" : "二维码";
                ButtonAt(copy,right-119,rowTop+(rowHeight-36)/2,96,36,Mint,Teal,Snow);
                ButtonAt(certificate,right-245,rowTop+rowHeight+(rowHeight-36)/2,222,36,Background,Teal,Snow);
            }
            else
            {
                int y = top+block-63;
                int x = left+24;
                if (page == Page.Files)
                {
                    ButtonAt(directory,right-127,rowTop+rowHeight/2-18,104,36,Mint,Teal,Snow);
                    if (prefs.Folder.Length > 0)
                        ButtonAt(clearFolder,right-198,rowTop+rowHeight/2-18,63,36,Background,Muted,Snow);
                    if (phase != Phase.Approved)
                    {
                        jump.Text = jump.AccessibleName = server == null ? "连接设置" : "查看配对码";
                        ButtonAt(jump,x,y,120,40,Mint,Teal,Snow);
                    }
                }
                if (phase == Phase.Pending || requesting)
                {
                    bool downgrade = phase == Phase.Pending && ((viewer.Purpose == Purpose.Control && viewer.ControlAllowed)
                        || viewer.Purpose == Purpose.CastControl);
                    ButtonAt(deny,x,y,96,41,Background,Ink,Snow);
                    if (downgrade) ButtonAt(viewOnly,right-270,y,110,41,Mint,Teal,Snow);
                    ButtonAt(allow,right-149,y,125,41,Teal,Snow,Snow);
                }
                else if (phase == Phase.Approved)
                {
                    bool transfer = job != null && job.Id != null;
                    bool incoming = transfer && job.Incoming && !job.Accepted;
                    ButtonAt(end,x,y,104,41,Color.FromArgb(253,235,234),Red,Snow);
                    if (controlling && !incoming) ButtonAt(revoke,x+116,y,106,41,Background,Ink,Snow);
                    if (transfer) ButtonAt(cancelFile,right-144,y,120,41,Background,Ink,Snow);
                    if (incoming) ButtonAt(receiveFile,right-260,y,106,41,Teal,Snow,Snow);
                    if (!viewer.IsCast && !transfer) ButtonAt(sendFiles,right-144,y,120,41,Teal,Snow,Snow);
                }
                else if (page == Page.Home && !locked && server == null)
                    ButtonAt(retry,x,y,120,40,Teal,Snow,Snow);
                if (page == Page.Home && server != null)
                    ButtonAt(certificate,right-245,rowTop+rowHeight+(rowHeight-36)/2,222,36,Background,Teal,Snow);
            }
            if (phase == Phase.Approved && (page == Page.Settings || requesting))
                ButtonAt(end,14,h-121,side-28,40,Color.FromArgb(253,235,234),Red,Snow);

            foreach (Control c in Controls)
            {
                bool on = c.Tag != null;
                if (c.Visible != on) c.Visible = on;
            }
            ResumeLayout(false);
            Invalidate();
        }

        private int CodeSize() { return Clamp(Math.Min(block/4, (width*2/3-120)/4),42,64); }
    }
}
