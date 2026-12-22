using System.Text;

namespace Varco.Core;

/// <summary>
/// Logger minimale su file (con rotazione) e, opzionalmente, su console.
/// Volutamente senza dipendenze: gira anche come SYSTEM sul desktop sicuro.
/// </summary>
/// <remarks>
/// Chi scrive nel log non aspetta il disco: spesso è il thread degli hook di mouse e tastiera, che Windows sgancia se è
/// lento, e con un antivirus o un disco occupato una riga può costare decine di millisecondi. Vedi <see cref="LogWriter"/>.
/// </remarks>
public static class Log
{
    private static readonly object InitGate = new();
    private static volatile LogWriter _writer = new(null);
    private static bool _hooked;
    private static volatile bool _exiting;

    public static bool ToConsole { get; set; }
    public static bool Verbose { get; set; }

    public static void Init(string directory, string fileName)
    {
        LogWriter next;
        try
        {
            Directory.CreateDirectory(directory);
            next = new LogWriter(Path.Combine(directory, fileName));
        }
        catch
        {
            next = new LogWriter(null);
        }
        lock (InitGate)
        {
            var old = _writer;
            _writer = next;
            old.Flush();
            if (_hooked) return;
            _hooked = true;
            // Le righe in coda quando il processo finisce, bene o male, sono proprio quelle che servono.
            AppDomain.CurrentDomain.ProcessExit += (_, _) => { _exiting = true; Flush(); };
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                Error("Errore non gestito", e.ExceptionObject as Exception);
                Flush();
            };
        }
    }

    /// <summary>Aspetta che tutto ciò che è stato scritto finora sia nel file.</summary>
    public static void Flush() => _writer.Flush();

    public static void Debug(string msg) { if (Verbose) Write("DBG", msg); }
    public static void Info(string msg) => Write("INF", msg);
    public static void Warn(string msg) => Write("WRN", msg);
    public static void Error(string msg, Exception? ex = null) =>
        Write("ERR", ex is null ? msg : $"{msg}: {ex.GetType().Name}: {ex.Message}");

    private static void Write(string level, string msg)
    {
        var writer = _writer;
        if (!writer.HasFile && !ToConsole) return;
        writer.Add($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] [{Environment.CurrentManagedThreadId,3}] {msg}", ToConsole);
        if (_exiting) writer.Flush(); // il processo sta finendo: non c'è un dopo in cui scrivere
    }
}

/// <summary>
/// Scrive le righe in ordine da un thread del pool, insieme quelle accumulate nel frattempo. Il file si apre e si chiude a
/// ogni giro: così si può copiare, cancellare o ruotare anche mentre Varco gira.
/// </summary>
internal sealed class LogWriter(string? path)
{
    /// <summary>Se il disco è fermo non si accumula memoria senza fine: le righe oltre queste si contano e basta.</summary>
    internal const int MaxQueued = 10_000;
    internal long MaxBytes { get; init; } = 5 * 1024 * 1024;

    private readonly object _queueGate = new();
    private readonly object _fileGate = new();
    private List<(string Line, bool Console)> _queue = [];
    private bool _scheduled;
    private int _dropped;
    /// <summary>Testo che il file, occupato da un altro programma, non ha ancora accettato (protetto da <see cref="_fileGate"/>).</summary>
    private string _unwritten = "";
    private bool _retryScheduled;
    private const int MaxUnwritten = 1024 * 1024;

    public bool HasFile => path is not null;

    public void Add(string line, bool console)
    {
        lock (_queueGate)
        {
            if (_queue.Count >= MaxQueued) { _dropped++; return; }
            _queue.Add((line, console));
            if (_scheduled) return;
            _scheduled = true;
        }
        ThreadPool.UnsafeQueueUserWorkItem(static w => w.Flush(), this, preferLocal: false);
    }

    /// <summary>Scrive tutto ciò che è in coda. Non lancia mai: il logging non deve far cadere l'app.</summary>
    public void Flush()
    {
        lock (_fileGate)
        {
            // Righe rimaste indietro e nessuna nuova: si riprova con quelle.
            bool idle;
            lock (_queueGate) idle = _queue.Count == 0;
            if (idle && _unwritten.Length > 0) Append("");
            while (true)
            {
                List<(string Line, bool Console)> batch;
                int dropped;
                lock (_queueGate)
                {
                    if (_queue.Count == 0) { _scheduled = false; return; }
                    batch = _queue;
                    _queue = [];
                    dropped = _dropped;
                    _dropped = 0;
                }
                try { WriteBatch(batch, dropped); }
                catch { }
            }
        }
    }

    private void WriteBatch(List<(string Line, bool Console)> batch, int dropped)
    {
        var text = new StringBuilder();
        foreach (var (line, console) in batch)
        {
            if (console) try { Console.WriteLine(line); } catch { }
            text.Append(line).Append(Environment.NewLine);
        }
        if (path is null) return;
        if (dropped > 0) text.Append($"[… {dropped} righe perse: il disco non teneva il passo]").Append(Environment.NewLine);

        // Rotazione a parte: se il vecchio file è tenuto aperto da qualcuno, le righe si scrivono lo stesso.
        try
        {
            var fi = new FileInfo(path);
            if (fi.Exists && fi.Length > MaxBytes) File.Move(path, path + ".1", overwrite: true);
        }
        catch { }

        Append(text.ToString());
    }

    /// <summary>
    /// Aggiunge al file ciò che era rimasto indietro e poi <paramref name="text"/>. Se un altro programma tiene il file
    /// occupato (antivirus, backup) non si perde nulla: resta in memoria e si riprova.
    /// </summary>
    private void Append(string text)
    {
        text = _unwritten + text;
        _unwritten = "";
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (attempt > 0) Thread.Sleep(20);
            try
            {
                File.AppendAllText(path!, text, Encoding.UTF8);
                return;
            }
            catch (IOException ex) when (ex is not DirectoryNotFoundException) { }
            catch { return; } // cartella tolta o permessi: aspettare non serve
        }
        // Se resta occupato a lungo si tengono le righe più recenti.
        _unwritten = text.Length <= MaxUnwritten ? text : text[^MaxUnwritten..];
        if (_retryScheduled) return;
        _retryScheduled = true;
        _ = Task.Delay(1000).ContinueWith(_ =>
        {
            lock (_fileGate) _retryScheduled = false;
            Flush();
        }, TaskScheduler.Default);
    }
}
