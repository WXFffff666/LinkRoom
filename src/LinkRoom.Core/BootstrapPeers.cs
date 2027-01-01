using System.Net;

namespace LinkRoom.Core;

/// <summary>A DNS-independent candidate is only another address for the user's existing, pinned node.</summary>
internal static class BootstrapPeers
{
    internal static IReadOnlyList<string> Candidates(AdvancedOptions adv)
    {
        if (!adv.IsSharedNodeEnabled) return [];
        var urls = (adv.SharedNodeUrls ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (urls.Count > 16) throw new ArgumentException("最多可配置 16 个共享节点地址。");
        if (string.IsNullOrWhiteSpace(adv.BootstrapIp)) return urls;
        if (urls.Count != 1 || !adv.EnableSecureMode || string.IsNullOrWhiteSpace(adv.SharedNodePublicKey))
            throw new ArgumentException("备用 IP 只适用于单个已锁定公钥的安全节点。请先填写节点管理员提供的公钥。");
        byte[] key;
        try { key = Convert.FromBase64String(adv.SharedNodePublicKey.Trim()); }
        catch (FormatException) { throw new ArgumentException("节点公钥必须是有效的 32 字节 Base64 公钥。"); }
        if (key.Length != 32 || key.All(x => x == 0)) throw new ArgumentException("节点公钥无效。");
        if (!Uri.TryCreate(urls[0], UriKind.Absolute, out var uri) || uri.Scheme is not ("tcp" or "udp") ||
            uri.UserInfo != "" || uri.Port is < 1 or > 65535 || uri.Query != "" || uri.Fragment != "" || uri.AbsolutePath is not ("" or "/"))
            throw new ArgumentException("备用 IP 需要 tcp://主机:端口 或 udp://主机:端口。");
        var input = adv.BootstrapIp.Trim().Trim('[', ']');
        if (!IPAddress.TryParse(input, out var ip) || (!input.Contains(':') && input != ip.ToString()) ||
            ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.IsIPv6Multicast ||
            ip.IsIPv4MappedToIPv6 || ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && (ip.GetAddressBytes()[0] >= 224 || ip.GetAddressBytes()[0] == 0))
            throw new ArgumentException("备用地址必须是管理员提供的单播 IPv4 / IPv6 地址。");
        var host = ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? $"[{ip}]" : ip.ToString();
        var candidate = $"{uri.Scheme}://{host}:{uri.Port}";
        if (!urls.Contains(candidate, StringComparer.OrdinalIgnoreCase)) urls.Add(candidate);
        return urls;
    }
}
