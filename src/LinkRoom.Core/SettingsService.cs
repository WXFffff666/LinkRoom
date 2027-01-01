using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace LinkRoom.Core;

/// <summary>
/// Persists and restores application settings. Password is NEVER persisted.
/// </summary>
public sealed class SettingsService
{
    readonly string _settingsPath;
    static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    static readonly Regex IpMaskRegex = new(
        @"\b(\d{1,3}\.\d{1,3}\.\d{1,3})\.\d{1,3}\b",
        RegexOptions.Compiled);

    static readonly Regex SecretRegex = new(
        @"(pass(?:word)?[=:\s""]+)(\S+)|(group_secret[=:\s""]+)(\S+)|(local_private_key[=:\s""]+)(\S+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public SettingsService() : this(null) { }

    /// <summary>Optional custom settings path (used by tests to isolate from AppPaths).</summary>
    public SettingsService(string? settingsPath)
    {
        if (settingsPath == null)
        {
            AppPaths.EnsureDataDirectories();
            _settingsPath = AppPaths.SettingsPath;
        }
        else
        {
            _settingsPath = settingsPath;
        }
    }

    public string SettingsPath => _settingsPath;

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                return JsonSerializer.Deserialize<AppSettings>(json, JsonOpts) ?? new AppSettings();
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Swallow intentionally: corrupt, unreadable, or access-denied file should fall back to defaults
            // (AV/ACL/quota 边缘情况不应让启动崩溃)
        }
        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        var dir = Path.GetDirectoryName(_settingsPath)!;
        Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(settings, JsonOpts);
        // 每次保存用唯一 tmp，避免并发 Save 交错写同一 tmp 文件导致损坏
        var tmp = $"{_settingsPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, _settingsPath, true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    public void AddRoomHistory(string roomId)
    {
        var s = Load();
        s.RoomHistory ??= [];
        s.RoomHistory.RemoveAll(r => r.Equals(roomId, StringComparison.OrdinalIgnoreCase));
        s.RoomHistory.Insert(0, roomId);
        if (s.RoomHistory.Count > 5) s.RoomHistory = s.RoomHistory.Take(5).ToList();
        Save(s);
    }

    public static string SanitizeLog(string line)
    {
        // Do not try to parse untrusted/escaped engine config dumps. A secret may
        // contain whitespace, and a link may contain both a password and a lock token.
        if (new[] { "network_secret", "network-secret", "local_private_key", "group_secret", "linkroom://", "RoomLockSecrets" }
            .Any(t => line.Contains(t, StringComparison.OrdinalIgnoreCase)))
            return "[REDACTED]";
        line = SecretRegex.Replace(line, m =>
        {
            if (m.Groups[1].Success) return m.Groups[1].Value + "[REDACTED]";
            if (m.Groups[3].Success) return m.Groups[3].Value + "[REDACTED]";
            if (m.Groups[5].Success) return m.Groups[5].Value + "[REDACTED]";
            return m.Value;
        });
        return IpMaskRegex.Replace(line, "$1.xxx");
    }
}

public sealed record AppSettings
{
    public string? LastRoomId { get; set; }
    public List<string>? RoomHistory { get; set; }
    public bool IsSharedNodeEnabled { get; set; }
    public string? BootstrapIp { get; set; }
    public string? SharedNodeUrls { get; set; } = AppPaths.DefaultSharedNode;
    public string LogLevel { get; set; } = "Info";
    public bool IsUpnpDisabled { get; set; } = true;
    public bool AutoCheckUpdate { get; set; } = true;
    public string? SkippedUpdateVersion { get; set; }
    public bool FirstRunCompleted { get; set; }
    public bool Ipv6Only { get; set; }
    public bool EnableSocks5 { get; set; }
    public int Socks5Port { get; set; } = 1080;
    public bool RoomLocked { get; set; }
    public string? CustomStunServers { get; set; }
    public int MaxReconnectAttempts { get; set; } = 5;
    /// <summary>
    /// EasyTier secure mode: E2EE per-peer encryption + Noise handshake. All
    /// nodes in a network must enable it consistently (same LinkRoom/EasyTier
    /// version), otherwise secure nodes reject non-secure peers. The X25519
    /// keypair itself is persisted separately (LinkRoomData/config/securemode.key)
    /// and never stored in settings.
    /// </summary>
    public bool EnableSecureMode { get; set; } = true;
    /// <summary>
    /// Optional base64 X25519 public key of the shared relay node to pin
    /// (<c>peer_public_key</c>). Empty = encrypted but not identity-verified
    /// (the official public.easytier.top node publishes no fixed key).
    /// </summary>
    public string? SharedNodePublicKey { get; set; }
    public string? StaticVirtualIp { get; set; }
    public int ListenerPort { get; set; } = 11010;
    public int Mtu { get; set; } = 1380;
    public bool PreferIPv6 { get; set; } = true;
    public bool PortableMode { get; set; } = true;
    public bool DarkMode { get; set; }
    /// <summary>LAN mode: TUN + UDP broadcast relay for game discovery.</summary>
    public bool UseLanMode { get; set; }
    public bool AutoStart { get; set; }
    public bool IsHostMode { get; set; } = true;
    public int? GamePortHint { get; set; }
    /// <summary>
    /// UI language: null/"system" = follow OS UI culture (en* → English,
    /// otherwise Chinese), "zh" = Chinese, "en" = English. Applied on startup.
    /// </summary>
    public string? Language { get; set; }
    /// <summary>
    /// Per-room EasyTier ACL group_secret for server-side room lock
    /// (key = RoomId). Set by the host when the lock is enabled; rotated on
    /// every new room creation. Never logged in plaintext.
    /// </summary>
    public Dictionary<string, string>? RoomLockSecrets { get; set; }
}

public record AdvancedOptions
{
    public bool IsSharedNodeEnabled { get; init; }
    public string? BootstrapIp { get; init; }
    public string? SharedNodeUrls { get; init; }
    public string? LogLevel { get; init; } = "Info";
    public bool IsUpnpDisabled { get; init; } = true;
    public string? CustomStunServers { get; init; }
    public int MaxReconnectAttempts { get; init; } = 5;
    public string? StaticVirtualIp { get; init; }
    public int ListenerPort { get; init; } = 11010;
    public int Mtu { get; init; } = 1380;
    public bool PreferIPv6 { get; init; }
    public bool PortableMode { get; init; } = true;
    public bool UseLanMode { get; init; }
    public bool IsHostMode { get; init; } = true;
    public int? GamePortHint { get; init; }
    public bool Ipv6Only { get; init; }
    public bool EnableSocks5 { get; init; }
    public int Socks5Port { get; init; } = 1080;
    public bool RoomLocked { get; init; }
    public bool EnableSecureMode { get; init; } = true;
    public string? SharedNodePublicKey { get; init; }
}

public record RoomOptions
{
    public string RoomId { get; init; } = "";
    public string Password { get; init; } = "";
    /// <summary>
    /// EasyTier ACL group_secret for server-side room lock. Null when the room
    /// is not locked. When set, the [acl.acl_v1] section is written into the
    /// generated TOML. MUST be identical on every node in the network — see
    /// <c>src/LinkRoom.Core/SPIKE-ACL.md</c> and README "房间锁定" section.
    /// </summary>
    public string? AclSecret { get; init; }
    public IReadOnlyList<GameEntrance> GameEntrances { get; init; } = [];
}
