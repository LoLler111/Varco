using Varco.Core;
using Varco.Core.Files;

namespace Varco.Unix;

/// <summary>
/// File copiati su un altro PC e incollati qui. Su Windows i dati arrivano mentre Esplora risorse incolla; su Linux e
/// macOS i programmi vogliono dei file veri sul disco, quindi Varco li scarica in una cartella della cache (una per
/// offerta) e negli appunti mette i percorsi di quella cartella. Una seconda incollatura della stessa copia è immediata.
/// Si tengono le ultime <see cref="KeepOffers"/> copie: le più vecchie si cancellano.
/// </summary>
internal sealed class FileReceiver(VarcoHost host, string cacheRoot)
{
    private const int KeepOffers = 3;
    private readonly object _gate = new();
    private (Guid Peer, FileOffer Offer)? _latest;
    private Task<string[]?>? _download;
    private Guid _downloading;

    /// <summary>L'ultima offerta arrivata (l'appunto vale per quella).</summary>
    public (Guid Peer, FileOffer Offer)? Latest { get { lock (_gate) return _latest; } }

    public static string DefaultCacheRoot() => OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Caches", "varco", "files")
        : Path.Combine(Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } x ? x
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache"), "varco", "files");

    public void Offered(Guid peer, FileOffer offer)
    {
        lock (_gate) _latest = (peer, offer);
    }

    /// <summary>Scarica (una volta sola) i file dell'offerta e dà i percorsi degli elementi di primo livello.</summary>
    public Task<string[]?> MaterializeAsync(Guid offerId)
    {
        lock (_gate)
        {
            if (_latest is not { } l || l.Offer.Id != offerId) return Task.FromResult<string[]?>(null);
            if (_download is not null && _downloading == offerId && !_download.IsFaulted) return _download;
            _downloading = offerId;
            return _download = Task.Run(() => DownloadAsync(l.Peer, l.Offer));
        }
    }

    private async Task<string[]?> DownloadAsync(Guid peer, FileOffer offer)
    {
        var dir = Path.Combine(cacheRoot, offer.Id.ToString("N"));
        var done = Path.Combine(dir, ".varco-completo");
        var top = offer.Entries.Where(e => !e.Path.Contains('\\')).Select(e => Path.Combine(dir, e.Path)).ToArray();
        if (File.Exists(done)) return top;
        Directory.CreateDirectory(cacheRoot);
        CleanOld();
        var started = Environment.TickCount64;
        using var notice = new Timer(_ => Notify($"Scarico {Describe(offer)} da un altro PC…"), null, 1500, Timeout.Infinite);
        try
        {
            Directory.CreateDirectory(dir);
            for (var i = 0; i < offer.Entries.Count; i++)
            {
                var e = offer.Entries[i];
                var path = Path.Combine(dir, e.Path.Replace('\\', '/'));
                if (!Path.GetFullPath(path).StartsWith(Path.GetFullPath(dir) + "/", StringComparison.Ordinal))
                    throw new IOException($"percorso non valido: {e.Path}");
                if (e.IsDirectory)
                {
                    Directory.CreateDirectory(path);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length == e.Size) continue; // già scaricato (tentativo precedente)
                var part = path + ".varco-parziale";
                await using (var remote = await host.OpenRemoteFileAsync(peer, offer.Id, i, 0, CancellationToken.None).ConfigureAwait(false))
                await using (var local = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
                    await remote.CopyToAsync(local).ConfigureAwait(false);
                File.Move(part, path, overwrite: true);
                try { File.SetLastWriteTimeUtc(path, e.LastWriteUtc); } catch { }
            }
            await File.WriteAllTextAsync(done, "").ConfigureAwait(false);
            var seconds = (Environment.TickCount64 - started) / 1000.0;
            Log.Info($"File incollati: {Describe(offer)} scaricati in {seconds:0.0} s in {dir}");
            if (seconds > 1.5) Notify($"{Describe(offer)} pronti");
            return top;
        }
        catch (Exception ex)
        {
            Log.Error("Download dei file copiati su un altro PC", ex);
            Notify($"File non scaricati: {ex.Message}");
            return null;
        }
    }

    private void CleanOld()
    {
        try
        {
            var old = new DirectoryInfo(cacheRoot).GetDirectories().OrderByDescending(d => d.LastWriteTimeUtc).Skip(KeepOffers - 1);
            foreach (var d in old)
                try { d.Delete(recursive: true); } catch (Exception ex) { Log.Debug($"Cache dei file: {d.Name} non cancellata ({ex.Message})"); }
        }
        catch (IOException) { }
    }

    public static string Describe(FileOffer offer)
    {
        var mb = offer.TotalBytes / (1024.0 * 1024);
        var size = mb >= 1024 ? $"{mb / 1024:0.0} GB" : mb >= 1 ? $"{mb:0} MB" : $"{offer.TotalBytes / 1024.0:0} KB";
        return $"{offer.FileCount} file ({size})";
    }

    /// <summary>Avviso sul desktop (notify-send su Linux, Centro notifiche su macOS), se disponibile.</summary>
    public static void Notify(string text)
    {
        try
        {
            if (OperatingSystem.IsMacOS())
                Platform.Output("osascript", ["-e", $"display notification \"{text.Replace("\\", "\\\\").Replace("\"", "\\\"")}\" with title \"Varco\""]);
            else
                Platform.Output("notify-send", ["-a", "Varco", "Varco", text]);
        }
        catch { }
    }

    /// <summary>Da "file:///home/a%20b" a "/home/a b". Null per URI non locali.</summary>
    public static string? PathFromUri(string uri)
    {
        uri = uri.Trim();
        if (uri.Length == 0 || uri.StartsWith('#')) return null;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || !u.IsFile) return null;
        if (!string.IsNullOrEmpty(u.Host) && u.Host != "localhost") return null;
        return Uri.UnescapeDataString(u.AbsolutePath);
    }

    /// <summary>Da "/home/a b" a "file:///home/a%20b". Fatto a mano: new Uri("/home/…") su Windows non è un percorso assoluto.</summary>
    public static string UriFromPath(string path) => "file://" + string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
}
