using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Varco.Core.Crypto;
using Varco.Core.Protocol;

namespace Varco.Core.Net;

/// <summary>
/// Una connessione cifrata e autenticata verso un altro PC.
/// Ha un heartbeat applicativo: se per <c>timeoutMs</c> non arriva nulla la connessione viene chiusa
/// (non ci si fida del keepalive TCP, che su una connessione "mezza aperta" impiega minuti).
/// </summary>
public sealed class PeerConnection : IAsyncDisposable
{
    /// <summary>Null per le connessioni tramite un altro PC (vedi <see cref="RelayTunnel"/>).</summary>
    private readonly Socket? _socket;
    private readonly Stream _stream;
    private readonly FrameCipher _cipher;
    private readonly Channel<byte[]> _outbox = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    // Dati voluminosi (appunti): un pezzo per scrittura, dopo i messaggi normali, così un'immagine copiata non rallenta il mouse.
    // In coda ci sono i messaggi, codificati solo al momento dell'invio: con tre PC collegati i dati restano in memoria una volta sola.
    private readonly System.Collections.Concurrent.ConcurrentQueue<ClipChunk> _bulk = new();
    /// <summary>Quanti dati voluminosi possono essere in viaggio (vedi <see cref="BulkWindow"/>).</summary>
    private readonly BulkWindow _window = new();
    /// <summary>Segnaposto nell'outbox: "c'è qualcosa in <see cref="_bulk"/>". Mai inviato.</summary>
    private static readonly byte[] BulkReady = new byte[0];
    // Audio verso il PC centrale: solo gli ultimi pacchetti. Se la rete si blocca, alla ripresa partono quelli recenti
    // invece di secondi di audio vecchio (che il centrale butterebbe comunque per non accumulare ritardo).
    private readonly System.Collections.Concurrent.ConcurrentQueue<byte[]> _audio = new();
    /// <summary>Segnaposto nell'outbox: "c'è qualcosa in <see cref="_audio"/>". Mai inviato.</summary>
    private static readonly byte[] AudioReady = new byte[0];
    /// <summary>Pacchetti audio in coda al massimo (20 ms l'uno).</summary>
    private const int MaxAudioQueue = 10;
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<string> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly int _intervalMs;
    private readonly int _timeoutMs;
    private long _lastReceived;
    private long _lastSent;
    private long _lastInput = long.MinValue / 2;
    private long _lastPing;
    private int _closing;
    private readonly SocketQos? _qos;

    // Mentre si usa il mouse su questo collegamento si manda un ping ogni ActivePingMs:
    //  • la scheda Wi-Fi in risparmio energetico non si "addormenta" e non consegna i movimenti a raffiche;
    //  • se un pacchetto si perde, il traffico continuo fa partire subito la ritrasmissione TCP invece di aspettare centinaia di ms.
    private const int ActivePingMs = 20;
    private const int ActiveWindowMs = 30_000;
    private const int StatsEveryMs = 10_000;
    private readonly object _statsGate = new();
    private int _rttCount, _rttSlow;
    private double _rttSum, _rttMax;
    private long _lastStats = Environment.TickCount64;

    public Guid PeerId { get; }
    public string PeerName { get; }
    public int PeerListenPort { get; }

    /// <summary>
    /// I file da questo PC li chiediamo con la richiamata: la connessione diretta verso di lui non è riuscita
    /// (firewall), inutile riprovarla a ogni file. Vale finché dura questa connessione.
    /// </summary>
    internal bool FilesNeedDialBack { get; set; }
    /// <summary>Indirizzo dell'altro PC; per le connessioni tramite un altro PC, quello del PC tramite.</summary>
    public IPEndPoint RemoteEndPoint { get; }
    /// <summary>Connessione tramite un altro PC: la connessione con lui (null = diretta).</summary>
    public PeerConnection? Via { get; }
    public bool IsRelayed => Via is not null;
    /// <summary>Id del PC che ha aperto la connessione (serve a risolvere connessioni doppie in modo deterministico).</summary>
    public Guid InitiatorId { get; }
    public long EstablishedAt { get; } = Environment.TickCount64;
    public DateTime EstablishedUtc { get; } = DateTime.UtcNow;
    /// <summary>Indirizzo di questo PC usato dalla connessione (dice se passa dal cavo o dal Wi-Fi).</summary>
    public IPEndPoint? LocalEndPoint { get; }
    public byte[] SessionId { get; }
    /// <summary>Chiave di gruppo con cui è nata la connessione: può essere una chiave sostituita (PC rimasto spento a un cambio).</summary>
    public byte[] GroupKey { get; }
    public double RttMs { get; private set; } = -1;

    /// <summary>Messaggi applicativi ricevuti (Ping/Pong sono gestiti internamente).</summary>
    public event Action<PeerConnection, Message>? MessageReceived;

    /// <summary>Completata con il motivo della chiusura.</summary>
    public Task<string> Closed => _closed.Task;

    internal PeerConnection(Socket socket, NetworkStream stream, HandshakeResult hs, Guid initiatorId, int intervalMs, int timeoutMs)
        : this(socket, stream, hs, initiatorId, intervalMs, timeoutMs, via: null)
    {
    }

    /// <summary>Connessione tramite un altro PC, sopra un tunnel di inoltro.</summary>
    internal PeerConnection(RelayTunnel tunnel, HandshakeResult hs, Guid initiatorId, int intervalMs, int timeoutMs)
        : this(null, tunnel, hs, initiatorId, intervalMs, timeoutMs, via: tunnel.Carrier)
    {
    }

    private PeerConnection(Socket? socket, Stream stream, HandshakeResult hs, Guid initiatorId, int intervalMs, int timeoutMs, PeerConnection? via)
    {
        _socket = socket;
        _stream = stream;
        Via = via;
        _cipher = hs.Cipher;
        PeerId = hs.PeerId;
        PeerName = hs.PeerName;
        PeerListenPort = hs.PeerListenPort;
        InitiatorId = initiatorId;
        SessionId = hs.SessionId;
        GroupKey = hs.GroupKey;
        RemoteEndPoint = socket is not null ? (IPEndPoint)socket.RemoteEndPoint! : via!.RemoteEndPoint;
        LocalEndPoint = socket?.LocalEndPoint as IPEndPoint;
        _intervalMs = intervalMs;
        _timeoutMs = timeoutMs;
        _lastReceived = _lastSent = Environment.TickCount64;
        _qos = socket is null ? null : SocketQos.TryApply(socket);
    }

    /// <summary>Avvia lettura, scrittura e heartbeat. Va chiamato dopo aver agganciato gli eventi.</summary>
    internal void Start()
    {
        _ = Task.Run(ReadLoop);
        _ = Task.Run(WriteLoop);
        _ = Task.Run(HeartbeatLoop);
    }

    public void Send(Message m)
    {
        if (_closing != 0) return;
        if (IsInput(m)) Volatile.Write(ref _lastInput, Environment.TickCount64);
        if (m is ClipChunk chunk)
        {
            // Il primo pezzo di nuovi appunti rende inutile il resto di quelli vecchi ancora in coda.
            if (chunk.Offset == 0) _bulk.Clear();
            _bulk.Enqueue(chunk);
            _outbox.Writer.TryWrite(BulkReady);
            return;
        }
        if (m is AudioFrame)
        {
            _audio.Enqueue(MessageCodec.Encode(m));
            while (_audio.Count > MaxAudioQueue && _audio.TryDequeue(out _)) { }
            _outbox.Writer.TryWrite(AudioReady);
            return;
        }
        _outbox.Writer.TryWrite(MessageCodec.Encode(m));
    }

    private static bool IsInput(Message m) => m is MouseMove or MouseButtonMsg or MouseWheel or KeyMsg or Enter;

    internal bool InputActive => Environment.TickCount64 - Volatile.Read(ref _lastInput) < ActiveWindowMs;

    /// <summary>
    /// Il mouse è in uso su questo collegamento o su quello che lo trasporta: i dati voluminosi lasciano libera la rete.
    /// </summary>
    private bool PointerNeedsRoom => InputActive || Via is { InputActive: true };

    private void OnPong(long timestamp)
    {
        var ms = (Stopwatch.GetTimestamp() - timestamp) * 1000.0 / Stopwatch.Frequency;
        if (!_window.Acknowledge(timestamp, ms))
        {
            _window.ObserveRtt(ms);
            RecordRtt(ms);
        }
        // Un pezzo è arrivato: c'è posto per il prossimo.
        else if (!_bulk.IsEmpty) _outbox.Writer.TryWrite(BulkReady);
    }

    private void RecordRtt(double ms)
    {
        RttMs = ms;
        if (!InputActive) return;
        lock (_statsGate)
        {
            _rttCount++;
            _rttSum += ms;
            if (ms > _rttMax) _rttMax = ms;
            if (ms > 50) _rttSlow++;
        }
    }

    private void MaybeLogStats(long now)
    {
        if (now - _lastStats < StatsEveryMs) return;
        _lastStats = now;
        lock (_statsGate)
        {
            if (_rttCount > 0)
                Log.Info($"Latenza con {PeerName}: media {_rttSum / _rttCount:0.0} ms, massima {_rttMax:0} ms, " +
                         $"oltre 50 ms {_rttSlow} su {_rttCount}");
            _rttCount = _rttSlow = 0;
            _rttSum = _rttMax = 0;
        }
    }

    public void Close(string reason)
    {
        if (Interlocked.Exchange(ref _closing, 1) != 0) return;
        _outbox.Writer.TryComplete();
        _cts.Cancel();
        _qos?.Dispose();
        if (_socket is not null)
        {
            try { _socket.Shutdown(SocketShutdown.Both); } catch { }
            try { _socket.Close(0); } catch { }
        }
        else
        {
            try { _stream.Dispose(); } catch { }
        }
        _cipher.Dispose();
        _closed.TrySetResult(reason);
    }

    private async Task ReadLoop()
    {
        try
        {
            // Dopo l'handshake nessuno legge più direttamente da _stream, quindi non si perdono byte.
            var input = new FrameReader(_stream, 64 * 1024);
            while (!_cts.IsCancellationRequested)
            {
                var frame = await input.ReadAsync(_cts.Token).ConfigureAwait(false);
                Volatile.Write(ref _lastReceived, Environment.TickCount64);
                var msg = MessageCodec.Decode(_cipher.OpenInPlace(frame));
                switch (msg)
                {
                    case null: break;
                    case Ping p: Send(new Pong(p.Timestamp)); break;
                    case Pong p: OnPong(p.Timestamp); break;
                    default:
                        if (IsInput(msg)) Volatile.Write(ref _lastInput, Environment.TickCount64);
                        try { MessageReceived?.Invoke(this, msg); }
                        catch (Exception ex) { Log.Error($"Errore gestendo {msg.GetType().Name} da {PeerName}", ex); }
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Close(_closing != 0 ? "chiusa" : $"lettura: {ex.GetType().Name}");
        }
    }

    private async Task WriteLoop()
    {
        // Tutti i messaggi già in coda (es. un Pong e un movimento) partono con una sola scrittura, quindi in un solo pacchetto:
        // sul Wi-Fi ogni pacchetto in meno è tempo d'antenna in meno. Nessuna attesa: si manda solo ciò che è già pronto.
        var reader = _outbox.Reader;
        var batch = new System.Buffers.ArrayBufferWriter<byte>(512);
        try
        {
            while (await reader.WaitToReadAsync(_cts.Token).ConfigureAwait(false))
            {
                batch.ResetWrittenCount();
                while (batch.WrittenCount < 64 * 1024 && reader.TryRead(out var plain))
                {
                    if (ReferenceEquals(plain, BulkReady)) continue;
                    if (ReferenceEquals(plain, AudioReady))
                    {
                        while (_audio.TryDequeue(out var sound)) Framing.AppendSealed(batch, _cipher, sound);
                    }
                    else Framing.AppendSealed(batch, _cipher, plain);
                }
                // Al massimo un pezzo voluminoso per scrittura, e solo se la rete ha già consegnato quelli prima: altrimenti
                // ci risveglia la conferma. Se ne restano, ci si risveglia per il prossimo.
                if (!_bulk.IsEmpty && _window.HasRoom(PointerNeedsRoom) && _bulk.TryDequeue(out var chunk))
                {
                    AppendChunk(batch, chunk);
                    if (!_bulk.IsEmpty) _outbox.Writer.TryWrite(BulkReady);
                }
                if (batch.WrittenCount == 0) continue;
                await _stream.WriteAsync(batch.WrittenMemory, _cts.Token).ConfigureAwait(false);
                Volatile.Write(ref _lastSent, Environment.TickCount64);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Close($"scrittura: {ex.GetType().Name}");
        }
    }

    /// <summary>Un pezzo di appunti seguito da un ping: il pong dice che è arrivato (tutte le versioni rispondono ai ping).</summary>
    private void AppendChunk(System.Buffers.ArrayBufferWriter<byte> batch, ClipChunk chunk)
    {
        Span<byte> header = stackalloc byte[MessageCodec.ClipChunkHeader];
        MessageCodec.WriteClipChunkHeader(header, chunk);
        Framing.AppendSealed(batch, _cipher, header, chunk.Data);
        var mark = _window.Sent(chunk.Data.Length, Stopwatch.GetTimestamp());
        Framing.AppendSealed(batch, _cipher, MessageCodec.Encode(new Ping(mark)));
    }

    private async Task HeartbeatLoop()
    {
        var idleTick = Math.Max(50, _intervalMs / 2);
        var lastTick = Environment.TickCount64;
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var active = InputActive;
                var tick = active ? ActivePingMs / 2 : idleTick;
                await Task.Delay(tick, _cts.Token).ConfigureAwait(false);
                var now = Environment.TickCount64;
                // Svegliati molto in ritardo: era fermo questo PC (processo o thread pool bloccati, CPU satura), non
                // l'altro. Le sue risposte possono essere già arrivate e aspettare la lettura nel socket: il tempo in
                // cui qui non girava niente non conta come silenzio dell'altro PC. Senza questo, alla ripresa si chiudeva
                // una connessione sana, perdendo i messaggi appena arrivati e non ancora letti.
                var cur = Volatile.Read(ref _lastReceived);
                var excused = ExcuseStall(cur, now, lastTick, tick, _intervalMs);
                lastTick = now;
                // Se intanto il loop di lettura ha aggiornato l'ultima ricezione, vale la sua.
                if (excused != cur) Interlocked.CompareExchange(ref _lastReceived, excused, cur);
                if (now - Volatile.Read(ref _lastReceived) > _timeoutMs && !DataWaiting())
                {
                    Close($"nessuna risposta da {_timeoutMs} ms");
                    return;
                }
                var due = active ? now - _lastPing >= ActivePingMs : now - Volatile.Read(ref _lastSent) >= _intervalMs;
                if (due)
                {
                    _lastPing = now;
                    Send(new Ping(Stopwatch.GetTimestamp()));
                }
                if (active) MaybeLogStats(now);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// L'ultima ricezione da usare per il timeout: se il controllo si è svegliato in ritardo di più di un intervallo
    /// (<paramref name="now"/> − <paramref name="lastTick"/> − <paramref name="tick"/>), quel ritardo era di questo PC
    /// e non conta come silenzio dell'altro. Mai oltre <paramref name="now"/>.
    /// </summary>
    internal static long ExcuseStall(long lastReceived, long now, long lastTick, int tick, int intervalMs)
    {
        var stalled = now - lastTick - tick;
        return stalled > intervalMs ? Math.Min(now, lastReceived + stalled) : lastReceived;
    }

    /// <summary>Ci sono byte arrivati e non ancora letti: l'altro PC è vivo, è la lettura qui a essere in ritardo.</summary>
    private bool DataWaiting()
    {
        try { return _socket is { } s && s.Available > 0; }
        catch { return false; }
    }

    public ValueTask DisposeAsync()
    {
        Close("dispose");
        return ValueTask.CompletedTask;
    }

    public override string ToString() => Via is { } v ? $"{PeerName} (tramite {v.PeerName})" : $"{PeerName} ({RemoteEndPoint})";
}
