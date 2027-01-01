using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using LinkRoom.Core;

namespace LinkRoom;

public static class RuntimeAssetExtractor
{
    static readonly string[] Assets =
    [
        "easytier-core.exe", "easytier-cli.exe", "easytier-web.exe", "easytier-web-embed.exe",
        "wintun.dll", "WinDivert64.sys"
    ];

    // Generated from the archive pinned in tools/fetch-easytier.ps1, not from the writable cache.
    static readonly Dictionary<string,string> Hashes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["easytier-cli.exe"] = "2FE5D84768FA6E9942715310306F6759FC108A8F7715A446AC9E75EB6D3AC611",
        ["easytier-core.exe"] = "E0B4C1FDB1041E179235451AD6433D691E4B2978E87E8C762DB48CB7BAA747A9",
        ["easytier-web-embed.exe"] = "22D7A3066A390FA88BF61FFBA9274B2359E11D9534F6B6E12E6FE77031834319",
        ["easytier-web.exe"] = "FD85A26ED55F678DEBFDB2A4AE2D4ACABFA0E7A361991E69D2D719D197FEA5C1",
        ["WinDivert64.sys"] = "8DA085332782708D8767BCACE5327A6EC7283C17CFB85E40B03CD2323A90DDC2",
        ["wintun.dll"] = "E5DA8447DC2C320EDC0FC52FA01885C103DE8C118481F683643CACC3220DAFCE"
    };

    const string EtagFile = ".etag";
    const string EtagHeader = "LinkRoom.Runtime.Etag v1";

    static string? _runtimeDir;

    public static string RuntimeDir => _runtimeDir ?? throw new InvalidOperationException("Runtime not extracted.");

    public static string EnsureExtracted(string version = AppPaths.EasyTierVersion)
    {
        _runtimeDir = AppPaths.RuntimeDir;

        var asm = Assembly.GetExecutingAssembly();
        var expected = ReadExpectedSizes(asm);
        var licenseDir = Path.Combine(AppPaths.DataRoot, "licenses");
        Directory.CreateDirectory(licenseDir);
        foreach (var id in asm.GetManifestResourceNames().Where(n => n.StartsWith("license.", StringComparison.Ordinal)))
        {
            using var resource = asm.GetManifestResourceStream(id)!;
            using var output = File.Create(Path.Combine(licenseDir, id["license.".Length..]));
            resource.CopyTo(output);
        }

        // Cache hit only when every asset exists, is non-empty AND the on-disk .etag
        // matches the embedded manifest. .etag is written last (after all files), so a
        // crash during extraction leaves no .etag → next start re-extracts everything.
        if (Directory.Exists(_runtimeDir) && AllPresent() && EtagMatches(expected))
            return _runtimeDir;

        Directory.CreateDirectory(_runtimeDir);
        RestrictAcl(_runtimeDir);

        var written = new List<(string Name, long Size)>();
        foreach (var (name, _) in expected)
        {
            using var stream = asm.GetManifestResourceStream($"easytier.{name}");
            if (stream == null) throw new InvalidDataException($"缺失内嵌组件：{name}");
            written.Add((name, ExtractAtomically(stream, Path.Combine(_runtimeDir, name))));
        }
        if (!AllPresent()) throw new InvalidDataException("内嵌联机组件校验失败，已停止启动。");
        WriteEtag(written);

        return _runtimeDir;
    }

    /// <summary>Embedded manifest: asset name → expected byte count (resource stream Length, -1 when unavailable).</summary>
    static List<(string Name, long Size)> ReadExpectedSizes(Assembly asm)
    {
        var list = new List<(string, long)>();
        foreach (var name in Assets)
        {
            using var stream = asm.GetManifestResourceStream($"easytier.{name}");
            if (stream == null) throw new InvalidDataException($"缺失内嵌组件：{name}");
            list.Add((name, stream.CanSeek ? stream.Length : -1));
        }
        return list;
    }

    /// <summary>
    /// Atomic write: copy to dest.tmp, verify it is non-empty, then move over dest.
    /// A crash never leaves a half-written dest — only a .tmp that the next run overwrites.
    /// </summary>
    static long ExtractAtomically(Stream src, string dest)
    {
        var tmp = dest + ".tmp";
        try
        {
            long size;
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                src.CopyTo(fs);
                size = fs.Length;
            }
            if (size == 0)
            {
                File.Delete(tmp);
                return 0;
            }
            File.Move(tmp, dest, overwrite: true);
            return size;
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    static bool EtagMatches(List<(string Name, long Size)> expected)
    {
        var path = Path.Combine(_runtimeDir!, EtagFile);
        if (!File.Exists(path)) return false;
        string[] lines;
        try { lines = File.ReadAllLines(path); }
        catch { return false; }
        if (lines.Length != expected.Count + 1 || !string.Equals(lines[0], EtagHeader, StringComparison.Ordinal))
            return false;
        for (var i = 0; i < expected.Count; i++)
        {
            var parts = lines[i + 1].Split('\t');
            if (parts.Length != 2) return false;
            if (!string.Equals(parts[0], expected[i].Name, StringComparison.Ordinal)) return false;
            if (!long.TryParse(parts[1], out var size)) return false;
            // Expected size -1 (Length unavailable) → accept any non-negative stored size.
            if (expected[i].Size >= 0 && size != expected[i].Size) return false;
        }
        return true;
    }

    static void WriteEtag(List<(string Name, long Size)> written)
    {
        var sb = new StringBuilder();
        sb.AppendLine(EtagHeader);
        foreach (var (name, size) in written)
            sb.Append(name).Append('\t').Append(size).AppendLine();

        var path = Path.Combine(_runtimeDir!, EtagFile);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }

    static bool AllPresent()
    {
        foreach (var name in Assets)
        {
            var path = Path.Combine(_runtimeDir!, name);
            if (!File.Exists(path) || new FileInfo(path).Length == 0) return false;
            using var stream = File.OpenRead(path);
            if (!Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).Equals(Hashes[name], StringComparison.Ordinal)) return false;
        }
        return true;
    }

    static void RestrictAcl(string dir)
    {
        try
        {
            var di = new DirectoryInfo(dir);
            var sec = di.GetAccessControl();
            var user = WindowsIdentity.GetCurrent().Name;
            sec.SetOwner(WindowsIdentity.GetCurrent().User!);
            sec.SetAccessRule(new FileSystemAccessRule(user,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            di.SetAccessControl(sec);
        }
        catch { }
    }
}
