using System.Net;
using System.Net.Sockets;

namespace LinkRoom.Core;

public sealed record GameForwardTarget(string Ip, string Name)
{
    public string Display => $"{Name} · {Ip}";

    public static GameForwardTarget? FromPeer(PeerInfo p)
    {
        if (string.Equals(p.Cost, "Local", StringComparison.OrdinalIgnoreCase) ||
            !IPAddress.TryParse(p.IPv4?.Split('/')[0], out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            return null;
        var b = ip.GetAddressBytes();
        if (b[0] is 0 or 127 or >= 224 || (b[0] == 169 && b[1] == 254)) return null;
        return new(ip.ToString(), string.Concat((p.Hostname ?? "Peer").Where(c => !char.IsControl(c)).Take(64)));
    }

    public static bool IsGamePort(int port) => port is >= 1024 and <= 65535 and not (15888 or 15889 or 3389 or 5985 or 5986);
}


/// <summary>Only the live-member selector in the Core assembly can create this transient rule.</summary>
public sealed class GameEntrance
{
    public string Target { get; }
    public int GamePort { get; }
    public int LocalPort { get; }
    public string Protocol { get; }
    internal GameEntrance(string target,int gamePort,int localPort,string protocol) =>
        (Target,GamePort,LocalPort,Protocol) = (target,gamePort,localPort,protocol);
}
