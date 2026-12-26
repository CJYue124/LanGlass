// Build with the production session classes. Only bind to localhost and never
// grant desktop viewing or input. No Android device or logged-in account needed.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using LanGlass;

internal static class SessionChecks
{
    private static readonly CancellationTokenSource Timeout = new CancellationTokenSource(60000);
    private static LocalServer server;
    private static Pairing Pair { get { return server.Pairing; } }

    private static void Check(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }

    private static void Send(ClientWebSocket socket, string text)
    {
        var data = new ArraySegment<byte>(Encoding.UTF8.GetBytes(text));
        socket.SendAsync(data, WebSocketMessageType.Text, true, Timeout.Token).Wait();
    }

    private static ClientWebSocket Connect(string mode, string pin)
    {
        var client = new ClientWebSocket();
        client.Options.Proxy = null;
        client.Options.SetRequestHeader("Origin", server.Url);
        client.ConnectAsync(new Uri(server.Url.Replace("https://", "wss://") + "/view"), Timeout.Token).Wait();
        Send(client, "pair " + pin + " " + mode);
        return client;
    }

    private static string ReadMessage(ClientWebSocket client)
    {
        var data = new ArraySegment<byte>(new byte[4096]);
        for (;;)
        {
            var result = client.ReceiveAsync(data, Timeout.Token).Result;
            Check(result.MessageType == WebSocketMessageType.Text, "Unexpected desktop data");
            string text = Encoding.UTF8.GetString(data.Array, 0, result.Count);
            if (text == "ping") { Send(client, "pong"); continue; }
            return text;
        }
    }

    private static void Expect(ClientWebSocket client, string expected)
    {
        string text = ReadMessage(client);
        Check(text == expected, "Expected " + expected + ", received " + text);
    }

    private static void Idle(string previous)
    {
        Check(SpinWait.SpinUntil(() => Pair.Active == null, 2500), "Session did not end");
        Check(Pair.Code != previous, "Pairing code not renewed");
    }

    private static void TestTransport()
    {
        var address = new Uri(server.Url);
        Check(address.Scheme == "https", "Unexpected unencrypted address");
        using (var key = server.Identity.Certificate.GetRSAPublicKey())
            Check(key != null && key.KeySize >= 2048, "Wrong TLS identity");
        using (var client = new TcpClient(address.Host, address.Port))
        using (var tls = new SslStream(client.GetStream(), false,
            (s, cert, chain, errors) => cert != null && LanIdentity.Hash(cert) == server.Identity.Fingerprint))
        {
            tls.AuthenticateAsClient(address.Host, null, SslProtocols.Tls12, false);
            Check(tls.IsEncrypted && tls.IsAuthenticated, "Unauthenticated TLS transport");
        }
        using (var plain = new TcpClient(address.Host, address.Port))
        {
            plain.ReceiveTimeout = 6000;
            Stream stream = plain.GetStream();
            LocalServer.Write(stream, "GET / HTTP/1.1\r\nHost: " + address.Authority + "\r\n\r\n");
            try { Check(stream.ReadByte() != 'H', "HTTP fallback exposed"); }
            catch (IOException) { } // connection reset before an HTTP response
        }
    }

    private static void TestPreferences()
    {
        var p = Preferences.Parse(new[] { "name=工作站 A", "fps=24", "quality=smooth", "minutes=2",
            "discovery=0", "control=0", "width=1132", @"folder=C:\Users\Public" });
        var saved = Preferences.Parse(p.Lines());
        Check(saved.Name == p.Name && saved.Fps == 24 && saved.Quality == "smooth" && saved.Minutes == 2 &&
            !saved.Discovery && !saved.AllowControl && saved.Width == 1132 && saved.Folder == p.Folder,
            "Settings did not round trip");
        var bad = Preferences.Parse(new[] { "fps=0", "quality=bad", "name=\t", "height=-1", "minutes=1000" });
        Check(bad.Fps == 30 && bad.Quality == "clear" && bad.Name == "Windows 电脑" && bad.Minutes == 5 &&
            bad.Height > 0, "Invalid settings changed defaults");
        Pair.Configure(saved);
        string pin = Pair.Code;
        Check(Pair.RemainingSeconds <= 120 && Pair.RemainingSeconds > 115 && Pair.FrameRate == 24, "Wrong host settings");
        using (var denied = Connect("control", pin)) Expect(denied, "control-disabled");
        using (var view = Connect("view", pin))
        {
            Expect(view, "pending");
            var peer = Pair.Active;
            Check(peer.Quality == "smooth" && !peer.ControlAllowed, "View policy not applied");
            Pair.Decide(peer, Phase.Denied);
            Expect(view, "denied");
        }
        Idle(pin);
        Pair.Configure(new Preferences());
        string request = "LanGlass/1 discover 1234567890abcdef12345678";
        string endpoint = new Uri(server.Url).Authority;
        Check(Discovery.Reply(request, endpoint) == "LanGlass/1 here 1234567890abcdef12345678 " + endpoint,
            "Discovery includes unexpected data");
        Check(Discovery.Reply(request + "0",endpoint) == null && Discovery.Reply(request.Replace("abcdef","hello!"),endpoint) == null,
            "Malformed discovery request accepted");
    }

    private static string DeviceDescription()
    {
        var address = new Uri(server.Url);
        using (var client = new TcpClient(address.Host, address.Port))
        using (var tls = new SslStream(client.GetStream(), false,
            (s, cert, chain, errors) => cert != null && LanIdentity.Hash(cert) == server.Identity.Fingerprint))
        {
            client.ReceiveTimeout = 3500;
            tls.AuthenticateAsClient(address.Host, null, SslProtocols.Tls12, false);
            LocalServer.Write(tls, "GET /device HTTP/1.1\r\nHost: " + address.Authority + "\r\n\r\n");
            return new StreamReader(tls, Encoding.UTF8).ReadToEnd();
        }
    }

    private static void TestDiscovery()
    {
        Check(DeviceDescription().StartsWith("HTTP/1.1 404"), "Device advertised when disabled");
        server.DisplayName = "测试电脑";
        Check(server.SetDiscovery(true), "Discovery port occupied, exit LanGlass for this test");
        using (var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
        {
            socket.Client.ReceiveTimeout = 2500;
            var bytes=Encoding.ASCII.GetBytes("LanGlass/1 discover 1234567890abcdef12345678");
            socket.Send(bytes, bytes.Length, new IPEndPoint(IPAddress.Loopback, Discovery.Port));
            var source=new IPEndPoint(IPAddress.Any,0);
            string answer=Encoding.ASCII.GetString(socket.Receive(ref source));
            Check(source.Port==Discovery.Port && answer=="LanGlass/1 here 1234567890abcdef12345678 "+
                new Uri(server.Url).Authority, "Unexpected reply");
        }
        Check(DeviceDescription().EndsWith("LanGlass/1\nready\ncontrol\n测试电脑"), "Device identity missing");
        string code=Pair.Code;
        using (var pending = Connect("files",code))
        {
            Expect(pending,"pending");
            Check(DeviceDescription().EndsWith("LanGlass/1\nbusy\ncontrol\n测试电脑"), "Busy state missing");
            Pair.Decide(Pair.Active,Phase.Denied);
            Expect(pending,"denied");
        }
        Idle(code);
        Check(server.SetDiscovery(false) && DeviceDescription().StartsWith("HTTP/1.1 404"),
            "Stopping discovery did not hide metadata");
        Console.WriteLine("Discovery on loopback, HTTPS identity, busy state and opt-out OK");
    }

    private static void TestConnections()
    {
        string pin = Pair.Code;
        Viewer old;
        using (var denied = Connect("control", pin))
        {
            Expect(denied, "pending");
            old = Pair.Active;
            Check(!old.ControlEnabled, "Control before approval");
            Pair.Decide(old, Phase.Denied);
            Expect(denied, "denied");
        }
        Idle(pin);
        using (var stale = Connect("view", pin)) Expect(stale, "invalid");
        for (int i = 0; i < 20; i++)
        {
            pin = Pair.Code;
            using (var client = Connect("files", pin))
            {
                Expect(client, "pending");
                Pair.Decide(old, Phase.Approved);
                var peer = Pair.Active;
                Check(peer.State == Phase.Pending, "Approval applied to the wrong request");
                Pair.Decide(peer, Phase.Approved);
                Expect(client, "files-only");
                Check(!peer.HasDesktop && !peer.ControlEnabled, "File session has desktop privileges");
                if (i == 0) using (var other = Connect("view", pin)) Expect(other, "busy");
                if (i%2 == 0) client.Abort();
                else Send(client, "bye");
            }
            Idle(pin);
        }
    }

    private static void TestFiles(string folder)
    {
        const string id = "ab0123456789abcd";
        string pin = Pair.Code;
        string path = Path.Combine(folder, "received.txt");
        File.WriteAllText(path, "original");
        using (var client = Connect("files", pin))
        {
            Expect(client, "pending");
            Viewer peer = Pair.Active;
            Pair.Decide(peer, Phase.Approved);
            Expect(client, "files-only");
            string msg = "file " + id + " ";
            for (int i=0; i<3; i++)
            {
                Send(client, msg + "offer 5 received.txt");
                Check(SpinWait.SpinUntil(() => peer.Files.Status().Id == id, 2000), "Missing offer");
                peer.Files.Accept(id, path, true);
                Expect(client, msg + "accept");
                byte[] bytes = Encoding.ASCII.GetBytes("F" + id + (i==2 ? "hello" : "hi"));
                client.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Binary, true, Timeout.Token).Wait();
                Expect(client, msg + (i==2 ? "ack 5" : "ack 2"));
                if (i == 0) peer.Files.Cancel(id);
                else Send(client, msg + "end");
                Expect(client, msg + (i==0 ? "cancel" : i==1 ? "error" : "done"));
                Check(File.ReadAllText(path) == (i==2 ? "hello" : "original"), "Unexpected overwrite");
                Check(Directory.GetFiles(folder,"*.part").Length==0, "Leftover partial file");
            }
            Send(client, "bye");
        }
        Idle(pin);
    }

    private static void TestDownloads(string folder)
    {
        string pin = Pair.Code;
        string[] sources = { Path.Combine(folder, "中文 file.bin"), Path.Combine(folder, "empty.txt") };
        byte[] sample = new byte[FileLink.Chunk * 8 + 13];
        new Random(42).NextBytes(sample);
        File.WriteAllBytes(sources[0], sample);
        File.WriteAllBytes(sources[1], new byte[0]);
        using (var client = Connect("files", pin))
        {
            Expect(client, "pending");
            Viewer peer = Pair.Active;
            Pair.Decide(peer, Phase.Approved);
            Expect(client, "files-only");
            peer.Files.Offer(sources);
            foreach (string source in sources)
            {
                byte[] expected = File.ReadAllBytes(source);
                string[] offer = ReadMessage(client).Split(' ');
                Check(offer.Length == 5 && offer[0] == "file" && offer[2] == "offer" &&
                    offer[3] == expected.Length.ToString() && Uri.UnescapeDataString(offer[4]) == Path.GetFileName(source),
                    "Unexpected file name or size");
                string id = offer[1];
                string msg = "file " + id + " ";
                Send(client, msg + "accept");
                int received = 0;
                var packet = new ArraySegment<byte>(new byte[FileLink.Prefix + FileLink.Chunk]);
                while (received < expected.Length)
                {
                    WebSocketReceiveResult result;
                    int used = 0;
                    do
                    {
                        Check(used < packet.Count, "Oversized file chunk");
                        var tail = new ArraySegment<byte>(packet.Array, used, packet.Count - used);
                        result = client.ReceiveAsync(tail, Timeout.Token).Result;
                        used += result.Count;
                    } while (!result.EndOfMessage);
                    if (result.MessageType == WebSocketMessageType.Text &&
                        Encoding.UTF8.GetString(packet.Array, 0, used) == "ping")
                    {
                        Send(client, "pong");
                        continue;
                    }
                    Check(result.MessageType == WebSocketMessageType.Binary &&
                        used > FileLink.Prefix && Encoding.ASCII.GetString(packet.Array, 0, FileLink.Prefix) == "F" + id,
                        "Expected a chunk of the accepted file");
                    for (int i = FileLink.Prefix; i < used; i++)
                        Check(received < expected.Length && packet.Array[i] == expected[received++], "Corrupt file");
                    Send(client, msg + "ack " + received);
                }
                Expect(client, msg + "end");
                Send(client, msg + "done");
            }
            Check(SpinWait.SpinUntil(() => peer.Files.Status().Id == null, 2000), "File queue not empty");
            Send(client, "bye");
        }
        Idle(pin);
    }

    private static void TestPhone(string mode, bool viewOnly)
    {
        bool control = mode == "cast-control" && !viewOnly;
        string pin = Pair.Code;
        using (var client = Connect(mode, pin))
        {
            Expect(client, "pending");
            Viewer peer = Pair.Active;
            Check(!peer.Phone.Interactive && !peer.HasDesktop, "Wrong privileges before cast approval");
            Pair.Decide(peer, Phase.Approved, viewOnly);
            Expect(client, control ? "cast-ready control" : "cast-ready view");
            Check(!peer.ControlEnabled && peer.Phone.Interactive == control, "Wrong cast direction");
            foreach (var size in new[] { new Size(160,90), new Size(90,160) })
            {
                using (var bytes = new MemoryStream())
                using (var frame = new Bitmap(size.Width, size.Height))
                {
                    frame.Save(bytes, ImageFormat.Jpeg);
                    var packet = new ArraySegment<byte>(bytes.ToArray());
                    client.SendAsync(packet, WebSocketMessageType.Binary, true, Timeout.Token).Wait();
                }
                Expect(client, "ack");
                using (Bitmap received = peer.Phone.Take())
                    Check(received != null && received.Size == size, "Cast did not follow rotation");
            }
            peer.Phone.Queue("key back");
            if (control)
            {
                Expect(client, "key back");
                Send(client, "revoke");
                Check(SpinWait.SpinUntil(() => !peer.Phone.Interactive, 2000), "Phone revoke ignored");
                peer.Phone.Queue("key home");
            }
            Check(peer.Phone.Pending() == null, "Control queued in view-only mode");
            Pair.Decide(peer, Phase.Ended);
            Expect(client, "ended");
        }
        Idle(pin);
    }

    public static int Main(string[] args)
    {
        string folder = Path.Combine(".work", "session-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var local = new LanAddress { IP=IPAddress.Loopback, Mask=IPAddress.Parse("255.0.0.0"), Name="Local" };
            using (server = new LocalServer(local))
            {
                // This isolated process trusts only the exact temporary loopback certificate.
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                ServicePointManager.ServerCertificateValidationCallback = (s, cert, chain, errors) =>
                    cert != null && LanIdentity.Hash(cert) == server.Identity.Fingerprint;
                TestTransport();
                TestPreferences();
                if (Array.IndexOf(args,"-Discovery")>=0) TestDiscovery();
                TestConnections();
                TestFiles(folder);
                TestDownloads(folder);
                TestPhone("cast", false);
                TestPhone("cast-control", true); // Desktop only accepts video.
                TestPhone("cast-control", false);
            }
            Console.WriteLine("PASS: host settings, discovery format, consent, code renewal, single peer, 20 reconnects, atomic file receipts, multi-file downloads, mirror rotation and control revocation");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        finally
        {
            File.Delete(Path.Combine(folder,"received.txt"));
            File.Delete(Path.Combine(folder,"中文 file.bin"));
            File.Delete(Path.Combine(folder,"empty.txt"));
            Directory.Delete(folder);
            ServicePointManager.ServerCertificateValidationCallback = null;
            Timeout.Dispose();
        }
    }
}
