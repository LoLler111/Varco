using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Varco.Core;
using Varco.Core.Clipboard;
using Varco.Core.Config;
using Varco.Core.Control;
using Varco.Core.Crypto;
using Varco.Core.Input;
using Varco.Core.Net;
using Varco.Core.Protocol;

namespace Varco.Tests;

/// <summary>Quanti dati voluminosi stanno in viaggio: pochi mentre si usa il mouse, abbastanza da non rallentare la copia.</summary>
public class BulkWindowTests
{
    private const int Chunk = 32 * 1024;

    [Fact]
    public void Stops_at_the_minimum_while_the_pointer_is_in_use_and_goes_further_when_idle()
    {
        var w = new BulkWindow();
        var sent = 0;
        while (w.HasRoom(pointerInUse: true)) { w.Sent(Chunk, sent); sent += Chunk; }
        Assert.Equal(BulkWindow.Min, sent);
        while (w.HasRoom(pointerInUse: false)) { w.Sent(Chunk, sent); sent += Chunk; }
        Assert.Equal(BulkWindow.Idle, sent);
    }

    [Fact]
    public void Always_lets_one_chunk_go_when_nothing_is_in_flight()
    {
        var w = new BulkWindow();
        var mark = w.Sent(100 * BulkWindow.Max, 1); // più grande di qualunque finestra
        Assert.False(w.HasRoom(false));
        Assert.True(w.Acknowledge(mark, 5000));
        Assert.True(w.HasRoom(true));
    }

    [Fact]
    public void Marks_are_unique_and_ordinary_pongs_do_not_confirm_chunks()
    {
        var w = new BulkWindow();
        var a = w.Sent(Chunk, 10);
        var b = w.Sent(Chunk, 10); // stesso istante: il timestamp deve comunque essere diverso
        Assert.NotEqual(a, b);
        Assert.False(w.Acknowledge(5, 1));
        Assert.False(w.Acknowledge(b, 1)); // le conferme arrivano in ordine
        Assert.True(w.Acknowledge(a, 1));
        Assert.True(w.Acknowledge(b, 1));
        Assert.False(w.Acknowledge(b, 1));
    }

    [Fact]
    public void Grows_on_a_fast_link_and_shrinks_when_the_delay_rises()
    {
        var w = new BulkWindow();
        w.ObserveRtt(40); // una VPN lontana: conta il ritardo aggiunto, non quello della rete
        Assert.True(Capacity(w, 41) > 4 * BulkWindow.Min);
        Assert.Equal(BulkWindow.Min, Capacity(w, 200));
    }

    /// <summary>Riempie e svuota la finestra più volte con quella latenza; restituisce quanti byte ammette alla fine.</summary>
    private static int Capacity(BulkWindow w, double rttMs)
    {
        var total = 0;
        for (var round = 0; round < 20; round++)
        {
            var marks = new List<long>();
            while (w.HasRoom(pointerInUse: true)) marks.Add(w.Sent(Chunk, 0));
            total = marks.Count * Chunk;
            foreach (var m in marks) Assert.True(w.Acknowledge(m, rttMs));
        }
        return total;
    }
}

/// <summary>Il formato dei messaggi non deve cambiare: nel gruppo possono esserci PC con versioni precedenti.</summary>
public class WireFormatTests
{
    public static TheoryData<Message, string> Small => new()
    {
        { new Ping(0x0102030405060708), "010807060504030201" },
        { new Pong(-2), "02FEFFFFFFFFFFFFFF" },
        { new MouseMove(-3, 7), $"{(byte)MsgType.MouseMove:X2}FDFFFFFF07000000" },
        { new MouseButtonMsg(MouseButton.Right, true), $"{(byte)MsgType.MouseButton:X2}{(byte)MouseButton.Right:X2}01" },
        { new MouseWheel(-120, true), $"{(byte)MsgType.MouseWheel:X2}88FFFFFF01" },
        { new KeyMsg(0x41, 0x21D, KeyFlags.Up), $"{(byte)MsgType.Key:X2}41001D02{(byte)KeyFlags.Up:X2}" },
    };

    [Theory, MemberData(nameof(Small))]
    public void Small_messages_keep_the_same_bytes(Message m, string hex)
    {
        var bytes = MessageCodec.Encode(m);
        Assert.Equal(hex, Convert.ToHexString(bytes));
        Assert.Equal(m, MessageCodec.Decode(bytes));
        Assert.Equal(m, MessageCodec.Decode([.. bytes, 1, 2, 3])); // campi aggiunti in coda da versioni future
        Assert.ThrowsAny<Exception>(() => MessageCodec.Decode(bytes[..^1]));
    }

    [Fact]
    public void Clip_chunk_header_matches_the_full_encoding()
    {
        var c = new ClipChunk(7, 100, 32, [1, 2, 3]);
        var header = new byte[MessageCodec.ClipChunkHeader];
        MessageCodec.WriteClipChunkHeader(header, c);
        Assert.Equal(MessageCodec.Encode(c), header.Concat(c.Data).ToArray());
    }

    [Fact]
    public async Task Frames_survive_any_split_and_are_readable_by_the_plain_api()
    {
        byte[] k1 = RandomNumberGenerator.GetBytes(32), k2 = RandomNumberGenerator.GetBytes(32);
        using var sender = new FrameCipher(k1, k2);
        using var receiver = new FrameCipher(k2, k1);
        using var old = new FrameCipher(k2, k1);
        int[] sizes = [1, 9, 0, 300, 5000, 9, 70_000, 2];
        var plain = sizes.Select(RandomNumberGenerator.GetBytes).ToList();
        var w = new System.Buffers.ArrayBufferWriter<byte>();
        foreach (var p in plain) Framing.AppendSealed(w, sender, p.AsSpan(0, p.Length / 2), p.AsSpan(p.Length / 2));

        foreach (var step in new[] { 1, 7, 100_000 })
        {
            using var r = new FrameCipher(k2, k1);
            // Buffer più piccolo di alcuni frame: deve crescere e spostare ciò che ha già letto.
            var reader = new FrameReader(new Trickle(w.WrittenSpan.ToArray(), step), 256);
            foreach (var p in plain) Assert.Equal(p, r.OpenInPlace(await reader.ReadAsync(default)).ToArray());
            await Assert.ThrowsAsync<EndOfStreamException>(async () => await reader.ReadAsync(default));
        }

        // Le versioni precedenti leggono un frame alla volta: stessi byte.
        using var ms = new MemoryStream(w.WrittenSpan.ToArray());
        foreach (var p in plain) Assert.Equal(p, old.Open(await Framing.ReadFrameAsync(ms, default)));
    }

    [Fact]
    public async Task Oversized_or_altered_frames_are_refused()
    {
        var huge = new FrameReader(new MemoryStream([0xFF, 0xFF, 0xFF, 0x7F, 0]), 64);
        await Assert.ThrowsAsync<InvalidDataException>(async () => await huge.ReadAsync(default));

        byte[] k = RandomNumberGenerator.GetBytes(32);
        using var a = new FrameCipher(k, k);
        using var b = new FrameCipher(k, k);
        var frame = a.Seal([1, 2, 3]);
        frame[0] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => b.OpenInPlace(frame));
    }

    /// <summary>Stream che consegna al massimo <paramref name="step"/> byte per lettura, come una rete lenta.</summary>
    private sealed class Trickle(byte[] data, int step) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            base.ReadAsync(buffer[..Math.Min(step, buffer.Length)], ct);
    }
}

public class NetworkRobustnessTests : IAsyncLifetime
{
    private readonly List<NetworkNode> _nodes = [];
    private readonly List<string> _dirs = [];
    private readonly byte[] _key = GroupKey.TryParse(GroupKey.Generate(), out var k) ? k : throw new();

    private NetworkNode NewNode(string name, params string[] manual)
    {
        var n = new NetworkNode(Guid.NewGuid(), name, _key, new NodeOptions
        {
            TcpPort = 0, DiscoveryPort = 0, BackoffMinMs = 100, BackoffMaxMs = 500, ManualAddresses = manual,
        });
        _nodes.Add(n);
        return n;
    }

    private static async Task Eventually(Func<bool> cond, string what, int timeoutMs = 10_000)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < until)
        {
            if (cond()) return;
            await Task.Delay(25);
        }
        Assert.Fail($"Timeout: {what}");
    }

    [Fact]
    public async Task Pointer_waits_behind_a_handful_of_clipboard_chunks_at_most()
    {
        var b = NewNode("B");
        var a = NewNode("A", $"127.0.0.1:{b.ListenPort}");
        var before = 0;
        var chunksSeen = 0;
        var gate = new ManualResetEventSlim();
        var moved = new TaskCompletionSource();
        var done = new TaskCompletionSource();
        var wire = RandomNumberGenerator.GetBytes(8 * 1024 * 1024);
        var last = ClipboardSync.Chunks(1, wire).Count();
        b.MessageReceived += (_, m) =>
        {
            if (m is ClipChunk)
            {
                gate.Wait(TimeSpan.FromSeconds(10)); // B è fermo, come una rete lenta
                if (++chunksSeen == last) done.TrySetResult();
            }
            else if (m is MouseMove { Dx: 5 }) { before = chunksSeen; moved.TrySetResult(); }
        };
        a.Start(); b.Start();
        await Eventually(() => a.IsConnected(b.Me.Id) && b.IsConnected(a.Me.Id), "connessione");

        a.Send(b.Me.Id, new MouseMove(1, 1)); // il mouse è in uso
        foreach (var c in ClipboardSync.Chunks(1, wire)) a.Send(b.Me.Id, c);
        await Task.Delay(300);
        a.Send(b.Me.Id, new MouseMove(5, 5));
        gate.Set();
        await moved.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.InRange(before, 1, BulkWindow.Min / (32 * 1024) + 1);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20)); // e gli appunti arrivano comunque tutti
    }

    [Fact]
    public void Tcp_port_is_released_when_the_udp_port_is_taken()
    {
        using var udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = true };
        udp.Bind(new IPEndPoint(IPAddress.Any, 0));
        var tcpPort = FreeTcpPort();
        var opts = new NodeOptions { TcpPort = tcpPort, DiscoveryPort = ((IPEndPoint)udp.LocalEndPoint!).Port };
        Assert.ThrowsAny<SocketException>(() => new NetworkNode(Guid.NewGuid(), "A", _key, opts));
        // Subito, senza aspettare il garbage collector.
        using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        probe.Bind(new IPEndPoint(IPAddress.Any, tcpPort));
        probe.Listen();
    }

    [Fact]
    public async Task Network_comes_up_by_itself_when_the_port_is_freed_and_stays_down_after_dispose()
    {
        var blocker = Occupy(0);
        var port = ((IPEndPoint)blocker.LocalEndPoint!).Port;
        var host = NewHost(port);
        await host.StartAsync();
        Assert.Null(host.Node);

        blocker.Dispose();
        await Eventually(() => host.Node is not null, "rete avviata da sola");
        // I tentativi rimasti in sospeso non devono riavviare una rete che funziona.
        var node = host.Node;
        await Task.Delay(300);
        Assert.Same(node, host.Node);
        await host.DisposeAsync();

        using var again = Occupy(port);
        var closed = NewHost(port);
        await closed.StartAsync();
        await closed.DisposeAsync(); // con un tentativo in attesa
        again.Dispose();
        await Task.Delay(300);
        Assert.Null(closed.Node);
    }

    [Fact]
    public async Task Manual_address_can_be_a_host_name()
    {
        var b = NewNode("B");
        var a = NewNode("A", $"localhost:{b.ListenPort}", "nome.che.non.esiste.invalid");
        a.Start(); b.Start();
        await Eventually(() => a.IsConnected(b.Me.Id), "connessione per nome");
        await Eventually(() => a.GetStatus().Any(s => s.LastError == "nome non trovato"), "nome sconosciuto segnalato");
    }

    [Fact]
    public async Task Own_host_name_is_ignored()
    {
        var port = FreeTcpPort();
        var a = new NetworkNode(Guid.NewGuid(), "A", _key, new NodeOptions { TcpPort = port, DiscoveryPort = 0, ManualAddresses = ["localhost"] });
        _nodes.Add(a);
        Assert.Single(a.GetStatus());
        a.Start();
        await Eventually(() => a.GetStatus().Count == 0, "slot verso sé stesso tolto");
    }

    /// <summary>Occupa una porta come fa il nodo: IPv6 e IPv4 insieme, o solo IPv4 dove IPv6 manca.</summary>
    private static Socket Occupy(int port)
    {
        Socket s;
        try
        {
            s = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp) { DualMode = true };
            s.Bind(new IPEndPoint(IPAddress.IPv6Any, port));
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.AddressFamilyNotSupported or SocketError.AddressNotAvailable)
        {
            s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            s.Bind(new IPEndPoint(IPAddress.Any, port));
        }
        s.Listen();
        return s;
    }

    private static int FreeTcpPort()
    {
        using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        s.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)s.LocalEndPoint!).Port;
    }

    private VarcoHost NewHost(int port)
    {
        var dir = Path.Combine(Path.GetTempPath(), "varco-test-" + Guid.NewGuid().ToString("N"));
        _dirs.Add(dir);
        return new VarcoHost(new ConfigStore(dir), new NoInput(), tcpPort: port, discoveryPort: 0) { NetworkRetryMs = 100 };
    }

    private sealed class NoInput : IInputPlatform
    {
        public void Post(Action action) => action();
        public Rect GetVirtualScreen() => new(0, 0, 1920, 1080);
        public IReadOnlyList<Rect> GetMonitors() => [new Rect(0, 0, 1920, 1080)];
        public (int X, int Y) GetCursorPos() => (0, 0);
        public void SetCursorPos(int x, int y) { }
        public void InjectMoveTo(int x, int y) { }
        public void InjectButton(MouseButton button, bool down) { }
        public void InjectWheel(int delta, bool horizontal) { }
        public void InjectKey(ushort vk, ushort scan, KeyFlags flags) { }
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var n in _nodes) await n.DisposeAsync();
        foreach (var d in _dirs) try { Directory.Delete(d, recursive: true); } catch { }
    }
}

/// <summary>La configurazione contiene identità e chiave di gruppo: perderla vuol dire riabbinare tutti i PC.</summary>
public class ConfigStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "varco-test-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("")]
    [InlineData("\0\0\0\0\0\0\0\0")]
    [InlineData("null")]
    [InlineData("{ \"MachineId\": ")]
    public void Unreadable_file_is_restored_from_the_copy(string content)
    {
        var store = new ConfigStore(_dir);
        store.Update(c => { c.GroupKey = GroupKey.Generate(); c.KnownPeers.Add(new KnownPeer { Id = Guid.NewGuid(), Name = "B" }); }, immediate: true);
        var saved = store.Current;

        File.WriteAllText(store.FilePath, content);
        var back = new ConfigStore(_dir);
        Assert.Equal(saved.MachineId, back.Current.MachineId);
        Assert.Equal(saved.GroupKey, back.Current.GroupKey);
        Assert.Equal("B", Assert.Single(back.Current.KnownPeers).Name);
        Assert.Equal(content, File.ReadAllText(store.FilePath + ".guasto"));
        // Il file principale è di nuovo buono.
        File.Delete(store.BackupPath);
        Assert.Equal(saved.MachineId, new ConfigStore(_dir).Current.MachineId);
    }

    [Fact]
    public void Deleting_the_file_still_starts_from_scratch()
    {
        var store = new ConfigStore(_dir);
        var id = store.Current.MachineId;
        File.Delete(store.FilePath);
        Assert.NotEqual(id, new ConfigStore(_dir).Current.MachineId);
    }

    [Fact]
    public void File_locked_for_a_moment_is_not_replaced()
    {
        var store = new ConfigStore(_dir);
        var id = store.Current.MachineId;
        File.Delete(store.BackupPath);
        var locked = new FileStream(store.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        // Un thread suo, non un Task: con i test in parallelo il pool può essere occupato e il file restava bloccato oltre
        // il secondo in cui ConfigStore riprova (visto su GitHub).
        var release = new Thread(() => { Thread.Sleep(250); locked.Dispose(); }) { IsBackground = true };
        release.Start();
        Assert.Equal(id, new ConfigStore(_dir).Current.MachineId);
        release.Join();
    }

    [Fact]
    public void Copy_is_as_private_as_the_original()
    {
        var store = new ConfigStore(_dir);
        if (OperatingSystem.IsWindows()) return; // lì vale l'ACL, uguale per i due file
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(store.BackupPath));
        Assert.Equal(File.GetUnixFileMode(store.FilePath), File.GetUnixFileMode(store.BackupPath));
    }

    [Fact]
    public async Task Readers_never_see_a_list_change_under_them()
    {
        var store = new ConfigStore(_dir);
        for (var i = 0; i < 50; i++) store.Update(c => c.KnownPeers.Add(new KnownPeer { Id = Guid.NewGuid() }));
        using var stop = new CancellationTokenSource();
        var writer = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
                store.Update(c => { c.KnownPeers.RemoveAt(0); c.KnownPeers.Add(new KnownPeer { Id = Guid.NewGuid() }); });
        });
        var until = Environment.TickCount64 + 500;
        while (Environment.TickCount64 < until) Assert.Equal(50, store.Current.KnownPeers.Select(p => p.Id).ToHashSet().Count);
        stop.Cancel();
        await writer;
    }

    [Fact]
    public void Failed_change_leaves_the_configuration_as_it_was()
    {
        var store = new ConfigStore(_dir);
        var before = store.Current;
        Assert.Throws<InvalidOperationException>(() => store.Update(c => { c.MachineName = "a metà"; throw new InvalidOperationException(); }));
        Assert.Same(before, store.Current);
        Assert.NotEqual("a metà", store.Current.MachineName);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }
}

public class LogWriterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("varco-test-").FullName;
    private string LogPath => Path.Combine(_dir, "agent.log");

    [Fact]
    public async Task Every_line_arrives_once_and_in_order_for_each_thread()
    {
        var log = new LogWriter(LogPath);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(t => Task.Run(() =>
        {
            for (var i = 0; i < 500; i++) log.Add($"{t} {i}", console: false);
        })));
        log.Flush();
        var lines = File.ReadAllLines(LogPath).Select(l => l.Split(' ')).ToList();
        Assert.Equal(2000, lines.Count);
        for (var t = 0; t < 4; t++)
            Assert.Equal(Enumerable.Range(0, 500), lines.Where(l => l[0] == t.ToString()).Select(l => int.Parse(l[1])));
    }

    [Fact]
    public async Task Lines_reach_the_file_without_an_explicit_flush()
    {
        new LogWriter(LogPath).Add("ciao", console: false);
        var until = Environment.TickCount64 + 5000;
        while (!(File.Exists(LogPath) && new FileInfo(LogPath).Length > 0) && Environment.TickCount64 < until) await Task.Delay(20);
        Assert.Equal("ciao", Assert.Single(File.ReadAllLines(LogPath)));
    }

    [Fact]
    public void Old_file_is_kept_aside_when_too_big()
    {
        var log = new LogWriter(LogPath) { MaxBytes = 10 };
        log.Add("una riga più lunga di dieci byte", console: false);
        log.Flush();
        log.Add("nuova", console: false);
        log.Flush();
        Assert.Equal("nuova", Assert.Single(File.ReadAllLines(LogPath)));
        Assert.Single(File.ReadAllLines(LogPath + ".1"));
    }

    [Fact]
    public async Task Lines_written_while_the_file_is_locked_are_not_lost()
    {
        var log = new LogWriter(LogPath);
        using (new FileStream(LogPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            log.Add("prima", console: false);
            log.Flush(); // rinuncia dopo qualche tentativo, ma la riga resta in attesa
            log.Add("seconda", console: false);
            log.Flush();
        }
        // Arrivano da sole, senza che qualcuno scriva altro.
        var until = Environment.TickCount64 + 10_000;
        while (new FileInfo(LogPath).Length == 0 && Environment.TickCount64 < until) await Task.Delay(50);
        log.Flush();
        Assert.Equal(["prima", "seconda"], File.ReadAllLines(LogPath));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }
}
