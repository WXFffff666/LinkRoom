using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using LinkRoom.Network;
using Microsoft.Extensions.Logging.Abstractions;

namespace LinkRoom.Core.Tests;

public class CampusConnectionTests
{
    private static AdvancedOptions Pinned => new() {
        IsSharedNodeEnabled = true, SharedNodeUrls = "tcp://relay.example:11010", EnableSecureMode = true,
        SharedNodePublicKey = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray()), BootstrapIp = "2001:db8::4" };
    [Fact] public void PinnedIpv6PreservesTransportAndPort() =>
        Assert.Equal(new[]{"tcp://relay.example:11010","tcp://[2001:db8::4]:11010"},BootstrapPeers.Candidates(Pinned));
    [Fact] public void UnsafeOrAmbiguousFallbackFailsClosed()
    {
        foreach (var opt in new[]{ Pinned with { EnableSecureMode=false },Pinned with {SharedNodePublicKey=null},
            Pinned with {SharedNodePublicKey="bad"},Pinned with { BootstrapIp="other.example" },
            Pinned with { SharedNodeUrls="wss://relay.example:443" },Pinned with {SharedNodeUrls="tcp://a:1,tcp://b:2"},
            Pinned with {BootstrapIp="0.0.0.0"},Pinned with {BootstrapIp="224.0.0.251"},Pinned with {BootstrapIp="::"} })
            Assert.Throws<ArgumentException>(() => BootstrapPeers.Candidates(opt));
        Assert.Empty(BootstrapPeers.Candidates(Pinned with {IsSharedNodeEnabled=false}));
    }
    [Fact] public void HardNatRetainsTcpAndUdpAndDoesNotForceP2pOnly()
    {
        var ps = new PathSelectionStrategy(NullLogger<PathSelectionStrategy>.Instance);
        var r = ps.Evaluate(new NetworkSnapshot { NatType=NatType.Symmetric, StunReachable=true, PublicIPv4="192.0.2.1" },Pinned);
        Assert.Equal("direct-or-relay",r.Strategy);
        Assert.DoesNotContain(r.TomlFlags,f=>f.Contains("disable_udp_hole")||f.Contains("disable_tcp_hole"));
        Assert.DoesNotContain("--p2p-only",r.Flags);
    }
    [Fact] public void DetectsOwnedWindowsTcpAndUdpWithoutScanningTheNetwork()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var tcp = new TcpListener(IPAddress.Loopback,0); tcp.Start();
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        var snapshot = OwnedGamePorts.Read();
        Assert.Contains(snapshot,b=>b.Pid==Environment.ProcessId && b.Tcp && b.Loopback && b.Port==((IPEndPoint)tcp.LocalEndpoint).Port);
        Assert.Contains(snapshot,b=>b.Pid==Environment.ProcessId && !b.Tcp && b.Loopback && b.Port==((IPEndPoint)udp.Client.LocalEndPoint!).Port);
    }
    [Fact] public void ProcessOwnedRandomPorts_NotUnrelatedOrLoopback_AndFallbackIsLabelled()
    {
        var g = new GameProcessInfo("javaw","Minecraft Java",25565);
        var result = OwnedGamePorts.Match([(g,101),(g,110)], [new(101,55321,true,false),new(101,55321,true,false),new(101,9111,true,true),new(300,25565,true,false)]);
        Assert.Equal(2,result.Count);
        Assert.Contains(result,r=>r.Pid==101&&r.Port==55321&&r.Protocol=="TCP");
        Assert.Contains(result,r=>r.Pid==110&&r.Port==25565&&r.Protocol==null);
    }
    [Fact] public async Task ActualIpv6ListenerConfigAndSafeGameAdmission()
    {
        var builder = new EasyTierConfigBuilder(NullLogger<EasyTierConfigBuilder>.Instance);
        var cfg = await builder.BuildAsync(new RoomOptions { RoomId="test" },null,new AdvancedOptions {
            Ipv6Only=true, EnableSecureMode=false, IsHostMode=true, GamePortHint=51327, EnableSocks5=true
        });
        try {
            var text = await File.ReadAllTextAsync(cfg.ConfigFilePath);
            Assert.Contains("tcp://[::]:11010",text); Assert.DoesNotContain("0.0.0.0",text);
            Assert.Contains("socks5://127.0.0.1:1080",text);
            Assert.Contains("ports = [\"51327\"]",text);
            Assert.Contains("default_action = 2",text);
            Assert.Contains("relay_network_whitelist = \"\"",text);
            Assert.DoesNotContain("disable_ipv4",text);
        } finally { cfg.Cleanup(); }
    }
    [Fact] public void FullInviteSurvivesCliDispatch()
    {
        var invite=LinkCodeService.Encode("ABCDEFGH","test",50123,"test-lock");
        Assert.Equal(invite,CliRunner.Parse(["--join",invite,"--headless"])?.Invitation);
    }
    [Theory][InlineData("Local","10.0.0.1")][InlineData("p2p","127.0.0.1")][InlineData("relay(2)","169.254.5.1")]
    public void OnlyRealRemoteVirtualMembersAreEligible(string cost,string ip) =>
        Assert.Null(GameForwardTarget.FromPeer(new PeerInfo{Cost=cost,IPv4=ip}));
    [Fact] public void SecretMaterialNeverLeavesLogOrDiagnosticLine()
    {
        foreach (var text in new[]{"local_private_key = \"fixture private value\"","network_secret = \"fixture spaced value\"",
            "share linkroom://link/abc?pass=fixture&lock=fixture","group_secret = \"fixture group\""})
            Assert.DoesNotContain("fixture",SettingsService.SanitizeLog(text));
    }
}
