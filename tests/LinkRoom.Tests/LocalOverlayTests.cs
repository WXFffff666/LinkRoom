using System.Net;
using System.Net.Sockets;
using LinkRoom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace LinkRoom.Tests;

[CollectionDefinition("Runtime", DisableParallelization = true)]
public sealed class RuntimeCollection;

[Collection("Runtime")]
public sealed class LocalOverlayTests(Xunit.Abstractions.ITestOutputHelper trace)
{
    // An installed Npcap is required by the official Windows engine. Never silently
    // download/install it in CI. A private release-validation fixture may provide its
    // own previously licensed, exact historical copy outside the shipped artifacts.
    public sealed class NativeRuntimeFact : FactAttribute
    {
        public NativeRuntimeFact()
        {
            var fixture = Environment.GetEnvironmentVariable("LINKROOM_TEST_PACKET_DLL");
            if (NpcapRuntime.Locate(AppPaths.RuntimeDir) == null && (fixture == null || !File.Exists(fixture)))
                Skip = "Local Npcap installation not present; run native integration on a provisioned Windows runner.";
        }
    }
    [NativeRuntimeFact]
    public async Task ShippedConfigAndClient_RealDirectPeerAndRelayedGameTraffic()
    {
        var runtime = RuntimeAssetExtractor.EnsureExtracted();
        var dependency = Environment.GetEnvironmentVariable("LINKROOM_TEST_PACKET_DLL");
        if (NpcapRuntime.Locate(runtime) == null && !string.IsNullOrEmpty(dependency))
            File.Copy(dependency,Path.Combine(runtime,"Packet.dll"));
        var logs = Path.Combine(AppPaths.DataRoot, "fixturelogs");
        var ports = new HashSet<int>();
        int Free()
        {
            while (true)
            {
                using var sock = new TcpListener(IPAddress.Loopback, 0);
                sock.Start(); int p = ((IPEndPoint)sock.LocalEndpoint).Port;
                if (ports.Add(p)) return p;
            }
        }
        using var tcpGame = new TcpListener(IPAddress.Loopback, Free());
        tcpGame.Start();
        int gamePort = ((IPEndPoint)tcpGame.LocalEndpoint).Port;
        using var udpGame = new UdpClient(new IPEndPoint(IPAddress.Loopback, gamePort));
        var processes = new List<EasyTierProcessService>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var ct = timeout.Token;
        var room = new RoomOptions { RoomId = "local-" + Guid.NewGuid().ToString("N"), Password = Guid.NewGuid().ToString("N") };
        var middlePort = Free();
        var keys = Enumerable.Range(1,3).ToDictionary(n => n,n => {
            var priv = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
            return (Convert.ToBase64String(priv),Convert.ToBase64String(SecureModeKeys.DerivePublicKey(priv)));
        });
        async Task<EasyTierCliClient> Start(string name, int suffix, bool host, IReadOnlyList<GameEntrance>? rules = null)
        {
            int rpc = Free(), outer = suffix == 1 ? middlePort : Free();
            var opt = new AdvancedOptions {
                // The fixture supplies three independent secure-mode identities below.
                EnableSecureMode = false, StaticVirtualIp = $"10.248.77.{suffix}/24", IsHostMode = host,
                GamePortHint = host ? gamePort : null, ListenerPort = outer,
                IsSharedNodeEnabled = suffix != 1, SharedNodeUrls = $"tcp://127.0.0.1:{middlePort}" };
            var proc = new EasyTierProcessService(Path.Combine(runtime,"easytier-core.exe"), logs, NullLogger<EasyTierProcessService>.Instance);
            processes.Add(proc);
            var builder = new EasyTierConfigBuilder(NullLogger<EasyTierConfigBuilder>.Instance);
            var cfg = await builder.BuildAsync(room with { GameEntrances = rules ?? [] }, null, opt, ct:ct);
            try
            {
                // Isolate OS bind addresses; keep the production credentials section, admission
                // policy, game-port ACL, game role and target peers exactly as written by LinkRoom.
                var toml = (await File.ReadAllTextAsync(cfg.ConfigFilePath,ct)).Replace("0.0.0.0:", "127.0.0.1:");
                toml += $"\n[secure_mode]\nenabled = true\nlocal_private_key = \"{keys[suffix].Item1}\"\nlocal_public_key = \"{keys[suffix].Item2}\"\n";
                await File.WriteAllTextAsync(cfg.ConfigFilePath,toml,ct);
                await proc.StartAsync(cfg.ConfigFilePath,$"127.0.0.1:{rpc}","local-fixture",
                    ["--hostname",name,"--no-tun","--bind-device=false","--disable-upnp=true","--disable-ipv6=true",
                     "--disable-p2p=true","--disable-udp-hole-punching=true","--disable-tcp-hole-punching=true","--stun-servers","--stun-servers-v6"],ct);
            }
            finally { cfg.Cleanup(); }
            return new EasyTierCliClient(Path.Combine(runtime,"easytier-cli.exe"),$"127.0.0.1:{rpc}",NullLogger<EasyTierCliClient>.Instance);
        }
        async Task<PeerInfo> Wait(EasyTierCliClient client,string name)
        {
            while (!ct.IsCancellationRequested)
            {
                var p = (await client.GetPeersAsync(ct)).FirstOrDefault(p => p.Hostname == name && p.Cost != "Local");
                if (p != null) return p;
                await Task.Delay(180,ct);
            }
            throw new TimeoutException("No remote peer " + name);
        }
        try
        {
            _ = await Start("middle",1,false);
            var host = await Start("game-host",2,true);
            Assert.Equal("p2p",(await Wait(host,"middle")).Cost);
            var guest = await Start("game-guest",3,false);
            Assert.Contains("relay",(await Wait(guest,"game-host")).Cost);
            trace.WriteLine("Mesh reached relay");
            var own = await guest.GetNodeInfoAsync(ct);
            Assert.Equal("10.248.77.3",own!.IPv4?.Split('/')[0]);
            await Assert.ThrowsAsync<InvalidOperationException>(() => guest.PlanLocalGamePortAsync("192.0.2.1",gamePort,"tcp",ct));
            var tcpRule = await guest.PlanLocalGamePortAsync("10.248.77.2",gamePort,"tcp",ct);
            var udpRule = await guest.PlanLocalGamePortAsync("10.248.77.2",gamePort,"udp",ct);
            var lp = tcpRule.LocalPort;
            processes[^1].Dispose(); processes.RemoveAt(processes.Count-1);
            trace.WriteLine("Reopen first guest");
            guest = await Start("game-guest",3,false,[tcpRule,udpRule]);
            _ = await Wait(guest,"game-host");
            Assert.NotEqual(gamePort, lp); // host game already owns that port on this test machine
            var bytes = "linkroom-built-from-source"u8.ToArray();
            using var gameClient = new TcpClient();
            trace.WriteLine("Connect local entrance");
            await gameClient.ConnectAsync(IPAddress.Loopback,lp,ct);
            await gameClient.GetStream().WriteAsync(bytes,ct);
            trace.WriteLine("Wait host TCP");
            using var server = await tcpGame.AcceptTcpClientAsync(ct);
            var received = new byte[bytes.Length];
            await server.GetStream().ReadExactlyAsync(received,ct);
            Assert.Equal(bytes,received);
            await server.GetStream().WriteAsync(received,ct);
            await gameClient.GetStream().ReadExactlyAsync(received,ct);
            Assert.Equal(bytes,received);
            var up = udpRule.LocalPort;
            using var udpClient = new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
            await udpClient.SendAsync(bytes, new IPEndPoint(IPAddress.Loopback,up),ct);
            trace.WriteLine("Wait host UDP");
            var msg = await udpGame.ReceiveAsync(ct);
            Assert.Equal(bytes,msg.Buffer);
            await udpGame.SendAsync(msg.Buffer,msg.RemoteEndPoint,ct);
            Assert.Equal(bytes,(await udpClient.ReceiveAsync(ct)).Buffer);
            // Admission check using only our own synthetic game fixture: another local
            // listener is not on the host's approved port list, so it receives no payload.
            using (var unselected = new TcpListener(IPAddress.Loopback,Free()))
            {
                unselected.Start();
                var unused = ((IPEndPoint)unselected.LocalEndpoint).Port;
                var extra = await guest.PlanLocalGamePortAsync("10.248.77.2",unused,"tcp",ct);
                processes[^1].Dispose(); processes.RemoveAt(processes.Count-1);
                trace.WriteLine("Reopen guest for admission");
            guest = await Start("game-guest",3,false,[extra]);
                _ = await Wait(guest,"game-host");
                var probePort = extra.LocalPort;
                using var ordinaryClient = new TcpClient();
                await ordinaryClient.ConnectAsync(IPAddress.Loopback,probePort,ct);
                await ordinaryClient.GetStream().WriteAsync(bytes,ct);
                using var wait = new CancellationTokenSource(TimeSpan.FromMilliseconds(800));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                {
                    using var unexpected = await unselected.AcceptTcpClientAsync(wait.Token);
                });
            }

        }
        finally { foreach (var proc in processes) proc.Dispose(); }
    }
}
