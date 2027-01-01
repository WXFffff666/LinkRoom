using System.Net;
using System.Runtime.InteropServices;

namespace LinkRoom.Core;

/// <summary>Read-only snapshot of local socket owner tables. No probes or firewall changes.</summary>
internal static class OwnedGamePorts
{
    internal readonly record struct Binding(int Pid, int Port, bool Tcp, bool Loopback);

    [DllImport("iphlpapi.dll", SetLastError = false)]
    private static extern uint GetExtendedTcpTable(IntPtr buffer, ref uint size, bool sorted, int family, int tableClass, uint reserved);
    [DllImport("iphlpapi.dll", SetLastError = false)]
    private static extern uint GetExtendedUdpTable(IntPtr buffer, ref uint size, bool sorted, int family, int tableClass, uint reserved);

    internal static List<Binding> Read()
    {
        List<Binding> result = [];
        if (!OperatingSystem.IsWindows()) return result;
        foreach (int family in new[]{2, 23}) // AF_INET, AF_INET6
        foreach (bool tcp in new[]{true, false})
        {
            uint Query(IntPtr buf, ref uint size) => tcp
                ? GetExtendedTcpTable(buf, ref size, false, family, 3, 0) // OWNER_PID_LISTENER
                : GetExtendedUdpTable(buf, ref size, false, family, 1, 0); // OWNER_PID
            uint size = 0;
            if (Query(IntPtr.Zero, ref size) != 122) continue;
            for (var retry = 0; retry < 3 && size is >= 4 and <= 16_777_216; retry++)
            {
                var allocated = size;
                var ptr = Marshal.AllocHGlobal((int)size);
                try
                {
                    var rc = Query(ptr, ref size);
                    if (rc == 122) continue;
                    if (rc != 0) break; // denied/unsupported: do not guess ownership
                    var v6 = family == 23;
                    var stride = v6 ? (tcp ? 56 : 28) : (tcp ? 24 : 12);
                    var count = Marshal.ReadInt32(ptr);
                    if (count < 0 || count > (allocated - 4) / stride) break;
                    for (var i = 0; i < count; i++)
                    {
                        var row = IntPtr.Add(ptr, 4 + i * stride);
                        var portOffset = v6 ? 20 : tcp ? 8 : 4;
                        var port = Marshal.ReadByte(row, portOffset) * 256 + Marshal.ReadByte(row, portOffset + 1);
                        var addr = new byte[v6 ? 16 : 4];
                        Marshal.Copy(IntPtr.Add(row, !v6 && tcp ? 4 : 0), addr, 0, addr.Length);
                        var ip = new IPAddress(addr);
                        result.Add(new(Marshal.ReadInt32(row, stride - 4), port, tcp,
                            IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip)));
                    }
                    break;
                }
                finally { Marshal.FreeHGlobal(ptr); }
            }
        }
        return result;
    }

    internal static List<GameProcessInfo> Match(IEnumerable<(GameProcessInfo Game, int Pid)> games, IEnumerable<Binding> bindings)
    {
        var byPid = bindings.Where(b => !b.Loopback && b.Port is > 0 and <= 65535).ToLookup(b => b.Pid);
        List<GameProcessInfo> result = [];
        foreach (var (game, pid) in games)
        {
            var ports = byPid[pid].DistinctBy(b => (b.Tcp, b.Port))
                .OrderByDescending(b => b.Port == game.Port).ThenByDescending(b => b.Tcp).ThenBy(b => b.Port).ToList();
            if (ports.Count == 0) result.Add(game with { Pid = pid });
            else result.AddRange(ports.Select(b => game with { Port = b.Port, Pid = pid, Protocol = b.Tcp ? "TCP" : "UDP" }));
        }
        return result;
    }
}
