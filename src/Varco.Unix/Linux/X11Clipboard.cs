using System.Collections.Concurrent;
using System.Text;
using Varco.Core;
using Varco.Core.Clipboard;

namespace Varco.Unix.Linux;

/// <summary>
/// Appunti di X11 (la selezione CLIPBOARD, quella di Ctrl+C / Ctrl+V), con una connessione e un thread tutti suoi.
///  • Lettura: XFixes avvisa quando cambia il proprietario della selezione; Varco chiede l'elenco dei formati (TARGETS) e
///    poi testo, HTML, RTF e PNG, uno alla volta. I dati grandi arrivano a pezzi (protocollo INCR dell'ICCCM).
///  • Scrittura: Varco diventa proprietario della selezione e risponde alle richieste dei programmi finché un altro
///    programma non copia qualcosa.
///  • File: chi copia file nel gestore dei file (Nautilus, Dolphin, Thunar…) mette negli appunti text/uri-list (e GNOME
///    anche x-special/gnome-copied-files): i percorsi diventano un'offerta per gli altri PC. I file copiati su un altro
///    PC si offrono qui con gli stessi formati; quando un programma incolla, Varco li scarica nella cache
///    (<see cref="FileReceiver"/>) e risponde con i percorsi. Il programma aspetta la fine del download.
///  • Privacy: i gestori di password (KeePassXC, quelli di KDE) segnano le password copiate con il formato
///    x-kde-passwordManagerHint = secret. Quei contenuti restano su questo PC, come su Windows.
/// </summary>
internal sealed unsafe class X11Clipboard : IClipboardPlatform, IDisposable
{
    public event Action<ClipContent>? LocalChanged;

    private Func<bool> _shouldRead = () => true;
    public Func<bool> ShouldRead { set => _shouldRead = value; }

    private const int ReadTimeoutMs = 3000;

    private readonly nint _d, _win;
    private readonly int _fixesEvent;
    private readonly Thread _thread;
    private readonly X11.Waker _waker = new();
    private readonly ConcurrentQueue<Action> _queue = new();
    private volatile bool _stop;
    private readonly long _maxProperty;

    private readonly nint _clipboard, _targets, _incr, _prop, _utf8, _string, _text, _textPlain, _textPlainUtf8,
        _html, _rtf, _png, _passwordHint, _timestamp, _uriList, _gnomeFiles;

    /// <summary>Per i file copiati su un altro PC: chi li scarica, e quale offerta sto servendo.</summary>
    public FileReceiver? Files { get; set; }
    private Guid? _servingOffer;

    /// <summary>Contenuto da servire quando Varco è proprietario della selezione: formato X11 → byte.</summary>
    private Dictionary<nint, byte[]> _serving = [];
    private nint _servingSince;

    // Lettura in corso: formati ancora da chiedere, già letti, e un eventuale trasferimento INCR.
    private Queue<nint>? _pending;
    private Dictionary<nint, byte[]>? _read;
    private nint _readTime;
    private nint _current;
    private MemoryStream? _incrData;
    private long _readStarted;
    private bool _changedWhileReading;

    private X11Clipboard(nint display)
    {
        _d = display;
        var root = X11.XDefaultRootWindow(_d);
        _win = X11.XCreateSimpleWindow(_d, root, 0, 0, 1, 1, 0, 0, 0);
        X11.XSelectInput(_d, _win, (nint)X11.PropertyChangeMask);
        if (X11.XFixesQueryExtension(_d, out _fixesEvent, out _) == 0) throw new InvalidOperationException("Il server X non ha XFixes");

        nint A(string name) => X11.XInternAtom(_d, name, 0);
        _clipboard = A("CLIPBOARD");
        _targets = A("TARGETS");
        _incr = A("INCR");
        _prop = A("VARCO_CLIPBOARD");
        _utf8 = A("UTF8_STRING");
        _string = X11.XA_STRING;
        _text = A("TEXT");
        _textPlain = A("text/plain");
        _textPlainUtf8 = A("text/plain;charset=utf-8");
        _html = A("text/html");
        _rtf = A("text/rtf");
        _png = A("image/png");
        _passwordHint = A("x-kde-passwordManagerHint");
        _timestamp = A("TIMESTAMP");
        _uriList = A("text/uri-list");
        _gnomeFiles = A("x-special/gnome-copied-files");
        X11.XFixesSelectSelectionInput(_d, _win, _clipboard, X11.XFixesSetSelectionOwnerNotifyMask);

        // Oltre questa dimensione una proprietà non sta in una sola richiesta X: allora si resta senza quel formato.
        var max = X11.XExtendedMaxRequestSize(_d);
        _maxProperty = (max != 0 ? max : X11.XMaxRequestSize(_d)) * 4L - 1024;
        X11.XFlush(_d);
        _thread = new Thread(Loop) { IsBackground = true, Name = "Varco X11 appunti" };
    }

    public static X11Clipboard Open()
    {
        var d = X11.XOpenDisplay(0);
        if (d == 0) throw new InvalidOperationException("Impossibile aprire il display X11 per gli appunti");
        var c = new X11Clipboard(d);
        c._thread.Start();
        return c;
    }

    public void SetContent(ClipContent content)
    {
        _queue.Enqueue(() => Serve(content));
        _waker.Wake();
    }

    // ───────────────────────────── ciclo ─────────────────────────────

    private void Loop()
    {
        var fds = stackalloc X11.PollFd[2];
        fds[0] = new X11.PollFd { Fd = X11.XConnectionNumber(_d), Events = X11.POLLIN };
        fds[1] = new X11.PollFd { Fd = _waker.Fd, Events = X11.POLLIN };
        while (!_stop)
        {
            try
            {
                while (_queue.TryDequeue(out var a)) a();
                while (X11.XPending(_d) > 0)
                {
                    X11.XEvent e;
                    X11.XNextEvent(_d, out e);
                    OnEvent(ref e);
                }
                if (_pending is not null && Environment.TickCount64 - _readStarted > ReadTimeoutMs)
                {
                    Log.Warn($"Appunti X11: il programma che ha copiato non risponde ({X11.AtomName(_d, _current)}): lettura annullata");
                    FinishRead(failed: true);
                }
                X11.XFlush(_d);
                fds[0].Revents = fds[1].Revents = 0;
                X11.poll(fds, 2, 250);
                if ((fds[1].Revents & X11.POLLIN) != 0) _waker.Drain();
            }
            catch (Exception ex)
            {
                Log.Error("Appunti X11", ex);
                _pending = null;
            }
        }
    }

    private void OnEvent(ref X11.XEvent e)
    {
        if (e.Type == _fixesEvent) // XFixesSelectionNotify
        {
            var owner = e.Long(48);
            var selection = e.Long(56);
            if (selection != _clipboard) return;
            if (owner == _win || owner == 0) return; // scritti da Varco, o selezione vuota
            if (!_shouldRead()) return; // nessun PC collegato che li riceve: non si legge niente
            StartRead(e.Long(64));
            return;
        }
        switch (e.Type)
        {
            case X11.SelectionNotify:
                OnSelectionNotify(e.Long(48), e.Long(56));
                break;
            case X11.PropertyNotify:
                if (e.Long(32) == _win && e.Long(40) == _prop && e.Int(56) == X11.PropertyNewValue && _incrData is not null)
                    ReadIncrChunk();
                break;
            case X11.SelectionRequest:
                OnSelectionRequest(e.Long(40), e.Long(48), e.Long(56), e.Long(64), e.Long(72));
                break;
            case X11.SelectionClear:
                if (e.Long(40) == _clipboard) { _serving = []; _servingOffer = null; }
                break;
        }
    }

    // ───────────────────────────── lettura ─────────────────────────────

    private void StartRead(nint time)
    {
        if (_pending is not null)
        {
            // Copiato di nuovo mentre leggevo la copia precedente: la rileggo quando ho finito.
            _changedWhileReading = true;
            return;
        }
        _pending = new Queue<nint>();
        _read = [];
        _readTime = time;
        Request(_targets);
    }

    private void Request(nint target)
    {
        _current = target;
        _readStarted = Environment.TickCount64;
        X11.XDeleteProperty(_d, _win, _prop);
        X11.XConvertSelection(_d, _clipboard, target, _prop, _win, _readTime);
    }

    private void OnSelectionNotify(nint target, nint property)
    {
        if (_pending is null || target != _current) return;
        if (property == 0) { Next(); return; } // il programma non sa dare quel formato

        if (X11.XGetWindowProperty(_d, _win, _prop, 0, 0x1FFFFFFF, 1, X11.AnyPropertyType,
                out var type, out var format, out var n, out _, out var data) != 0)
        {
            Next();
            return;
        }
        try
        {
            if (type == _incr)
            {
                // A pezzi: ogni pezzo arriva come nuova proprietà, finché non ne arriva uno vuoto.
                _incrData = new MemoryStream();
                return;
            }
            if (target == _targets)
            {
                var atoms = format == 32 && data != 0 ? new ReadOnlySpan<nint>((void*)data, (int)n).ToArray() : [];
                ChooseTargets(atoms);
                Next();
                return;
            }
            Store(target, Bytes(data, format, n));
            Next();
        }
        finally { if (data != 0) X11.XFree(data); }
    }

    private void ReadIncrChunk()
    {
        if (X11.XGetWindowProperty(_d, _win, _prop, 0, 0x1FFFFFFF, 1, X11.AnyPropertyType,
                out _, out var format, out var n, out _, out var data) != 0) return;
        try
        {
            _readStarted = Environment.TickCount64;
            var chunk = Bytes(data, format, n);
            if (chunk.Length > 0)
            {
                _incrData!.Write(chunk);
                if (_incrData.Length > ClipboardSync.MaxRawBytes)
                {
                    Log.Info("Appunti X11: contenuto troppo grande, resta su questo PC");
                    FinishRead(failed: true);
                }
                return;
            }
            var all = _incrData!.ToArray();
            _incrData = null;
            Store(_current, all);
            Next();
        }
        finally { if (data != 0) X11.XFree(data); }
    }

    private static byte[] Bytes(nint data, int format, nint n)
    {
        if (data == 0 || n == 0) return [];
        // Formato 32: in memoria sono long (8 byte); per i dati degli appunti si usa sempre il formato 8.
        var size = format switch { 8 => (int)n, 16 => (int)n * 2, 32 => (int)n * sizeof(nint), _ => 0 };
        return new ReadOnlySpan<byte>((void*)data, size).ToArray();
    }

    private void ChooseTargets(nint[] offered)
    {
        if (offered.Contains(_passwordHint))
        {
            Log.Info("Appunti: password copiata da un gestore di password, resta su questo PC");
            _pending!.Clear();
            _read = null;
            return;
        }
        // File copiati: i percorsi bastano (i gestori di file offrono anche il testo, che sarebbe solo l'elenco dei nomi).
        var files = new[] { _uriList, _gnomeFiles }.FirstOrDefault(offered.Contains);
        if (files != 0)
        {
            _pending!.Enqueue(files);
            return;
        }
        var text = new[] { _utf8, _textPlainUtf8, _string, _textPlain }.FirstOrDefault(offered.Contains);
        if (text != 0) _pending!.Enqueue(text);
        foreach (var t in new[] { _html, _rtf, _png })
            if (offered.Contains(t)) _pending!.Enqueue(t);
    }

    private void Store(nint target, byte[] data)
    {
        if (_read is null || data.Length == 0) return;
        _read[target] = data;
    }

    private void Next()
    {
        if (_pending is { Count: > 0 } q) { Request(q.Dequeue()); return; }
        FinishRead(failed: false);
    }

    private void FinishRead(bool failed)
    {
        var read = _read;
        _pending = null;
        _read = null;
        _incrData = null;
        _current = 0;
        if (!failed && read is { Count: > 0 })
        {
            var content = ToContent(read);
            if (content.Formats.Count > 0)
            {
                try { LocalChanged?.Invoke(content); }
                catch (Exception ex) { Log.Error("Appunti copiati", ex); }
            }
        }
        if (_changedWhileReading)
        {
            _changedWhileReading = false;
            if (X11.XGetSelectionOwner(_d, _clipboard) is var owner && owner != 0 && owner != _win) StartRead(X11.CurrentTime);
        }
    }

    /// <summary>Dai formati di X11 a quelli che viaggiano in rete (vedi <see cref="PortableFormats"/>).</summary>
    private ClipContent ToContent(Dictionary<nint, byte[]> read)
    {
        var formats = new List<ClipFormat>();
        foreach (var (target, data) in read)
        {
            if (target == _uriList || target == _gnomeFiles)
            {
                var paths = Encoding.UTF8.GetString(data).TrimEnd('\0').Split('\n')
                    .Select(FileReceiver.PathFromUri).OfType<string>().ToList();
                if (paths.Count > 0)
                    formats.Add(new ClipFormat(ClipboardSync.LocalFilesFormat, Encoding.UTF8.GetBytes(string.Join('\0', paths))));
            }
            else if (target == _html) formats.Add(new ClipFormat(PortableFormats.Html, PortableFormats.ToCfHtml(DecodeHtml(data))));
            else if (target == _rtf) formats.Add(new ClipFormat("Rich Text Format", data));
            else if (target == _png)
            {
                formats.Add(new ClipFormat(PortableFormats.Png, data));
                // Paint e i programmi vecchi di Windows leggono solo CF_DIB. Solo per immagini non enormi: è senza compressione.
                if (data.Length < 8 * 1024 * 1024 && PortableFormats.PngToDib(data) is { Length: < 40 * 1024 * 1024 } dib)
                    formats.Add(new ClipFormat(PortableFormats.Dib, dib));
            }
            else
            {
                var s = target == _string ? Encoding.Latin1.GetString(data) : Encoding.UTF8.GetString(data);
                formats.Add(new ClipFormat(PortableFormats.Text, PortableFormats.ToUnicodeText(s.TrimEnd('\0'))));
            }
        }
        return new ClipContent(formats);
    }

    /// <summary>Firefox mette in text/html l'UTF-16 con il BOM; gli altri UTF-8.</summary>
    private static string DecodeHtml(byte[] data) =>
        data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE ? Encoding.Unicode.GetString(data, 2, data.Length - 2).TrimEnd('\0')
        : Encoding.UTF8.GetString(data).TrimEnd('\0');

    // ───────────────────────────── scrittura ─────────────────────────────

    private void Serve(ClipContent content)
    {
        var serving = new Dictionary<nint, byte[]>();
        foreach (var f in content.Formats)
        {
            switch (f.Name)
            {
                case PortableFormats.Text:
                    var utf8 = Encoding.UTF8.GetBytes(PortableFormats.FromUnicodeText(f.Data));
                    foreach (var t in new[] { _utf8, _textPlainUtf8, _text, _string, _textPlain }) serving[t] = utf8;
                    break;
                case PortableFormats.Html when PortableFormats.FromCfHtml(f.Data) is { } html:
                    serving[_html] = Encoding.UTF8.GetBytes(html);
                    break;
                case "Rich Text Format":
                    serving[_rtf] = f.Data;
                    break;
                case PortableFormats.Png:
                    serving[_png] = f.Data;
                    break;
            }
        }
        // Una schermata fatta con Stamp su Windows arriva solo come CF_DIB.
        if (!serving.ContainsKey(_png) && content.Formats.FirstOrDefault(f => f.Name == PortableFormats.Dib) is { } dibFormat
            && PortableFormats.DibToPng(dibFormat.Data) is { } png)
            serving[_png] = png;

        if (serving.Count == 0) return;
        _servingOffer = null;
        _serving = serving;
        _servingSince = X11.CurrentTime;
        X11.XSetSelectionOwner(_d, _clipboard, _win, X11.CurrentTime);
        if (X11.XGetSelectionOwner(_d, _clipboard) != _win) Log.Warn("Appunti X11: impossibile diventare proprietario della selezione");
        X11.XFlush(_d);
    }

    /// <summary>File copiati su un altro PC: si offrono come se li avesse copiati il gestore dei file.</summary>
    public void SetFiles(Guid offerId)
    {
        _queue.Enqueue(() =>
        {
            // Segnaposto: i percorsi veri si conoscono solo dopo il download, alla prima richiesta.
            _serving = new Dictionary<nint, byte[]> { [_uriList] = [], [_gnomeFiles] = [] };
            _servingOffer = offerId;
            _servingSince = X11.CurrentTime;
            X11.XSetSelectionOwner(_d, _clipboard, _win, X11.CurrentTime);
            X11.XFlush(_d);
        });
        _waker.Wake();
    }

    private void OnSelectionRequest(nint requestor, nint selection, nint target, nint property, nint time)
    {
        if (property == 0) property = target; // client vecchi (ICCCM)
        if (selection == _clipboard && _servingOffer is { } offerId && (target == _uriList || target == _gnomeFiles)
            && _serving.TryGetValue(target, out var cached) && cached.Length == 0 && Files is { } files)
        {
            // Si risponde quando i file sono sul disco: il programma che incolla aspetta.
            files.MaterializeAsync(offerId).ContinueWith(t =>
            {
                var paths = t.IsCompletedSuccessfully ? t.Result : null;
                _queue.Enqueue(() =>
                {
                    if (paths is { Length: > 0 } && _servingOffer == offerId)
                    {
                        var uris = paths.Select(FileReceiver.UriFromPath).ToList();
                        _serving[_uriList] = Encoding.UTF8.GetBytes(string.Join("\r\n", uris) + "\r\n");
                        _serving[_gnomeFiles] = Encoding.UTF8.GetBytes("copy\n" + string.Join("\n", uris));
                    }
                    Reply(requestor, selection, target, property, time, paths is { Length: > 0 } && WriteTarget(requestor, target, property));
                });
                _waker.Wake();
            }, TaskScheduler.Default);
            return;
        }
        var ok = false;
        if (selection == _clipboard && _serving.Count > 0)
        {
            if (target == _targets)
            {
                var atoms = _serving.Keys.Append(_targets).Append(_timestamp).ToArray();
                fixed (nint* p = atoms)
                    X11.XChangeProperty(_d, requestor, property, X11.XA_ATOM, 32, X11.PropModeReplace, (byte*)p, atoms.Length);
                ok = true;
            }
            else if (target == _timestamp)
            {
                var t = _servingSince;
                X11.XChangeProperty(_d, requestor, property, X11.XA_INTEGER, 32, X11.PropModeReplace, (byte*)&t, 1);
                ok = true;
            }
            else ok = WriteTarget(requestor, target, property);
        }
        Reply(requestor, selection, target, property, time, ok);
    }

    private bool WriteTarget(nint requestor, nint target, nint property)
    {
        if (!_serving.TryGetValue(target, out var data) || data.Length == 0) return false;
        if (data.Length > _maxProperty)
        {
            Log.Info($"Appunti X11: {X11.AtomName(_d, target)} troppo grande per una sola richiesta ({data.Length} byte)");
            return false;
        }
        var type = target == _text ? _utf8 : target;
        fixed (byte* p = data)
            X11.XChangeProperty(_d, requestor, property, type, 8, X11.PropModeReplace, p, data.Length);
        return true;
    }

    private void Reply(nint requestor, nint selection, nint target, nint property, nint time, bool ok)
    {
        var reply = new X11.XEvent { Type = X11.SelectionNotify };
        reply.SetInt(16, 1); // send_event
        reply.SetLong(24, _d);
        reply.SetLong(32, requestor);
        reply.SetLong(40, selection);
        reply.SetLong(48, target);
        reply.SetLong(56, ok ? property : 0);
        reply.SetLong(64, time);
        X11.XSendEvent(_d, requestor, 0, 0, ref reply);
        X11.XFlush(_d);
    }

    public void Dispose()
    {
        _stop = true;
        _waker.Wake();
        _thread.Join(1000);
        try
        {
            X11.XDestroyWindow(_d, _win);
            X11.XCloseDisplay(_d);
        }
        catch { }
        _waker.Dispose();
    }
}
