using System.Text;
using Microsoft.Extensions.Logging;
using LinkRoom.Network;

namespace LinkRoom.Core;

public sealed class EasyTierConfigBuilder
{
    readonly ILogger<EasyTierConfigBuilder> _logger;

    public EasyTierConfigBuilder(ILogger<EasyTierConfigBuilder> logger) => _logger = logger;

    public async Task<EasyTierLaunchConfig> BuildAsync(
        RoomOptions room,
        NetworkSnapshot? snapshot,
        AdvancedOptions advanced,
        PathRecommendation? path = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(room.RoomId) || room.RoomId.Length is < 3 or > 64)
            throw new ArgumentException("Room ID must be 3-64 characters.");
        if (room.Password.Length > 128)
            throw new ArgumentException("Password max 128 characters.");

        var toml = BuildToml(room, snapshot, advanced, path);
        AppPaths.EnsureDataDirectories();
        var configPath = Path.Combine(AppPaths.TempDir, $"easytier-{Guid.NewGuid():N}.toml");
        await File.WriteAllTextAsync(configPath, toml, new UTF8Encoding(false), ct);

        var cliFlags = new List<string>();
        if (path != null)
            cliFlags.AddRange(path.Flags);

        _logger.LogDebug("Config written to {Path} ({Bytes} bytes)", configPath, toml.Length);
        return new EasyTierLaunchConfig(configPath, cliFlags);
    }

    static string BuildToml(RoomOptions room, NetworkSnapshot? snapshot, AdvancedOptions advanced, PathRecommendation? path)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# LinkRoom auto-generated EasyTier config");
        if (!string.IsNullOrWhiteSpace(advanced.StaticVirtualIp))
            sb.AppendLine($"ipv4 = \"{EscapeToml(advanced.StaticVirtualIp)}\"");
        else
            sb.AppendLine("dhcp = true");

        var ipv6 = advanced.Ipv6Only || advanced.PreferIPv6 || snapshot is { HasIPv6: true, HasIPv4: false };
        var binds = new List<string>();
        if (!advanced.Ipv6Only) binds.Add("0.0.0.0");
        if (ipv6) binds.Add("[::]");
        var listeners = binds.SelectMany(host => new[] { "tcp", "udp" }.Select(proto => $"\"{proto}://{host}:{advanced.ListenerPort}\""));
        sb.AppendLine($"listeners = [{string.Join(", ", listeners)}]");

        if (advanced.EnableSocks5 && advanced.Socks5Port is >= 1024 and <= 65535)
            sb.AppendLine($"socks5_proxy = \"socks5://127.0.0.1:{advanced.Socks5Port}\"");
        if (room.GameEntrances.Count > 2 || advanced.IsHostMode && room.GameEntrances.Count > 0)
            throw new ArgumentException("仅客人可以添加至多两个临时游戏入口。");
        foreach (var rule in room.GameEntrances)
        {
            sb.AppendLine("[[port_forward]]");
            sb.AppendLine($"bind_addr = \"127.0.0.1:{rule.LocalPort}\"");
            sb.AppendLine($"dst_addr = \"{rule.Target}:{rule.GamePort}\"");
            sb.AppendLine($"proto = \"{rule.Protocol}\"");
        }
        sb.AppendLine("[network_identity]");
        sb.AppendLine($"network_name = \"{EscapeToml(room.RoomId)}\"");
        if (!string.IsNullOrEmpty(room.Password))
            sb.AppendLine($"network_secret = \"{EscapeToml(room.Password)}\"");
        sb.AppendLine();

        sb.AppendLine("[flags]");
        sb.AppendLine("relay_network_whitelist = \"\""); // never advertise this client as a public relay
        sb.AppendLine("relay_all_peer_rpc = false");
        if (advanced.Mtu is >= 576 and <= 1500)
            sb.AppendLine($"mtu = {advanced.Mtu}");

        // Single source of truth for IPv6 TOML keys (PathSelectionStrategy no longer emits them):
        // advanced options plus runtime IPv6-only detection, each written exactly once.
        if (advanced.PreferIPv6 || advanced.Ipv6Only || snapshot is { HasIPv6: true, HasIPv4: false })
            sb.AppendLine("enable_ipv6 = true");

        // EasyTier 2.6.4 has no disable_ipv4 flag. Listener scope is set explicitly above.

        // Path flags consolidated in TOML only (no CLI duplication).
        // Must stay inside [flags] scope: any table header below (e.g. [proxy]) would capture them.
        if (path != null)
        {
            foreach (var flag in path.TomlFlags)
                sb.AppendLine(flag);
        }

        sb.AppendLine($"disable_upnp = {(advanced.IsUpnpDisabled ? "true" : "false")}");

        if (advanced.EnableSecureMode)
        {
            // E2EE per-peer encryption (Noise handshake). easytier-core 2.6.4
            // does NOT auto-generate the keypair when loading a config file —
            // only the CLI --secure-mode path does (see SPIKE-SECUREMODE.md) —
            // so both local_private_key and local_public_key must be written.
            // The keypair is persisted per install (LinkRoomData/config/securemode.key)
            // so the identity stays stable across restarts. All nodes in a
            // network must enable secure mode consistently.
            var (priv, pub) = SecureModeKeys.LoadOrCreate();
            sb.AppendLine();
            sb.AppendLine("[secure_mode]");
            sb.AppendLine("enabled = true");
            sb.AppendLine($"local_private_key = \"{priv}\"");
            sb.AppendLine($"local_public_key = \"{pub}\"");
        }

        if (advanced.IsSharedNodeEnabled)
        {
            sb.AppendLine();
            foreach (var url in BootstrapPeers.Candidates(advanced))
            {
                var trimmed = url.Trim();
                if (!string.IsNullOrEmpty(trimmed))
                {
                    sb.AppendLine("[[peer]]");
                    sb.AppendLine($"uri = \"{EscapeToml(trimmed)}\"");
                    // Optional shared-node identity pin: with secure mode the
                    // Noise handshake verifies the relay's static public key;
                    // mismatch = connection rejected. Empty = encrypted but
                    // not identity-verified (official public node publishes
                    // no fixed key). Pin makes sense only with secure mode on.
                    if (!string.IsNullOrWhiteSpace(advanced.SharedNodePublicKey))
                        sb.AppendLine($"peer_public_key = \"{EscapeToml(advanced.SharedNodePublicKey.Trim())}\"");
                }
            }
        }

        // Server-side room lock via EasyTier ACL (zero-trust group filter).
        // Spiked: easytier-core parses [acl.acl_v1] in TOML identically to YAML
        // and logs "ACL rules built: N inbound" + "ACL rules hot reloaded" on
        // startup — see src/LinkRoom.Core/SPIKE-ACL.md.
        // Group "room-owner" is the only allowed source/dest; default_action=2
        // denies everything else. The group_secret MUST match across all nodes;
        // the host embeds it in the linkroom:// link (LinkCodeService.Encode) so
        // guests pick it up automatically.
        if (advanced.RoomLocked && !string.IsNullOrEmpty(room.AclSecret))
        {
            sb.AppendLine();
            sb.AppendLine("# --- server-side room lock (EasyTier ACL) ---");
            sb.AppendLine("[acl.acl_v1.group]");
            sb.AppendLine("members = [\"room-owner\"]");
            sb.AppendLine();
            sb.AppendLine("[[acl.acl_v1.group.declares]]");
            sb.AppendLine("group_name = \"room-owner\"");
            sb.AppendLine($"group_secret = \"{EscapeToml(room.AclSecret)}\"");
            sb.AppendLine();
            sb.AppendLine("[[acl.acl_v1.group.declares]]");
            sb.AppendLine("group_name = \"guest\"");
            sb.AppendLine($"group_secret = \"{EscapeToml(room.AclSecret)}\"");
            sb.AppendLine();
        }
        if (advanced.RoomLocked && string.IsNullOrEmpty(room.AclSecret))
            throw new ArgumentException("锁定房间缺少邀请凭证，请使用房主提供的完整链接。");
        RoomTrafficPolicy.Append(sb, advanced, advanced.RoomLocked);

        return sb.ToString();
    }

    static string EscapeToml(string value)
    {
        // TOML basic string：转义反斜杠/双引号，并把所有 C0 控制字符（< 0x20）
        // 统一写成 \u00XX —— 链式 Replace 会漏掉 \u0000-\u0008、VT(0x0B)、\u000E-\u001F。
        var sb = new System.Text.StringBuilder(value.Length + 8);
        foreach (var ch in value)
        {
            if (ch == '\\') sb.Append("\\\\");
            else if (ch == '"') sb.Append("\\\"");
            else if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4"));
            else sb.Append(ch);
        }
        return sb.ToString();
    }

    public static string MapLogLevel(string? level) => level?.ToLowerInvariant() switch
    {
        "debug" => "debug",
        "warning" => "warn",
        "error" => "error",
        _ => "info",
    };
}

public record EasyTierLaunchConfig(string ConfigFilePath, IReadOnlyList<string> CliFlags)
{
    public string CliArguments
    {
        get
        {
            var sb = new StringBuilder($"--config-file \"{ConfigFilePath}\"");
            foreach (var f in CliFlags)
                sb.Append(' ').Append(f);
            return sb.ToString();
        }
    }

    public void Cleanup()
    {
        try { File.Delete(ConfigFilePath); } catch { }
    }
}
