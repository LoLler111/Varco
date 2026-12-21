using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Varco.Core.Crypto;

namespace Varco.Core.Files;

/// <summary>Apre un elemento di un'offerta locale: (dati dalla posizione richiesta, byte rimanenti, errore).</summary>
public delegate (Stream? Data, long Length, string? Error) FileOpener(Guid peer, Guid offerId, int index, long offset);

/// <summary>
/// Trasferimento di un file su una connessione TCP dedicata, separata da quella di mouse e tastiera:
/// così un video da qualche GB non si mette in fila davanti ai movimenti del cursore.
///
///   client → server : "VRCF" 1                       (in chiaro: distingue dalle connessioni normali e dall'abbinamento)
///   handshake normale (chiave di gruppo, AES-GCM)
///   client → server : offerta(16) indice(int) posizione(long)
///   server → client : esito(byte: 0 ok, 1 errore) lunghezza(long) messaggio(string)
///   server → client : 0 + dati … poi 1 (fine) oppure 2 + messaggio (errore a metà)
///
/// Le versioni senza file (fino alla 0.5) non ricevono offerte, quindi non vengono mai contattate così.
///
/// Richiamata: se chi incolla non riesce a collegarsi (tipico: il portatile sul Wi-Fi "Pubblico" blocca le connessioni
/// in ingresso, ma la connessione di mouse e tastiera l'ha aperta lui), chiede sulla connessione normale
/// (<see cref="Protocol.FileDialBack"/>) che sia chi offre a collegarsi. Questo apre la TCP e manda "VRCD" 1 + token;
/// da lì il protocollo è identico, con chi incolla che fa sempre da client dell'handshake.
/// </summary>
public static class FileTransfer
{
    private static readonly byte[] Magic = [.. "VRCF"u8, 1];
    private static readonly byte[] DialBackMagic = [.. "VRCD"u8, 1];
    private const int ChunkSize = 64 * 1024;
    private const byte Data = 0, End = 1, Failed = 2;

    /// <summary>Senza traffico per così tanto il trasferimento si considera morto.</summary>
    public static int IdleTimeoutMs { get; set; } = 30_000;

    public static bool IsFileFrame(byte[] frame) => frame.AsSpan().SequenceEqual(Magic);

    /// <summary>Primo frame di una richiamata per i file: restituisce il token che chi incolla aveva chiesto.</summary>
    public static bool TryReadDialBack(byte[] frame, out Guid token)
    {
        token = default;
        if (frame.Length != DialBackMagic.Length + 16 || !frame.AsSpan(0, DialBackMagic.Length).SequenceEqual(DialBackMagic)) return false;
        token = new Guid(frame.AsSpan(DialBackMagic.Length));
        return true;
    }

    // ───────────────────────────── lato di chi offre ─────────────────────────────

    /// <summary>
    /// Richiamata: si collega a chi incolla (<paramref name="ep"/>), si presenta con <paramref name="token"/> e poi serve
    /// il file come se la connessione l'avesse aperta lui. Solo per <paramref name="expectedPeer"/>.
    /// </summary>
    internal static async Task DialBackAsync(IPEndPoint ep, Guid token, LocalIdentity me, Guid expectedPeer, FileOpener? open,
        Func<Guid, int> throttleMs, int connectTimeoutMs, int handshakeTimeoutMs, CancellationToken ct)
    {
        await using var s = await ConnectAsync(ep, connectTimeoutMs, ct).ConfigureAwait(false);
        using (var t = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            t.CancelAfter(handshakeTimeoutMs);
            await Framing.WriteFrameAsync(s, [.. DialBackMagic, .. token.ToByteArray()], t.Token).ConfigureAwait(false);
        }
        await ServeAsync(s, me, open, throttleMs, handshakeTimeoutMs, ct, expectedPeer).ConfigureAwait(false);
    }

    /// <param name="throttleMs">Pausa dopo ogni pezzo, in base a quanto il mouse verso quel PC ne risente.</param>
    internal static async Task ServeAsync(Stream s, LocalIdentity me, FileOpener? open, Func<Guid, int> throttleMs,
        int handshakeTimeoutMs, CancellationToken ct, Guid? expectedPeer = null)
    {
        HandshakeResult hs;
        using (var h = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            h.CancelAfter(handshakeTimeoutMs);
            hs = await Handshake.RunServerAsync(s, me, h.Token).ConfigureAwait(false);
        }
        using var cipher = hs.Cipher;
        if (expectedPeer is { } peer && hs.PeerId != peer) throw new IOException("alla richiamata risponde un altro PC");

        var req = cipher.Open(await ReadFrame(s, ct).ConfigureAwait(false));
        if (req.Length != 16 + 4 + 8) throw new InvalidDataException("Richiesta file non valida");
        var offerId = new Guid(req.AsSpan(0, 16));
        var index = BinaryPrimitives.ReadInt32LittleEndian(req.AsSpan(16));
        var offset = BinaryPrimitives.ReadInt64LittleEndian(req.AsSpan(20));

        var (data, length, error) = open is null ? (null, 0, "condivisione file non attiva") : open(hs.PeerId, offerId, index, offset);
        await using (data)
        {
            await WriteFrame(s, cipher, Header(data is null ? (byte)1 : (byte)0, length, error ?? ""), ct).ConfigureAwait(false);
            if (data is null)
            {
                Log.Info($"File richiesto da {hs.PeerName} non disponibile: {error}");
                return;
            }

            Log.Info($"Invio di un file a {hs.PeerName} ({length / 1024} KB{(offset > 0 ? $", da {offset / 1024} KB" : "")})");
            // Un solo buffer per tutto il file: [lunghezza][tipo][dati][tag]. Il file si legge già al suo posto nel frame e si
            // cifra lì, senza creare array nuovi per ogni pezzo (erano 5 GB di memoria da riciclare per ogni GB copiato).
            var buf = new byte[4 + 1 + ChunkSize + FrameCipher.TagSize];
            using var idle = new IdleTimeout(ct);
            long sent = 0;
            while (true)
            {
                int n;
                try { n = await data.ReadAsync(buf.AsMemory(4 + 1, ChunkSize), ct).ConfigureAwait(false); }
                catch (IOException ex)
                {
                    await WriteFrame(s, cipher, [Failed, .. Encoding.UTF8.GetBytes(ex.Message)], ct).ConfigureAwait(false);
                    return;
                }
                if (n == 0) break;
                await idle.Run(static (t, a) => a.s.WriteAsync(SealChunk(a.cipher, a.buf, a.n), t), (s, cipher, buf, n), "l'altro PC non riceve")
                    .ConfigureAwait(false);
                sent += n;
                var pause = throttleMs(hs.PeerId);
                if (pause > 0) await Task.Delay(pause, ct).ConfigureAwait(false);
            }
            await WriteFrame(s, cipher, [End], ct).ConfigureAwait(false);
            Log.Info($"File inviato a {hs.PeerName} ({sent / 1024} KB)");
        }
    }

    /// <summary>Completa e cifra sul posto il frame con <paramref name="n"/> byte di dati già in <paramref name="buf"/> dalla posizione 5.</summary>
    private static ReadOnlyMemory<byte> SealChunk(FrameCipher cipher, byte[] buf, int n)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(buf, (uint)(1 + n + FrameCipher.TagSize));
        buf[4] = Data;
        cipher.SealInPlace(buf.AsSpan(4, 1 + n), buf.AsSpan(4 + 1 + n, FrameCipher.TagSize));
        return buf.AsMemory(0, 4 + 1 + n + FrameCipher.TagSize);
    }

    private static byte[] Header(byte status, long length, string message)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8);
        w.Write(status);
        w.Write(length);
        w.Write(message);
        w.Flush();
        return ms.ToArray();
    }

    // ───────────────────────────── lato di chi incolla ─────────────────────────────

    /// <summary>Si collega a <paramref name="ep"/> e chiede l'elemento <paramref name="index"/> dell'offerta. Lancia <see cref="IOException"/> se non disponibile.</summary>
    internal static async Task<RemoteFile> OpenAsync(IPEndPoint ep, LocalIdentity me, Guid expectedPeer, Guid offerId, int index, long offset,
        int connectTimeoutMs, int handshakeTimeoutMs, CancellationToken ct)
    {
        var stream = await ConnectAsync(ep, connectTimeoutMs, ct).ConfigureAwait(false);
        return await RequestAsync(stream, sendMagic: true, me, expectedPeer, offerId, index, offset, handshakeTimeoutMs, ct).ConfigureAwait(false);
    }

    /// <summary>Connessione TCP verso l'altro PC. Lancia <see cref="PeerUnreachableException"/> se non risponde (es. firewall).</summary>
    internal static async Task<NetworkStream> ConnectAsync(IPEndPoint ep, int connectTimeoutMs, CancellationToken ct)
    {
        var socket = new Socket(ep.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
            t.CancelAfter(connectTimeoutMs);
            await socket.ConnectAsync(ep, t.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            socket.Dispose();
            ct.ThrowIfCancellationRequested();
            throw new PeerUnreachableException($"impossibile raggiungere l'altro PC ({(ex is SocketException se ? se.SocketErrorCode.ToString() : "timeout")})", ex);
        }
        return new NetworkStream(socket, ownsSocket: true);
    }

    /// <summary>L'altro PC non accetta la connessione: si può provare a farsi richiamare.</summary>
    public sealed class PeerUnreachableException(string message, Exception? inner = null) : IOException(message, inner);

    /// <summary>
    /// Chiede l'elemento <paramref name="index"/> dell'offerta su una connessione già aperta (da noi, o dall'altro PC
    /// con una richiamata: in quel caso il "VRCF" non serve). Lo stream passa al <see cref="RemoteFile"/>.
    /// </summary>
    internal static async Task<RemoteFile> RequestAsync(Stream stream, bool sendMagic, LocalIdentity me, Guid expectedPeer, Guid offerId,
        int index, long offset, int handshakeTimeoutMs, CancellationToken ct)
    {
        try
        {
            HandshakeResult hs;
            using (var t = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                t.CancelAfter(handshakeTimeoutMs);
                if (sendMagic) await Framing.WriteFrameAsync(stream, Magic, t.Token).ConfigureAwait(false);
                hs = await Handshake.RunClientAsync(stream, me, t.Token).ConfigureAwait(false);
            }
            if (hs.PeerId != expectedPeer)
            {
                hs.Cipher.Dispose();
                throw new IOException("all'indirizzo risponde un altro PC");
            }

            var req = new byte[16 + 4 + 8];
            offerId.TryWriteBytes(req);
            BinaryPrimitives.WriteInt32LittleEndian(req.AsSpan(16), index);
            BinaryPrimitives.WriteInt64LittleEndian(req.AsSpan(20), offset);
            await WriteFrame(stream, hs.Cipher, req, ct).ConfigureAwait(false);

            var header = hs.Cipher.Open(await ReadFrame(stream, ct).ConfigureAwait(false));
            using var r = new BinaryReader(new MemoryStream(header), Encoding.UTF8);
            var status = r.ReadByte();
            var length = r.ReadInt64();
            var message = r.ReadString();
            if (status != 0)
            {
                hs.Cipher.Dispose();
                throw new IOException(message.Length > 0 ? message : "file non disponibile");
            }
            return new RemoteFile(stream, hs.Cipher, length);
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Il file in arrivo, da leggere in sequenza. <see cref="Length"/> = byte attesi dalla posizione richiesta.</summary>
    public sealed class RemoteFile : Stream
    {
        private readonly Stream _net;
        private readonly FrameReader _in;
        private readonly FrameCipher _cipher;
        // Mai rilasciato: una lettura può essere ancora in corso quando si chiude il file, e senza timer armato non trattiene nulla.
        private readonly IdleTimeout _idle = new(CancellationToken.None);
        /// <summary>Dati decifrati non ancora consegnati: stanno nel buffer di <see cref="_in"/>, validi fino al frame dopo.</summary>
        private ReadOnlyMemory<byte> _chunk;
        private long _received;
        private bool _ended;

        internal RemoteFile(Stream net, FrameCipher cipher, long length)
        {
            _net = net;
            _in = new FrameReader(net, 128 * 1024 + 64);
            _cipher = cipher;
            Length = length;
        }

        public override long Length { get; }
        public override long Position { get => _received; set => throw new NotSupportedException(); }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            while (_chunk.IsEmpty)
            {
                if (_ended || buffer.Length == 0) return 0;
                Memory<byte> sealedFrame;
                using (_idle.Link(ct))
                    sealedFrame = await _idle.Run(static (t, input) => input.ReadAsync(t), _in, "l'altro PC non risponde", ct).ConfigureAwait(false);
                var frame = _cipher.OpenInPlace(sealedFrame);
                if (frame.Length == 0) throw new InvalidDataException("Pezzo vuoto");
                switch (frame.Span[0])
                {
                    case Data:
                        _chunk = frame[1..];
                        break;
                    case End:
                        _ended = true;
                        if (_received != Length) throw new IOException($"il file è cambiato durante la copia ({_received} byte invece di {Length})");
                        return 0;
                    default:
                        _ended = true;
                        throw new IOException("errore leggendo il file sull'altro PC: " + Encoding.UTF8.GetString(frame.Span[1..]));
                }
            }
            var n = Math.Min(buffer.Length, _chunk.Length);
            _chunk[..n].CopyTo(buffer);
            _chunk = _chunk[n..];
            _received += n;
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _net.Dispose();
                _cipher.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // ───────────────────────────── frame con timeout ─────────────────────────────

    /// <summary>
    /// Limite di tempo per ogni singola operazione di rete, con un solo timer riarmato per tutto il trasferimento
    /// invece di uno nuovo per ogni pezzo.
    /// </summary>
    private sealed class IdleTimeout(CancellationToken outer) : IDisposable
    {
        private readonly CancellationTokenSource _cts = CancellationTokenSource.CreateLinkedTokenSource(outer);

        /// <summary>Finché non si libera il risultato, annullare <paramref name="ct"/> interrompe l'operazione in corso.</summary>
        public CancellationTokenRegistration Link(CancellationToken ct) =>
            ct.UnsafeRegister(static c => ((CancellationTokenSource)c!).Cancel(), _cts);

        public async ValueTask<T> Run<TArg, T>(Func<CancellationToken, TArg, ValueTask<T>> op, TArg arg, string error, CancellationToken ct = default)
        {
            _cts.CancelAfter(IdleTimeoutMs);
            try { return await op(_cts.Token, arg).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!outer.IsCancellationRequested && !ct.IsCancellationRequested) { throw new IOException(error); }
            finally { _cts.CancelAfter(Timeout.Infinite); }
        }

        public async ValueTask Run<TArg>(Func<CancellationToken, TArg, ValueTask> op, TArg arg, string error)
        {
            _cts.CancelAfter(IdleTimeoutMs);
            try { await op(_cts.Token, arg).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!outer.IsCancellationRequested) { throw new IOException(error); }
            finally { _cts.CancelAfter(Timeout.Infinite); }
        }

        public void Dispose() => _cts.Dispose();
    }

    private static async Task<byte[]> ReadFrame(Stream s, CancellationToken ct)
    {
        using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
        t.CancelAfter(IdleTimeoutMs);
        try { return await Framing.ReadFrameAsync(s, t.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("l'altro PC non risponde"); }
    }

    private static async Task WriteFrame(Stream s, FrameCipher cipher, byte[] plain, CancellationToken ct)
    {
        using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
        t.CancelAfter(IdleTimeoutMs);
        try { await Framing.WriteFrameAsync(s, cipher.Seal(plain), t.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("l'altro PC non riceve"); }
    }
}
