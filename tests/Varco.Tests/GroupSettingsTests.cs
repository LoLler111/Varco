using Varco.Core;
using Varco.Core.Config;
using Varco.Core.Control;
using Varco.Core.Input;
using Varco.Core.Protocol;

namespace Varco.Tests;

public class GroupSettingsModelTests
{
    private static VarcoConfig Config(params Guid[] peers)
    {
        var c = new VarcoConfig();
        foreach (var p in peers) c.KnownPeers.Add(new KnownPeer { Id = p, Name = p.ToString()[..4] });
        return c;
    }

    [Fact]
    public void Snapshot_carries_every_option_and_applies_only_what_differs()
    {
        var b = Guid.NewGuid();
        var a = Config(b);
        a.ShareClipboard = false;
        a.EdgeDelay = true;
        a.AutoUpdate = false;
        var s = GroupSettings.Capture(a, null, new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc));
        Assert.Equal(GroupSettings.KnownMask, s.Mask);
        Assert.Equal([b], s.Targets);
        Assert.True(s.AppliesTo(b));
        Assert.False(s.AppliesTo(a.MachineId)); // l'autore ce le ha già
        Assert.False(s.AppliesTo(Guid.NewGuid())); // un PC entrato dopo

        var other = new VarcoConfig { MachineId = b };
        var changed = s.ApplyTo(other);
        Assert.Equal(["appunti condivisi", "sosta sul bordo", "aggiornamenti automatici"], changed.Select(x => x.Option.Name));
        Assert.False(other.ShareClipboard);
        Assert.True(other.EdgeDelay);
        Assert.False(other.AutoUpdate);
        Assert.Empty(s.ApplyTo(other)); // la seconda volta non cambia più niente
    }

    [Fact]
    public void Options_have_distinct_bits()
    {
        Assert.Equal(GroupSettings.Options.Count, GroupSettings.Options.Select(o => o.Bit).Distinct().Count());
        Assert.All(GroupSettings.Options, o => Assert.InRange(o.Bit, 0, 31));
    }

    [Fact]
    public void Bits_unknown_to_this_version_are_ignored_and_missing_ones_left_alone()
    {
        var cfg = new VarcoConfig { EdgeCorners = true, GroupLock = true };
        var me = cfg.MachineId;
        // Una versione futura: manda solo il blocco di gruppo (spento) più un bit che qui non esiste.
        var future = GroupSettings.FromMessage(new GroupSettingsMsg(Guid.NewGuid(), DateTime.UtcNow.Ticks,
            Mask: 1u << 7 | 1u << 31, Values: 1u << 31, Targets: [me]));
        var changed = future.ApplyTo(cfg);
        Assert.Equal("blocco di gruppo", Assert.Single(changed).Option.Name);
        Assert.False(cfg.GroupLock);
        Assert.True(cfg.EdgeCorners); // non c'era nel messaggio: resta com'è
    }

    [Fact]
    public void Newer_wins_even_with_the_clock_behind_and_ties_go_to_the_higher_id()
    {
        var cfg = new VarcoConfig();
        var t = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
        var first = GroupSettings.Capture(cfg, null, t);
        var second = GroupSettings.Capture(cfg, first, t.AddMinutes(-5)); // orologio indietro
        Assert.True(second.ChangedUtc > first.ChangedUtc);
        Assert.True(second.IsNewerThan(first));
        Assert.False(first.IsNewerThan(second));
        Assert.True(first.IsNewerThan(null));

        var low = new GroupSettings { Author = new Guid("00000000-0000-0000-0000-000000000001"), ChangedUtc = t };
        var high = new GroupSettings { Author = new Guid("ffffffff-0000-0000-0000-000000000000"), ChangedUtc = t };
        Assert.True(high.IsNewerThan(low));
        Assert.False(low.IsNewerThan(high));
        Assert.False(low.IsNewerThan(low.Clone()));
    }

    [Fact]
    public void Message_survives_the_codec_and_old_versions_skip_it()
    {
        var m = new GroupSettingsMsg(Guid.NewGuid(), 638_700_000_000_000_000, 0x7FF, 0x123, [Guid.NewGuid(), Guid.NewGuid()]);
        Assert.Equal(m, MessageCodec.Decode(MessageCodec.Encode(m)));
        var back = GroupSettings.FromMessage(m);
        Assert.Equal(m, back.ToMessage());
        Assert.Equal(MsgType.GroupSettings, (MsgType)MessageCodec.Encode(m)[0]);
    }
}

/// <summary>«Applica a tutti i PC» fra PC veri su loopback: subito ai PC collegati, dopo a quelli spenti.</summary>
public class GroupSettingsTests : IAsyncLifetime
{
    private sealed class NoInput : IInputPlatform
    {
        public void Post(Action action) => action();
        public IReadOnlyList<Rect> GetMonitors() => [new Rect(0, 0, 1920, 1080)];
        public (int X, int Y) GetCursorPos() => (0, 0);
        public void SetCursorPos(int x, int y) { }
        public void InjectMoveTo(int x, int y) { }
        public void InjectButton(MouseButton button, bool down) { }
        public void InjectWheel(int delta, bool horizontal) { }
        public void InjectKey(ushort vk, ushort scan, KeyFlags flags) { }
    }

    private readonly List<VarcoHost> _hosts = [];
    private readonly List<string> _dirs = [];
    private readonly Dictionary<string, int> _ports = [];

    private async Task<(VarcoHost Host, ConfigStore Store, string Dir)> NewHost(string name, string? dir = null)
    {
        if (dir is null)
        {
            dir = Path.Combine(Path.GetTempPath(), "varco-test-" + Guid.NewGuid().ToString("N"));
            _dirs.Add(dir);
        }
        var store = new ConfigStore(dir);
        store.Update(c => c.MachineName = name, immediate: true);
        if (!_ports.TryGetValue(dir, out var port)) _ports[dir] = port = FreePort();
        var host = new VarcoHost(store, new NoInput(), tcpPort: port, discoveryPort: 0);
        _hosts.Add(host);
        await host.StartAsync();
        return (host, store, dir);
    }

    private async Task Stop(VarcoHost host)
    {
        _hosts.Remove(host);
        await host.DisposeAsync();
    }

    private static async Task Eventually(Func<bool> cond, int timeoutMs = 10000, string what = "condizione")
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < until)
        {
            if (cond()) return;
            await Task.Delay(50);
        }
        throw new Xunit.Sdk.XunitException($"Timeout: {what}");
    }

    private static async Task Pair(VarcoHost from, VarcoHost to)
    {
        var r = await from.HandleAsync(new ControlRequest { Cmd = "pair", Address = $"127.0.0.1:{to.Node!.ListenPort}" });
        Assert.True(r.Ok, r.Error);
        PairRequestDto? req = null;
        await Eventually(() => (req = to.GetStatus().IncomingPair) is not null, what: "richiesta di abbinamento");
        await to.HandleAsync(new ControlRequest { Cmd = "pairAnswer", RequestId = req!.RequestId, Accept = true });
        await Eventually(() => from.GetStatus().OutgoingPair is { State: "Done" }, what: "abbinamento completato");
    }

    private static bool Connected(VarcoHost h, string peer) => h.GetStatus().Peers.Any(p => p.Name == peer && p.State == "Connected");

    [Fact]
    public async Task Options_reach_connected_pcs_at_once_and_offline_ones_when_they_come_back()
    {
        var (a, sa, _) = await NewHost("PC-A");
        var (b, sb, _) = await NewHost("PC-B");
        var (c, sc, dirC) = await NewHost("PC-C");
        await Pair(a, b);
        await Pair(a, c);
        await Eventually(() => Connected(a, "PC-B") && Connected(a, "PC-C"), what: "tutti collegati ad A");

        // C è spento quando su A si preme «Applica a tutti i PC».
        await Stop(c);
        await a.HandleAsync(new ControlRequest { Cmd = "setClipboard", Enabled = false });
        await a.HandleAsync(new ControlRequest { Cmd = "setEdgeOption", Option = "delay", Enabled = true });
        await a.HandleAsync(new ControlRequest { Cmd = "setInputOption", Option = "groupLock", Enabled = false });
        var r = await a.HandleAsync(new ControlRequest { Cmd = "applyToGroup" });
        Assert.True(r.Ok, r.Error);
        Assert.Equal("PC-A", r.Status!.GroupSettingsBy);

        await Eventually(() => !sb.Current.ShareClipboard && sb.Current.EdgeDelay && !sb.Current.GroupLock, what: "B riceve le opzioni");
        Assert.Equal("PC-A", b.GetStatus().GroupSettingsBy);
        Assert.True(sc.Current.ShareClipboard); // ancora spento: non le ha

        // Dopo, B cambia una sua opzione: resta sua, anche quando si ricollega.
        await b.HandleAsync(new ControlRequest { Cmd = "setEdgeOption", Option = "delay", Enabled = false });

        // C si riaccende e le riceve.
        var (c2, sc2, _) = await NewHost("PC-C", dirC);
        await Eventually(() => !sc2.Current.ShareClipboard && sc2.Current.EdgeDelay && !sc2.Current.GroupLock, what: "C riceve le opzioni");
        b.Node!.ResetAll("prova");
        await Eventually(() => Connected(b, "PC-A") && Connected(b, "PC-C"), what: "B ricollegato");
        await Task.Delay(500);
        Assert.False(sb.Current.EdgeDelay);
    }

    [Fact]
    public async Task A_pc_paired_later_keeps_its_own_options_but_passes_them_on()
    {
        var (a, sa, _) = await NewHost("PC-A");
        var (b, sb, _) = await NewHost("PC-B");
        await Pair(a, b);
        await Eventually(() => Connected(a, "PC-B"), what: "A e B collegati");
        await a.HandleAsync(new ControlRequest { Cmd = "setEdgeOption", Option = "corners", Enabled = false });
        await a.HandleAsync(new ControlRequest { Cmd = "applyToGroup" });
        await Eventually(() => !sb.Current.EdgeCorners, what: "B riceve le opzioni");

        var (d, sd, _) = await NewHost("PC-D");
        await Pair(a, d);
        await Eventually(() => sd.Current.SharedSettings is not null, what: "D conosce le opzioni del gruppo");
        Assert.True(sd.Current.EdgeCorners);
        Assert.Equal(sa.Current.SharedSettings!.ChangedUtc, sd.Current.SharedSettings!.ChangedUtc);
    }

    [Fact]
    public async Task Leaving_the_group_forgets_its_options()
    {
        var (a, sa, _) = await NewHost("PC-A");
        await a.HandleAsync(new ControlRequest { Cmd = "applyToGroup" });
        Assert.NotNull(sa.Current.SharedSettings);
        await a.HandleAsync(new ControlRequest { Cmd = "leaveGroup" });
        Assert.Null(sa.Current.SharedSettings);
    }

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var h in _hosts.ToList()) await h.DisposeAsync();
        foreach (var d in _dirs) try { Directory.Delete(d, true); } catch { }
    }
}
