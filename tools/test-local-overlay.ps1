# Exercise the pinned engine using loopback only. No virtual adapters, UPnP, public servers, or DNS.
[CmdletBinding()] param([string]$RuntimeDir = (Join-Path $PSScriptRoot '../src/LinkRoom.Core/Assets/easytier'))
$ErrorActionPreference = 'Stop'
$core = (Get-Item (Join-Path $RuntimeDir 'easytier-core.exe')).FullName
$cli = (Get-Item (Join-Path $RuntimeDir 'easytier-cli.exe')).FullName
$work = Join-Path ([IO.Path]::GetTempPath()) ('linkroom-local-' + [guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory $work)
$processes = [Collections.Generic.List[Diagnostics.Process]]::new()
$ports = [Collections.Generic.HashSet[int]]::new()
function FreePort {
    do {
        $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
        $listener.Start()
        try { $port = $listener.LocalEndpoint.Port } finally { $listener.Stop() }
    } until ($ports.Add($port))
    return $port
}
$room = 'fixture-' + [guid]::NewGuid().ToString('N')
$secret = [guid]::NewGuid().ToString('N')
function Start-Node($label, $ip, $listen, $rpc, $peer, $forceRelay) {
    $conf = Join-Path $work "$label.toml"
    $toml = @(
        "hostname = `"$label`"", "ipv4 = `"$ip/24`"", "listeners = [`"tcp://127.0.0.1:$listen`"]",
        'stun_servers = []', 'stun_servers_v6 = []',
        '[network_identity]', "network_name = `"$room`"", "network_secret = `"$secret`"",
        '[flags]', 'no_tun = true', 'disable_upnp = true', 'enable_ipv6 = false', 'bind_device = false',
        "disable_p2p = $($forceRelay.ToString().ToLowerInvariant())", 'enable_udp_broadcast_relay = false')
    if ($peer) { $toml += @('[[peer]]', "uri = `"tcp://127.0.0.1:$peer`"") }
    [IO.File]::WriteAllLines($conf,$toml,[Text.UTF8Encoding]::new($false))
    $args = @('--config-file', ('"' + $conf + '"'), '--rpc-portal', "127.0.0.1:$rpc", '--secure-mode=true', '--stun-servers', '--stun-servers-v6')
    $p = Start-Process $core -ArgumentList $args -WorkingDirectory $work -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $work "$label.out") -RedirectStandardError (Join-Path $work "$label.err")
    $processes.Add($p)
    $until = [datetime]::UtcNow.AddSeconds(10)
    do {
        if ($p.HasExited) { throw "$label exited: $($p.ExitCode)" }
        $sock = [Net.Sockets.TcpClient]::new()
        try { $sock.Connect('127.0.0.1',$rpc); return } catch { Start-Sleep -Milliseconds 120 } finally { $sock.Dispose() }
    } while ([datetime]::UtcNow -lt $until)
    throw "$label RPC did not start"
}
function Wait-Peer($rpc,$name) {
    $until = [datetime]::UtcNow.AddSeconds(23)
    do {
        $json = (& $cli --rpc-portal "127.0.0.1:$rpc" --output json peer 2>$null) -join [Environment]::NewLine
        if ($LASTEXITCODE -eq 0 -and $json) {
            $rows = @($json | ConvertFrom-Json)
            $match = $rows | Where-Object { $_.hostname -eq $name -and $_.cost -ne 'Local' } | Select-Object -First 1
            if ($match) { return $match }
        }
        Start-Sleep -Milliseconds 220
    } while ([datetime]::UtcNow -lt $until)
    throw "Timed out waiting for $name. Last non-sensitive peer summary: $(($rows | ForEach-Object { "$($_.hostname)/$($_.cost)" }) -join ',')"
}
try {
    $a = FreePort; $ar = FreePort; $b = FreePort; $br = FreePort; $c = FreePort; $cr = FreePort
    Start-Node 'middle' '10.249.79.1' $a $ar 0 $true
    Start-Node 'host' '10.249.79.2' $b $br $a $true
    $direct = Wait-Peer $br 'middle'
    if ($direct.cost -notmatch '^p2p') { throw "Expected a direct hop, got $($direct.cost)" }
    Start-Node 'guest' '10.249.79.3' $c $cr $a $true
    $via = Wait-Peer $cr 'host'
    if ($via.cost -notmatch 'relay') { throw "Expected a relayed hop, got $($via.cost)" }
    Write-Output "PASS: real EasyTier direct=$($direct.cost) and indirect=$($via.cost); virtual peer=$($via.ipv4)."
    Write-Output "Game payload and access policy are tested by LocalOverlayTests via the actual LinkRoom API."
} finally {
    foreach ($p in $processes) { try { if (!$p.HasExited) { $p.Kill(); $p.WaitForExit(2500) | Out-Null } } finally { $p.Dispose() } }
    $safe = [IO.Path]::GetFullPath($work)
    if ([IO.Path]::GetDirectoryName($safe).TrimEnd('\') -eq [IO.Path]::GetTempPath().TrimEnd('\') -and [IO.Path]::GetFileName($safe) -match '^linkroom-local-[a-f0-9]{32}$') { Remove-Item -LiteralPath $safe -Recurse -Force }
}
