using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace RigolPower
{
    /// <summary>Looks for Rigol scopes on the computer's own /24 networks. Runs only when the user asks.</summary>
    public static class ScopeFinder
    {
        public static async Task<string[]> FindAsync(CancellationToken cancel)
        {
            string[] open = (await Task.WhenAll(LocalHosts().Select(host => ProbeAsync(host, cancel)))).Where(h => h != null).ToArray();
            cancel.ThrowIfCancellationRequested();
            string[] scopes = await Task.WhenAll(open.Select(host => Task.Run(() => IsScope(host) ? host : null)));
            cancel.ThrowIfCancellationRequested();
            return scopes.Where(h => h != null).ToArray();
        }

        private static IEnumerable<string> LocalHosts()
        {
            HashSet<string> hosts = new HashSet<string>();
            foreach (NetworkInterface card in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (card.OperationalStatus != OperationalStatus.Up || card.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (UnicastIPAddressInformation info in card.GetIPProperties().UnicastAddresses)
                {
                    if (info.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    byte[] own = info.Address.GetAddressBytes(); if (own[0] == 169 && own[1] == 254) continue;
                    for (int last = 1; last < 255; last++) if (last != own[3]) hosts.Add(own[0] + "." + own[1] + "." + own[2] + "." + last);
                }
            }
            return hosts;
        }

        private static async Task<string> ProbeAsync(string host, CancellationToken cancel)
        {
            using (Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                Task connecting = Task.Factory.FromAsync(socket.BeginConnect(IPAddress.Parse(host), TcpTransport.DefaultPort, null, null), r => { try { socket.EndConnect(r); } catch (SocketException) { } catch (ObjectDisposedException) { } });
                await Task.WhenAny(connecting, Task.Delay(1000, cancel));
                return socket.Connected ? host : null;
            }
        }

        private static bool IsScope(string host)
        {
            try { using (new ScopeClient(VxiTransport.Open(host, 1000, 1500))) return true; }
            catch (ScopeBusyException) { return true; } // it is there, but another program uses it
            catch (Exception) { return false; } // Some other device answers on this port.
        }
    }
}
