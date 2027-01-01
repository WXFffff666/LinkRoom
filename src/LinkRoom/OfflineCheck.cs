using System.Diagnostics;
using System.IO;
using System.Text.Json;
using LinkRoom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace LinkRoom;

/// <summary>Non-interactive verification of the shipped package: no peers, network or administrator privileges.</summary>
internal static class OfflineCheck
{
    internal static async Task<int> RunAsync()
    {
        AppPaths.EnsureDataDirectories();
        var result = Path.Combine(AppPaths.DiagnosticsDir, "offline-check.json");
        try
        {
            var dir = RuntimeAssetExtractor.EnsureExtracted();
            if (NpcapRuntime.Locate(dir) == null)
            {
                await File.WriteAllTextAsync(result,JsonSerializer.Serialize(new { version=App.Version, packagedAssets="verified", missing="Npcap", next="https://npcap.com/#download" }));
                return 2;
            }
            var builder = new EasyTierConfigBuilder(NullLogger<EasyTierConfigBuilder>.Instance);
            var cfg = await builder.BuildAsync(new RoomOptions { RoomId = "OfflineFixture" }, null,
                new AdvancedOptions { EnableSecureMode = false, IsUpnpDisabled = true });
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(dir, "easytier-core.exe"))
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                psi.ArgumentList.Add("--config-file"); psi.ArgumentList.Add(cfg.ConfigFilePath);
                psi.ArgumentList.Add("--check-config");
                using var proc = Process.Start(NpcapRuntime.Prepare(psi)) ?? throw new IOException("Engine did not start");
                var drain = Task.WhenAll(proc.StandardOutput.ReadToEndAsync(), proc.StandardError.ReadToEndAsync());
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try { await proc.WaitForExitAsync(timeout.Token); } catch { if (!proc.HasExited) proc.Kill(true); throw; }
                await drain;
                if (proc.ExitCode != 0) throw new InvalidDataException("Engine rejected the offline configuration");
            }
            finally { cfg.Cleanup(); }
            await File.WriteAllTextAsync(result, JsonSerializer.Serialize(new { version = App.Version, runtime = AppPaths.EasyTierVersion, packagedAssets = "verified", configuration = "accepted", externalNetworkTest = false }));
            return 0;
        }
        catch (Exception ex)
        {
            await File.WriteAllTextAsync(result, JsonSerializer.Serialize(new { version = App.Version, error = ex.GetType().Name }));
            return 1;
        }
    }
}
