using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LanGlass
{
    internal sealed partial class MainWindow
    {
        private Rectangle Box(int x, int y, int w, int h)
        {
            return new Rectangle(Px(x),Px(y),Px(w),Px(h));
        }

        private void Label(Graphics g, string value, int x, int y, int w, int h, int size, Color color,
            bool bold = false, string family = "Microsoft YaHei UI", bool center = false)
        {
            if (w <= 0 || String.IsNullOrEmpty(value)) return;
            using (var font = new Font(family, size * dpi, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
                TextRenderer.DrawText(g, value, font, Box(x,y,w,h), color, TextFormatFlags.NoPadding |
                    TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.EndEllipsis | (center ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left));
        }

        private void Glyph(Graphics g,string code,int x,int y,int size,Color color)
        {
            if (code=="folder") DrawSmallIcon(g,code,Px(x),Px(y),dpi,color);
            else Label(g,code,x-size,y-size,size*2,size*2,size,color,false,"Segoe MDL2 Assets",true);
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

        private void Fill(Graphics g, int x, int y, int w, int h, int radius, Color color, bool border=false)
        {
            using (var outline = Round(Box(x,y,w,h),Px(radius)))
            using (var fill = new SolidBrush(color))
            {
                g.FillPath(fill,outline);
                if (border) using (var pen = new Pen(Line,dpi)) g.DrawPath(pen,outline);
            }
        }

        private void Rule(Graphics g, int y)
        {
            using (var pen = new Pen(Line,dpi)) g.DrawLine(pen,Px(left+22),Px(y),Px(left+width-22),Px(y));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (building || width <= 0) return;
            var g=e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int h = Units(ClientSize.Height);
            g.FillRectangle(Brushes.White,Box(0,0,side,h));
            using (var pen = new Pen(Line,dpi))
            {
                g.DrawLine(pen,Px(side),0,Px(side),Px(h));
                g.DrawLine(pen,Px(18),Px(h-77),Px(side-18),Px(h-77));
            }
            int logoX = side < 160 ? 14 : 21;
            g.DrawIcon(logo,Box(logoX,top/2-16,33,33));
            Label(g,"LanGlass",logoX+40,top/2-19,side-logoX-43,38,side<160 ? 17 : 20,Ink,true,"Segoe UI");
            Label(g,"局域网投屏",logoX,h-65,side-26,24,14,Ink,true);
            Label(g,"v"+typeof(Program).Assembly.GetName().Version.ToString(3),logoX,h-42,side-26,25,13,Muted,false,"Segoe UI");
            string title = page == Page.Settings ? "设置" : page == Page.Files ? "文件传输" : "设备连接";
            Label(g,title,left,top/2-21,width-186,42,25,Ink,true);
            bool pending = phase == Phase.Pending || requesting;
            string status = server == null ? "未连接" : pending ? "等待确认" : controlling ? "控制中" :
                phase == Phase.Approved ? (viewer.IsCast ? "手机投屏" : viewer.HasDesktop ? "共享中" : "仅传文件") :
                phase != null ? "断开中" : server.Discoverable ? "可被发现" : "手动连接";
            Color accent = server == null ? Muted : pending ? Color.FromArgb(158,90,7) : controlling ? Red : Teal;
            int right = left+width;
            Fill(g,right-112,top/2-16,112,32,16,pending ? Color.FromArgb(255,241,218) :
                controlling ? Color.MistyRose : server==null ? Line : Mint);
            using (var dot = new SolidBrush(accent)) g.FillEllipse(dot,Box(right-96,top/2-4,8,8));
            Label(g,status,right-79,top/2-16,74,32,14,accent,true);
            if (notice != "") Label(g,notice,left+124,top/2-14,width-246,28,13,Teal);
            if (page == Page.Settings) { DrawSettings(g); return; }
            if (page == Page.Home && code != null && server != null) DrawHome(g);
            else
            {
                Fill(g,left,top,width,block,18,Snow,true);
                DrawSession(g);
            }
            Fill(g,left,rowTop,width,2*rowHeight,17,Snow,true);
            Rule(g,rowTop+rowHeight);
            if (page == Page.Files)
            {
                InfoRow(g,0,"folder","默认接收位置",prefs.Folder.Length == 0 ? "沿用系统保存位置，每个文件单独确认" :
                    prefs.Folder,prefs.Folder.Length>0 ? 211 : 148);
                InfoRow(g,1,"\uE9D5","最近一次传输",lastTransfer.Length == 0 ? "本次连接还没有完成的传输" : lastTransfer,24);
            }
            else
            {
                string address = server == null ? "检测到局域网后自动显示地址" :
                    server.Url.Substring(8) + "    ·    " + server.Address.Name;
                InfoRow(g,0,"\uE701","局域网地址",address,copy.Visible ? 136 : 22);
                InfoRow(g,1,"\uE72E","TLS 加密",server == null ? "等待连接" :
                    width < 600 ? "首次连接请核对指纹" : "首次连接请核对完整证书指纹",server == null ? 22 : 254);
            }
        }

        private void InfoRow(Graphics g, int n, string glyph, string title, string value, int right)
        {
            int y=rowTop+n*rowHeight+rowHeight/2;
            Fill(g,left+20,y-20,40,40,11,Mint);
            Glyph(g,glyph,left+40,y,19,Teal);
            int x=left+76, w=width-76-right;
            Label(g,title,x,y-25,w,24,15,Ink,true);
            Label(g,value,x,y+1,w,24,14,Muted);
        }

        private void DrawHome(Graphics g)
        {
            int pad=Clamp(width/21,22,41), x=left+pad, cy=top+block/2;
            int column=Math.Max(150,Math.Min(256,width/3)), cx=left+width-column/2;
            int w=width-column-pad-8;
            using (var path=Round(Box(left,top,width,block),Px(20)))
            using (var paint=new LinearGradientBrush(Box(left,top,width,block),Navy,Color.FromArgb(16,78,84),16f))
            {
                g.FillPath(paint,path);
                var state=g.Save();
                g.SetClip(path);
                using (var orbit=new Pen(Color.FromArgb(32,117,247,221),1.2f*dpi))
                    for (int r=110; r<320; r+=48)
                        g.DrawEllipse(orbit,Box(cx-r+20,cy-r-23,2*r,2*r));
                g.Restore(state);
            }
            Color mint=Color.FromArgb(128,237,207), soft=Color.FromArgb(209,231,235);
            int size=CodeSize();
            int by=top+Math.Max(16,block/10);
            Glyph(g,"\uE7F4",x+11,by+13,21,mint);
            Label(g,prefs.Name,x+34,by-3,w-34,32,18,Snow,true);
            Label(g,"临时配对码",x,cy-size/2-25,w,23,13,soft);
            string pin=code.Substring(code.Length-6);
            Label(g,pin.Substring(0,3)+" "+pin.Substring(3),x-2,cy-size/2-8,size*4+10,size+16,size,mint,true,"Consolas");
            string time = (remaining/60).ToString("00")+":"+(remaining%60).ToString("00");
            Label(g,time+" 后更新",x+107,cy-size/2-25,w-107,23,13,soft);
            string hint = discoveryFailed ? "发现端口被占用，请手动输入下方地址" :
                prefs.Discovery ? "在手机 App 选择这台电脑，输入配对码" : "已关闭发现，请在手机上手动输入下方地址";
            Label(g,hint,x,top+block-50,w,32,width<630?13:14,soft);
            if (showQr && qr != null)
            {
                int edge=Math.Min(Math.Min(column-20,block-65),172);
                var rect = Box(cx-edge/2,top+(block-52-edge)/2,edge,edge);
                int sz = Math.Min(qr.Width, rect.Width);
                g.FillRectangle(Brushes.White,rect);
                int xx=rect.X+(rect.Width-sz)/2, yy=rect.Y+(rect.Height-sz)/2;
                if (sz == qr.Width) g.DrawImageUnscaled(qr,xx,yy);
                else
                {
                    var state=g.Save();
                    g.InterpolationMode=InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode=PixelOffsetMode.Half;
                    g.DrawImage(qr,new Rectangle(xx,yy,sz,sz));
                    g.Restore(state);
                }
            }
            else DrawDevices(g,cx,cy-22,Math.Min(1.24f,Math.Min(column/200f,(block-60)/152f)));
        }

        // Two outlines of the devices being paired. The geometry is resolution independent.
        private void DrawDevices(Graphics g,int cx,int cy,float scale)
        {
            var state=g.Save();
            g.TranslateTransform(Px(cx),Px(cy));
            g.ScaleTransform(dpi*scale,dpi*scale);
            Color mint=Color.FromArgb(132,240,214);
            using (var pen=new Pen(mint,3.0f))
            using (var light=new Pen(Color.FromArgb(172,216,234,241),3.0f))
            using (var glass = new SolidBrush(Color.FromArgb(21,72,90)))
            using (var phone = Round(new Rectangle(25,-12,46,78),9))
            using (var screen = Round(new Rectangle(-74,-51,125,83),9))
            using (var fill = new SolidBrush(mint))
            {
                pen.StartCap=pen.EndCap=LineCap.Round;
                g.DrawLine(light,-11,32,-11,47);
                g.DrawLine(light,-35,48,13,48);
                g.FillPath(glass,screen);
                g.DrawPath(light,screen);
                g.DrawLine(light,-72,18,48,18);
                for(int i=0;i<3;i++) g.FillEllipse(fill,-42+i*16,-17,7,7);
                g.FillPath(glass,phone);
                g.DrawPath(pen,phone);
                g.DrawLine(pen,41,57,55,57);
                g.DrawLine(pen,44,-3,52,-3);
            }
            g.Restore(state);
        }

        private void DrawSession(Graphics g)
        {
            bool sharing = phase == Phase.Approved, pending = phase == Phase.Pending;
            bool control = requesting || (pending && viewer.Purpose == Purpose.Control && viewer.ControlAllowed);
            bool file = viewer != null && viewer.Purpose == Purpose.Files;
            bool cast = viewer != null && viewer.IsCast;
            bool transfer = job != null && job.Id != null && !control;
            bool filePage = page == Page.Files;
            int x=left+24, y=top+(block-65)/2, w=width-48;
            string heading, note, detail=info;
            if (viewer == null)
            {
                heading = filePage ? "连接手机后即可收发文件" : locked ? "电脑已锁定" : "等待局域网连接";
                note = filePage ? "在手机 App 中选择电脑，点「传文件」并输入配对码。" : problem;
                detail = filePage ? "仅传文件时，双方都不会共享屏幕。" : "连接后可以在设置里切换网卡。";
            }
            else if (filePage && cast)
            {
                heading = "正在接收手机画面";
                note = "请先断开手机投屏，再用「传文件」连接。";
            }
            else if (filePage && !transfer)
            {
                heading = "将文件拖到这里，或点击「发送文件」";
                note = "已连接 " + viewer.Device + "   ·   支持多选，发送到手机每个文件最多 128 MB";
                detail = "手机发来的文件将在这里显示，接收后选择保存位置。";
            }
            else
            {
                heading = control ? "允许对方操作电脑吗？" : transfer ? (job.Incoming ? "手机发来的文件" : "正在发送文件") :
                    cast ? (pending ? "接收手机画面吗？" : "正在查看手机画面") :
                    file ? (pending ? "允许互传文件吗？" : "已连接文件传输") :
                    pending ? "允许查看完整桌面吗？" : controlling ? "对方正在控制电脑" :
                    sharing ? "正在共享完整桌面" : "正在断开…";
                note = transfer ? job.Name : viewer.Device + "   ·   " + viewer.Address;
                string rights = cast ? ((pending ? viewer.Purpose == Purpose.CastControl : viewer.Phone.Interactive) ?
                    "允许电脑操作手机" : "仅接收画面") : file ? "不共享屏幕" :
                    control ? "可查看并操作电脑" : controlling ? (hotkey ? "Ctrl + Alt + F9 断开" : "可停止控制") : "仅观看";
                if (!transfer) detail = rights + "    ·    " + info;
            }
            Fill(g,x,y-53,44,44,12,Mint);
            Glyph(g,filePage || transfer || file ? "folder" : cast ? "\uE8EA" : "\uE7F4",x+22,y-31,22,Teal);
            Label(g,heading,x+58,y-53,w-58,45,width<610 ? 19 : 22,Ink,true);
            Label(g,note,x,y-1,w,26,15,Ink);
            Label(g,detail,x,y+26,w,25,14,control ? Red : Muted);
            if (transfer && job.Accepted)
            {
                int progress = job.Length == 0 ? w : (int)(w * (job.Progress/(double)job.Length));
                Fill(g,x,y+54,w,5,2,Line);
                if (progress>=5) Fill(g,x,y+54,progress,5,2,Teal);
            }
        }

        private void DrawSettings(Graphics g)
        {
            int count=picture ? 4 : 5;
            Fill(g,left,rowTop,width,rowHeight*count,17,Snow,true);
            for(int i=1;i<count;i++) Rule(g,rowTop+rowHeight*i);
            if (picture)
            {
                Setting(g,0,"默认桌面画质","App 选择「跟随电脑」时生效",228);
                Setting(g,1,"桌面帧率上限","降低帧率可以减少占用",228);
                Setting(g,2,"文件接收位置",prefs.Folder == "" ? "每次确认保存，沿用系统位置" : prefs.Folder,154);
                Setting(g,3,"证书指纹",server == null ? "连接网络后可查看" : "点击右侧核对完整 SHA-256",254);
            }
            else
            {
                int span = Math.Min(301,width/2-14);
                Fill(g,left+width-22-span,rowTop+rowHeight/2-17,span-76,34,8,Background);
                Setting(g,0,"电脑名称","手机发现这台电脑时显示",span+34);
                Setting(g,1,"网络适配器",viewer == null ? "选择连接手机的本地网络" : "断开连接后可切换",span+34);
                Setting(g,2,"允许发现",discoveryFailed ? "发现不可用，关闭再打开可重试" :
                    "让同一局域网的 App 找到这台电脑",116);
                Setting(g,3,"允许控制请求","每次都需要在电脑上确认",116);
                Setting(g,4,"配对码有效期","更改后自动换码，断开后旧码失效",160);
            }
        }

        private void Setting(Graphics g, int n, string title, string detail, int right)
        {
            int y=rowTop+n*rowHeight+rowHeight/2;
            Label(g,title,left+24,y-23,width-24-right,24,15,Ink,true);
            Label(g,detail,left+24,y+1,width-24-right,22,13,Muted);
        }

        private static void DrawSmallIcon(Graphics g, string symbol, int x, int y, float scale, Color color)
        {
            var state = g.Save();
            g.TranslateTransform(x,y);
            g.ScaleTransform(scale,scale);
            using (var pen = new Pen(color,1.6f))
            {
                pen.LineJoin = LineJoin.Round;
                pen.StartCap = pen.EndCap = LineCap.Round;
                if (symbol=="devices")
                {
                    g.DrawLines(pen,new[] {new Point(0,5),new Point(-10,5),new Point(-10,-8),
                        new Point(6,-8),new Point(6,-5)});
                    g.DrawLine(pen,-3,5,-3,8);
                    g.DrawLine(pen,-6,8,0,8);
                    using (var outline=Round(new Rectangle(3,-2,7,12),1)) g.DrawPath(pen,outline);
                }
                else
                {
                    g.DrawPolygon(pen,new[] { new Point(-9,-7), new Point(-2,-7), new Point(1,-4),
                        new Point(9,-4), new Point(9,8), new Point(-9,8) });
                    g.DrawLine(pen,-9,-1,9,-1);
                }
            }
            g.Restore(state);
        }

        private sealed class Tile : Button
        {
            public string Glyph;
            public float ScaleFactor;
            public Color Surround;
            public bool? Toggle;
            private bool hover;
            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover=true; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover=false; Invalidate(); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g=e.Graphics;
                float s=ScaleFactor;
                int mid=Height/2;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Surround);
                if (Toggle.HasValue)
                {
                    int h=(int)(24*s), w=(int)(44*s), x=(Width-w)/2, y=mid-h/2, pad=(int)(3*s);
                    using (var path=Round(new Rectangle(x,y,w,h),h/2))
                    using (var tint=new SolidBrush(Toggle.Value ? Teal : Color.FromArgb(160,175,188)))
                        g.FillPath(tint,path);
                    g.FillEllipse(Brushes.White,x+pad+(Toggle.Value?w-h:0),y+pad,h-pad*2,h-pad*2);
                }
                else
                {
                    var rect=ClientRectangle;
                    using (var path=Round(rect,(int)(s*9)))
                    using (var fill=new SolidBrush(BackColor))
                    using (var shade=new SolidBrush(Color.FromArgb(hover ? 20 : 0, BackColor==Teal ? Snow : Ink)))
                    {
                        g.FillPath(fill,path);
                        g.FillPath(shade,path);
                    }
                    bool nav = Glyph.Length > 0;
                    var flags=TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis|
                        TextFormatFlags.SingleLine|TextFormatFlags.NoPadding;
                    if (nav)
                    {
                        rect.X = (int)(13*s);
                        if (Glyph=="folder" || Glyph=="devices") DrawSmallIcon(g,Glyph,(int)(22*s),mid,s,ForeColor);
                        else using (var f=new Font("Segoe MDL2 Assets",18*s,GraphicsUnit.Pixel))
                            TextRenderer.DrawText(g,Glyph,f,rect,ForeColor,flags);
                        rect.X = (int)(43*s);
                        rect.Width -= rect.X+(int)(4*s);
                    }
                    else flags |= TextFormatFlags.HorizontalCenter;
                    using (var f=new Font("Microsoft YaHei UI",(nav || Height>=40*s ? 15 : 13)*s,
                        ForeColor==Teal || Height>=40*s ? FontStyle.Bold : FontStyle.Regular,GraphicsUnit.Pixel))
                        TextRenderer.DrawText(g,Text,f,rect,Enabled?ForeColor:Muted,flags);
                }
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-4,-4));
            }
        }
    }
}
