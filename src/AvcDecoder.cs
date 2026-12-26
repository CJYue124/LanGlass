using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace LanGlass
{
    // One Media Foundation decoder on the session thread. No COM resources
    // survive a disconnect, and the UI never calls into the transform.
    internal sealed class AvcDecoder : IDisposable
    {
        private IntPtr handle;
        private int width, height;
        private int buffered;
        private bool fallback;

        public bool Decode(ArraySegment<byte> packet, PhoneScreen screen)
        {
            if (fallback) return true; // Ignore the last in-flight packets during fallback.
            if (packet.Count < 11) throw new FormatException();
            int i = packet.Offset;
            var b = packet.Array;
            int w = (b[i+2] << 8) | b[i+3], h = (b[i+4] << 8) | b[i+5];
            if (w < 16 || h < 16 || w > 1920 || h > 1920 || ((w | h) & 1) != 0 || w*h > 1920*1080)
                throw new FormatException();
            if (width != w || height != h)
            {
                Dispose();
                if (b[i+1] != 1) return UseJpeg();
#if BASIC
                return UseJpeg();
#else
                try { handle = lg_decoder(w,h); }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
                catch (BadImageFormatException) { }
                if (handle == IntPtr.Zero) return UseJpeg();
                width = w;
                height = h;
                buffered = 0;
#endif
            }
            Bitmap image = screen.Rent(w,h);
            int result;
            try
            {
                var data = image.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
                try { result = lg_decode(handle,b,i+6,packet.Count-6,data.Scan0,data.Stride); }
                finally { image.UnlockBits(data); }
            }
            catch { image.Dispose(); throw; }
            if (result == 1)
            {
                buffered = 0;
                screen.Publish(image);
                return true;
            }
            image.Dispose();
            if (result < 0 || ++buffered > 2) return UseJpeg();
            return true;
        }

        private bool UseJpeg()
        {
            Dispose();
            fallback = true;
            return false;
        }

        public void Dispose()
        {
            if (handle != IntPtr.Zero) lg_decoder_close(handle);
            handle = IntPtr.Zero;
            width = height = 0;
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        [DllImport("LanGlass.Video.dll", ExactSpelling=true)]
        private static extern IntPtr lg_decoder(int width, int height);
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        [DllImport("LanGlass.Video.dll", ExactSpelling=true)]
        private static extern int lg_decode(IntPtr decoder,byte[] data,int offset,int size,IntPtr pixels,int pitch);
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        [DllImport("LanGlass.Video.dll", ExactSpelling=true)]
        private static extern void lg_decoder_close(IntPtr decoder);
    }
}
