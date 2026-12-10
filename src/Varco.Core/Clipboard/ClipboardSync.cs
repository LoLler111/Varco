using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Varco.Core.Files;
using Varco.Core.Net;
using Varco.Core.Protocol;

namespace Varco.Core.Clipboard;

/// <summary>Un formato degli appunti: nome ("CF_UNICODETEXT", "HTML Format", "PNG"…) e byte grezzi.</summary>
public sealed record ClipFormat(string Name, byte[] Data);

/// <summary>Contenuto degli appunti da condividere (solo i formati che hanno senso fra PC diversi).</summary>
public sealed record ClipContent(IReadOnlyList<ClipFormat> Formats)
{
    public long TotalBytes => Formats.Sum(f => (long)f.Data.Length);
}

/// <summary>Accesso agli appunti del sistema. L'implementazione Windows sta nell'agent.</summary>
public interface IClipboardPlatform
{
    /// <summary>L'utente (o un programma) ha copiato qualcosa. Non scatta per i contenuti scritti con <see cref="SetContent"/>.</summary>
    event Action<ClipContent>? LocalChanged;
    void SetContent(ClipContent content);

    /// <summary>
    /// Vero se adesso serve leggere gli appunti copiati qui. Falso (connessione disattivata, nessun PC collegato che li
    /// riceve, appunti condivisi spenti) = la piattaforma non li legge affatto: un'immagine copiata vale decine di MB.
    /// </summary>
    Func<bool> ShouldRead { set { } }
}

/// <summary>
/// Appunti condivisi: quando su un PC si copia qualcosa, il contenuto viene compresso e mandato a pezzi
/// a tutti i PC connessi che hanno annunciato di saperlo gestire (<see cref="PeerCaps.Clipboard"/>).
/// I PC con la versione 0.4.0 o precedenti non annunciano nulla e quindi non ricevono niente.
/// </summary>
public sealed class ClipboardSync
{
    /// <summary>Pezzi piccoli: in coda a bassa priorità, fra un pezzo e l'altro passano mouse e tastiera.</summary>
    public const int ChunkSize = 32 * 1024;
    /// <summary>Oltre questa dimensione (non compressa) gli appunti restano solo sul PC dove si è copiato.</summary>
    public const int MaxRawBytes = 96 * 1024 * 1024;

    /// <summary>Formato locale per i file copiati in Esplora risorse: percorsi completi in UTF-8 separati da '\0'.</summary>
    public const string LocalFilesFormat = "CF_HDROP";
    /// <summary>Formato in rete per i file: un <see cref="FileOffer"/> (nomi e dimensioni, i dati arrivano quando si incolla).</summary>
    public const string FilesFormat = "Varco.Files";

    private const byte PayloadVersion = 1;

    private readonly IPeerNetwork _net;
    private readonly IClipboardPlatform _platform;
    private readonly FileOffers? _files;
    private readonly Func<bool> _enabled;
    private readonly Func<bool> _canSend;
    private readonly object _gate = new();
    private readonly Dictionary<Guid, PeerCaps> _caps = [];
    private readonly Dictionary<Guid, Incoming> _incoming = [];
    private uint _nextId = (uint)Random.Shared.Next();
    /// <summary>Impronta degli ultimi appunti noti (copiati qui o arrivati da un altro PC): evita di rimandarli indietro.</summary>
    private byte[]? _lastHash;

    /// <summary>Per i test: scatta dopo aver applicato appunti arrivati da un altro PC.</summary>
    internal event Action<Guid, ClipContent>? Applied;

    /// <summary>Un altro PC ha copiato dei file: vanno messi negli appunti come "file virtuali" (lo fa l'icona, con l'utente).</summary>
    public event Action<Guid, FileOffer>? FilesOffered;

    /// <param name="enabled">Impostazione "condividi gli appunti" di questo PC.</param>
    /// <param name="canSend">Falso mentre questo PC comanda un altro: le copie locali arrivano da programmi, non dall'utente.</param>
    /// <param name="files">Offerte di file di questo PC; null = i file non si condividono.</param>
    public ClipboardSync(IPeerNetwork net, IClipboardPlatform platform, Func<bool> enabled, Func<bool> canSend, FileOffers? files = null)
    {
        _net = net;
        _platform = platform;
        _files = files;
        _enabled = enabled;
        _canSend = canSend;
        _platform.LocalChanged += c => _ = Task.Run(() => OnLocalChanged(c));
        _platform.ShouldRead = () => HasReceivers;
    }

    /// <summary>
    /// Appunti condivisi attivi e almeno un PC collegato che li riceve. Altrimenti leggerli, serializzarli e calcolarne
    /// l'impronta è solo memoria sprecata: con un'immagine copiata, centinaia di MB che il GC restituisce tardi.
    /// </summary>
    public bool HasReceivers
    {
        get
        {
            if (!_enabled()) return false;
            lock (_gate) return _caps.Any(kv => kv.Value.HasFlag(PeerCaps.Clipboard) && _net.IsConnected(kv.Key));
        }
    }

    private PeerCaps MyCaps => !_enabled() ? PeerCaps.None
        : _files is null ? PeerCaps.Clipboard
        : PeerCaps.Clipboard | PeerCaps.Files | (DragSupported ? PeerCaps.DragFiles | PeerCaps.DragData : PeerCaps.None);

    /// <summary>Questo PC sa ricevere file, testo e immagini trascinati da un altro (l'agent con mouse e tastiera veri).</summary>
    public bool DragSupported { get; set; }

    /// <summary>Funzioni annunciate dal PC indicato (nessuna se non ha mandato <see cref="Capabilities"/>).</summary>
    public PeerCaps CapsOf(Guid id)
    {
        lock (_gate) return _caps.GetValueOrDefault(id);
    }

    public void OnPeerConnected(Guid id) => _net.Send(id, new Capabilities(MyCaps));

    public void OnPeerDisconnected(Guid id)
    {
        if (_net.IsConnected(id)) return;
        lock (_gate)
        {
            _caps.Remove(id);
            _incoming.Remove(id);
        }
    }

    /// <summary>Da chiamare dopo aver cambiato l'impostazione: gli altri PC smettono (o riprendono) a mandarci gli appunti.</summary>
    public void AnnounceCaps()
    {
        if (!_enabled()) lock (_gate) _incoming.Clear();
        _net.Broadcast(new Capabilities(MyCaps));
    }

    /// <summary>Gestisce i messaggi degli appunti; restituisce false per gli altri.</summary>
    public bool OnMessage(Guid from, Message msg)
    {
        switch (msg)
        {
            case Capabilities c:
                lock (_gate) _caps[from] = c.Caps;
                return true;
            case ClipChunk chunk:
                OnChunk(from, chunk);
                return true;
            default:
                return false;
        }
    }

    // ───────────────────────────── invio ─────────────────────────────

    /// <summary>
    /// File copiati su questo PC letti dall'icona, che gira con l'utente: l'agent (SYSTEM) a volte vede negli appunti
    /// di Esplora risorse solo il segnaposto OLE, senza l'elenco. Se li ha letti anche l'agent, la seconda copia è
    /// identica e viene scartata dal controllo sui duplicati.
    /// </summary>
    public void OfferLocalFiles(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        var content = new ClipContent([new ClipFormat(LocalFilesFormat, Encoding.UTF8.GetBytes(string.Join('\0', paths)))]);
        _ = Task.Run(() => OnLocalChanged(content));
    }

    private void OnLocalChanged(ClipContent content)
    {
        var size = content.TotalBytes;
        try
        {
            if (!_enabled() || content.Formats.Count == 0) return;
            var copiedFiles = content.Formats.Any(f => f.Name == LocalFilesFormat);
            if (!_canSend())
            {
                if (copiedFiles) Log.Info("File copiati non condivisi: questo PC ne sta comandando un altro");
                else Log.Debug("Appunti cambiati mentre questo PC ne comanda un altro: non li condivido");
                return;
            }
            if (!HasReceivers)
            {
                // Niente da preparare: le cartelle copiate non si scorrono e le immagini non si serializzano.
                if (copiedFiles) Log.Info("File copiati non condivisi: nessun PC collegato con gli appunti condivisi attivi");
                else Log.Debug("Appunti cambiati senza PC collegati che li ricevono: non li preparo");
                return;
            }
            if (content.TotalBytes > MaxRawBytes)
            {
                Log.Info($"Appunti troppo grandi da condividere ({content.TotalBytes / (1024 * 1024)} MB)");
                return;
            }
            content = WithFileOffer(content);
            if (content.Formats.Count == 0) return;

            var raw = Serialize(content);
            var hash = SHA256.HashData(raw);
            List<Guid> full, legacy;
            uint id;
            lock (_gate)
            {
                if (_lastHash is not null && hash.AsSpan().SequenceEqual(_lastHash)) return;
                _lastHash = hash;
                var peers = _caps.Where(kv => kv.Value.HasFlag(PeerCaps.Clipboard) && _net.IsConnected(kv.Key)).ToList();
                full = peers.Where(kv => kv.Value.HasFlag(PeerCaps.Files)).Select(kv => kv.Key).ToList();
                legacy = peers.Where(kv => !kv.Value.HasFlag(PeerCaps.Files)).Select(kv => kv.Key).ToList();
                id = ++_nextId;
            }

            // I PC con la 0.5 non conoscono i file: ricevono solo il resto (se c'è), altrimenti svuoterebbero i propri appunti.
            var hasFiles = content.Formats.Any(f => f.Name == FilesFormat);
            if (hasFiles)
            {
                if (full.Count == 0)
                    Log.Info(legacy.Count > 0
                        ? $"File copiati non condivisi: {legacy.Count} PC collegati hanno una versione di Varco che non riceve file"
                        : "File copiati non condivisi: nessun PC collegato con gli appunti condivisi attivi");
                var rest = new ClipContent(content.Formats.Where(f => f.Name != FilesFormat).ToList());
                // Stesso id per i due gruppi: sono PC diversi e ognuno ricompone per conto suo.
                if (rest.Formats.Count > 0) SendTo(legacy, Serialize(rest), rest, id);
                SendTo(full, raw, content, id);
            }
            else
            {
                SendTo([.. full, .. legacy], raw, content, id);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Invio degli appunti", ex);
        }
        finally
        {
            MemoryTrim.After(size);
        }
    }

    private void SendTo(List<Guid> targets, byte[] raw, ClipContent content, uint id)
    {
        if (targets.Count == 0) return;
        var wire = Compress(raw);
        Log.Info($"Appunti condivisi ({Describe(content)}, {Kb(wire.Length)} sulla rete) con {targets.Count} PC");
        foreach (var chunk in Chunks(id, wire))
            foreach (var t in targets)
                _net.Send(t, chunk);
    }

    /// <summary>File copiati: i percorsi locali diventano un'offerta (solo nomi e dimensioni).</summary>
    private ClipContent WithFileOffer(ClipContent content)
    {
        var local = content.Formats.FirstOrDefault(f => f.Name == LocalFilesFormat);
        if (local is null) return content;
        var rest = content.Formats.Where(f => f.Name != LocalFilesFormat).ToList();
        if (_files is null)
        {
            Log.Info("File copiati non condivisi: su questo PC la condivisione dei file non è disponibile");
            return new ClipContent(rest);
        }
        var paths = Encoding.UTF8.GetString(local.Data).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var offer = _files.Create(paths);
        if (offer is null)
        {
            Log.Info($"File copiati non condivisi: nessuno dei {paths.Length} elementi copiati si può leggere ({string.Join(", ", paths.Take(3))})");
            return new ClipContent(rest);
        }
        // Niente log qui: la stessa copia può arrivare due volte (agent e icona). Dopo il controllo dei doppioni
        // c'è sempre una riga: "Appunti condivisi (N file da …)" oppure "File copiati non condivisi: …".
        rest.Add(new ClipFormat(FilesFormat, offer.Serialize()));
        return new ClipContent(rest);
    }

    internal static IEnumerable<ClipChunk> Chunks(uint id, byte[] wire)
    {
        if (wire.Length == 0) yield break;
        for (var off = 0; off < wire.Length; off += ChunkSize)
            yield return new ClipChunk(id, wire.Length, off, wire.AsSpan(off, Math.Min(ChunkSize, wire.Length - off)).ToArray());
    }

    // ───────────────────────────── ricezione ─────────────────────────────

    private sealed class Incoming(uint id, int total)
    {
        public uint Id { get; } = id;
        public byte[] Buffer { get; } = new byte[total];
        public int Received { get; set; }
    }

    private void OnChunk(Guid from, ClipChunk c)
    {
        byte[]? complete = null;
        lock (_gate)
        {
            if (!_enabled()) return;
            _incoming.TryGetValue(from, out var inc);
            if (c.Offset == 0)
            {
                // Appunti nuovi: quelli eventualmente a metà sono superati.
                if (c.Total <= 0 || c.Total > MaxRawBytes) { _incoming.Remove(from); return; }
                _incoming[from] = inc = new Incoming(c.ClipId, c.Total);
            }
            if (inc is null || inc.Id != c.ClipId || c.Total != inc.Buffer.Length || c.Offset != inc.Received
                || c.Data.Length == 0 || c.Data.Length > inc.Buffer.Length - inc.Received)
            {
                // Pezzo fuori sequenza (es. connessione caduta a metà): si aspetta il prossimo inizio.
                _incoming.Remove(from);
                return;
            }
            c.Data.CopyTo(inc.Buffer, inc.Received);
            inc.Received += c.Data.Length;
            if (inc.Received == inc.Buffer.Length)
            {
                _incoming.Remove(from);
                complete = inc.Buffer;
            }
        }
        // Decompressione e scrittura fuori dal thread di lettura della connessione: il mouse non deve aspettare.
        if (complete is not null) _ = Task.Run(() => Apply(from, complete));
    }

    private void Apply(Guid from, byte[] wire)
    {
        long size = wire.Length;
        try
        {
            var raw = Decompress(wire);
            size += raw.Length;
            var content = Deserialize(raw);
            if (content.Formats.Count == 0) return;
            var hash = SHA256.HashData(raw);
            lock (_gate)
            {
                if (!_enabled()) return;
                if (_lastHash is not null && hash.AsSpan().SequenceEqual(_lastHash)) return;
                _lastHash = hash;
            }
            Log.Info($"Appunti ricevuti ({Describe(content)})");
            var files = content.Formats.FirstOrDefault(f => f.Name == FilesFormat);
            var rest = files is null ? content : new ClipContent(content.Formats.Where(f => f != files).ToList());
            if (rest.Formats.Count > 0) _platform.SetContent(rest);
            if (files is not null && _files is not null)
            {
                if (FileOffer.Deserialize(files.Data) is { } offer) FilesOffered?.Invoke(from, offer);
                else Log.Warn("Offerta di file non valida o di una versione più recente");
            }
            Applied?.Invoke(from, content);
        }
        catch (Exception ex)
        {
            Log.Error("Appunti ricevuti non validi", ex);
        }
        finally
        {
            MemoryTrim.After(size);
        }
    }

    // ───────────────────────────── formato ─────────────────────────────

    internal static byte[] Serialize(ClipContent content)
    {
        // Dimensione esatta in anticipo: con un'immagine grande un MemoryStream che raddoppia lascerebbe dietro di sé
        // diverse copie intermedie da decine di MB, più quella finale di ToArray.
        long size = 1 + 4;
        foreach (var f in content.Formats)
        {
            var name = Encoding.UTF8.GetByteCount(f.Name);
            size += SevenBitLength(name) + name + 4 + f.Data.Length;
        }
        var buffer = new byte[size];
        using var ms = new MemoryStream(buffer);
        using var w = new BinaryWriter(ms, Encoding.UTF8);
        w.Write(PayloadVersion);
        w.Write(content.Formats.Count);
        foreach (var f in content.Formats)
        {
            w.Write(f.Name);
            w.Write(f.Data.Length);
            w.Write(f.Data);
        }
        w.Flush();
        if (ms.Position != buffer.Length) throw new InvalidOperationException("Dimensione degli appunti serializzati sbagliata");
        return buffer;
    }

    /// <summary>Byte del prefisso di lunghezza che <see cref="BinaryWriter.Write(string)"/> mette davanti a una stringa.</summary>
    private static int SevenBitLength(int value)
    {
        var n = 1;
        for (var v = (uint)value; v >= 0x80; v >>= 7) n++;
        return n;
    }

    internal static ClipContent Deserialize(byte[] raw)
    {
        using var r = new BinaryReader(new MemoryStream(raw), Encoding.UTF8);
        if (r.ReadByte() != PayloadVersion) return new ClipContent([]); // formato futuro: meglio niente che spazzatura
        var count = r.ReadInt32();
        if (count is < 0 or > 64) throw new InvalidDataException($"Troppi formati ({count})");
        var list = new List<ClipFormat>(count);
        for (var i = 0; i < count; i++)
        {
            var name = r.ReadString();
            var len = r.ReadInt32();
            if (len < 0 || len > raw.Length - r.BaseStream.Position) throw new InvalidDataException("Formato troncato");
            list.Add(new ClipFormat(name, r.ReadBytes(len)));
        }
        return new ClipContent(list);
    }

    internal static byte[] Compress(byte[] raw)
    {
        using var ms = new MemoryStream(raw.Length / 2 + 64);
        using (var b = new BrotliStream(ms, CompressionLevel.Fastest, leaveOpen: true)) b.Write(raw);
        return ms.ToArray();
    }

    /// <summary>Decompressione con tetto: un PC del gruppo non può far esplodere la memoria con una "bomba" compressa.</summary>
    internal static byte[] Decompress(byte[] wire)
    {
        using var b = new BrotliStream(new MemoryStream(wire), CompressionMode.Decompress);
        using var ms = new MemoryStream(wire.Length * 2);
        var buf = new byte[81920];
        int n;
        while ((n = b.Read(buf)) > 0)
        {
            if (ms.Length + n > MaxRawBytes + 64 * 1024) throw new InvalidDataException("Appunti decompressi troppo grandi");
            ms.Write(buf, 0, n);
        }
        return ms.ToArray();
    }

    private static string Describe(ClipContent c)
    {
        var kinds = new List<string>();
        if (c.Formats.FirstOrDefault(f => f.Name == FilesFormat) is { } ff && FileOffer.Deserialize(ff.Data) is { } offer)
            kinds.Add($"{offer.FileCount} file da {Kb(offer.TotalBytes)}");
        if (c.Formats.Any(f => f.Name == "CF_UNICODETEXT")) kinds.Add("testo");
        if (c.Formats.Any(f => f.Name is "CF_DIB" or "CF_DIBV5" or "PNG")) kinds.Add("immagine");
        if (kinds.Count == 0) kinds.Add(string.Join("+", c.Formats.Select(f => f.Name)));
        return $"{string.Join(" e ", kinds)}, {Kb(c.TotalBytes)}";
    }

    private static string Kb(long bytes) => bytes < 1024 * 1024 ? $"{Math.Max(1, bytes / 1024)} KB" : $"{bytes / (1024.0 * 1024):0.0} MB";
}
