using System;
using System.ComponentModel;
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
        private readonly EncoderParameters options = new EncoderParameters(1);
        private Bitmap frame;
        private Graphics graphics;

        public int Width { get { return frame == null ? 0 : frame.Width; } }
        public int Height { get { return frame == null ? 0 : frame.Height; } }

        public DesktopCapture()
        {
            options.Param[0] = new EncoderParameter(Encoder.Quality, 80L);
        }

        public ArraySegment<byte> Capture()
        {
            // The origin can be negative on a multi-monitor desktop.
            Rectangle area = SystemInformation.VirtualScreen;
            if (area.Width <= 0 || area.Height <= 0)
                throw new InvalidOperationException("没有可用的桌面。");
            double scale = Math.Min(1, Math.Min(1920.0 / area.Width, 1080.0 / area.Height));
            int width = Math.Max(1, (int)Math.Round(area.Width * scale));
            int height = Math.Max(1, (int)Math.Round(area.Height * scale));
            if (width != Width || height != Height)
            {
                ReleaseFrame();
                frame = new Bitmap(width, height, PixelFormat.Format32bppRgb);
                graphics = Graphics.FromImage(frame);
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
                        SetStretchBltMode(target, Halftone);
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

            encoded.SetLength(0);
            frame.Save(encoded, Jpeg, options);
            return new ArraySegment<byte>(encoded.GetBuffer(), 0, (int)encoded.Length);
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

        private void ReleaseFrame()
        {
            if (graphics != null) graphics.Dispose();
            if (frame != null) frame.Dispose();
            graphics = null;
            frame = null;
        }

        public void Dispose()
        {
            ReleaseFrame();
            encoded.Dispose();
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
