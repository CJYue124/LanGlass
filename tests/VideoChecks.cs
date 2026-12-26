// Loop through the shipped codec wrapper without opening a network port or
// capturing a desktop. Alternating markers expose hidden frame reordering.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using LanGlass;

internal static class VideoChecks
{
    public static int Main()
    {
        try
        {
            using (var screen = new PhoneScreen())
            using (var decoder = new AvcDecoder())
            {
                Verify(screen,decoder,1920,1080);
                Verify(screen,decoder,1080,1920);
                Verify(screen,decoder,1728,1080);
                Verify(screen,decoder,1280,720);
            }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }

    private static void Verify(PhoneScreen screen, AvcDecoder decoder, int w, int h)
    {
        using (var image = new Bitmap(w,h,PixelFormat.Format32bppRgb))
        using (var draw = Graphics.FromImage(image))
        using (var encoder = new AvcEncoder())
        {
            var timer = Stopwatch.StartNew();
            draw.Clear(Color.White);
            for (int i=0;i<36;i++)
            {
                bool red = i%2 == 0;
                draw.FillRectangle(red ? Brushes.Red : Brushes.Lime, 0, 0, 100, 100);
                draw.FillRectangle(Brushes.Blue, w-120,h-120,100,100);
                bool key = i == 0 || i == 18;
                ArraySegment<byte> packet = encoder.Encode(image,w==1280,key);
                if (packet.Count<=6 || packet.Array[0]!='V' || (key && packet.Array[1]!=1))
                    throw new InvalidOperationException("Expected immediate H.264 frame or keyframe");
                if (!decoder.Decode(packet,screen)) throw new InvalidOperationException("Decoder unavailable");
                Bitmap actual = screen.Take();
                if (actual == null || actual.Size != image.Size) throw new InvalidOperationException("Delayed or mis-sized output");
                Color pixel = actual.GetPixel(50,50);
                if (red ? pixel.R<200 || pixel.G>45 : pixel.G<200 || pixel.R>45)
                    throw new InvalidOperationException("Incorrect frame or colour");
                if (actual.GetPixel(w-70,h-70).B<200 || actual.GetPixel(w-70,h-70).R>45)
                    throw new InvalidOperationException("Image stride or visible region incorrect");
                screen.Recycle(actual);
            }
            Console.WriteLine("{0}x{1} 36/36 frames in order, {2:F1} ms/frame (local codec loop)",
                w,h,timer.Elapsed.TotalMilliseconds/36);
        }
    }
}
