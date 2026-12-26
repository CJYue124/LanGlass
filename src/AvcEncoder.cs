using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace LanGlass
{
    // Used only when the receiver advertises WebCodecs. One bounded output
    // buffer serves the whole burst. A non-immediate encoder falls back to JPEG.
    internal sealed class AvcEncoder : IDisposable
    {
        private IntPtr handle;
        private byte[] packet;

        public ArraySegment<byte> Encode(Bitmap bitmap, bool fast, bool sync)
        {
            int w=bitmap.Width, h=bitmap.Height;
            if (handle == IntPtr.Zero)
            {
#if !BASIC
                try { handle=lg_encoder(w,h,fast ? 3500000 : 10000000); }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
                catch (BadImageFormatException) { }
#endif
                if (handle == IntPtr.Zero) return new ArraySegment<byte>();
                packet = new byte[2*1024*1024];
            }
            var pixels=bitmap.LockBits(new Rectangle(0,0,w,h), ImageLockMode.ReadOnly,
                                       PixelFormat.Format32bppRgb);
            int count;
            try { count=lg_encode(handle,pixels.Scan0,pixels.Stride,packet,packet.Length,sync ? 1 : 0); }
            finally { bitmap.UnlockBits(pixels); }
            return count <= 0 ? new ArraySegment<byte>() : new ArraySegment<byte>(packet,0,count);
        }

        public void Dispose()
        {
            if (handle != IntPtr.Zero) lg_encoder_close(handle);
            handle = IntPtr.Zero;
            packet = null;
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        [DllImport("LanGlass.Video.dll", ExactSpelling=true)]
        private static extern IntPtr lg_encoder(int width,int height,int bitrate);
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        [DllImport("LanGlass.Video.dll", ExactSpelling=true)]
        private static extern int lg_encode(IntPtr encoder,IntPtr pixels,int stride,[Out] byte[] output,int capacity,int sync);
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        [DllImport("LanGlass.Video.dll", ExactSpelling=true)]
        private static extern void lg_encoder_close(IntPtr encoder);
    }
}
