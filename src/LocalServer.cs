using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Threading.Tasks;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace LanGlass
{
    internal sealed class LanAddress
    {
        public string Name, Id;
        public int Index;
        public IPAddress IP, Mask;
        private int priority;

        public override string ToString() { return Name + "   " + IP; }

        private static bool IsPrivate(IPAddress ip)
        {
            byte[] a = ip.GetAddressBytes();
            return a.Length == 4 && (a[0] == 10 ||
                (a[0] == 172 && a[1] >= 16 && a[1] <= 31) ||
                (a[0] == 192 && a[1] == 168) || (a[0] == 169 && a[1] == 254) ||
                (a[0] == 100 && a[1] >= 64 && a[1] <= 127));
        }

        public bool Allows(IPAddress peer)
        {
            if (IPAddress.IsLoopback(IP)) return IPAddress.IsLoopback(peer);
            if (!IsPrivate(peer)) return false;
            byte[] mask = Mask.GetAddressBytes(), local = IP.GetAddressBytes(), remote = peer.GetAddressBytes();
            for (int i = 0; i < 4; i++)
                if ((local[i] & mask[i]) != (remote[i] & mask[i])) return false;
            return true;
        }

        public static List<LanAddress> GetAll()
        {
            var result = new List<LanAddress>();
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                var info = nic.GetIPProperties();
                foreach (var ip in info.UnicastAddresses)
                {
                    if (!IsPrivate(ip.Address) || ip.IPv4Mask == null || ip.IPv4Mask.Equals(IPAddress.Any)) continue;
                    int rank = info.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork) ? 10 : 0;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) rank += 2;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet) rank++;
                    result.Add(new LanAddress { Name = nic.Name, Id = nic.Id, Index = info.GetIPv4Properties().Index,
                        IP = ip.Address, Mask = ip.IPv4Mask, priority = rank });
                }
            }
            return result.OrderByDescending(a => a.priority).ToList();
        }
    }

    // Only one selected interface. No HTTP.sys reservation, wildcard binding or firewall changes.
    internal sealed class LocalServer : IDisposable
    {
        public readonly LanAddress Address;
        public readonly string Url;
        public readonly LanIdentity Identity;
        public readonly Pairing Pairing = new Pairing();
        public volatile string DisplayName = "Windows 电脑";
        private volatile Discovery discovery;
        public bool Discoverable
        {
            get { var running = discovery; return running != null && !running.Failed; }
        }

        public bool SetDiscovery(bool enabled)
        {
            if ((!enabled || !Discoverable) && discovery != null)
            {
                var old = discovery;
                discovery = null;
                old.Dispose();
            }
            if (enabled && discovery == null && !stopped)
            {
                try { discovery = new Discovery(Address, Url.Substring(8)); }
                catch (SocketException) { return false; }
            }
            return Discoverable == enabled;
        }

        private readonly TcpListener listener;
        private readonly HashSet<TcpClient> clients = new HashSet<TcpClient>();
        private volatile bool stopped;
        public bool Failed { get; private set; }

        public LocalServer(LanAddress address)
        {
            Address = address;
            Identity = new LanIdentity(address.IP);
            for (int port = 47321; ; port++)
            {
                listener = new TcpListener(address.IP, port);
                listener.ExclusiveAddressUse = true;
                try { listener.Start(16); break; }
                catch (SocketException ex)
                {
                    listener.Stop();
                    if (port >= 47330 || (ex.SocketErrorCode != SocketError.AddressAlreadyInUse &&
                        ex.SocketErrorCode != SocketError.AccessDenied)) { Identity.Dispose(); throw; }
                }
            }
            Url = "https://" + listener.LocalEndpoint;
            new Thread(Listen) { IsBackground = true, Name = "LAN listener" }.Start();
        }

        private void Listen()
        {
            try
            {
                while (!stopped)
                {
                    TcpClient client = listener.AcceptTcpClient();
                    lock (clients)
                    {
                        var peer = (IPEndPoint)client.Client.RemoteEndPoint;
                        if (stopped || clients.Count >= 12 || peer == null || !Address.Allows(peer.Address))
                        {
                            client.Close();
                            continue;
                        }
                        clients.Add(client);
                        ThreadPool.QueueUserWorkItem(_ => Serve(client, peer.Address));
                    }
                }
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { Failed = !stopped; }
            catch (SocketException) { Failed = !stopped; }
        }

        private void Serve(TcpClient client, IPAddress peer)
        {
            SslStream stream = null;
            try
            {
                lock (clients)
                {
                    if (stopped) return;
                    client.NoDelay = true;
                    client.ReceiveTimeout = 4000;
                    client.SendTimeout = 3000;
                    stream = new SslStream(client.GetStream(), false);
                }
                // No HTTP fallback. Protect even the initial request and PIN.
                const SslProtocols tls13 = (SslProtocols)12288;
                stream.AuthenticateAsServer(Identity.Certificate, false, SslProtocols.Tls12 | tls13, false);
                if (!stream.IsEncrypted || (stream.SslProtocol != SslProtocols.Tls12 && stream.SslProtocol != tls13)) return;
                Dictionary<string, string> headers;
                string path = ReadRequest(stream, out headers);
                if (stopped || headers["Host"] != Url.Substring(8)) return;
                if (path == "/device" && Discoverable)
                {
                    string text = "LanGlass/1\n" + (Pairing.Active == null ? "ready" : "busy") + "\n" +
                        (Pairing.AllowControl ? "control" : "view") + "\n" + DisplayName;
                    byte[] bytes = Encoding.UTF8.GetBytes(text);
                    Write(stream, "HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\n" +
                        "Cache-Control: no-store\r\nContent-Length: " + bytes.Length + "\r\nConnection: close\r\n\r\n");
                    stream.Write(bytes, 0, bytes.Length);
                    return;
                }
                if (path == "/view")
                {
                    if (headers["Origin"] != Url || !headers["Upgrade"].Equals("websocket", StringComparison.OrdinalIgnoreCase)
                        || !headers["Connection"].Split(',').Any(v => v.Trim().Equals("upgrade", StringComparison.OrdinalIgnoreCase))
                        || headers["Sec-WebSocket-Version"] != "13") return;
                    var socket = new ViewSocket(stream, headers["Sec-WebSocket-Key"]);
                    string agent;
                    headers.TryGetValue("User-Agent", out agent);
                    string device;
                    headers.TryGetValue("X-LanGlass-Device", out device);
                    Pairing.Handle(socket, peer.ToString(), agent ?? "", device);
                    socket.Close();
                    // Let browsers distinguish an intentional end from a TLS reset.
                    stream.ShutdownAsync().GetAwaiter().GetResult();
                    return;
                }

                string type;
                switch (path)
                {
                    case "/favicon.ico":
                        Write(stream, "HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n");
                        return;
                    case "/": path = "/index.html"; type = "text/html"; break;
                    case "/gestures.js":
                    case "/files.js":
                    case "/viewer.js": type = "text/javascript"; break;
                    case "/viewer.css": type = "text/css"; break;
                    default:
                        Write(stream, "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                        return;
                }
                using (var file = Assembly.GetExecutingAssembly().GetManifestResourceStream(path.Substring(1)))
                {
                    Write(stream, "HTTP/1.1 200 OK\r\nContent-Type: " + type + "; charset=utf-8\r\nContent-Length: " +
                        file.Length + "\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\n" +
                        "X-Content-Type-Options: nosniff\r\nContent-Security-Policy: default-src 'none'; script-src 'self'; " +
                        "style-src 'self'; img-src 'self' blob:; connect-src wss://" + Url.Substring(8) +
                        "; base-uri 'none'; form-action 'none'; frame-ancestors 'none'\r\nConnection: close\r\n\r\n");
                    file.CopyTo(stream);
                }
            }
            catch (IOException) { }
            catch (AuthenticationException) { }
            catch (CryptographicException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
            catch (FormatException) { }
            catch (KeyNotFoundException) { }
            finally
            {
                if (stream != null) stream.Dispose();
                client.Close();
                lock (clients)
                {
                    clients.Remove(client);
                    if (stopped && clients.Count == 0) Identity.Dispose();
                }
            }
        }

        private static string ReadRequest(Stream stream, out Dictionary<string, string> headers)
        {
            // The browser has to wait for the upgrade response before sending the first message.
            byte[] bytes = new byte[8192];
            int used = 0;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (used < bytes.Length && timer.ElapsedMilliseconds < 5000)
            {
                int n = stream.Read(bytes, used, bytes.Length - used);
                if (n == 0) break;
                used += n;
                if (used < 4 || bytes[used-4] != 13 || bytes[used-3] != 10 || bytes[used-2] != 13 || bytes[used-1] != 10) continue;
                var lines = Encoding.ASCII.GetString(bytes, 0, used - 4).Split(new[] { "\r\n" }, StringSplitOptions.None);
                string[] request = lines[0].Split(' ');
                if (request.Length != 3 || request[0] != "GET" || request[2] != "HTTP/1.1") break;
                headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon <= 0) throw new FormatException();
                    string name = lines[i].Substring(0, colon);
                    if (headers.ContainsKey(name)) throw new FormatException();
                    headers.Add(name, lines[i].Substring(colon + 1).Trim());
                }
                return request[1];
            }
            throw new FormatException();
        }

        public static void Write(Stream stream, string value)
        {
            byte[] data = Encoding.ASCII.GetBytes(value);
            stream.Write(data, 0, data.Length);
        }

        public void Dispose()
        {
            if (stopped) return;
            stopped = true;
            SetDiscovery(false);
            Pairing.Stop();
            listener.Stop();
            lock (clients)
            {
                foreach (var c in clients) c.Close();
                if (clients.Count == 0) Identity.Dispose();
            }
        }
    }

    // RFC 6455 with bounded text commands and explicit limits for binary data.
    internal sealed class ViewSocket
    {
        private readonly Stream stream;
        private readonly byte[] first = new byte[1];
        private Task<int> pending;
        private readonly byte[] buffer = new byte[131];

        public ViewSocket(Stream stream, string key)
        {
            if (key.Length != 24 || Convert.FromBase64String(key).Length != 16) throw new FormatException();
            this.stream = stream;
            using (var sha = SHA1.Create())
            {
                var input = Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11");
                LocalServer.Write(stream, "HTTP/1.1 101 Switching Protocols\r\nConnection: Upgrade\r\nUpgrade: websocket\r\n" +
                    "Sec-WebSocket-Accept: " + Convert.ToBase64String(sha.ComputeHash(input)) + "\r\n\r\n");
            }
        }

        // TLS may have another decrypted message buffered even if TCP is quiet.
        public bool Readable(int microseconds)
        {
            if (pending == null) pending = stream.ReadAsync(first, 0, 1);
            if (pending.IsCompleted) return true;
            if (microseconds == 0) return false;
            try { return pending.Wait((microseconds+999)/1000); }
            catch (AggregateException ex) { throw new IOException("Connection closed", ex.GetBaseException()); }
        }

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private byte[] payload = new byte[4096];

        private void ReadExactly(byte[] dest, int offset, int size)
        {
            if (pending != null)
            {
                int n = pending.GetAwaiter().GetResult();
                pending = null;
                if (n == 0) throw new EndOfStreamException();
                dest[offset++] = first[0];
                size--;
            }
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (size > 0)
            {
                int n = stream.Read(dest, offset, size);
                if (n == 0 || timer.ElapsedMilliseconds > 4500) throw new EndOfStreamException();
                offset += n;
                size -= n;
            }
        }

        public string Receive()
        {
            ArraySegment<byte> unused;
            return Receive(0, out unused);
        }

        // Fragmented browser messages are reassembled within a per-session limit.
        // A returned segment only remains valid until the next receive.
        public string Receive(int maxBinary, out ArraySegment<byte> binary)
        {
            binary = new ArraySegment<byte>();
            int used = 0, kind = 0, fragments = 0;
            do
            {
                if (++fragments > 128) throw new FormatException();
                ReadExactly(buffer, 0, 2);
                int op = buffer[0] & 15, length = buffer[1] & 127;
                bool final = (buffer[0] & 128) != 0;
                if (buffer[1] < 128 || (buffer[0] & 112) != 0) throw new FormatException();
                if (op >= 8)
                {
                    if (!final || length > 125 || op > 10) throw new FormatException();
                    ReadExactly(buffer, 0, length + 4);
                    for (int i = 0; i < length; i++) buffer[i+4] ^= buffer[i%4];
                    if (op == 8) { Send(8, new ArraySegment<byte>(buffer, 4, length)); throw new EndOfStreamException(); }
                    if (op == 9) Send(10, new ArraySegment<byte>(buffer, 4, length));
                    if (kind == 0) return "";
                    continue;
                }
                if (kind == 0 && (op == 1 || op == 2)) kind = op;
                else if (kind == 0 || op != 0) throw new FormatException();
                int limit = kind == 1 ? 4096 : maxBinary;
                if (limit == 0) throw new FormatException();
                if (length >= 126)
                {
                    int extended = length == 126 ? 2 : 8;
                    ReadExactly(buffer, 0, extended);
                    length = 0;
                    for (int i = 0; i < extended; i++)
                    {
                        if (length > limit / 256) throw new FormatException();
                        length = (length << 8) | buffer[i];
                    }
                }
                if (used + length > limit) throw new FormatException();
                if (payload.Length < used + length)
                    Array.Resize(ref payload, Math.Min(limit, Math.Max(used + length, payload.Length * 2)));
                ReadExactly(buffer, 0, 4);
                ReadExactly(payload, used, length);
                for (int i = 0; i < length; i++) payload[used+i] ^= buffer[i%4];
                used += length;
                if (!final) continue;
                if (kind == 1)
                {
                    try { return Utf8.GetString(payload, 0, used); }
                    catch (DecoderFallbackException) { throw new FormatException(); }
                }
                binary = new ArraySegment<byte>(payload, 0, used);
                return null;
            } while (true);
        }

        public void Text(string message) { Send(1, new ArraySegment<byte>(Utf8.GetBytes(message))); }
        public void Frame(ArraySegment<byte> data) { Send(2, data); }
        public void Close() { Send(8, new ArraySegment<byte>(new byte[] { 3, 232 })); } // 1000, normal closure

        private void Send(byte op, ArraySegment<byte> data)
        {
            int count = data.Count;
            int extended = count < 126 ? 0 : count <= 65535 ? 2 : 8;
            var header = new byte[2 + extended];
            header[0] = (byte)(128 | op);
            header[1] = (byte)(extended == 0 ? count : extended == 2 ? 126 : 127);
            for (int i = header.Length - 1; i >= 2; i--)
            {
                header[i] = (byte)count;
                count >>= 8;
            }
            stream.Write(header, 0, header.Length);
            if (data.Count > 0) stream.Write(data.Array, data.Offset, data.Count);
        }
    }
}
