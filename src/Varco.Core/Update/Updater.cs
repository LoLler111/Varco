using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.AccessControl;
using System.Security.Principal;
using Varco.Core.Control;

namespace Varco.Core.Update;

public sealed class UpdaterOptions
{
    /// <summary>
    /// Link all'ultima release (<c>…/releases/latest</c>, che rimanda a <c>…/releases/tag/vX.Y.Z</c>); i file si scaricano da
    /// <c>…/releases/download/vX.Y.Z/</c>. Si può cambiare per i test con un server locale organizzato allo stesso modo.
    /// </summary>
    public string FeedUrl { get; init; } = Updater.GitHubFeed;
    public required Version CurrentVersion { get; init; }
    /// <summary>Cartella dei download: accessibile solo a SYSTEM e Administrators.</summary>
    public required string DownloadDirectory { get; init; }
    public string PublicKey { get; init; } = UpdateSignature.PublicKey;
    public TimeSpan FirstCheckDelay { get; init; } = TimeSpan.FromMinutes(2);
    public TimeSpan CheckInterval { get; init; } = TimeSpan.FromHours(6);
    public TimeSpan RetryWhileBusy { get; init; } = TimeSpan.FromMinutes(1);
    /// <summary>Vero se adesso si può installare (nessun PC sta usando mouse e tastiera).</summary>
    public Func<bool> CanInstallNow { get; init; } = () => true;
    /// <summary>Aggiornamenti automatici attivi (impostazione dell'utente).</summary>
    public Func<bool> Enabled { get; init; } = () => true;
    /// <summary>Avvia l'installazione dell'exe scaricato e verificato. Di default: "exe --install --update".</summary>
    public Action<string> Launch { get; init; } = Updater.LaunchInstaller;
    public HttpMessageHandler? Handler { get; init; }
    /// <summary>Limita la cartella dei download a SYSTEM e Administrators (spento solo nei test).</summary>
    public bool ProtectDirectory { get; init; } = true;
}

/// <summary>
/// Controlla le release su GitHub, scarica la nuova versione, ne verifica firma e hash e la fa installare.
/// Gira nell'agent (SYSTEM): l'installazione non chiede nulla all'utente.
/// Niente API REST di GitHub (api.github.com): senza token permette 60 richieste l'ora per indirizzo IP, in comune fra
/// tutti i PC del gruppo e gli altri dispositivi della stessa rete. Il rimando di github.com/…/releases/latest e i link
/// dei file delle release non hanno quel limite.
/// </summary>
public sealed class Updater : IDisposable
{
    public const string GitHubFeed = "https://github.com/LoLler111/Varco/releases/latest";

    private readonly UpdaterOptions _o;
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _statusLock = new();
    private readonly UpdateStatusDto _status = new();
    private TaskCompletionSource _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _loop;
    private string? _ready; // exe scaricato e verificato in attesa del momento giusto
    private int _force; // 1 = al prossimo giro installa subito, anche se qualcuno sta usando mouse e tastiera

    public Updater(UpdaterOptions options)
    {
        _o = options;
        _http = new HttpClient(options.Handler ?? new HttpClientHandler(), disposeHandler: options.Handler is null)
        {
            Timeout = TimeSpan.FromMinutes(10),
        };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Varco-Updater", options.CurrentVersion.ToString(3)));
    }

    public UpdateStatusDto Status
    {
        get
        {
            lock (_statusLock)
                return new UpdateStatusDto
                {
                    State = _status.State,
                    Latest = _status.Latest,
                    Message = _status.Message,
                    LastCheckUtc = _status.LastCheckUtc,
                };
        }
    }

    public void Start()
    {
        if (_loop is not null) return;
        // Exe di aggiornamenti già installati: non servono più (quello appena usato potrebbe essere ancora in chiusura).
        try
        {
            if (Directory.Exists(_o.DownloadDirectory))
                foreach (var f in Directory.EnumerateFiles(_o.DownloadDirectory, "Varco-*"))
                    try { File.Delete(f); } catch { }
        }
        catch { }
        _loop = Task.Run(LoopAsync);
    }

    /// <summary>Controllo immediato (pulsante "Controlla aggiornamenti").</summary>
    public void CheckSoon() => _wake.TrySetResult();

    /// <summary>
    /// Installa subito senza aspettare che mouse e tastiera siano liberi (pulsante «Aggiorna subito tutti i PC», qui o su
    /// un altro PC del gruppo). Se l'aggiornamento non è ancora stato scaricato lo controlla e lo scarica prima.
    /// </summary>
    public void InstallNow()
    {
        Interlocked.Exchange(ref _force, 1);
        _wake.TrySetResult();
    }

    private async Task LoopAsync()
    {
        var ct = _cts.Token;
        var delay = _o.FirstCheckDelay;
        while (!ct.IsCancellationRequested)
        {
            var manual = await WaitAsync(delay, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) break;
            try
            {
                // Letto dopo l'attesa: una richiesta arrivata a metà di un giro vale per il giro successivo (che parte subito).
                var force = Interlocked.Exchange(ref _force, 0) == 1;
                if (force || manual || _o.Enabled()) await CheckAndInstallAsync(ct, force).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                Log.Warn($"Aggiornamento non riuscito: {ex.Message}");
                SetStatus("Error", message: ex.Message);
            }
            // In attesa che nessuno stia usando il mouse: riprovo presto. Altrimenti al prossimo giro, con un po' di
            // casualità perché i PC del gruppo non interroghino GitHub tutti nello stesso istante.
            delay = _ready is not null
                ? _o.RetryWhileBusy
                : _o.CheckInterval + TimeSpan.FromMinutes(Random.Shared.Next(0, 30));
        }
    }

    /// <summary>Attende il tempo indicato o una richiesta manuale (true).</summary>
    private async Task<bool> WaitAsync(TimeSpan delay, CancellationToken ct)
    {
        var wake = _wake.Task;
        var timer = Task.Delay(delay, ct);
        var done = await Task.WhenAny(wake, timer).ConfigureAwait(false);
        if (done == wake)
        {
            _wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return true;
        }
        return false;
    }

    /// <summary>Un giro completo: controlla, scarica, verifica, installa. Ritorna la versione installata (o null).</summary>
    /// <param name="force">Installa anche se un PC sta usando mouse e tastiera.</param>
    public async Task<Version?> CheckAndInstallAsync(CancellationToken ct = default, bool force = false)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_ready is null)
            {
                SetStatus("Checking");
                var release = await GetLatestAsync(ct).ConfigureAwait(false);
                var now = DateTime.UtcNow;
                if (release is null || release.Version <= _o.CurrentVersion)
                {
                    SetStatus("UpToDate", latest: release?.Version, checkedUtc: now);
                    return null;
                }
                Log.Info($"Nuova versione disponibile: {release.Version} (installata {_o.CurrentVersion.ToString(3)})");
                SetStatus("Downloading", latest: release.Version, checkedUtc: now);
                _ready = await DownloadAsync(release, ct).ConfigureAwait(false);
            }

            if (force) Log.Info("Installazione immediata richiesta dall'utente");
            else if (!_o.CanInstallNow())
            {
                SetStatus("Waiting", message: "Installo appena nessun PC sta usando mouse e tastiera.");
                return null;
            }

            // Ultimo controllo subito prima di avviare: il file è in una cartella che solo SYSTEM/Administrators possono toccare.
            var exe = _ready;
            _ready = null;
            var v = VerifyDownloaded(exe, null);
            SetStatus("Installing", latest: v);
            Log.Info($"Avvio l'installazione di Varco {v.ToString(3)}");
            _o.Launch(exe);
            return v;
        }
        finally
        {
            _gate.Release();
        }
    }

    internal sealed record Release(Version Version, string ExeUrl, string SigUrl);

    internal async Task<Release?> GetLatestAsync(CancellationToken ct)
    {
        // HEAD: conta solo dove rimanda il link, non la pagina HTML della release.
        using var request = new HttpRequestMessage(HttpMethod.Head, _o.FeedUrl);
        using var resp = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // ancora nessuna release
        var latest = (int)resp.StatusCode is >= 300 and < 400 ? resp.Headers.Location : null;
        if (latest is null)
        {
            // HttpClientHandler segue da sé il rimando: l'indirizzo finale è quello della release.
            resp.EnsureSuccessStatusCode();
            latest = resp.RequestMessage?.RequestUri;
        }
        else if (!latest.IsAbsoluteUri)
            latest = new Uri(new Uri(_o.FeedUrl), latest);
        return ReleaseAt(_o.FeedUrl, latest);
    }

    /// <summary>
    /// La release a cui rimanda <paramref name="feedUrl"/> (<c>…/releases/tag/vX.Y.Z</c>), con i link dei suoi file, che
    /// hanno sempre lo stesso nome. Null se non rimanda a una release (GitHub rimanda all'elenco quando non ce n'è nessuna).
    /// </summary>
    internal static Release? ReleaseAt(string feedUrl, Uri? latest)
    {
        const string marker = "/releases/tag/";
        var path = latest?.AbsolutePath ?? "";
        var i = path.IndexOf(marker, StringComparison.Ordinal);
        if (i < 0) return null;
        var tag = Uri.UnescapeDataString(path[(i + marker.Length)..].TrimEnd('/'));
        if (tag.Length == 0 || tag.Contains('/') || !UpdateSignature.TryParseVersion(tag, out var version)) return null;
        var folder = feedUrl.TrimEnd('/');
        if (folder.EndsWith("/latest", StringComparison.Ordinal))
            folder = folder[..^"/latest".Length];
        var download = $"{folder}/download/{Uri.EscapeDataString(tag)}/";
        return new Release(version, download + UpdateSignature.ExeAssetName, download + UpdateSignature.SigAssetName);
    }

    private async Task<string> DownloadAsync(Release r, CancellationToken ct)
    {
        var sigJson = await _http.GetStringAsync(r.SigUrl, ct).ConfigureAwait(false);
        var m = UpdateSignature.Deserialize(sigJson) ?? throw new InvalidDataException("File di firma illeggibile");
        if (!UpdateSignature.Verify(m, _o.PublicKey)) throw new InvalidDataException("Firma dell'aggiornamento non valida: ignorato");
        if (!UpdateSignature.TryParseVersion(m.Version, out var signed) || signed != r.Version)
            throw new InvalidDataException($"La firma è per la versione {m.Version}, la release dice {r.Version.ToString(3)}");

        var dir = PrepareDirectory(_o.DownloadDirectory, _o.ProtectDirectory);
        foreach (var old in Directory.EnumerateFiles(dir, "Varco-*.exe"))
            try { File.Delete(old); } catch { /* ancora in uso: lo tolgo al prossimo giro */ }

        var exe = Path.Combine(dir, $"Varco-{r.Version.ToString(3)}.exe");
        var tmp = exe + ".part";
        try
        {
            using var resp = await _http.GetAsync(r.ExeUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            if (resp.Content.Headers.ContentLength is long len && len != m.Size)
                throw new InvalidDataException($"Dimensione inattesa ({len} invece di {m.Size} byte)");
            await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                long total = 0;
                int n;
                while ((n = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += n;
                    if (total > m.Size) throw new InvalidDataException("Il download è più grande del previsto");
                    await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                }
            }
            File.Move(tmp, exe, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
        File.WriteAllText(exe + ".sig", sigJson);
        VerifyDownloaded(exe, m);
        Log.Info($"Scaricato e verificato {exe}");
        return exe;
    }

    /// <summary>Ricontrolla firma, hash e dimensione dell'exe su disco. Lancia un'eccezione (e lo cancella) se non torna.</summary>
    private Version VerifyDownloaded(string exe, UpdateManifest? m)
    {
        try
        {
            m ??= UpdateSignature.Deserialize(File.ReadAllText(exe + ".sig")) ?? throw new InvalidDataException("Firma mancante");
            if (!UpdateSignature.Verify(m, _o.PublicKey)) throw new InvalidDataException("Firma non valida");
            var (sha, size) = UpdateSignature.HashFile(exe);
            if (size != m.Size || !string.Equals(sha, m.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Il file scaricato non corrisponde alla firma");
            UpdateSignature.TryParseVersion(m.Version, out var v);
            return v;
        }
        catch
        {
            try { File.Delete(exe); } catch { }
            throw;
        }
    }

    /// <summary>Crea la cartella dei download con accesso solo a SYSTEM e Administrators (niente ereditarietà).</summary>
    private static string PrepareDirectory(string dir, bool protect)
    {
        Directory.CreateDirectory(dir);
        if (protect && OperatingSystem.IsWindows())
        {
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
                sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(dir).SetAccessControl(sec);
        }
        return dir;
    }

    public static void LaunchInstaller(string exe) =>
        Process.Start(new ProcessStartInfo(exe, "--install --update")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        })?.Dispose();

    private void SetStatus(string state, Version? latest = null, string? message = null, DateTime? checkedUtc = null)
    {
        lock (_statusLock)
        {
            _status.State = state;
            if (latest is not null) _status.Latest = latest.ToString(3);
            _status.Message = message;
            if (checkedUtc is not null) _status.LastCheckUtc = checkedUtc;
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop?.Wait(2000); } catch { }
        _http.Dispose();
        _cts.Dispose();
    }
}
