using LinkRoom.Network;
using Microsoft.Extensions.Logging;

namespace LinkRoom.Core;

public sealed class PathSelectionStrategy
{
    readonly ILogger<PathSelectionStrategy> _logger;

    public PathSelectionStrategy(ILogger<PathSelectionStrategy> logger) => _logger = logger;

    public PathRecommendation Evaluate(NetworkSnapshot? snapshot, AdvancedOptions advanced)
    {
        var rec = new PathRecommendation();

        if (snapshot == null || !snapshot.StunReachable)
        {
            _logger.LogWarning("No network snapshot — default path");
            rec.Strategy = "default";
            rec.Warnings.Add("网络检测不可用，连接可能不稳定。");
        }
        else
        {
            switch (snapshot.NatType)
            {
                case NatType.OpenInternet:
                case NatType.FullCone:
                case NatType.RestrictedCone:
                case NatType.PortRestrictedCone:
                    rec.Strategy = "udp-hole-punch";
                    // A local NAT observation never rules out TCP or IPv6 to a particular peer.
                    break;
                case NatType.Symmetric:
                case NatType.SymmetricUdpFirewall:
                    rec.Strategy = advanced.IsSharedNodeEnabled ? "direct-or-relay" : "direct";
                    if (!advanced.IsUpnpDisabled)
                        rec.Warnings.Add("已启用 UPnP，将在路由器上映射端口。");
                    else
                        rec.Warnings.Add("对称型 NAT：保留 TCP/UDP 直连候选；如双方都受限，请配置可信共享节点，不必开启 UPnP。");
                    break;
                default:
                    rec.Strategy = "auto";
                    break;
            }

            // IPv6 TOML keys are written once by EasyTierConfigBuilder (from advanced + runtime
            // snapshot) — only keep the strategy suffix here to avoid duplicate TOML keys.
            if (snapshot is { HasIPv6: true, HasIPv4: false } || advanced.Ipv6Only)
                rec.Strategy += "+ipv6";

            if (advanced.Ipv6Only)
                rec.Strategy += "+ipv6-only";
        }

        if (advanced.IsSharedNodeEnabled)
        {
            if (snapshot is { HasAnyConnectivity: false } or { NatType: NatType.Blocked })
            {
                rec.Strategy = "relay-via-shared-node";
                rec.Warnings.Add("未检测到可用直连；将尝试已配置的共享节点，实际路径以对端连接为准。");
            }
        }

        // LAN mode: virtual NIC + UDP broadcast relay for MC etc.
        if (advanced.UseLanMode)
        {
            rec.TomlFlags.Add("# LAN mode: virtual NIC for game discovery");
            rec.TomlFlags.Add("enable_udp_broadcast_relay = true");
            rec.Flags.Add("--enable-kcp-proxy=false");
        }
        else
        {
            rec.TomlFlags.Add("# Lightweight mode: no virtual NIC");
            rec.Flags.Add("--no-tun");
        }

        rec.Flags.Add("--lazy-p2p");

        if (advanced.IsHostMode)
            rec.Flags.Add("--need-p2p");

        _logger.LogInformation("Path: {Strategy} lan={Lan} host={Host}",
            rec.Strategy, advanced.UseLanMode, advanced.IsHostMode);

        return rec;
    }
}

public sealed record PathRecommendation
{
    public string Strategy { get; set; } = "auto";
    public List<string> Flags { get; init; } = [];
    public List<string> TomlFlags { get; init; } = [];
    public List<string> Warnings { get; init; } = [];
}
