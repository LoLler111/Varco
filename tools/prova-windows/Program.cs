using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using Varco.Core;
using Varco.Core.Clipboard;
using Varco.Core.Config;
using Varco.Core.Control;
using Varco.Core.Crypto;
using Varco.Core.Input;
using Varco.Core.Net;
using Varco.Core.Protocol;

if (args[0] == "ctl")
{
    var req = new ControlRequest { Cmd = args[1] };
    if (args.Length > 2) req.Enabled = bool.Parse(args[2]);
    var r = await ControlClient.SendAsync(req, 5000);
    if (args[1] == "exportLogs") { File.WriteAllBytes("log-esportati.zip", r.Zip!); Console.WriteLine($"zip {r.Zip!.Length}"); return 0; }
    Console.WriteLine(JsonSerializer.Serialize(r));
    return r.Ok ? 0 : 1;
}
if (args[0] == "misure") { await Misure(); return 0; }

// ── peer <etichetta>: si collega all'agent installato come un altro PC del gruppo ──
timeBeginPeriod(1);
var label = args[1];
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine($"{(ok ? "OK  " : "NO  ")} [{label}] {what}"); if (!ok) failures++; }
Console.WriteLine($"[{label}] sessione {Process.GetCurrentProcess().SessionId}, sessione console {WTSGetActiveConsoleSessionId()}");

var keyText = (await ControlClient.SendAsync(new ControlRequest { Cmd = "getKey" }, 5000)).Key!;
GroupKey.TryParse(keyText, out var key);
await Fase("rete libera", 0);
await Fase("rete da 4 MB/s", 4_000_000);
return failures;

async Task Fase(string rete, int rate)
{
    var port = rate == 0 ? 47800 : Proxy(47800, rate);
    await using var n = new NetworkNode(Guid.NewGuid(), "PC-Prova", key, new NodeOptions { TcpPort = 0, DiscoveryPort = 0, ManualAddresses = [$"127.0.0.1:{port}"] });
    var clipboard = new FakeClipboard();
    var sync = new ClipboardSync(n, clipboard, () => true, () => true);
    var agent = new TaskCompletionSource<Guid>();
    var ready = new TaskCompletionSource();
    n.PeerConnected += c => { sync.OnPeerConnected(c.PeerId); agent.TrySetResult(c.PeerId); };
    n.MessageReceived += (id, m) => { sync.OnMessage(id, m); if (m is Capabilities) ready.TrySetResult(); };
    n.Start();
    Guid peer;
    try { peer = await agent.Task.WaitAsync(TimeSpan.FromSeconds(15)); await ready.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
    catch (TimeoutException) { Check(false, $"{rete}: collegamento con l'agent"); return; }
    Check(true, $"{rete}: collegato all'agent");
    await Task.Delay(500);

    // Mouse: si entra dal bordo sinistro e si sposta il cursore vero, misurando dall'invio al movimento sullo schermo.
    n.Send(peer, new Enter(Edge.Left, 0.5f));
    await Task.Delay(300);
    for (var i = 0; i < 10; i++) { n.Send(peer, new MouseMove(30, 0)); await Task.Delay(10); }
    await Task.Delay(300);
    var dx = 10;
    async Task<double?> Move()
    {
        GetCursorPos(out var before);
        dx = -dx;
        var t = Stopwatch.GetTimestamp();
        n.Send(peer, new MouseMove(dx, 0));
        while (Stopwatch.GetElapsedTime(t).TotalSeconds < 8)
        {
            GetCursorPos(out var now);
            if (now.X != before.X) return Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            await Task.Delay(1);
        }
        return null;
    }
    var idle = new List<double>();
    for (var i = 0; i < 100; i++) { if (await Move() is { } ms) idle.Add(ms); else { idle.Clear(); break; } await Task.Delay(5); }
    Check(idle.Count == 100, $"{rete}: il cursore di Windows si muove. {P(idle)}");
    if (idle.Count == 0) return;

    // Appunti dal PC di prova a Windows, mentre il mouse si muove.
    var dib = Dib(1);
    var lat = new List<double>();
    var sw = Stopwatch.StartNew();
    clipboard.Copy(new ClipContent([new ClipFormat("CF_DIB", dib)]));
    double? arrived = null;
    while (sw.Elapsed.TotalSeconds < 40 && arrived is null)
    {
        if (await Move() is { } ms) lat.Add(ms);
        if (GetClipboardSequenceNumber() is var seq && seq != FakeClipboard.LastSeen) { FakeClipboard.LastSeen = seq; if (Same(ReadDib(), dib)) arrived = sw.Elapsed.TotalSeconds; }
        await Task.Delay(5);
    }
    Check(arrived is not null, $"{rete}: immagine da 12 MB arrivata negli appunti di Windows in {arrived:0.0} s, identica");
    Console.WriteLine($"      [{label}] {rete}: ritardo del cursore mentre arriva l'immagine: {P(lat)}");

    // Appunti da Windows al PC di prova: la latenza dei ping dice quanto l'agent fa aspettare i suoi messaggi.
    await Task.Delay(1500);
    var other = Dib(2);
    var rtt = new List<double>();
    sw.Restart();
    WriteDib(other);
    FakeClipboard.LastSeen = GetClipboardSequenceNumber();
    double? got = null;
    while (sw.Elapsed.TotalSeconds < 40 && got is null)
    {
        n.Send(peer, new MouseMove(dx = -dx, 0)); // il mouse è in uso
        await Task.Delay(10);
        rtt.Add(n.GetStatus().First(s => s.Id == peer).RttMs);
        if (clipboard.Last?.Formats.FirstOrDefault(f => f.Name == "CF_DIB") is { } f && Same(f.Data, other)) got = sw.Elapsed.TotalSeconds;
    }
    Check(got is not null, $"{rete}: immagine copiata su Windows arrivata al PC di prova in {got:0.0} s, identica");
    Console.WriteLine($"      [{label}] {rete}: latenza dell'agent mentre manda l'immagine: {P(rtt)}");
    n.Send(peer, new Leave());
    await Task.Delay(300);
    Check(n.IsConnected(peer), $"{rete}: ancora collegati alla fine");
}

static string P(List<double> v)
{
    if (v.Count == 0) return "nessuna misura";
    v.Sort();
    return $"tipico {v[v.Count / 2]:0.0} ms, 95% entro {v[(int)(v.Count * .95)]:0.0} ms, massimo {v[^1]:0.0} ms ({v.Count} misure)";
}

/// Le misure già fatte su Linux: appunti su rete veloce, costo di un movimento, file, log.
static async Task Misure()
{
    GroupKey.TryParse(GroupKey.Generate(), out var key);
    NetworkNode New(string name, params string[] manual) => new(Guid.NewGuid(), name, key, new NodeOptions { TcpPort = 0, DiscoveryPort = 0, ManualAddresses = manual });
    await using var b = New("B");
    await using var a = New("A", $"127.0.0.1:{b.ListenPort}");
    var clip = new TaskCompletionSource(); var moves = 0; const int clipSize = 64 << 20; const long size = 1L << 30;
    b.MessageReceived += (_, m) => { if (m is MouseMove) Interlocked.Increment(ref moves); else if (m is ClipChunk c && c.Offset + c.Data.Length == clipSize) clip.TrySetResult(); };
    b.FileProvider = (_, _, _, _) => (new Zeros(size), size, null);
    a.Start(); b.Start();
    while (!a.IsConnected(b.Me.Id) || !b.IsConnected(a.Me.Id)) await Task.Delay(20);

    async Task Moves(int count) { moves = 0; for (var i = 0; i < count; i++) { a.Send(b.Me.Id, new MouseMove(i, 1)); while (Volatile.Read(ref moves) < i - 200) await Task.Yield(); } while (Volatile.Read(ref moves) < count) await Task.Yield(); }
    await Moves(30000);
    var al = GC.GetTotalAllocatedBytes(true); await Moves(100000);
    Console.WriteLine($"movimento del mouse: {(GC.GetTotalAllocatedBytes(true) - al) / 100000} byte allocati");

    var wire = new byte[clipSize]; new Random(1).NextBytes(wire);
    var sw = Stopwatch.StartNew(); foreach (var c in ClipboardSync.Chunks(5, wire)) a.Send(b.Me.Id, c);
    await clip.Task; Console.WriteLine($"appunti 64 MB, rete veloce, mouse in uso: {64 / sw.Elapsed.TotalSeconds:0} MB/s");

    for (var r = 0; r < 3; r++)
    {
        al = GC.GetTotalAllocatedBytes(true); sw.Restart(); long got = 0; var buf = new byte[128 * 1024];
        await using (var f = await a.OpenFileAsync(b.Me.Id, Guid.NewGuid(), 0, 0, default)) { int k; while ((k = await f.ReadAsync(buf)) > 0) got += k; }
        Console.WriteLine($"file 1 GB: {got / 1048576.0 / sw.Elapsed.TotalSeconds:0} MB/s, {(GC.GetTotalAllocatedBytes(true) - al) / 1048576} MB allocati");
    }
    Log.Init(Directory.CreateTempSubdirectory().FullName, "x.log"); var v = new List<double>();
    for (var i = 0; i < 3000; i++) { var t = Stopwatch.GetTimestamp(); Log.Info("riga di prova"); v.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds * 1000); }
    v.Sort(); Console.WriteLine($"Log.Info: tipico {v[1500]:0.0} us, 95% entro {v[2850]:0.0} us, 99,9% entro {v[2997]:0.0} us");
}

static byte[] Dib(int seed)
{
    const int w = 2000, h = 1500;
    var d = new byte[40 + w * h * 4];
    new Random(seed).NextBytes(d);
    d.AsSpan(0, 40).Clear();
    BitConverter.TryWriteBytes(d.AsSpan(0), 40); BitConverter.TryWriteBytes(d.AsSpan(4), w); BitConverter.TryWriteBytes(d.AsSpan(8), h);
    BitConverter.TryWriteBytes(d.AsSpan(12), (short)1); BitConverter.TryWriteBytes(d.AsSpan(14), (short)32); BitConverter.TryWriteBytes(d.AsSpan(20), w * h * 4);
    return d;
}

static bool Same(byte[]? got, byte[] want) => got is not null && got.Length >= want.Length && got.AsSpan(0, want.Length).SequenceEqual(want);

static bool Open(IntPtr hwnd) { for (var i = 0; i < 100; i++) { if (OpenClipboard(hwnd)) return true; Thread.Sleep(10); } return false; }

static byte[]? ReadDib()
{
    if (!Open(0)) return null;
    try
    {
        var h = GetClipboardData(8); if (h == 0) return null;
        var data = new byte[(int)GlobalSize(h)]; var p = GlobalLock(h); Marshal.Copy(p, data, 0, data.Length); GlobalUnlock(h); return data;
    }
    finally { CloseClipboard(); }
}

static void WriteDib(byte[] data)
{
    var wnd = CreateWindowExW(0, "STATIC", null, 0, 0, 0, 0, 0, -3, 0, 0, 0);
    if (!Open(wnd)) throw new("appunti occupati");
    EmptyClipboard();
    var h = GlobalAlloc(2, (nuint)data.Length); Marshal.Copy(data, 0, GlobalLock(h), data.Length); GlobalUnlock(h);
    if (SetClipboardData(8, h) == 0) throw new($"SetClipboardData {Marshal.GetLastWin32Error()}");
    CloseClipboard(); DestroyWindow(wnd);
}

/// Rete lenta: inoltra al massimo quei byte al secondo in ogni direzione.
static int Proxy(int target, int rate)
{
    var l = new TcpListener(IPAddress.Loopback, 0); l.Server.ReceiveBufferSize = 32 * 1024; l.Start();
    _ = Task.Run(async () =>
    {
        while (true)
        {
            var s = await l.AcceptSocketAsync(); s.NoDelay = true;
            var t = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true, ReceiveBufferSize = 32 * 1024 };
            await t.ConnectAsync(IPAddress.Loopback, target); Pump(s, t, rate); Pump(t, s, rate);
        }
    });
    return ((IPEndPoint)l.LocalEndpoint).Port;
}

static void Pump(Socket a, Socket b, int rate) => new Thread(() =>
{
    var buf = new byte[8192]; double free = 0; var clock = Stopwatch.StartNew();
    try
    {
        while (true)
        {
            var n = a.Receive(buf); if (n == 0) break;
            var now = clock.Elapsed.TotalSeconds;
            free = Math.Max(free, now - 0.005) + (double)n / rate; // fino a 5 ms di credito: i timer di Windows non sono precisi
            var w = free - now; if (w > 0.001) Thread.Sleep(TimeSpan.FromSeconds(w));
            b.Send(buf, n, SocketFlags.None);
        }
    }
    catch { }
    a.Dispose(); b.Dispose();
}) { IsBackground = true }.Start();

[DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
[DllImport("kernel32.dll")] static extern uint WTSGetActiveConsoleSessionId();
[DllImport("user32.dll")] static extern bool GetCursorPos(out Pt p);
[DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
[DllImport("user32.dll", SetLastError = true)] static extern bool OpenClipboard(IntPtr h);
[DllImport("user32.dll")] static extern bool CloseClipboard();
[DllImport("user32.dll")] static extern bool EmptyClipboard();
[DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint f);
[DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetClipboardData(uint f, IntPtr h);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(uint ex, string cls, string? name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
[DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
[DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags, nuint size);
[DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr h);
[DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr h);
[DllImport("kernel32.dll")] static extern nuint GlobalSize(IntPtr h);

struct Pt { public int X, Y; }

sealed class FakeClipboard : IClipboardPlatform
{
    public static uint LastSeen;
    public event Action<ClipContent>? LocalChanged;
    public volatile ClipContent? Last;
    public void SetContent(ClipContent content) => Last = content;
    public void Copy(ClipContent c) => LocalChanged?.Invoke(c);
}

sealed class Zeros(long size) : Stream
{
    private long _left = size;
    public override int Read(byte[] b, int o, int c) => Read(b.AsSpan(o, c));
    public override int Read(Span<byte> b) { var n = (int)Math.Min(b.Length, _left); _left -= n; return n; }
    public override ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken ct = default) => ValueTask.FromResult(Read(b.Span));
    public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
    public override long Length => 0; public override long Position { get => 0; set { } }
    public override void Flush() { }
    public override long Seek(long o, SeekOrigin s) => 0;
    public override void SetLength(long v) { }
    public override void Write(byte[] b, int o, int c) { }
}
