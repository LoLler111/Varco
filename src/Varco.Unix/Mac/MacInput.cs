using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Varco.Core;
using Varco.Core.Input;
using Varco.Core.Protocol;

namespace Varco.Unix.Mac;

/// <summary>
/// Mouse e tastiera su macOS.
///  • Un event tap di sessione vede ogni evento di mouse e tastiera prima delle app e, mentre si comanda un altro PC, lo
///    blocca (restituisce NULL). Serve il permesso «Monitoraggio dell'input» (e «Accessibilità» per iniettare).
///  • Mentre si comanda un altro PC il cursore resta fermo e nascosto (CGAssociateMouseAndMouseCursorPosition): gli
///    spostamenti si leggono dai campi delta degli eventi.
///  • Sul PC comandato l'input si inietta con CGEventPost, marcato con un valore in kCGEventSourceUserData per non
///    scambiarlo per input fisico. Il doppio clic va dichiarato (kCGMouseEventClickState), e i modificatori vanno messi
///    a mano in ogni evento.
///  • I tasti multimediali (volume, play/pausa, brani) non sono tasti: sono eventi "di sistema" (NSSystemDefined, sottotipo
///    8) con il codice NX_KEYTYPE_* nei dati. Si leggono e si creano con NSEvent.
/// Le coordinate sono in punti (come tutto su macOS), non in pixel: sui Retina un monitor 4K vale 1920×1080 nel layout.
/// </summary>
internal sealed unsafe class MacInput : IInputPlatform, IDisposable
{
    /// <summary>Marca gli eventi iniettati da Varco ("VARC").</summary>
    private const long Marker = 0x56415243;

    private readonly Thread _tapThread, _injectThread;
    private readonly BlockingCollection<Action> _queue = new();
    private readonly nint _source;
    private readonly bool _iso;
    private nint _tap, _runLoop;
    private GCHandle _self;
    private readonly ManualResetEventSlim _started = new();
    private string? _startError;

    private (double X, double Y) _park;
    private bool _parked;
    private ulong _injectFlags;
    private int _buttonsDown; // bit per MouseButton, per gli eventi di trascinamento iniettati
    private (double X, double Y) _injectPos;
    private int _wheelV, _wheelH;
    private long _lastClickAt;
    private MouseButton _lastClickButton;
    private (double X, double Y) _lastClickPos;
    private int _clickCount;
    private readonly HashSet<int> _modsDown = [];

    public InputCoordinator? Coordinator { get; set; }
    public long LastPhysicalInputMs => Interlocked.Read(ref _lastPhysical);
    private long _lastPhysical;

    private MacInput()
    {
        _source = Mac.CGEventSourceCreate(Mac.EventSourceStateHIDSystemState);
        try { _iso = Mac.KBGetLayoutType(Mac.LMGetKbdType()) == Mac.KeyboardISO; } catch { _iso = false; }
        _tapThread = new Thread(TapLoop) { IsBackground = true, Name = "Varco event tap", Priority = ThreadPriority.AboveNormal };
        _injectThread = new Thread(() => { foreach (var a in _queue.GetConsumingEnumerable()) Run(a); })
            { IsBackground = true, Name = "Varco iniezione", Priority = ThreadPriority.AboveNormal };
    }

    public static MacInput Open()
    {
        if (!Mac.CGPreflightListenEventAccess())
        {
            Mac.CGRequestListenEventAccess();
            throw new InvalidOperationException("Varco non ha il permesso di vedere mouse e tastiera. Aprilo in " +
                "Impostazioni di sistema › Privacy e sicurezza › Monitoraggio dell'input, poi riavvia Varco.");
        }
        if (!Mac.CGPreflightPostEventAccess())
        {
            Mac.CGRequestPostEventAccess();
            Log.Warn("Varco non ha il permesso Accessibilità: da altri PC non si potrà comandare questo Mac " +
                     "(Impostazioni di sistema › Privacy e sicurezza › Accessibilità)");
        }
        var input = new MacInput();
        input._tapThread.Start();
        input._started.Wait(5000);
        if (input._startError is { } err) throw new InvalidOperationException(err);
        input._injectThread.Start();
        try { Mac.LoadAppKit(); } catch (Exception ex) { Log.Warn($"macOS: AppKit non caricato, niente tasti multimediali ({ex.Message})"); }
        input.AllowCursorHidingInBackground();
        Log.Info($"macOS: event tap attivo, tastiera {(input._iso ? "ISO" : "ANSI")}");
        return input;
    }

    private static void Run(Action a)
    {
        try { a(); } catch (Exception ex) { Log.Error("Iniezione macOS", ex); }
    }

    /// <summary>Senza questa proprietà della connessione con il WindowServer, un processo senza finestre non può nascondere il cursore.</summary>
    private void AllowCursorHidingInBackground()
    {
        try
        {
            var cid = Mac._CGSDefaultConnection();
            var key = Mac.CFStringCreateWithCString(0, "SetsCursorInBackground", Mac.kCFStringEncodingUTF8);
            Mac.CGSSetConnectionProperty(cid, cid, key, Mac.BooleanTrue);
            Mac.CFRelease(key);
        }
        catch (Exception ex)
        {
            Log.Warn($"macOS: il cursore resterà visibile al centro mentre comandi un altro PC ({ex.Message})");
        }
    }

    // ───────────────────────────── event tap ─────────────────────────────

    private void TapLoop()
    {
        _self = GCHandle.Alloc(this);
        ulong mask = 0;
        foreach (var t in new[] { Mac.LeftMouseDown, Mac.LeftMouseUp, Mac.RightMouseDown, Mac.RightMouseUp, Mac.MouseMoved,
                     Mac.LeftMouseDragged, Mac.RightMouseDragged, Mac.KeyDown, Mac.KeyUp, Mac.FlagsChanged, Mac.ScrollWheel,
                     Mac.OtherMouseDown, Mac.OtherMouseUp, Mac.OtherMouseDragged, Mac.SystemDefined })
            mask |= 1UL << (int)t;
        _tap = Mac.CGEventTapCreate(Mac.SessionEventTap, Mac.HeadInsertEventTap, Mac.TapOptionDefault, mask,
            (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&OnTap, GCHandle.ToIntPtr(_self));
        if (_tap == 0)
        {
            _startError = "macOS non ha permesso a Varco di vedere mouse e tastiera (event tap rifiutato): " +
                          "controlla Monitoraggio dell'input e Accessibilità in Privacy e sicurezza.";
            _started.Set();
            return;
        }
        var src = Mac.CFMachPortCreateRunLoopSource(0, _tap, 0);
        _runLoop = Mac.CFRunLoopGetCurrent();
        Mac.CFRunLoopAddSource(_runLoop, src, Mac.CommonModes);
        Mac.CGEventTapEnable(_tap, true);
        _started.Set();
        Mac.CFRunLoopRun();
        Mac.CFRelease(src);
    }

    [UnmanagedCallersOnly]
    private static nint OnTap(nint proxy, uint type, nint ev, nint user)
    {
        try
        {
            var self = (MacInput)GCHandle.FromIntPtr(user).Target!;
            return self.Handle(type, ev) ? 0 : ev;
        }
        catch (Exception ex)
        {
            Log.Error("Event tap", ex);
            return ev;
        }
    }

    /// <summary>Un evento dal tap. Restituisce true se va bloccato.</summary>
    private bool Handle(uint type, nint ev)
    {
        if (type is Mac.TapDisabledByTimeout or Mac.TapDisabledByUserInput)
        {
            // macOS spegne il tap se una risposta tarda: lo riaccendo subito.
            Log.Warn("macOS ha sospeso l'event tap: lo riattivo");
            Mac.CGEventTapEnable(_tap, true);
            return false;
        }
        if (Mac.CGEventGetIntegerValueField(ev, Mac.EventSourceUserData) == Marker) return false; // iniettato da Varco
        if (type == Mac.SystemDefined) return OnSystemDefined(ev);
        Interlocked.Exchange(ref _lastPhysical, Environment.TickCount64);
        var c = Coordinator;
        if (c is null) return false;

        switch (type)
        {
            case Mac.MouseMoved:
            case Mac.LeftMouseDragged:
            case Mac.RightMouseDragged:
            case Mac.OtherMouseDragged:
            {
                if (_parked)
                {
                    // Cursore fermo al centro: lo spostamento è nei campi delta.
                    var dx = Mac.CGEventGetIntegerValueField(ev, Mac.MouseEventDeltaX);
                    var dy = Mac.CGEventGetIntegerValueField(ev, Mac.MouseEventDeltaY);
                    return c.OnLocalMouseMove((int)Math.Round(_park.X + dx), (int)Math.Round(_park.Y + dy));
                }
                var p = Mac.CGEventGetLocation(ev);
                return c.OnLocalMouseMove((int)Math.Round(p.X), (int)Math.Round(p.Y));
            }
            case Mac.LeftMouseDown: return c.OnLocalButton(MouseButton.Left, true);
            case Mac.LeftMouseUp: return c.OnLocalButton(MouseButton.Left, false);
            case Mac.RightMouseDown: return c.OnLocalButton(MouseButton.Right, true);
            case Mac.RightMouseUp: return c.OnLocalButton(MouseButton.Right, false);
            case Mac.OtherMouseDown:
            case Mac.OtherMouseUp:
            {
                MouseButton? b = Mac.CGEventGetIntegerValueField(ev, Mac.MouseEventButtonNumber) switch
                {
                    2 => MouseButton.Middle,
                    3 => MouseButton.X1,
                    4 => MouseButton.X2,
                    _ => null,
                };
                return b is { } mb && c.OnLocalButton(mb, type == Mac.OtherMouseDown);
            }
            case Mac.ScrollWheel:
            {
                // Rotelle vere: righe (1 riga = 120 come su Windows). Trackpad e Magic Mouse: punti (10 punti ≈ una riga).
                var continuous = Mac.CGEventGetIntegerValueField(ev, Mac.ScrollWheelEventIsContinuous) != 0;
                long v, h;
                if (continuous)
                {
                    v = Mac.CGEventGetIntegerValueField(ev, Mac.ScrollWheelEventPointDeltaAxis1) * 12;
                    h = Mac.CGEventGetIntegerValueField(ev, Mac.ScrollWheelEventPointDeltaAxis2) * 12;
                }
                else
                {
                    v = Mac.CGEventGetIntegerValueField(ev, Mac.ScrollWheelEventDeltaAxis1) * 120;
                    h = Mac.CGEventGetIntegerValueField(ev, Mac.ScrollWheelEventDeltaAxis2) * 120;
                }
                var block = false;
                if (v != 0) block |= c.OnLocalWheel((int)v, false);
                if (h != 0) block |= c.OnLocalWheel((int)-h, true); // sul Mac positivo = sinistra, su Windows = destra
                return block;
            }
            case Mac.KeyDown:
            case Mac.KeyUp:
            {
                var code = (int)Mac.CGEventGetIntegerValueField(ev, Mac.KeyboardEventKeycode);
                return KeyMap.FromMac(code, _iso) is { } k && c.OnLocalKey(k.Vk, k.Scan, k.Flags(up: type == Mac.KeyUp));
            }
            case Mac.FlagsChanged:
                return OnFlagsChanged(c, ev);
        }
        return false;
    }

    /// <summary>
    /// I modificatori non hanno KeyDown e KeyUp: arriva FlagsChanged con il keycode del tasto, e i bit dipendenti dal lato
    /// dicono se adesso è premuto. Bloc Maiusc manda un solo evento per pressione (cambia lo stato): giù e su insieme.
    /// </summary>
    private bool OnFlagsChanged(InputCoordinator c, nint ev)
    {
        var code = (int)Mac.CGEventGetIntegerValueField(ev, Mac.KeyboardEventKeycode);
        var flags = Mac.CGEventGetFlags(ev);
        if (KeyMap.FromMac(code, _iso) is not { } k) return false;
        if (code == 0x39) // Bloc Maiusc
        {
            var b1 = c.OnLocalKey(k.Vk, k.Scan, k.Flags(false));
            var b2 = c.OnLocalKey(k.Vk, k.Scan, k.Flags(true));
            return b1 || b2;
        }
        bool? down = code switch
        {
            0x38 => (flags & Mac.DevLShift) != 0,
            0x3C => (flags & Mac.DevRShift) != 0,
            0x3B => (flags & Mac.DevLCtl) != 0,
            0x3E => (flags & Mac.DevRCtl) != 0,
            0x3A => (flags & Mac.DevLAlt) != 0,
            0x3D => (flags & Mac.DevRAlt) != 0,
            0x37 => (flags & Mac.DevLCmd) != 0,
            0x36 => (flags & Mac.DevRCmd) != 0,
            _ => null,
        };
        if (down is not bool d)
        {
            // Un modificatore senza bit di lato: alterno.
            d = _modsDown.Add(code);
            if (!d) _modsDown.Remove(code);
        }
        return c.OnLocalKey(k.Vk, k.Scan, k.Flags(up: !d));
    }

    // ───────────────────────────── tasti multimediali ─────────────────────────────

    /// <summary>NX_KEYTYPE_* → tasto di Windows (VK, scancode con E0).</summary>
    private static PcKey? MediaKey(int nx) => nx switch
    {
        0 => new PcKey(0xAF, 0x30, true),        // volume su
        1 => new PcKey(0xAE, 0x2E, true),        // volume giù
        7 => new PcKey(0xAD, 0x20, true),        // muto
        16 => new PcKey(0xB3, 0x22, true),       // play/pausa
        17 or 19 => new PcKey(0xB0, 0x19, true), // successivo (o avanti veloce)
        18 or 20 => new PcKey(0xB1, 0x10, true), // precedente (o indietro)
        _ => null,
    };

    private static int? NxOf(ushort vk) => vk switch
    {
        0xAF => 0, 0xAE => 1, 0xAD => 7, 0xB3 => 16, 0xB0 => 17, 0xB1 => 18,
        _ => null,
    };

    /// <summary>Tasti multimediali iniettati da poco (codice NX → quando): non vanno presi per tasti premuti qui.</summary>
    private readonly ConcurrentDictionary<int, long> _injectedMedia = new();

    private bool OnSystemDefined(nint ev)
    {
        int subtype, nx, state;
        var pool = Mac.objc_autoreleasePoolPush();
        try
        {
            var ns = Mac.Send(Mac.objc_getClass("NSEvent"), Mac.sel_registerName("eventWithCGEvent:"), ev);
            if (ns == 0) return false;
            subtype = (short)Mac.Send(ns, Mac.sel_registerName("subtype"));
            var data1 = (long)Mac.Send(ns, Mac.sel_registerName("data1"));
            nx = (int)((data1 & 0xFFFF0000) >> 16);
            state = (int)((data1 & 0xFF00) >> 8);
        }
        finally { Mac.objc_autoreleasePoolPop(pool); }
        if (subtype != 8 || MediaKey(nx) is not { } key || state is not (0xA or 0xB)) return false;
        if (_injectedMedia.TryGetValue(nx, out var at) && Environment.TickCount64 - at < 300) return false;
        Interlocked.Exchange(ref _lastPhysical, Environment.TickCount64);
        return Coordinator is { } c && c.OnLocalKey(key.Vk, key.Scan, key.Flags(up: state == 0xB));
    }

    /// <summary>Un tasto multimediale da un altro PC: un evento di sistema come quello della tastiera Apple.</summary>
    private void PostMediaKey(int nx, bool down)
    {
        _injectedMedia[nx] = Environment.TickCount64;
        var pool = Mac.objc_autoreleasePoolPush();
        try
        {
            var flags = (nuint)(down ? 0xA00 : 0xB00);
            var data1 = (nint)((nx << 16) | ((down ? 0xA : 0xB) << 8));
            var msgSend = (delegate* unmanaged<nint, nint, nuint, Mac.CGPoint, nuint, double, nint, nint, short, nint, nint, nint>)
                NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libobjc.A.dylib"), "objc_msgSend");
            var ns = msgSend(Mac.objc_getClass("NSEvent"),
                Mac.sel_registerName("otherEventWithType:location:modifierFlags:timestamp:windowNumber:context:subtype:data1:data2:"),
                Mac.SystemDefined, new Mac.CGPoint(0, 0), flags, 0, 0, 0, 8, data1, -1);
            var cg = ns == 0 ? 0 : Mac.Send(ns, Mac.sel_registerName("CGEvent"));
            if (cg == 0) return;
            Mac.CGEventSetIntegerValueField(cg, Mac.EventSourceUserData, Marker);
            Mac.CGEventPost(Mac.HIDEventTap, cg); // l'evento appartiene a NSEvent: niente CFRelease
        }
        finally { Mac.objc_autoreleasePoolPop(pool); }
    }

    // ───────────────────────────── IInputPlatform ─────────────────────────────

    public void Post(Action action) => _queue.Add(action);

    public IReadOnlyList<Rect> GetMonitors()
    {
        var ids = stackalloc uint[16];
        if (Mac.CGGetActiveDisplayList(16, ids, out var count) != 0 || count == 0) return [new Rect(0, 0, 1920, 1080)];
        var main = Mac.CGMainDisplayID();
        var list = new List<Rect>();
        for (var i = 0; i < count; i++)
        {
            var b = Mac.CGDisplayBounds(ids[i]);
            var r = new Rect((int)b.Origin.X, (int)b.Origin.Y, (int)(b.Origin.X + b.Size.Width), (int)(b.Origin.Y + b.Size.Height));
            if (ids[i] == main) list.Insert(0, r); else list.Add(r);
        }
        return list;
    }

    public (int X, int Y) GetCursorPos()
    {
        var ev = Mac.CGEventCreate(0);
        var p = Mac.CGEventGetLocation(ev);
        Mac.CFRelease(ev);
        return ((int)Math.Round(p.X), (int)Math.Round(p.Y));
    }

    public void SetCursorPos(int x, int y) => Mac.CGWarpMouseCursorPosition(new Mac.CGPoint(x, y));

    public (int X, int Y) ParkCursor(int x, int y)
    {
        _park = (x, y);
        Mac.CGWarpMouseCursorPosition(new Mac.CGPoint(x, y));
        Mac.CGAssociateMouseAndMouseCursorPosition(false);
        Mac.CGDisplayHideCursor(Mac.CGMainDisplayID());
        _parked = true;
        return (x, y);
    }

    public void OnModeChanged(InputMode mode, Guid? peer)
    {
        if (mode == InputMode.Controlling || !_parked) return;
        _parked = false;
        Mac.CGAssociateMouseAndMouseCursorPosition(true);
        Mac.CGDisplayShowCursor(Mac.CGMainDisplayID());
    }

    private void PostEvent(nint ev)
    {
        if (ev == 0) return;
        Mac.CGEventSetIntegerValueField(ev, Mac.EventSourceUserData, Marker);
        Mac.CGEventPost(Mac.HIDEventTap, ev);
        Mac.CFRelease(ev);
    }

    public void InjectMoveTo(int x, int y)
    {
        _injectPos = (x, y);
        // Con un pulsante premuto il movimento è un trascinamento: senza, le app non trascinano niente.
        var (type, button) = (_buttonsDown & 1) != 0 ? (Mac.LeftMouseDragged, 0u)
            : (_buttonsDown & 2) != 0 ? (Mac.RightMouseDragged, 1u)
            : _buttonsDown != 0 ? (Mac.OtherMouseDragged, 2u)
            : (Mac.MouseMoved, 0u);
        var ev = Mac.CGEventCreateMouseEvent(_source, type, new Mac.CGPoint(x, y), button);
        Mac.CGEventSetFlags(ev, _injectFlags);
        PostEvent(ev);
    }

    public void InjectButton(MouseButton button, bool down)
    {
        var (type, number) = button switch
        {
            MouseButton.Left => (down ? Mac.LeftMouseDown : Mac.LeftMouseUp, 0u),
            MouseButton.Right => (down ? Mac.RightMouseDown : Mac.RightMouseUp, 1u),
            MouseButton.Middle => (down ? Mac.OtherMouseDown : Mac.OtherMouseUp, 2u),
            MouseButton.X1 => (down ? Mac.OtherMouseDown : Mac.OtherMouseUp, 3u),
            _ => (down ? Mac.OtherMouseDown : Mac.OtherMouseUp, 4u),
        };
        if (down)
        {
            // Doppio e triplo clic: macOS li riconosce solo dal contatore nell'evento.
            var now = Environment.TickCount64;
            var near = Math.Abs(_injectPos.X - _lastClickPos.X) < 5 && Math.Abs(_injectPos.Y - _lastClickPos.Y) < 5;
            _clickCount = button == _lastClickButton && near && now - _lastClickAt < 500 ? _clickCount + 1 : 1;
            _lastClickAt = now;
            _lastClickButton = button;
            _lastClickPos = _injectPos;
            _buttonsDown |= 1 << (int)button;
        }
        else _buttonsDown &= ~(1 << (int)button);
        var ev = Mac.CGEventCreateMouseEvent(_source, type, new Mac.CGPoint(_injectPos.X, _injectPos.Y), number);
        Mac.CGEventSetIntegerValueField(ev, Mac.MouseEventClickState, Math.Max(1, _clickCount));
        Mac.CGEventSetFlags(ev, _injectFlags);
        PostEvent(ev);
    }

    public void InjectWheel(int delta, bool horizontal)
    {
        ref var rest = ref horizontal ? ref _wheelH : ref _wheelV;
        rest += delta;
        var lines = rest / 120;
        if (lines == 0) return;
        rest -= lines * 120;
        var ev = horizontal
            ? Mac.CGEventCreateScrollWheelEvent2(_source, Mac.ScrollUnitLine, 2, 0, -lines, 0)
            : Mac.CGEventCreateScrollWheelEvent2(_source, Mac.ScrollUnitLine, 1, lines, 0, 0);
        PostEvent(ev);
    }

    private static ulong ModifierFlags(int mac) => mac switch
    {
        0x38 => Mac.FlagShift | Mac.DevLShift,
        0x3C => Mac.FlagShift | Mac.DevRShift,
        0x3B => Mac.FlagControl | Mac.DevLCtl,
        0x3E => Mac.FlagControl | Mac.DevRCtl,
        0x3A => Mac.FlagAlternate | Mac.DevLAlt,
        0x3D => Mac.FlagAlternate | Mac.DevRAlt,
        0x37 => Mac.FlagCommand | Mac.DevLCmd,
        0x36 => Mac.FlagCommand | Mac.DevRCmd,
        _ => 0,
    };

    public void InjectKey(ushort vk, ushort scan, KeyFlags flags)
    {
        if (NxOf(vk) is int nx)
        {
            PostMediaKey(nx, !flags.HasFlag(KeyFlags.Up));
            return;
        }
        if (KeyMap.ToMac(vk, scan, flags, _iso) is not int code)
        {
            Log.Debug($"Tasto senza equivalente su macOS: VK {vk:X2}, scancode {scan:X2}");
            return;
        }
        var down = !flags.HasFlag(KeyFlags.Up);
        if (code == 0x39) // Bloc Maiusc: cambia stato alla pressione
        {
            if (!down) return;
            _injectFlags ^= Mac.FlagAlphaShift;
            var caps = Mac.CGEventCreateKeyboardEvent(_source, (ushort)code, true);
            Mac.CGEventSetType(caps, Mac.FlagsChanged);
            Mac.CGEventSetFlags(caps, _injectFlags);
            PostEvent(caps);
            return;
        }
        var mod = ModifierFlags(code);
        if (mod != 0)
        {
            // Il bit generico (es. Maiusc) resta finché è premuto uno dei due lati.
            var side = mod & ~(Mac.FlagShift | Mac.FlagControl | Mac.FlagAlternate | Mac.FlagCommand);
            var generic = mod & ~side;
            if (down) _injectFlags |= mod;
            else
            {
                _injectFlags &= ~side;
                var otherSides = generic switch
                {
                    Mac.FlagShift => Mac.DevLShift | Mac.DevRShift,
                    Mac.FlagControl => Mac.DevLCtl | Mac.DevRCtl,
                    Mac.FlagAlternate => Mac.DevLAlt | Mac.DevRAlt,
                    _ => Mac.DevLCmd | Mac.DevRCmd,
                };
                if ((_injectFlags & otherSides) == 0) _injectFlags &= ~generic;
            }
        }
        var ev = Mac.CGEventCreateKeyboardEvent(_source, (ushort)code, down);
        if (mod != 0) Mac.CGEventSetType(ev, Mac.FlagsChanged);
        Mac.CGEventSetFlags(ev, _injectFlags);
        PostEvent(ev);
    }

    public void Dispose()
    {
        OnModeChanged(InputMode.Local, null);
        if (_runLoop != 0) Mac.CFRunLoopStop(_runLoop);
        _queue.CompleteAdding();
        if (_tap != 0) Mac.CGEventTapEnable(_tap, false);
    }
}
