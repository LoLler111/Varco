using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Varco.Core;
using Varco.Core.Input;
using Varco.Core.Protocol;

namespace Varco.Unix.Linux;

/// <summary>
/// Mouse e tastiera su Linux con X11 (Xorg).
///  • Si osserva l'input con gli eventi "raw" di XInput2 sulla finestra radice: arrivano per ogni movimento, pulsante e
///    tasto, a qualunque finestra vadano, e dicono da quale dispositivo vengono. Quelli di XTest (iniettati da Varco o da
///    altri programmi) non contano come input fisico.
///  • Mentre si comanda un altro PC, Varco prende mouse e tastiera (XGrabPointer, XGrabKeyboard): le altre finestre non
///    ricevono più niente. Il cursore, nascosto con XFixes, torna al centro dopo ogni movimento: lo spostamento si misura
///    da lì, con l'accelerazione di X già applicata (come l'hook di Windows).
///  • Sul PC comandato l'input arriva con XTest. I tasti viaggiano come scancode di Windows: in X11 il keycode è il codice
///    evdev più 8 (vedi <see cref="KeyMap"/>).
///  • I tasti multimediali si prendono con XGrabKey, se il desktop non li ha già presi: così Varco può mandarli al PC che
///    suona invece di lasciarli anche qui (vedi <see cref="MediaKeysGrabbed"/>).
/// Tutto Xlib gira su un thread solo (<see cref="Post"/>), come vuole l'interfaccia.
/// </summary>
internal sealed unsafe class X11Input : IInputPlatform, IDisposable
{
    private readonly nint _d;
    private readonly nint _root;
    private readonly int _xiOpcode;
    private readonly Thread _thread;
    private readonly ConcurrentQueue<Action> _queue = new();
    private readonly X11.Waker _waker = new();
    private readonly HashSet<int> _xtestDevices = [];
    private volatile bool _stop;
    private bool _grabbed, _cursorHidden, _idleHidden;
    private int _wheelRemainderV, _wheelRemainderH;
    private IReadOnlyList<Rect> _monitors = [];
    private long _monitorsAt;
    private readonly object _monitorGate = new();
    private readonly nint _atomActiveWindow, _atomWmState, _atomFullscreen;

    /// <summary>Codici evdev di muto, volume giù/su, brano successivo, play/pausa, brano precedente, stop.</summary>
    private static readonly int[] MediaEvdev = [113, 114, 115, 163, 164, 165, 166];
    /// <summary>Keycode X11 dei tasti multimediali presi da Varco; vuoto se il desktop li usa già.</summary>
    private readonly HashSet<int> _mediaKeycodes = [];
    /// <summary>Tasti multimediali premuti che restano a questo PC: al rilascio si rifanno qui, senza la presa di Varco.</summary>
    private readonly HashSet<int> _replayLocal = [];

    /// <summary>
    /// Varco ha i tasti multimediali tutti per sé, quindi può mandarli altrove senza che agiscano anche qui. Se il desktop
    /// li ha già presi (GNOME, KDE, Xfce con il plugin del volume…) X11 non li dà a nessun altro: restano a questo PC.
    /// </summary>
    public bool MediaKeysGrabbed => Volatile.Read(ref _mediaGrabbed);
    private bool _mediaGrabbed;

    public InputCoordinator? Coordinator { get; set; }

    /// <summary>
    /// Solo per le prove con Xvfb, dove non c'è un mouse vero: l'input simulato con xdotool (XTest) conta come fisico.
    /// Mai su un PC che viene comandato: scambierebbe per fisico anche l'input iniettato da Varco.
    /// </summary>
    private static readonly bool XTestIsPhysical = Environment.GetEnvironmentVariable("VARCO_TEST_XTEST_IS_PHYSICAL") == "1";

    /// <summary>Ultimo input fisico (TickCount64), per il master del gruppo e il blocco di gruppo.</summary>
    public long LastPhysicalInputMs => Interlocked.Read(ref _lastPhysical);
    private long _lastPhysical;

    private X11Input(nint display)
    {
        _d = display;
        _root = X11.XDefaultRootWindow(_d);
        if (X11.XQueryExtension(_d, "XInputExtension", out _xiOpcode, out _, out _) == 0)
            throw new InvalidOperationException("Il server X non ha XInput2");
        int major = 2, minor = 1;
        if (X11.XIQueryVersion(_d, ref major, ref minor) != 0)
            throw new InvalidOperationException("Serve XInput 2.1 o successivo");
        if (X11.XTestQueryExtension(_d, out _, out _, out _, out _) == 0)
            throw new InvalidOperationException("Il server X non ha XTest");
        _atomActiveWindow = X11.XInternAtom(_d, "_NET_ACTIVE_WINDOW", 0);
        _atomWmState = X11.XInternAtom(_d, "_NET_WM_STATE", 0);
        _atomFullscreen = X11.XInternAtom(_d, "_NET_WM_STATE_FULLSCREEN", 0);

        // Eventi raw di tutti i dispositivi master: il dispositivo vero sta in sourceid.
        var mask = stackalloc byte[3];
        foreach (var ev in new[] { X11.XI_RawKeyPress, X11.XI_RawKeyRelease, X11.XI_RawButtonPress, X11.XI_RawButtonRelease, X11.XI_RawMotion })
            mask[ev >> 3] |= (byte)(1 << (ev & 7));
        var m = new X11.XIEventMask { DeviceId = X11.XIAllMasterDevices, MaskLen = 3, Mask = mask };
        X11.XISelectEvents(_d, _root, &m, 1);
        FindXTestDevices();
        GrabMediaKeys();
        // Tasto tenuto premuto: solo pressioni ripetute, senza i rilasci finti che X11 metterebbe fra una e l'altra.
        X11.XkbSetDetectableAutoRepeat(_d, 1, out _);
        X11.XFlush(_d);

        _thread = new Thread(Loop) { IsBackground = true, Name = "Varco X11 input", Priority = ThreadPriority.AboveNormal };
    }

    /// <summary>Apre il display ($DISPLAY) e parte. Errore con un messaggio chiaro se non c'è X11.</summary>
    public static X11Input Open()
    {
        X11.XInitThreads();
        X11.InstallErrorHandler();
        var d = X11.XOpenDisplay(0);
        if (d == 0) throw new InvalidOperationException($"Impossibile aprire il display X11 \"{Environment.GetEnvironmentVariable("DISPLAY")}\"");
        var input = new X11Input(d);
        input._thread.Start();
        return input;
    }

    /// <summary>I dispositivi XTest ("Virtual core XTEST pointer/keyboard"): il loro input è simulato, non fisico.</summary>
    private void FindXTestDevices()
    {
        var info = X11.XIQueryDevice(_d, 0, out var count); // XIAllDevices
        try
        {
            for (var i = 0; i < count; i++)
            {
                var name = Marshal.PtrToStringUTF8((nint)info[i].Name) ?? "";
                if (name.Contains("XTEST", StringComparison.OrdinalIgnoreCase)) _xtestDevices.Add(info[i].DeviceId);
            }
        }
        finally { if (info is not null) X11.XIFreeDeviceInfo(info); }
        Log.Info($"X11: dispositivi XTest {string.Join(", ", _xtestDevices)} (input simulato, non conta come fisico)");
    }

    private void GrabMediaKeys()
    {
        if (Environment.GetEnvironmentVariable("VARCO_NO_MEDIA_GRAB") == "1") return;
        var before = X11.ErrorCount;
        foreach (var ev in MediaEvdev)
            X11.XGrabKey(_d, ev + 8, X11.AnyModifier, _root, 0, X11.GrabModeAsync, X11.GrabModeAsync);
        X11.XSync(_d, 0);
        if (X11.ErrorCount == before)
        {
            foreach (var ev in MediaEvdev) _mediaKeycodes.Add(ev + 8);
            Volatile.Write(ref _mediaGrabbed, true);
            Log.Info("X11: tasti multimediali presi da Varco (vanno al PC che suona)");
            return;
        }
        // Tutti o nessuno: con metà dei tasti al desktop il comportamento sarebbe incomprensibile.
        foreach (var ev in MediaEvdev) X11.XUngrabKey(_d, ev + 8, X11.AnyModifier, _root);
        X11.XSync(_d, 0);
        Log.Info("X11: il desktop usa già i tasti multimediali, restano a questo PC (non vanno al PC che suona)");
    }

    // ───────────────────────────── ciclo degli eventi ─────────────────────────────

    private void Loop()
    {
        var fds = stackalloc X11.PollFd[2];
        fds[0] = new X11.PollFd { Fd = X11.XConnectionNumber(_d), Events = X11.POLLIN };
        fds[1] = new X11.PollFd { Fd = _waker.Fd, Events = X11.POLLIN };
        while (!_stop)
        {
            try
            {
                RunQueue();
                var moved = false;
                while (X11.XPending(_d) > 0)
                {
                    X11.XEvent e;
                    X11.XNextEvent(_d, out e);
                    if (e.Type == X11.GenericEvent) moved |= OnGeneric(&e);
                    else if (_grabbed) moved |= OnGrabbed(&e);
                    else if (e.Type is X11.KeyPress or X11.KeyRelease) OnCoreKey((int)e.UInt(84), e.Type == X11.KeyRelease);
                }
                // Un solo XQueryPointer per tutti i movimenti in coda: i mouse a 1000 Hz ne mandano molti.
                if (moved) OnMotion();
                RunQueue();
                if (X11.XPending(_d) > 0) continue;
                fds[0].Revents = fds[1].Revents = 0;
                X11.poll(fds, 2, 100);
                if ((fds[1].Revents & X11.POLLIN) != 0) _waker.Drain();
            }
            catch (Exception ex)
            {
                Log.Error("Input X11", ex);
            }
        }
    }

    private void RunQueue()
    {
        var any = false;
        while (_queue.TryDequeue(out var a))
        {
            any = true;
            try { a(); } catch (Exception ex) { Log.Error("Azione di input X11", ex); }
        }
        if (any) X11.XFlush(_d);
    }

    /// <summary>Un evento raw. Restituisce true se è un movimento fisico (il cursore si legge dopo, una volta sola).</summary>
    private bool OnGeneric(X11.XEvent* e)
    {
        var cookie = *(X11.XGenericEventCookie*)e;
        if (cookie.Extension != _xiOpcode || X11.XGetEventData(_d, ref cookie) == 0) return false;
        try
        {
            var raw = (X11.XIRawEvent*)cookie.Data;
            if (_xtestDevices.Contains(raw->SourceId) && !XTestIsPhysical) return false; // simulato (da Varco o da un altro programma)
            Interlocked.Exchange(ref _lastPhysical, Environment.TickCount64);
            var c = Coordinator;
            if (c is null) return false;
            switch (cookie.EvType)
            {
                case X11.XI_RawMotion:
                    return true;
                case X11.XI_RawButtonPress:
                case X11.XI_RawButtonRelease:
                    OnButton(c, raw->Detail, cookie.EvType == X11.XI_RawButtonPress);
                    return false;
                case X11.XI_RawKeyPress:
                case X11.XI_RawKeyRelease:
                    if (_mediaKeycodes.Contains(raw->Detail)) return false; // arriva come evento normale (presa di Varco)
                    if (KeyMap.FromEvdev(raw->Detail - 8) is { } k)
                        c.OnLocalKey(k.Vk, k.Scan, k.Flags(up: cookie.EvType == X11.XI_RawKeyRelease));
                    return false;
            }
            return false;
        }
        finally { X11.XFreeEventData(_d, ref cookie); }
    }

    /// <summary>
    /// Mentre Varco tiene mouse e tastiera (si comanda un altro PC) il server X non gli manda più gli eventi raw: arrivano
    /// gli eventi normali, proprio per via della presa. Questi hanno anche la ripetizione dei tasti tenuti premuti, che
    /// serve: il PC comandato non la fa da sé con l'input iniettato.
    /// </summary>
    private bool OnGrabbed(X11.XEvent* e)
    {
        var c = Coordinator;
        if (c is null) return false;
        Interlocked.Exchange(ref _lastPhysical, Environment.TickCount64);
        switch (e->Type)
        {
            case X11.MotionNotify:
                return true;
            case X11.ButtonPress:
            case X11.ButtonRelease:
                OnButton(c, (int)e->UInt(84), e->Type == X11.ButtonPress);
                return false;
            case X11.KeyPress:
            case X11.KeyRelease:
                OnCoreKey((int)e->UInt(84), e->Type == X11.KeyRelease);
                return false;
        }
        return false;
    }

    /// <summary>
    /// Un tasto arrivato per una presa di Varco: tutta la tastiera mentre si comanda un altro PC, oppure un tasto
    /// multimediale. Un tasto multimediale che resta a questo PC (suona qui) non è arrivato a nessun altro: si rifà qui.
    /// </summary>
    private void OnCoreKey(int keycode, bool up)
    {
        Interlocked.Exchange(ref _lastPhysical, Environment.TickCount64);
        if (Coordinator is not { } c || KeyMap.FromEvdev(keycode - 8) is not { } k) return;
        var taken = c.OnLocalKey(k.Vk, k.Scan, k.Flags(up));
        if (!KeyCodes.IsMediaKey(k.Vk) || (!_grabbed && !_mediaKeycodes.Contains(keycode))) return;
        if (!up)
        {
            if (!taken) _replayLocal.Add(keycode);
            return;
        }
        if (_replayLocal.Remove(keycode)) ReplayLocally(keycode);
    }

    /// <summary>
    /// Rifà un tasto su questo PC senza le prese di Varco, così arriva al desktop o all'app come se Varco non ci fosse.
    /// Pressione e rilascio insieme, al rilascio: fra i due il desktop avrebbe la tastiera e Varco non potrebbe riprenderla.
    /// </summary>
    private void ReplayLocally(int keycode)
    {
        var passive = _mediaKeycodes.Contains(keycode);
        Log.Debug($"Tasto multimediale {keycode} rifatto su questo PC");
        if (_grabbed) X11.XUngrabKeyboard(_d, X11.CurrentTime);
        if (passive) X11.XUngrabKey(_d, keycode, X11.AnyModifier, _root);
        X11.XTestFakeKeyEvent(_d, (uint)keycode, 1, 0);
        X11.XTestFakeKeyEvent(_d, (uint)keycode, 0, 0);
        X11.XSync(_d, 0);
        if (passive) X11.XGrabKey(_d, keycode, X11.AnyModifier, _root, 0, X11.GrabModeAsync, X11.GrabModeAsync);
        if (_grabbed) X11.XGrabKeyboard(_d, _root, 0, X11.GrabModeAsync, X11.GrabModeAsync, X11.CurrentTime);
        X11.XFlush(_d);
    }

    private void OnButton(InputCoordinator c, int button, bool down)
    {
        ShowIdleCursor();
        switch (button)
        {
            // Rotella: in X11 sono pulsanti, uno scatto = premuto e rilasciato. Conta solo la pressione.
            case 4: if (down) c.OnLocalWheel(120, false); return;
            case 5: if (down) c.OnLocalWheel(-120, false); return;
            case 6: if (down) c.OnLocalWheel(-120, true); return;
            case 7: if (down) c.OnLocalWheel(120, true); return;
        }
        MouseButton? b = button switch
        {
            1 => MouseButton.Left,
            2 => MouseButton.Middle,
            3 => MouseButton.Right,
            8 => MouseButton.X1,
            9 => MouseButton.X2,
            _ => null,
        };
        if (b is { } mb) c.OnLocalButton(mb, down);
    }

    private void OnMotion()
    {
        ShowIdleCursor();
        X11.XQueryPointer(_d, _root, out _, out _, out var x, out var y, out _, out _, out _);
        var c = Coordinator;
        if (c is null) return;
        c.OnLocalMouseMove(x, y);
        // Mentre si comanda un altro PC il cursore torna al punto di parcheggio: il prossimo movimento si misura da lì.
        if (c.Mode == InputMode.Controlling && (x, y) != _park)
        {
            X11.XWarpPointer(_d, 0, _root, 0, 0, 0, 0, _park.X, _park.Y);
            X11.XFlush(_d);
        }
    }

    private (int X, int Y) _park;

    // ───────────────────────────── IInputPlatform ─────────────────────────────

    /// <summary>Esegue sul thread di Xlib e aspetta il risultato (al massimo 2 secondi, poi il valore predefinito).</summary>
    public T Invoke<T>(Func<T> func)
    {
        if (Environment.CurrentManagedThreadId == _thread.ManagedThreadId) return func();
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try { tcs.SetResult(func()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task.Wait(2000) ? tcs.Task.Result : default!;
    }

    /// <summary>
    /// Come un tocco del mouse per il conto dell'inattività del server X (salvaschermo, DPMS, e il contatore IDLETIME da
    /// cui i desktop decidono quando spegnere lo schermo e bloccare): un movimento nullo con XTest, che non sposta niente.
    /// </summary>
    public void PokeIdle() => Post(() =>
    {
        X11.XResetScreenSaver(_d);
        X11.XTestFakeRelativeMotionEvent(_d, 0, 0, 0);
    });

    /// <summary>Spegnimento dello schermo secondo il server X (DPMS o salvaschermo), in secondi; 0 = mai.</summary>
    public int ScreenSaverTimeoutSeconds() => Invoke(() =>
    {
        var values = new List<int>();
        if (X11.DPMSQueryExtension(_d, out _, out _) != 0 && X11.DPMSInfo(_d, out _, out var enabled) != 0 && enabled != 0
            && X11.DPMSGetTimeouts(_d, out var standby, out var suspend, out var off) != 0)
            values.AddRange(new[] { standby, suspend, off }.Where(v => v > 0).Select(v => (int)v));
        if (X11.XGetScreenSaver(_d, out var timeout, out _, out _, out _) != 0 && timeout > 0) values.Add(timeout);
        return values.Count > 0 ? values.Min() : 0;
    });

    public void Post(Action action)
    {
        if (Environment.CurrentManagedThreadId == _thread.ManagedThreadId) { action(); return; }
        _queue.Enqueue(action);
        _waker.Wake();
    }

    public IReadOnlyList<Rect> GetMonitors()
    {
        // Chiamato a ogni movimento vicino ai bordi: lo rileggo al massimo ogni 2 secondi.
        var now = Environment.TickCount64;
        if (_monitors.Count > 0 && now - Interlocked.Read(ref _monitorsAt) < 2000) return _monitors;
        IReadOnlyList<Rect> list = [];
        lock (_monitorGate)
        {
            var info = X11.XRRGetMonitors(_d, _root, 1, out var count);
            if (info is not null)
            {
                var rects = new List<(Rect R, bool Primary)>();
                for (var i = 0; i < count; i++)
                    rects.Add((new Rect(info[i].X, info[i].Y, info[i].X + info[i].Width, info[i].Y + info[i].Height), info[i].Primary != 0));
                X11.XRRFreeMonitors(info);
                list = rects.OrderByDescending(r => r.Primary).Select(r => r.R).ToList();
            }
            if (list.Count == 0)
            {
                var s = X11.XDefaultScreen(_d);
                list = [new Rect(0, 0, X11.XDisplayWidth(_d, s), X11.XDisplayHeight(_d, s))];
            }
        }
        _monitors = list;
        Interlocked.Exchange(ref _monitorsAt, now);
        return list;
    }

    public (int X, int Y) GetCursorPos()
    {
        X11.XQueryPointer(_d, _root, out _, out _, out var x, out var y, out _, out _, out _);
        return (x, y);
    }

    public void SetCursorPos(int x, int y)
    {
        X11.XWarpPointer(_d, 0, _root, 0, 0, 0, 0, x, y);
        X11.XFlush(_d);
    }

    /// <summary>Inizio del controllo di un altro PC: Varco prende mouse e tastiera, nasconde il cursore e lo porta al centro.</summary>
    public (int X, int Y) ParkCursor(int x, int y)
    {
        _park = (x, y);
        Grab();
        SetCursorPos(x, y);
        return (x, y);
    }

    private void Grab()
    {
        if (_grabbed) return;
        var mask = (uint)(X11.PointerMotionMask | X11.ButtonPressMask | X11.ButtonReleaseMask);
        var p = X11.XGrabPointer(_d, _root, 0, mask, X11.GrabModeAsync, X11.GrabModeAsync, 0, 0, X11.CurrentTime);
        var k = X11.XGrabKeyboard(_d, _root, 0, X11.GrabModeAsync, X11.GrabModeAsync, X11.CurrentTime);
        if (p != X11.GrabSuccess || k != X11.GrabSuccess)
            Log.Warn($"X11: mouse o tastiera già presi da un altro programma (puntatore {p}, tastiera {k}): " +
                     "l'input arriva anche a questo PC finché non li lascia");
        HideCursor(true);
        _grabbed = true;
        X11.XFlush(_d);
    }

    private void Ungrab()
    {
        if (!_grabbed) return;
        X11.XUngrabPointer(_d, X11.CurrentTime);
        X11.XUngrabKeyboard(_d, X11.CurrentTime);
        HideCursor(false);
        _grabbed = false;
        X11.XFlush(_d);
    }

    private void HideCursor(bool hide)
    {
        if (hide == _cursorHidden) return;
        if (hide) X11.XFixesHideCursor(_d, _root); else X11.XFixesShowCursor(_d, _root);
        _cursorHidden = hide;
    }

    /// <summary>Dal coordinatore: fuori dal controllo di un altro PC si lasciano mouse e tastiera.</summary>
    public void OnModeChanged(InputMode mode, Guid? peer)
    {
        if (mode != InputMode.Controlling) Post(Ungrab);
    }

    public void InjectMoveTo(int x, int y)
    {
        X11.XTestFakeMotionEvent(_d, -1, x, y, 0);
        X11.XFlush(_d);
    }

    public void InjectButton(MouseButton button, bool down)
    {
        uint b = button switch
        {
            MouseButton.Left => 1,
            MouseButton.Middle => 2,
            MouseButton.Right => 3,
            MouseButton.X1 => 8,
            MouseButton.X2 => 9,
            _ => 0,
        };
        if (b == 0) return;
        X11.XTestFakeButtonEvent(_d, b, down ? 1 : 0, 0);
        X11.XFlush(_d);
    }

    /// <summary>La rotella di Windows conta 120 per scatto (anche mezzi scatti, dai touchpad): in X11 ogni scatto è un clic.</summary>
    public void InjectWheel(int delta, bool horizontal)
    {
        ref var rest = ref horizontal ? ref _wheelRemainderH : ref _wheelRemainderV;
        rest += delta;
        while (Math.Abs(rest) >= 120)
        {
            var positive = rest > 0;
            // Verticale: positivo = su (4). Orizzontale: positivo = destra (7).
            uint b = horizontal ? (positive ? 7u : 6u) : (positive ? 4u : 5u);
            X11.XTestFakeButtonEvent(_d, b, 1, 0);
            X11.XTestFakeButtonEvent(_d, b, 0, 0);
            rest -= positive ? 120 : -120;
        }
        X11.XFlush(_d);
    }

    public void InjectKey(ushort vk, ushort scan, KeyFlags flags)
    {
        if (KeyMap.ToEvdev(vk, scan, flags) is not int code)
        {
            Log.Debug($"Tasto senza equivalente su Linux: VK {vk:X2}, scancode {scan:X2}");
            return;
        }
        var keycode = code + 8;
        // Un tasto multimediale preso da Varco tornerebbe a Varco come se fosse premuto qui: lo inietto senza la presa.
        var passive = _mediaKeycodes.Contains(keycode);
        if (passive) X11.XUngrabKey(_d, keycode, X11.AnyModifier, _root);
        X11.XTestFakeKeyEvent(_d, (uint)keycode, flags.HasFlag(KeyFlags.Up) ? 0 : 1, 0);
        if (passive)
        {
            X11.XSync(_d, 0);
            X11.XGrabKey(_d, keycode, X11.AnyModifier, _root, 0, X11.GrabModeAsync, X11.GrabModeAsync);
        }
        X11.XFlush(_d);
        Log.Debug($"Tasto iniettato: VK {vk:X2} scancode {scan:X2}{(flags.HasFlag(KeyFlags.Extended) ? " E0" : "")} → keycode X11 {code + 8}{(flags.HasFlag(KeyFlags.Up) ? " su" : " giù")}");
    }

    public LockKeys? GetLockKeys()
    {
        if (X11.XkbGetIndicatorState(_d, X11.XkbUseCoreKbd, out var state) != 0) return null;
        // Nella mappa xkb standard le spie sono in quest'ordine: Bloc Maiusc, Bloc Num, Bloc Scorr.
        var keys = LockKeys.None;
        if ((state & 1) != 0) keys |= LockKeys.Caps;
        if ((state & 2) != 0) keys |= LockKeys.Num;
        if ((state & 4) != 0) keys |= LockKeys.Scroll;
        return keys;
    }

    public void SetLockKeys(LockKeys state)
    {
        if (GetLockKeys() is not { } now) return;
        foreach (var (key, code) in new[] { (LockKeys.Caps, 58), (LockKeys.Num, 69), (LockKeys.Scroll, 70) })
        {
            if (now.HasFlag(key) == state.HasFlag(key)) continue;
            X11.XTestFakeKeyEvent(_d, (uint)(code + 8), 1, 0);
            X11.XTestFakeKeyEvent(_d, (uint)(code + 8), 0, 0);
        }
        X11.XFlush(_d);
    }

    /// <summary>La finestra attiva è a schermo intero (_NET_WM_STATE_FULLSCREEN)? Vale per il monitor dove sta il cursore.</summary>
    public bool IsFullscreenAppAt(int x, int y)
    {
        if (ReadWindowProperty(_root, _atomActiveWindow, X11.XA_WINDOW) is not { Length: > 0 } active || active[0] == 0) return false;
        return ReadWindowProperty(active[0], _atomWmState, X11.XA_ATOM) is { } states && states.Contains(_atomFullscreen);
    }

    private nint[]? ReadWindowProperty(nint window, nint property, int type)
    {
        if (X11.XGetWindowProperty(_d, window, property, 0, 64, 0, type, out _, out var format, out var n, out _, out var data) != 0 || data == 0)
            return null;
        try
        {
            if (format != 32 || n == 0) return [];
            var result = new nint[n];
            for (var i = 0; i < n; i++) result[i] = ((nint*)data)[i]; // formato 32: long in memoria
            return result;
        }
        finally { X11.XFree(data); }
    }

    /// <summary>Il controllo è passato altrove: il cursore resta fermo sul bordo, lo nascondo fino al prossimo movimento.</summary>
    public void HideIdleCursor()
    {
        if (_cursorHidden) return;
        HideCursor(true);
        _idleHidden = true;
        X11.XFlush(_d);
    }

    private void ShowIdleCursor()
    {
        if (!_idleHidden) return;
        _idleHidden = false;
        if (!_grabbed) HideCursor(false);
    }

    public void Dispose()
    {
        _stop = true;
        _waker.Wake();
        _thread.Join(1000);
        try { Ungrab(); X11.XCloseDisplay(_d); } catch { }
        _waker.Dispose();
    }
}
