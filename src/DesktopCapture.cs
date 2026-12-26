using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LanGlass
{
    // One instance per approved session. The sender must finish using a frame
    // before requesting the next one, since both backing buffers are reused.
    internal sealed class DesktopCapture : IDisposable
    {
        private const uint SrcCopy = 0x00CC0020;
        private const int Halftone = 4, CursorShowing = 1, DrawNormal = 3;
        private static readonly ImageCodecInfo Jpeg = Array.Find(
            ImageCodecInfo.GetImageEncoders(), c => c.FormatID == ImageFormat.Jpeg.Guid);

        private readonly MemoryStream encoded = new MemoryStream(256 * 1024);
        private readonly MemoryStream lossless = new MemoryStream();
        private readonly EncoderParameters options = new EncoderParameters(1);
        private Bitmap frame;
        private Graphics graphics;
        private readonly Stopwatch lastFull = Stopwatch.StartNew();
        private readonly Stopwatch lastMotion = new Stopwatch();
        private readonly AvcEncoder encoder = new AvcEncoder();
        private int motion;
        private bool video, allowedVideo;
        private bool Baseline
        {
            get { return refresh || (video ? lastMotion.ElapsedMilliseconds >= 230 : lastFull.ElapsedMilliseconds >= 12000); }
        }
        private int[] previous, row;
        private int maxWidth = 1920, maxHeight = 1080;
        private bool fast, refresh = true;
        private Rectangle sourceArea;
        private IntPtr desktop;
        private bool preciseClock;
        public bool SendingVideo { get { return video; } }
        public bool Accelerated { get { return desktop != IntPtr.Zero; } }
        public int IdleFrames { get; private set; }

        public int Width { get { return frame == null ? 0 : frame.Width; } }
        public int Height { get { return frame == null ? 0 : frame.Height; } }

        public DesktopCapture()
        {
            options.Param[0] = new EncoderParameter(Encoder.Quality, 80L);
            preciseClock = timeBeginPeriod(1) == 0;
        }

        public void SetQuality(string setting)
        {
            if (setting != "clear" && setting != "smooth" && setting != "native") throw new FormatException();
            fast = setting == "smooth";
            ResetEncoder();
            maxWidth = fast ? 1280 : setting == "native" ? 2560 : 1920;
            maxHeight = fast ? 720 : setting == "native" ? 1600 : 1080;
            options.Param[0].Dispose();
            options.Param[0] = new EncoderParameter(Encoder.Quality, fast ? 76L : setting == "native" ? 94L : 88L);
            refresh = true;
        }

        public void RequestFull() { refresh = true; }
        public void SetVideo(bool allowed)
        {
            allowedVideo = allowed;
            if (!allowed) { ResetEncoder(); RequestFull(); }
        }

        private void ResetEncoder()
        {
            encoder.Dispose();
            motion=0;
            video=false;
            lastMotion.Reset();
        }

        public ArraySegment<byte> Capture()
        {
            // The origin can be negative on a multi-monitor desktop.
            Rectangle area = SystemInformation.VirtualScreen;
            if (area.Width <= 0 || area.Height <= 0)
                throw new InvalidOperationException("没有可用的桌面。");
            double scale = Math.Min(1, Math.Min((double)maxWidth / Math.Max(area.Width,area.Height),
                                                 (double)maxHeight / Math.Min(area.Width,area.Height)));
            int width = Math.Max(1, (int)Math.Round(area.Width * scale));
            int height = Math.Max(1, (int)Math.Round(area.Height * scale));
            if (width != Width || height != Height || area != sourceArea)
            {
                ReleaseFrame();
                sourceArea = area;
                frame = new Bitmap(width, height, PixelFormat.Format32bppRgb);
                graphics = Graphics.FromImage(frame);
                previous = new int[width * height];
                row = new int[width];
                refresh = true;
#if !BASIC
                try { desktop = lg_open(area.Left, area.Top, area.Width, area.Height, width, height); }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
                catch (BadImageFormatException) { }
#endif
            }

            if (Accelerated)
            {
                int status;
                var bits = frame.LockBits(new Rectangle(0,0,width,height),ImageLockMode.ReadWrite,frame.PixelFormat);
                try { status = lg_grab(desktop, bits.Scan0, bits.Stride); }
                finally { frame.UnlockBits(bits); }
                if (status == 0 && !Baseline)
                {
                    IdleFrames++;
                    return new ArraySegment<byte>();
                }
                if (status == 2)
                {
                    IntPtr dc = graphics.GetHdc();
                    try { DrawCursor(dc,area,scale); }
                    finally { graphics.ReleaseHdc(dc); }
                }
                if (status >= 0) return Encode();
                // Display modes and driver resets can invalidate duplication.
                CloseDesktop();
                refresh = true;
            }

            IntPtr source = GetDC(IntPtr.Zero);
            if (source == IntPtr.Zero) throw new Win32Exception();
            try
            {
                IntPtr target = graphics.GetHdc();
                try
                {
                    if (scale < 1)
                    {
                        SetStretchBltMode(target, fast ? 3 : Halftone);
                        SetBrushOrgEx(target, 0, 0, IntPtr.Zero);
                    }
                    // Avoid CAPTUREBLT on the live desktop. It can disturb the local
                    // hardware cursor. Only draw the pointer into the offscreen bitmap.
                    if (!StretchBlt(target, 0, 0, width, height, source, area.X, area.Y,
                                    area.Width, area.Height, SrcCopy))
                        throw new Win32Exception();
                    DrawCursor(target, area, scale);
                }
                finally { graphics.ReleaseHdc(target); }
            }
            finally { ReleaseDC(IntPtr.Zero, source); }

            return Encode();
        }

        // Scan the entire desktop. Unchanged areas stay on the browser canvas.
        // Use a fresh baseline periodically and after every size/quality change.
        private ArraySegment<byte> Encode()
        {
            var full = new Rectangle(0,0,Width,Height);
            bool reset=Baseline;
            Rectangle dirty = Difference(full, reset);
            if (dirty.IsEmpty) { IdleFrames++; return new ArraySegment<byte>(); }
            IdleFrames = 0;
            // Text and small edits stay at JPEG quality. Sustained motion across a
            // large region benefits from inter-frame coding. End every burst with a
            // full-resolution still so residual video compression never lingers.
            if (!reset && allowedVideo && maxWidth<=1920 && ((Width | Height) & 1)==0)
            {
                // Three large, expensive updates in a row justify video. A
                // scrolling editor benefits, an isolated click or caret does not.
                bool large = dirty.Width*dirty.Height >= Width*Height*(fast ? 0.12 : 0.30);
                if (large && (video || encoded.Length >= (fast ? 32768 : 98304)))
                {
                    motion = lastMotion.IsRunning && lastMotion.ElapsedMilliseconds < 125 ? Math.Min(3, motion+1) : 1;
                    lastMotion.Restart();
                }
                else if (!video) motion=0;
                if (motion>=3 || video)
                {
                    var compressed = encoder.Encode(frame,fast,!video);
                    if (compressed.Count > 0) { video=true; return compressed; }
                    allowedVideo=false;
                    ResetEncoder();
                    dirty=full;
                }
            }
            if (reset && video) ResetEncoder();
            encoded.SetLength(0);
            if (dirty.Width * dirty.Height >= Width * Height * 0.7)
            {
                frame.Save(encoded, Jpeg, options);
                refresh = false;
                lastFull.Restart();
            }
            else
            {
                // 'D' + big-endian x,y + a JPEG or PNG. The ordered reliable stream
                // and per-frame ACK keep updates attached to the correct baseline.
                encoded.WriteByte((byte)'D');
                encoded.WriteByte((byte)(dirty.X >> 8)); encoded.WriteByte((byte)dirty.X);
                encoded.WriteByte((byte)(dirty.Y >> 8)); encoded.WriteByte((byte)dirty.Y);
                using (var rectangle = frame.Clone(dirty, PixelFormat.Format32bppRgb))
                {
                    // Keep tiny text, carets and coloured edges exact. Do not
                    // penalize photographic regions with large lossless updates.
                    if (!fast && dirty.Width*dirty.Height <= 32768)
                    {
                        lossless.SetLength(0);
                        rectangle.Save(lossless, ImageFormat.Png);
                        if (lossless.Length <= 24576) lossless.WriteTo(encoded);
                    }
                    if (encoded.Length == 5) rectangle.Save(encoded, Jpeg, options);
                }
            }
            return new ArraySegment<byte>(encoded.GetBuffer(), 0, (int)encoded.Length);
        }

        private Rectangle Difference(Rectangle full, bool reset)
        {
            int width = full.Width, height = full.Height;
            int left=width, top=height, right=-1, bottom=-1;
            var data = frame.LockBits(full, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                for (int y=0; y<height; y++)
                {
                    int index=y*width;
                    IntPtr pixels=IntPtr.Add(data.Scan0,y*data.Stride);
                    if (reset) { Marshal.Copy(pixels,previous,index,width); continue; }
                    Marshal.Copy(pixels,row,0,width);
                    int a=0, b=width-1;
                    while (a<width && row[a]==previous[index+a]) a++;
                    if (a==width) continue;
                    while (b>a && row[b]==previous[index+b]) b--;
                    left=Math.Min(left,a);
                    right=Math.Max(right,b);
                    top=Math.Min(top,y);
                    bottom=y;
                    Array.Copy(row,a,previous,index+a,b-a+1);
                }
            }
            finally { frame.UnlockBits(data); }
            if (reset) return full;
            if (right < 0) return Rectangle.Empty;
            // Keep JPEG block boundaries stable to avoid fringes along the update edge.
            return Rectangle.FromLTRB(left & ~15,top & ~15,
                Math.Min(width,(right+16)&~15),Math.Min(height,(bottom+16)&~15));
        }

        private static void DrawCursor(IntPtr target, Rectangle area, double scale)
        {
            CursorInfo cursor = new CursorInfo { Size = Marshal.SizeOf(typeof(CursorInfo)) };
            if (!GetCursorInfo(ref cursor) || cursor.Flags != CursorShowing) return;
            IconInfo icon;
            if (!GetIconInfo(cursor.Handle, out icon)) return;
            try
            {
                Size size = SystemInformation.CursorSize;
                DrawIconEx(target,
                    (int)Math.Round((cursor.Point.X - area.X - icon.HotX) * scale),
                    (int)Math.Round((cursor.Point.Y - area.Y - icon.HotY) * scale),
                    cursor.Handle, Math.Max(1, (int)Math.Round(size.Width * scale)),
                    Math.Max(1, (int)Math.Round(size.Height * scale)), 0, IntPtr.Zero, DrawNormal);
            }
            finally
            {
                // GetIconInfo creates these bitmaps. The cursor itself is shared.
                if (icon.Mask != IntPtr.Zero) DeleteObject(icon.Mask);
                if (icon.Color != IntPtr.Zero) DeleteObject(icon.Color);
            }
        }

        private void CloseDesktop()
        {
            if (!Accelerated) return;
            lg_close(desktop);
            desktop = IntPtr.Zero;
        }

        private void ReleaseFrame()
        {
            CloseDesktop();
            ResetEncoder();
            if (graphics != null) graphics.Dispose();
            if (frame != null) frame.Dispose();
            graphics = null;
            frame = null;
            previous = row = null;
        }

        public void Dispose()
        {
            ReleaseFrame();
            if (preciseClock) { timeEndPeriod(1); preciseClock = false; }
            encoded.Dispose();
            lossless.Dispose();
            options.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CursorInfo
        {
            public int Size, Flags;
            public IntPtr Handle;
            public Point Point;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IconInfo
        {
            public int IsIcon, HotX, HotY;
            public IntPtr Mask, Color;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetDC(IntPtr window);
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        [DllImport("LanGlass.Video.dll", ExactSpelling=true)]
        private static extern IntPtr lg_open(int left,int top,int width,int height,int w,int h);
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        [DllImport("LanGlass.Video.dll", ExactSpelling=true)]
        private static extern int lg_grab(IntPtr reader,IntPtr pixels,int stride);
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        [DllImport("LanGlass.Video.dll", ExactSpelling=true)]
        private static extern void lg_close(IntPtr reader);
        [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint milliseconds);
        [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint milliseconds);
        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("gdi32.dll")]
        private static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")]
        private static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr previous);
        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern bool StretchBlt(IntPtr target, int x, int y, int width, int height,
            IntPtr source, int sx, int sy, int sw, int sh, uint operation);
        [DllImport("user32.dll")]
        private static extern bool GetCursorInfo(ref CursorInfo info);
        [DllImport("user32.dll")]
        private static extern bool GetIconInfo(IntPtr cursor, out IconInfo info);
        [DllImport("user32.dll")]
        private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr cursor,
            int width, int height, int step, IntPtr brush, int flags);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr obj);
    }
}
