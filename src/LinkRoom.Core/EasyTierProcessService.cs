using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace LinkRoom.Core;

/// <summary>
/// Manages the EasyTier core subprocess (easytier-core.exe).
/// Spawns, monitors, and terminates the process.
/// The room secret is NEVER passed on the command line — it lives in the config file.
/// </summary>
public sealed class EasyTierProcessService : IProcessHealth, IDisposable
{
    private Process? _process;
    private readonly string _easytierCorePath;
    private readonly string _logDir;
    private readonly ILogger<EasyTierProcessService> _logger;
    private bool _disposed;

    readonly object _logLock = new();

    /// <summary>
    /// Whether the EasyTier core process is currently running.
    /// </summary>
    public bool IsRunning => _process is { HasExited: false };

    /// <summary>
    /// The process ID of the running EasyTier core, or null if not running.
    /// </summary>
    public int? ProcessId => _process?.Id;

    /// <summary>
    /// Raised when the process exits unexpectedly.
    /// </summary>
    public event EventHandler<int>? UnexpectedExit;

    public EasyTierProcessService(string easytierCorePath, string logDir, ILogger<EasyTierProcessService> logger)
    {
        _easytierCorePath = easytierCorePath;
        _logDir = logDir;
        _logger = logger;
    }

    /// <summary>
    /// Starts easytier-core.exe with the given config file.
    /// The config file contains the network secret — it is NEVER passed as a CLI argument.
    /// </summary>
    public async Task StartAsync(string configFilePath, string rpcPortal, string devName, IEnumerable<string>? extraArgs = null, CancellationToken ct = default)
    {
        if (IsRunning)
            throw new InvalidOperationException("EasyTier core is already running.");

        if (!File.Exists(_easytierCorePath))
            throw new FileNotFoundException($"EasyTier core not found: {_easytierCorePath}");

        if (!File.Exists(configFilePath))
            throw new FileNotFoundException($"Config file not found: {configFilePath}");

        Directory.CreateDirectory(_logDir);
        var logFile = Path.Combine(_logDir, $"easytier-{DateTime.Now:yyyyMMdd-HHmmss}.log");

        var args = $"--config-file \"{configFilePath}\" --rpc-portal {rpcPortal} --dev-name \"{devName}\"";
        if (extraArgs != null)
            foreach (var a in extraArgs) args += $" {a}";

        _logger.LogInformation("Starting EasyTier core: {Path} --config-file {Config} --rpc-portal {Portal} --dev-name {Dev}",
            _easytierCorePath, configFilePath, rpcPortal, devName);

        var psi = new ProcessStartInfo
        {
            FileName = _easytierCorePath,
            Arguments = args,
            WorkingDirectory = Path.GetDirectoryName(_easytierCorePath) ?? "",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };

        _process = new Process { StartInfo = NpcapRuntime.Prepare(psi), EnableRaisingEvents = true };

        _process.OutputDataReceived += (_, e) => LogSanitized(e.Data, logFile, "OUT");
        _process.ErrorDataReceived += (_, e) => LogSanitized(e.Data, logFile, "ERR");

        var owned = _process;
        _process.Exited += (_, _) =>
        {
            if (!ReferenceEquals(Volatile.Read(ref _process), owned)) return; // deliberate stop or replacement
            int exitCode;
            try { exitCode = owned.ExitCode; } catch (InvalidOperationException) { return; }
            _logger.LogWarning("EasyTier core exited with code {ExitCode}", exitCode);
            UnexpectedExit?.Invoke(this, exitCode);
        };

        _process.Start();
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();

        _logger.LogInformation("EasyTier core started: PID {Pid}", _process.Id);

        // The caller removes the secret-bearing config when this returns. Wait until the
        // actual child has read it and owns its RPC listener; Process.Start alone races it.
        try
        {
            if (!System.Net.IPEndPoint.TryParse(rpcPortal, out var ep) || !System.Net.IPAddress.IsLoopback(ep.Address))
                throw new ArgumentException("管理端口必须绑定回环地址。");
            var until = Stopwatch.StartNew();
            while (until.Elapsed < TimeSpan.FromSeconds(12))
            {
                ct.ThrowIfCancellationRequested();
                if (owned.HasExited) throw new InvalidOperationException($"联机引擎启动失败（退出码 {owned.ExitCode}），请检查监听端口或节点配置。");
                if (OwnedGamePorts.Read().Any(b => b.Pid == owned.Id && b.Tcp && b.Port == ep.Port && b.Loopback)) return;
                await Task.Delay(125, ct);
            }
            throw new TimeoutException("联机引擎未能绑定本机管理端口，请检查端口是否已被占用。");
        }
        catch { await StopAsync(CancellationToken.None); throw; }
    }

    /// <summary>
    /// Stops the EasyTier core process gracefully, falling back to kill.
    /// </summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        var owned = Interlocked.Exchange(ref _process, null);
        if (owned == null) return;
        using (owned)
        {
            try
            {
                if (owned.HasExited) return;
                _logger.LogInformation("Stopping EasyTier core (PID {Pid})...", owned.Id);
                owned.CloseMainWindow();
                using var grace = CancellationTokenSource.CreateLinkedTokenSource(ct);
                grace.CancelAfter(TimeSpan.FromSeconds(3));
                try { await owned.WaitForExitAsync(grace.Token); }
                catch (OperationCanceledException)
                {
                    if (!owned.HasExited) owned.Kill(entireProcessTree: true);
                    await owned.WaitForExitAsync(CancellationToken.None);
                }
            }
            catch (InvalidOperationException) { /* child exited during shutdown */ }
            catch (Exception ex) { _logger.LogError(ex, "Error stopping EasyTier core"); }
        }
    }

    private void LogSanitized(string? data, string logFile, string stream)
    {
        if (data == null) return;

        var sanitized = SettingsService.SanitizeLog(data);
        lock (_logLock)
        {
            try { File.AppendAllText(logFile, $"[{DateTime.Now:HH:mm:ss}] [{stream}] {sanitized}{Environment.NewLine}"); }
            catch (IOException) { /* logging is best effort */ }
            catch (UnauthorizedAccessException) { }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        var owned = Interlocked.Exchange(ref _process, null);
        if (owned != null)
        {
            using (owned)
                try { if (!owned.HasExited) owned.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { /* already exited */ }
        }
    }
}
