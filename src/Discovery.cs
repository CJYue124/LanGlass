using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace LanGlass
{
    // A foreground app asks for LanGlass on its own link. Respond only to
    // exact, versioned requests. Names and availability travel separately over TLS.
    internal sealed class Discovery : IDisposable
    {
        public const int Port = 47331;
        private const string Prefix = "LanGlass/1 discover ";
        private const int NonceSize = 24;
        private readonly Socket socket;
        private readonly LanAddress address;
        private readonly string endpoint;
        private volatile bool stopped;
        public volatile bool Failed;

        public Discovery(LanAddress local, string endpoint)
        {
            address = local;
            this.endpoint = endpoint;
            socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            try
            {
                // Windows receives directed broadcasts on a wildcard socket.
                // Filter every request by source subnet and the incoming adapter.
                socket.ExclusiveAddressUse = true;
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.PacketInformation, true);
                socket.Bind(new IPEndPoint(IPAddress.Any, Port));
                new Thread(Receive) { IsBackground = true, Name = "LanGlass discovery" }.Start();
            }
            catch { socket.Dispose(); throw; }
        }

        internal static string Reply(string query, string endpoint)
        {
            if (query.Length != Prefix.Length + NonceSize || !query.StartsWith(Prefix, StringComparison.Ordinal))
                return null;
            for (int i = Prefix.Length; i < query.Length; i++)
                if (!Uri.IsHexDigit(query[i])) return null;
            return "LanGlass/1 here " + query.Substring(Prefix.Length) + " " + endpoint;
        }

        private void Receive()
        {
            var data = new byte[128];
            var budget = Stopwatch.StartNew();
            int replies = 0;
            try
            {
                while (!stopped)
                {
                    EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                    SocketFlags flags = SocketFlags.None;
                    IPPacketInformation packet;
                    int length;
                    try { length = socket.ReceiveMessageFrom(data, 0, data.Length, ref flags, ref from, out packet); }
                    catch (SocketException ex)
                    {
                        if (ex.SocketErrorCode == SocketError.MessageSize || ex.SocketErrorCode == SocketError.ConnectionReset)
                            continue;
                        throw;
                    }
                    var peer = (IPEndPoint)from;
                    if (peer.Port < 1024 || stopped || length != Prefix.Length + NonceSize) continue;
                    // Android virtual networks can deliver the host alias over loopback.
                    bool loop = IPAddress.IsLoopback(peer.Address) && IPAddress.IsLoopback(packet.Address);
                    if (!loop && (!address.Allows(peer.Address) ||
                        (address.Index != 0 && packet.Interface != address.Index))) continue;
                    if (budget.ElapsedMilliseconds >= 1000) { budget.Restart(); replies = 0; }
                    if (replies >= 20) continue;
                    string answer = Reply(Encoding.ASCII.GetString(data, 0, length), endpoint);
                    if (answer == null) continue;
                    replies++;
                    try { socket.SendTo(Encoding.ASCII.GetBytes(answer), from); }
                    catch (SocketException) { /* A phone can leave the network between request and reply. */ }
                }
            }
            catch (ObjectDisposedException) { }
            catch (SocketException) { Failed = !stopped; }
        }

        public void Dispose()
        {
            stopped = true;
            socket.Close();
        }
    }
}
