using System.Diagnostics;
using System.Security.Cryptography;

namespace LinkRoom.Core;

/// <summary>The upstream Windows binaries import Packet.dll. It is not licensed for bundling in this project.</summary>
public static class NpcapRuntime
{
    private const string HistoricalHash = "C7C03A87EAC7243CCBE331554624B18803010B740E311FC8CFDDB573096EACAC";
    public const string Help = "此电脑缺少 Npcap 运行库。请从 https://npcap.com/#download 自行安装官方 Windows x64 版本后再连接；LinkRoom 不会安装驱动。";

    public static string? Locate(string runtime)
    {
        // The OS searches the child executable's directory first. Do not silently accept
        // an unexpected DLL there even when a system installation is available.
        var local = Path.Combine(runtime, "Packet.dll");
        if (File.Exists(local)) return VerifiedLegacy(local) ? Path.GetFullPath(runtime) : null;
        var sys = Environment.SystemDirectory;
        foreach (var dir in new[] { Path.Combine(sys, "Npcap"), sys })
        {
            var file = Path.Combine(dir, "Packet.dll");
            if (File.Exists(file) && string.Equals(FileVersionInfo.GetVersionInfo(file).ProductName,"Npcap",StringComparison.OrdinalIgnoreCase))
                return dir;
        }
        // Upgrade in place: use a pre-existing, exact known component of the user's
        // old installation. No copy, remote download, installer or registry write.
        var legacy = Path.GetFullPath(Path.Combine(runtime, "..", "2.6.4"));
        return VerifiedLegacy(Path.Combine(legacy, "Packet.dll")) ? legacy : null;
    }

    static bool VerifiedLegacy(string path)
    {
        if (!File.Exists(path)) return false;
        using var f = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f)) == HistoricalHash;
    }

    public static ProcessStartInfo Prepare(ProcessStartInfo info)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(info.FileName))!;
        var provider = Locate(dir) ?? throw new FileNotFoundException(Help);
        info.UseShellExecute = false;
        info.WorkingDirectory = dir;
        // Only the subprocess's search path changes, never the user's PATH.
        info.Environment["PATH"] = string.Join(Path.PathSeparator,new[] { provider, Environment.SystemDirectory, Environment.GetFolderPath(Environment.SpecialFolder.Windows) }.Distinct(StringComparer.OrdinalIgnoreCase));
        return info;
    }
}
