using System;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;

namespace LanGlass
{
    internal enum Phase { Pending, Approved, Denied, Ended }
    internal enum Purpose { View, Control, Files, Cast, CastControl }

    internal sealed class Viewer : IDisposable
    {
        public readonly string Device, Address;
        public readonly Stopwatch Waiting = new Stopwatch();
        public readonly Stopwatch Sharing = new Stopwatch();
        public volatile Phase State;
        public volatile int Width, Height, Fps;
        public Purpose Purpose;
        public readonly FileLink Files = new FileLink();
        public readonly PhoneScreen Phone = new PhoneScreen();
        public bool HasDesktop { get { return Purpose == Purpose.View || Purpose == Purpose.Control; } }
        public bool IsCast { get { return Purpose == Purpose.Cast || Purpose == Purpose.CastControl; } }
        public volatile bool ControlEnabled, ControlRequested;
        private readonly object inputLock = new object();
        private readonly Stopwatch controlWait = new Stopwatch();
        private DesktopInput input;
        public Viewer(string address, string agent)
        {
            Address = address;
            Device = agent.Contains("iPhone") ? "iPhone" : agent.Contains("iPad") ? "iPad" :
                agent.Contains("Android") ? "Android" : agent.Contains("Windows") ? "Windows" : "浏览器";
        }

        public void Grant(bool allow)
        {
            lock (inputLock)
            {
                if (allow && (State != Phase.Approved || !HasDesktop)) return;
                if (input != null) input.Dispose();
                input = allow ? new DesktopInput() : null;
                ControlEnabled = allow;
                ControlRequested = false;
            }
        }

        public void RequestControl()
        {
            lock (inputLock)
            {
                if (!HasDesktop || State != Phase.Approved || ControlRequested || ControlEnabled) return;
                controlWait.Restart();
                ControlRequested = true;
            }
        }

        public bool ApplyInput(string message)
        {
            lock (inputLock)
                return State == Phase.Approved && ControlEnabled && input != null && input.Apply(message);
        }

        public void CheckInput()
        {
            lock (inputLock)
            {
                if (ControlRequested && controlWait.Elapsed.TotalSeconds >= Pairing.RequestSeconds)
                    ControlRequested = false;
                if (input != null) input.ExpireDrag();
            }
        }

        public void Dispose() { State = Phase.Ended; Grant(false); Files.Dispose(); Phone.Dispose(); }
    }

    internal sealed class Pairing
    {
        private readonly object gate = new object();
        private readonly Stopwatch lifetime = Stopwatch.StartNew();
        private readonly Stopwatch attempts = Stopwatch.StartNew();
        private int failures;
        private bool stopped;
        private Viewer active;
        private string code;
        public const int RequestSeconds = 45;
        public Viewer Active { get { lock (gate) return active; } }
        public string Code
        {
            get
            {
                lock (gate)
                {
                    if (active != null || stopped) return null;
                    if (code == null || lifetime.Elapsed.TotalMinutes >= 5) Renew();
                    return code;
                }
            }
        }

        public void Renew()
        {
            lock (gate)
            {
                if (active != null || stopped) return;
                using (var rng = RandomNumberGenerator.Create())
                {
                    var buffer = new byte[4];
                    string next;
                    do
                    {
                        uint n;
                        do { rng.GetBytes(buffer); n = BitConverter.ToUInt32(buffer, 0); } while (n >= 4294000000u);
                        next = (n % 1000000).ToString("D6", CultureInfo.InvariantCulture);
                    } while (next == code);
                    code = next;
                }
                lifetime.Restart();
            }
        }

        private string TryPair(string request, Viewer peer)
        {
            lock (gate)
            {
                if (stopped || active != null) return "busy";
                if (attempts.ElapsedMilliseconds >= 30000) { failures = 0; attempts.Restart(); }
                if (failures >= 8) return "limited";
                string expected = "pair " + Code;
                if (request == expected || request == expected + " view") peer.Purpose = Purpose.View;
                else if (request == expected + " control") peer.Purpose = Purpose.Control;
                else if (request == expected + " files") peer.Purpose = Purpose.Files;
                else if (request == expected + " cast") peer.Purpose = Purpose.Cast;
                else if (request == expected + " cast-control") peer.Purpose = Purpose.CastControl;
                else { failures++; return "invalid"; }
                peer.Waiting.Start();
                active = peer;
                failures = 0;
                return null;
            }
        }

        // UI actions are bound to the exact request displayed, including after a timeout or reconnect.
        public void Decide(Viewer peer, Phase decision, bool viewOnly = false)
        {
            lock (gate)
            {
                if (peer == null || active != peer) return;
                if (decision == Phase.Ended) { peer.Dispose(); return; }
                if (peer.State != Phase.Pending || peer.Waiting.Elapsed.TotalSeconds >= RequestSeconds) return;
                if (decision == Phase.Approved)
                {
                    peer.Sharing.Start();
                    peer.Phone.Interactive = !viewOnly && peer.Purpose == Purpose.CastControl;
                }
                peer.State = decision;
                if (decision == Phase.Approved && !viewOnly && peer.Purpose == Purpose.Control)
                    peer.Grant(true);
            }
        }

        public void Stop()
        {
            lock (gate)
            {
                stopped = true;
                if (active != null) active.Dispose();
            }
        }

        public void Handle(ViewSocket socket, string address, string agent)
        {
            var peer = new Viewer(address, agent);
            string result = TryPair(socket.Receive(), peer);
            if (result != null) { socket.Text(result); return; }
            try
            {
                socket.Text("pending");
                Run(socket, peer);
            }
            finally
            {
                lock (gate)
                {
                    peer.Dispose();
                    active = null;
                    Renew();
                }
            }
        }

        private static void RunPhone(ViewSocket socket, Viewer peer)
        {
            using (var decoder = new AvcDecoder()) RunPhone(socket,peer,decoder);
        }

        private static void RunPhone(ViewSocket socket, Viewer peer, AvcDecoder decoder)
        {
            var screen = peer.Phone;
            socket.Text(screen.Interactive ? "cast-ready control" : "cast-ready view");
            var timer = Stopwatch.StartNew();
            long lastData = 0, ping = 3000;
            while (peer.State == Phase.Approved)
            {
                long now = timer.ElapsedMilliseconds;
                if (now - lastData > 12000) break;
                if (now >= ping) { socket.Text("ping"); ping = now + 3000; }
                string action = screen.Pending();
                if (action != null && screen.Interactive) socket.Text(action);
                if (!socket.Readable(action == null ? 20000 : 0)) continue;
                ArraySegment<byte> bytes;
                string message = socket.Receive(PhoneScreen.MaxFrame, out bytes);
                lastData = timer.ElapsedMilliseconds;
                if (message == null)
                {
                    if (bytes.Count > 0 && bytes.Array[bytes.Offset] == (byte)'V')
                    {
                        if (!decoder.Decode(bytes,screen)) socket.Text("video jpeg");
                    }
                    else screen.Receive(bytes);
                    if (screen.Status == "等待手机画面…") screen.Status = "";
                    socket.Text("ack");
                }
                else if (message == "bye") return;
                else if (message == "revoke") screen.Revoke();
                else if (message == "blocked") screen.Status = "手机已阻止此操作，请在手机上确认";
                else if (message == "ok") screen.Status = "";
                else if (message != "pong" && message != "") return;
            }
            socket.Text("ended");
        }

        private static void Run(ViewSocket socket, Viewer peer)
        {
            var clock = Stopwatch.StartNew();
            long ping = 3000, lastHeard = 0, lastAck = 0, stats = 0;
            const double frameMs = 1000.0 / 30;
            double nextFrame = 0;
            int outstanding = 0, displayed = 0;
            bool approved = false, control = false, asked = false, video = false, fallback = false;
            long noticeAfter = 0, qualityAfter = 0;
            string quality = "clear";
            DesktopCapture capture = null;
            try
            {
                while (true)
                {
                    long now = clock.ElapsedMilliseconds;
                    if (now - lastHeard >= 10000 || (outstanding > 0 && now - lastAck >= 8000))
                    {
                        socket.Text("ended");
                        return;
                    }
                    if (now >= ping)
                    {
                        socket.Text("ping");
                        ping = now + 3000;
                    }
                    Phase phase = peer.State;
                    if (phase == Phase.Denied || phase == Phase.Ended)
                    {
                        socket.Text(phase == Phase.Denied ? "denied" : "ended");
                        return;
                    }
                    if (phase == Phase.Pending && peer.Waiting.Elapsed.TotalSeconds >= RequestSeconds)
                    {
                        socket.Text("expired");
                        return;
                    }
                    if (phase == Phase.Approved)
                    {
                        if (peer.IsCast) { RunPhone(socket, peer); return; }
                        peer.CheckInput();
                        if (!approved)
                        {
                            approved = true;
                            socket.Text(peer.HasDesktop ? "approved" : "files-only");
                            stats = now;
                        }
                        if (control != peer.ControlEnabled || (asked && !peer.ControlRequested))
                        {
                            control = peer.ControlEnabled;
                            socket.Text(control ? "control-on" : "control-off");
                        }
                        asked = peer.ControlRequested;
                        peer.Files.Pump(socket);
                    }

                    // Some platform AVC decoders buffer reference frames. Bound
                    // both paths and stop capture while waiting for display ACKs.
                    int window = capture != null && capture.SendingVideo ? 4 : 2;
                    bool ready = phase == Phase.Approved && peer.HasDesktop && outstanding < window;
                    int wait = ready ? (int)Math.Min(50, Math.Max(0, Math.Ceiling(nextFrame - now))) : 50;
                    if (approved && peer.Files.CanWrite) wait = 0;
                    if (socket.Readable(wait * 1000))
                    {
                        ArraySegment<byte> data;
                        string command = socket.Receive(approved ? FileLink.Chunk + FileLink.Prefix : 0, out data);
                        if (command == "bye") return;
                        if (approved && command == null) peer.Files.Receive(data);
                        else if (approved && command.StartsWith("file ", StringComparison.Ordinal)) peer.Files.Receive(command);
                        else if (approved && command == "request-control")
                        {
                            peer.RequestControl();
                            asked = peer.ControlRequested;
                            if (asked) socket.Text("control-pending");
                        }
                        else if (approved && command == "release-control") peer.Grant(false);
                        else if (approved && peer.HasDesktop && (command == "video avc" || command == "video jpeg"))
                        {
                            if (command == "video jpeg") fallback=true;
                            bool available = command == "video avc" && !fallback;
                            if (video != available)
                            {
                                video=available;
                                if (capture != null) capture.SetVideo(video);
                            }
                        }
                        else if (approved && peer.HasDesktop && command.StartsWith("quality ", StringComparison.Ordinal))
                        {
                            string next = command.Substring(8);
                            if (next != "native" && next != "smooth" && next != "clear") throw new FormatException();
                            if (quality != next && now >= qualityAfter)
                            {
                                quality = next;
                                if (capture != null) capture.SetQuality(quality);
                                nextFrame = 0;
                                qualityAfter = now + 600;
                            }
                            socket.Text("quality " + quality);
                        }
                        else if (approved && peer.HasDesktop && command == "refresh")
                        {
                            if (capture != null && now >= qualityAfter)
                            {
                                capture.RequestFull();
                                qualityAfter = now + 600;
                            }
                        }
                        else if (approved && command.StartsWith("input ", StringComparison.Ordinal))
                        {
                            if (capture != null && capture.IdleFrames > 5) nextFrame = 0;
                            if (!peer.ApplyInput(command.Substring(6)) && now >= noticeAfter)
                            {
                                socket.Text("input-blocked");
                                noticeAfter = now + 1200;
                            }
                        }
                        else if (command == "ack" && outstanding > 0)
                        {
                            lastAck = clock.ElapsedMilliseconds;
                            outstanding--;
                            displayed++;
                        }
                        else if (command != "pong" && command != "") return;
                        lastHeard = clock.ElapsedMilliseconds;
                        if (!ready || now < nextFrame) continue;
                    }
                    if (!ready || peer.State != Phase.Approved || clock.ElapsedMilliseconds < nextFrame) continue;
                    // Preserve the absolute cadence through slight scheduler jitter.
                    // After a slow receiver catches up, do not burst stale frames.
                    long start = clock.ElapsedMilliseconds;
                    if (start - nextFrame > frameMs) nextFrame = start;
                    nextFrame += frameMs;
                    ArraySegment<byte> image;
                    try
                    {
                        if (capture == null)
                        {
                            capture = new DesktopCapture();
                            capture.SetQuality(quality);
                            capture.SetVideo(video);
                        }
                        image = capture.Capture();
                    }
                    catch (Exception)
                    {
                        socket.Text("error");
                        return;
                    }
                    if (peer.State != Phase.Approved) continue;
                    if (image.Count > 0)
                    {
                        if (outstanding++ == 0) lastAck = clock.ElapsedMilliseconds;
                        socket.Frame(image);
                    }
                    else if (!capture.Accelerated && capture.IdleFrames > 12)
                        nextFrame = clock.ElapsedMilliseconds + 65;
                    peer.Width = capture.Width;
                    peer.Height = capture.Height;
                    long elapsed = clock.ElapsedMilliseconds - stats;
                    if (elapsed >= 1000)
                    {
                        peer.Fps = (int)Math.Round(displayed * 1000.0 / elapsed);
                        displayed = 0;
                        stats += elapsed;
                    }
                }
            }
            finally { if (capture != null) capture.Dispose(); }
        }
    }
}
