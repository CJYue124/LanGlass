using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace LanGlass
{
    // The Android sender owns projection and may independently withdraw control.
    internal sealed class PhoneScreen : IDisposable
    {
        internal const int MaxFrame = 3 * 1024 * 1024;
        private readonly object gate = new object();
        private readonly Queue<string> actions = new Queue<string>();
        private Bitmap latest, spare;
        private bool closed;
        public volatile bool Interactive;
        public volatile string Status = "等待手机画面…";
        public event Action FrameReady;

        public void Receive(ArraySegment<byte> frame)
        {
            if (frame.Count < 4 || frame.Array[frame.Offset] != 255 || frame.Array[frame.Offset+1] != 216)
                throw new FormatException();
            try
            {
                using (var source = new MemoryStream(frame.Array,frame.Offset,frame.Count,false))
                using (var jpeg = Image.FromStream(source, false, false))
                {
                    if (jpeg.Width > 2048 || jpeg.Height > 2048) throw new FormatException();
                    Publish(new Bitmap(jpeg));
                }
            }
            catch (ArgumentException) { throw new FormatException(); }
            catch (OutOfMemoryException) { throw new FormatException(); }
        }

        public Bitmap Rent(int width, int height)
        {
            lock (gate)
            {
                var image = spare;
                spare = null;
                if (image != null)
                {
                    if (image.Width == width && image.Height == height) return image;
                    image.Dispose();
                }
            }
            return new Bitmap(width,height,System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        }

        public void Recycle(Bitmap image)
        {
            if (image == null) return;
            lock (gate)
            {
                if (!closed && spare == null && image.PixelFormat == System.Drawing.Imaging.PixelFormat.Format32bppRgb)
                    spare = image;
                else image.Dispose();
            }
        }

        public void Publish(Bitmap next)
        {
            bool notify;
            lock (gate)
            {
                if (closed) { next.Dispose(); return; }
                notify = latest == null;
                if (latest != null) latest.Dispose();
                latest = next;
            }
            // One pending presentation at most. Never block input behind the UI.
            var ready = FrameReady;
            if (notify && ready != null) ready();
        }

        public Bitmap Take()
        {
            lock (gate) { var frame = latest; latest = null; return frame; }
        }

        public void Queue(string command)
        {
            lock (gate)
            {
                if (!closed && Interactive && actions.Count < 12) actions.Enqueue(command);
            }
        }
        public void Revoke()
        {
            lock (gate) { Interactive = false; actions.Clear(); Status = "手机已停止控制"; }
        }

        public string Pending()
        {
            lock (gate) return actions.Count == 0 ? null : actions.Dequeue();
        }

        public void Dispose()
        {
            lock (gate)
            {
                closed = true;
                actions.Clear();
                if (latest != null) latest.Dispose();
                latest = null;
                if (spare != null) spare.Dispose();
                spare = null;
            }
        }
    }

    internal sealed class PhoneWindow : Form
    {
        private readonly Viewer peer;
        private readonly PhoneScreen phone;
        private readonly PictureBox display = new PictureBox();
        private readonly Timer refresh = new Timer {Interval=180};
        private readonly Stopwatch statistics = Stopwatch.StartNew();
        private int samples;
        private readonly FlowLayoutPanel bar = new FlowLayoutPanel();
        private readonly TextBox text = new TextBox();
        private readonly Label info = new Label();
        private readonly Stopwatch press = new Stopwatch();
        private Point? start;
        private int shown;
        private readonly FlowLayoutPanel controls = new FlowLayoutPanel();
        private readonly Button floatButton;
        private bool fullScreen;
        private Rectangle previous;
        private FormWindowState previousState;

        public PhoneWindow(Viewer source)
        {
            peer=source;
            phone=source.Phone;
            Text="手机投屏  ·  " + source.Device + "  ·  " + source.Address;
            Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            StartPosition=FormStartPosition.CenterScreen;
            BackColor=Color.FromArgb(10,21,32);
            Font=new Font("Microsoft YaHei UI",10);
            Size work=Screen.PrimaryScreen.WorkingArea.Size;
            MinimumSize=new Size(480,320);
            Size=new Size(Math.Min(980,work.Width-30),Math.Min(800,work.Height-70));
            KeyPreview=true;
            display.Dock=DockStyle.Fill;
            display.SizeMode=PictureBoxSizeMode.Zoom;
            Controls.Add(display);
            bar.Dock=DockStyle.Top;
            bar.BackColor=Color.FromArgb(236,245,245);
            bar.AutoSize=true;
            bar.Padding=new Padding(6);
            Controls.Add(bar);
            AddButton(bar,"全屏  F11", delegate { ToggleFullScreen(); });
            floatButton = AddButton(bar,"置顶", delegate {
                TopMost = !TopMost;
                floatButton.Text = TopMost ? "取消置顶" : "置顶";
            });
            var stop = AddButton(bar,"断开",delegate { Close(); });
            stop.ForeColor = Color.FromArgb(182,56,54);
            controls.AutoSize=true;
            controls.Margin=Padding.Empty;
            controls.WrapContents=true;
            bar.Controls.Add(controls);
            bar.SizeChanged+=(s,e)=>{controls.MaximumSize=new Size(Math.Max(300,bar.Width-14),0);};
            AddButton(controls,"返回", delegate { phone.Queue("key back"); });
            AddButton(controls,"主页", delegate { phone.Queue("key home"); });
            AddButton(controls,"最近任务", delegate { phone.Queue("key recent"); });
            text.Width=210;
            text.MaxLength=512;
            text.Margin=new Padding(5,7,3,3);
            text.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;ReplaceText();}};
            controls.Controls.Add(text);
            AddButton(controls,"替换文字", delegate { ReplaceText(); });
            info.AutoSize=false;
            info.Dock=DockStyle.Bottom;
            info.Height=36;
            info.TextAlign=ContentAlignment.MiddleCenter;
            info.ForeColor=Color.White;
            Controls.Add(info);
            display.MouseDown+=Down;
            display.MouseUp+=Up;
            display.MouseWheel+=ScrollPhone;
            MouseWheel+=(s,e)=>{
                Point at=display.PointToClient(PointToScreen(e.Location));
                if(display.ClientRectangle.Contains(at))
                    ScrollPhone(display,new MouseEventArgs(e.Button,e.Clicks,at.X,at.Y,e.Delta));
            };
            KeyDown+=(s,e)=>{
                if(e.KeyCode==Keys.F11 || (fullScreen && e.KeyCode==Keys.Escape))
                { e.SuppressKeyPress=true; ToggleFullScreen(); }
                else if (e.KeyCode==Keys.Escape) {phone.Queue("key back");e.Handled=true;}
            };
            display.DoubleClick+=(s,e)=>{ if (!phone.Interactive) ToggleFullScreen(); };
            refresh.Tick+=(s,e)=>RefreshPhone();
            phone.FrameReady+=Present;
            refresh.Start();
            RefreshPhone();
        }

        private void ReplaceText()
        {
            if (text.Text.Length == 0 || !phone.Interactive) return;
            phone.Queue("replace " + text.Text);
            text.Clear();
            display.Focus();
        }

        private void ToggleFullScreen()
        {
            start=null;
            if (!fullScreen)
            {
                var screen=Screen.FromControl(this);
                previousState=WindowState;
                previous=WindowState==FormWindowState.Normal ? Bounds : RestoreBounds;
                WindowState=FormWindowState.Normal;
                FormBorderStyle=FormBorderStyle.None;
                Bounds=screen.Bounds;
                fullScreen=true;
                bar.Visible=info.Visible=false;
            }
            else
            {
                fullScreen=false;
                FormBorderStyle=FormBorderStyle.Sizable;
                Bounds=previous;
                WindowState=previousState;
                bar.Visible=info.Visible=true;
            }
            display.Focus();
        }

        private Button AddButton(FlowLayoutPanel parent,string label, EventHandler action)
        {
            var b=new Button {Text=label,AutoSize=true,BackColor=Color.White,ForeColor=Color.FromArgb(0,105,99),
                FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand};
            b.FlatAppearance.BorderSize=0;
            b.Click+=action;
            parent.Controls.Add(b);
            return b;
        }

        private void Present()
        {
            // Rendering is driven by incoming frames. The timer handles idle
            // sessions, status changes and disconnects only.
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)RefreshPhone); }
            catch (InvalidOperationException) { }
        }

        private void RefreshPhone()
        {
            if (IsDisposed || Disposing) return;
            if (peer.State != Phase.Approved) {Close();return;}
            controls.Visible=phone.Interactive;
            display.Cursor=phone.Interactive ? Cursors.Hand : Cursors.Default;
            var next=phone.Take();
            if (next != null)
            {
                var old=display.Image;
                if (old != null && old.Size != next.Size) start=null;
                display.Image=next;
                phone.Recycle(old as Bitmap);
                shown++;
                samples++;
                peer.Width=next.Width;
                peer.Height=next.Height;
            }
            if (statistics.ElapsedMilliseconds>=1000)
            {
                peer.Fps=(int)Math.Round(samples*1000.0/statistics.ElapsedMilliseconds);
                samples=0;
                statistics.Restart();
            }
            string hint = phone.Interactive ? "点击或拖动操作手机 · 滚轮滑动 · Esc 返回" : "仅观看 · 双击画面或按 F11 全屏 · Esc 退出全屏";
            string size = peer.Width > 0 ? peer.Width + " × " + peer.Height + "    " + peer.Fps + " FPS     " : "";
            info.Text = shown==0 ? "等待 Android 授权投屏…" : size + (phone.Status.Length>0 ? phone.Status : hint);
        }

        private Point? Map(Point mouse)
        {
            Image img=display.Image;
            if (!phone.Interactive || img==null) return null;
            double scale=Math.Min(display.Width/(double)img.Width, display.Height/(double)img.Height);
            double u=(mouse.X-(display.Width-img.Width*scale)/2)/(img.Width*scale);
            double v=(mouse.Y-(display.Height-img.Height*scale)/2)/(img.Height*scale);
            if (u<0 || v<0 || u>1 || v>1) return null;
            return new Point((int)Math.Round(u*65535),(int)Math.Round(v*65535));
        }

        private void Down(object sender,MouseEventArgs e)
        {
            display.Focus();
            if (e.Button==MouseButtons.Right) { phone.Queue("key back"); return; }
            if (e.Button!=MouseButtons.Left) return;
            start=Map(e.Location);
            press.Restart();
        }

        private void Up(object sender,MouseEventArgs e)
        {
            var finish=Map(e.Location);
            var origin=start;
            start=null;
            if (origin.HasValue && finish.HasValue && e.Button==MouseButtons.Left)
                Gesture(origin.Value,finish.Value,Math.Max(50,Math.Min(1800,press.ElapsedMilliseconds)));
        }

        private void ScrollPhone(object sender, MouseEventArgs e)
        {
            var handled=e as HandledMouseEventArgs;
            if (handled!=null) handled.Handled=true;
            var pos=Map(e.Location);
            if (!pos.HasValue) return;
            int y=Math.Min(53000, Math.Max(12500,pos.Value.Y));
            int half=Math.Sign(e.Delta)*11000;
            Gesture(new Point(pos.Value.X,y-half), new Point(pos.Value.X,y+half),220);
        }

        private void Gesture(Point a,Point b,long ms)
        {
            phone.Queue(String.Format(System.Globalization.CultureInfo.InvariantCulture,
                "touch {0} {1} {2} {3} {4}", a.X,a.Y,b.X,b.Y,ms));
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            phone.FrameReady-=Present;
            refresh.Dispose();
            if (display.Image!=null) display.Image.Dispose();
            if (peer.State == Phase.Approved) peer.Dispose();
            base.OnFormClosed(e);
        }
    }
}
