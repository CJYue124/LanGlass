using System;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;

namespace LanGlass
{
    internal enum Phase { Pending, Approved, Denied, Ended }

    internal sealed class Viewer
    {
        public readonly string Device, Address;
        public readonly Stopwatch Waiting = new Stopwatch();
        public readonly Stopwatch Sharing = new Stopwatch();
        public volatile Phase State;
        public volatile int Width, Height, Fps;
        public Viewer(string address, string agent)
        {
            Address = address;
            Device = agent.Contains("iPhone") ? "iPhone" : agent.Contains("iPad") ? "iPad" :
                agent.Contains("Android") ? "Android" : agent.Contains("Windows") ? "Windows" : "浏览器";
        }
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
                if (request != "pair " + Code) { failures++; return "invalid"; }
                peer.Waiting.Start();
                active = peer;
                failures = 0;
                return null;
            }
        }

        // UI actions are bound to the exact request displayed, including after a timeout or reconnect.
        public void Decide(Viewer peer, Phase decision)
        {
            lock (gate)
            {
                if (peer == null || active != peer) return;
                if (decision == Phase.Ended) { peer.State = Phase.Ended; return; }
                if (peer.State != Phase.Pending || peer.Waiting.Elapsed.TotalSeconds >= RequestSeconds) return;
                if (decision == Phase.Approved) peer.Sharing.Start();
                peer.State = decision;
            }
        }

        public void Stop()
        {
            lock (gate)
            {
                stopped = true;
                if (active != null) active.State = Phase.Ended;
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
                    active = null;
                    Renew();
                }
            }
        }

        private static void Run(ViewSocket socket, Viewer peer)
        {
            var clock = Stopwatch.StartNew();
            long ping = 3000, lastHeard = 0, nextFrame = 0, lastAck = 0, stats = 0;
            int outstanding = 0, displayed = 0;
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

                    // A maximum of two unacknowledged frames allows decoding while the next frame
                    // is captured, without building a backlog on a slower Wi-Fi connection.
                    bool ready = phase == Phase.Approved && outstanding < 2;
                    int wait = ready ? (int)Math.Min(50L, Math.Max(0L, nextFrame - now)) : 80;
                    if (socket.Readable(wait * 1000))
                    {
                        string command = socket.Receive();
                        if (command == "bye") return;
                        if (command == "ack" && outstanding > 0)
                        {
                            lastAck = clock.ElapsedMilliseconds;
                            outstanding--;
                            displayed++;
                        }
                        else if (command != "pong" && command != "") return;
                        lastHeard = clock.ElapsedMilliseconds;
                        continue;
                    }
                    if (!ready || peer.State != Phase.Approved || clock.ElapsedMilliseconds < nextFrame) continue;
                    if (capture == null)
                    {
                        socket.Text("approved");
                        stats = clock.ElapsedMilliseconds;
                    }
                    nextFrame = clock.ElapsedMilliseconds + 33;
                    ArraySegment<byte> image;
                    try
                    {
                        if (capture == null) capture = new DesktopCapture();
                        image = capture.Capture();
                    }
                    catch (Exception)
                    {
                        socket.Text("error");
                        return;
                    }
                    if (peer.State != Phase.Approved) continue;
                    if (outstanding++ == 0) lastAck = clock.ElapsedMilliseconds;
                    socket.Frame(image);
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
