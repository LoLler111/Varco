using System.Runtime.InteropServices;

namespace Varco.Unix.Linux;

/// <summary>
/// Le poche funzioni di Xlib, XInput2, XTest, XFixes e XRandR che servono a Varco. Strutture per Linux a 64 bit
/// (long e puntatori da 8 byte), lette per offset dal buffer di <see cref="XEvent"/>.
/// </summary>
internal static unsafe partial class X11
{
    private const string LibX11 = "libX11.so.6", LibXi = "libXi.so.6", LibXtst = "libXtst.so.6",
        LibXfixes = "libXfixes.so.3", LibXrandr = "libXrandr.so.2";

    // tipi di evento
    public const int KeyPress = 2, KeyRelease = 3, ButtonPress = 4, ButtonRelease = 5, MotionNotify = 6,
        PropertyNotify = 28, SelectionClear = 29, SelectionRequest = 30, SelectionNotify = 31, GenericEvent = 35;
    public const int PropertyNewValue = 0, PropertyDelete = 1;
    // maschere
    public const long PointerMotionMask = 1L << 6, ButtonPressMask = 1L << 2, ButtonReleaseMask = 1L << 3, PropertyChangeMask = 1L << 22;
    public const int GrabModeAsync = 1, GrabSuccess = 0, CurrentTime = 0, PropModeReplace = 0, AnyPropertyType = 0;
    public const int XA_ATOM = 4, XA_STRING = 31, XA_WINDOW = 33, XA_INTEGER = 19;
    // XInput2
    public const int XIAllMasterDevices = 1;
    public const int XI_RawKeyPress = 13, XI_RawKeyRelease = 14, XI_RawButtonPress = 15, XI_RawButtonRelease = 16, XI_RawMotion = 17;
    public const int XIPointerEmulated = 1 << 16;
    public const int XIMasterPointer = 1, XIMasterKeyboard = 2, XISlavePointer = 3, XISlaveKeyboard = 4, XIFloatingSlave = 5;
    // XFixes
    public const int XFixesSetSelectionOwnerNotifyMask = 1;
    public const int XkbUseCoreKbd = 0x0100;

    /// <summary>Unione XEvent: 24 long.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 192)]
    public struct XEvent
    {
        public int Type;
        public int Int(int offset) { fixed (XEvent* p = &this) return *(int*)((byte*)p + offset); }
        public uint UInt(int offset) { fixed (XEvent* p = &this) return *(uint*)((byte*)p + offset); }
        public nint Long(int offset) { fixed (XEvent* p = &this) return *(nint*)((byte*)p + offset); }
        public void SetInt(int offset, int v) { fixed (XEvent* p = &this) *(int*)((byte*)p + offset) = v; }
        public void SetLong(int offset, nint v) { fixed (XEvent* p = &this) *(nint*)((byte*)p + offset) = v; }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XGenericEventCookie
    {
        public int Type;
        public nint Serial;
        public int SendEvent;
        public nint Display;
        public int Extension;
        public int EvType;
        public uint Cookie;
        public nint Data;
    }

    /// <summary>XIRawEvent fino a sourceid/detail/flags: il resto (valori degli assi) non serve.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct XIRawEvent
    {
        public int Type;
        public nint Serial;
        public int SendEvent;
        public nint Display;
        public int Extension;
        public int EvType;
        public nint Time;
        public int DeviceId;
        public int SourceId;
        public int Detail;
        public int Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XIEventMask
    {
        public int DeviceId;
        public int MaskLen;
        public byte* Mask;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XIDeviceInfo
    {
        public int DeviceId;
        public byte* Name;
        public int Use;
        public int Attachment;
        public int Enabled;
        public int NumClasses;
        public nint Classes;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XRRMonitorInfo
    {
        public nint Name;
        public int Primary;
        public int Automatic;
        public int NOutput;
        public int X, Y, Width, Height;
        public int MWidth, MHeight;
        public nint Outputs;
    }

    [LibraryImport(LibX11)] public static partial int XInitThreads();
    [LibraryImport(LibX11)] public static partial nint XOpenDisplay(nint name);
    [LibraryImport(LibX11)] public static partial int XCloseDisplay(nint d);
    [LibraryImport(LibX11)] public static partial nint XDefaultRootWindow(nint d);
    [LibraryImport(LibX11)] public static partial int XDefaultScreen(nint d);
    [LibraryImport(LibX11)] public static partial int XDisplayWidth(nint d, int screen);
    [LibraryImport(LibX11)] public static partial int XDisplayHeight(nint d, int screen);
    [LibraryImport(LibX11)] public static partial int XConnectionNumber(nint d);
    [LibraryImport(LibX11)] public static partial int XPending(nint d);
    [LibraryImport(LibX11)] public static partial int XNextEvent(nint d, out XEvent e);
    [LibraryImport(LibX11)] public static partial int XFlush(nint d);
    [LibraryImport(LibX11)] public static partial int XSync(nint d, int discard);
    [LibraryImport(LibX11)] public static partial int XFree(nint data);
    [LibraryImport(LibX11)] public static partial nint XSetErrorHandler(nint handler);
    [LibraryImport(LibX11)] public static partial nint XMaxRequestSize(nint d);
    [LibraryImport(LibX11)] public static partial nint XExtendedMaxRequestSize(nint d);

    [LibraryImport(LibX11)]
    public static partial int XQueryPointer(nint d, nint w, out nint root, out nint child, out int rootX, out int rootY,
        out int winX, out int winY, out uint mask);
    [LibraryImport(LibX11)]
    public static partial int XWarpPointer(nint d, nint src, nint dest, int srcX, int srcY, uint srcW, uint srcH, int destX, int destY);
    [LibraryImport(LibX11)]
    public static partial int XGrabPointer(nint d, nint w, int ownerEvents, uint eventMask, int pointerMode, int keyboardMode,
        nint confineTo, nint cursor, nint time);
    [LibraryImport(LibX11)] public static partial int XUngrabPointer(nint d, nint time);
    [LibraryImport(LibX11)] public static partial int XGrabKeyboard(nint d, nint w, int ownerEvents, int pointerMode, int keyboardMode, nint time);
    [LibraryImport(LibX11)] public static partial int XUngrabKeyboard(nint d, nint time);
    [LibraryImport(LibX11)]
    public static partial int XGrabKey(nint d, int keycode, uint modifiers, nint grabWindow, int ownerEvents, int pointerMode, int keyboardMode);
    [LibraryImport(LibX11)] public static partial int XUngrabKey(nint d, int keycode, uint modifiers, nint grabWindow);
    public const uint AnyModifier = 1 << 15;
    [LibraryImport(LibX11)] public static partial int XResetScreenSaver(nint d);
    [LibraryImport(LibX11)]
    public static partial int XGetScreenSaver(nint d, out int timeout, out int interval, out int preferBlanking, out int allowExposures);
    [LibraryImport(LibX11)] public static partial int XSelectInput(nint d, nint w, nint mask);

    [LibraryImport(LibX11)]
    public static partial nint XCreateSimpleWindow(nint d, nint parent, int x, int y, uint w, uint h, uint border, nint borderPixel, nint background);
    [LibraryImport(LibX11)] public static partial int XDestroyWindow(nint d, nint w);
    [LibraryImport(LibX11, StringMarshalling = StringMarshalling.Utf8)] public static partial nint XInternAtom(nint d, string name, int onlyIfExists);
    [LibraryImport(LibX11)] public static partial nint XGetAtomName(nint d, nint atom);
    [LibraryImport(LibX11)]
    public static partial int XChangeProperty(nint d, nint w, nint property, nint type, int format, int mode, byte* data, int nelements);
    [LibraryImport(LibX11)]
    public static partial int XGetWindowProperty(nint d, nint w, nint property, nint offset, nint length, int delete, nint reqType,
        out nint actualType, out int actualFormat, out nint nitems, out nint bytesAfter, out nint prop);
    [LibraryImport(LibX11)] public static partial int XDeleteProperty(nint d, nint w, nint property);
    [LibraryImport(LibX11)] public static partial int XSetSelectionOwner(nint d, nint selection, nint owner, nint time);
    [LibraryImport(LibX11)] public static partial nint XGetSelectionOwner(nint d, nint selection);
    [LibraryImport(LibX11)] public static partial int XConvertSelection(nint d, nint selection, nint target, nint property, nint requestor, nint time);
    [LibraryImport(LibX11)] public static partial int XSendEvent(nint d, nint w, int propagate, nint mask, ref XEvent e);
    [LibraryImport(LibX11, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int XQueryExtension(nint d, string name, out int opcode, out int firstEvent, out int firstError);
    [LibraryImport(LibX11)] public static partial int XGetEventData(nint d, ref XGenericEventCookie cookie);
    [LibraryImport(LibX11)] public static partial void XFreeEventData(nint d, ref XGenericEventCookie cookie);
    [LibraryImport(LibX11)] public static partial int XkbGetIndicatorState(nint d, uint deviceSpec, out uint state);
    [LibraryImport(LibX11)] public static partial int XkbSetDetectableAutoRepeat(nint d, int detectable, out int supported);

    [LibraryImport(LibXi)] public static partial int XIQueryVersion(nint d, ref int major, ref int minor);
    [LibraryImport(LibXi)] public static partial int XISelectEvents(nint d, nint w, XIEventMask* masks, int count);
    [LibraryImport(LibXi)] public static partial XIDeviceInfo* XIQueryDevice(nint d, int deviceId, out int count);
    [LibraryImport(LibXi)] public static partial void XIFreeDeviceInfo(XIDeviceInfo* info);

    [LibraryImport(LibXtst)] public static partial int XTestFakeMotionEvent(nint d, int screen, int x, int y, nint delay);
    [LibraryImport(LibXtst)] public static partial int XTestFakeButtonEvent(nint d, uint button, int isPress, nint delay);
    [LibraryImport(LibXtst)] public static partial int XTestFakeKeyEvent(nint d, uint keycode, int isPress, nint delay);
    [LibraryImport(LibXtst)] public static partial int XTestFakeRelativeMotionEvent(nint d, int dx, int dy, nint delay);

    private const string LibXext = "libXext.so.6";
    [LibraryImport(LibXext)] public static partial int DPMSQueryExtension(nint d, out int eventBase, out int errorBase);
    [LibraryImport(LibXext)] public static partial int DPMSInfo(nint d, out ushort powerLevel, out byte state);
    [LibraryImport(LibXext)] public static partial int DPMSGetTimeouts(nint d, out ushort standby, out ushort suspend, out ushort off);
    [LibraryImport(LibXtst)] public static partial int XTestQueryExtension(nint d, out int eventBase, out int errorBase, out int major, out int minor);

    [LibraryImport(LibXfixes)] public static partial void XFixesHideCursor(nint d, nint w);
    [LibraryImport(LibXfixes)] public static partial void XFixesShowCursor(nint d, nint w);
    [LibraryImport(LibXfixes)] public static partial int XFixesQueryExtension(nint d, out int eventBase, out int errorBase);
    [LibraryImport(LibXfixes)] public static partial void XFixesSelectSelectionInput(nint d, nint w, nint selection, nint mask);

    [LibraryImport(LibXrandr)] public static partial XRRMonitorInfo* XRRGetMonitors(nint d, nint w, int getActive, out int count);
    [LibraryImport(LibXrandr)] public static partial void XRRFreeMonitors(XRRMonitorInfo* monitors);

    /// <summary>
    /// Gestore degli errori X che li scrive nel log invece di chiudere il processo (il comportamento predefinito di Xlib).
    /// Una finestra che sparisce mentre le si risponde negli appunti, per esempio, non deve far cadere l'agent.
    /// </summary>
    [UnmanagedCallersOnly]
    private static int OnError(nint display, nint error)
    {
        var code = ((byte*)error)[32 + 0]; // XErrorEvent: type, display, resourceid, serial, error_code
        LastErrorCode = code;
        Interlocked.Increment(ref _errors);
        Varco.Core.Log.Debug($"Errore X11 {code} (ignorato)");
        return 0;
    }

    private static int _errors;
    /// <summary>Errori X arrivati finora: si confronta prima e dopo un XSync per sapere se una richiesta è fallita.</summary>
    public static int ErrorCount => Volatile.Read(ref _errors);
    public static byte LastErrorCode { get; private set; }
    public const byte BadAccess = 10;

    public static void InstallErrorHandler() => XSetErrorHandler((nint)(delegate* unmanaged<nint, nint, int>)&OnError);

    public static string AtomName(nint d, nint atom)
    {
        if (atom == 0) return "";
        var p = XGetAtomName(d, atom);
        if (p == 0) return "";
        try { return Marshal.PtrToStringUTF8(p) ?? ""; }
        finally { XFree(p); }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    public const short POLLIN = 1;

    [LibraryImport("libc", SetLastError = true)] public static partial int poll(PollFd* fds, nuint nfds, int timeout);
    [LibraryImport("libc", SetLastError = true)] public static partial int eventfd(uint initval, int flags);
    [LibraryImport("libc", SetLastError = true)] public static partial nint read(int fd, void* buf, nuint count);
    [LibraryImport("libc", SetLastError = true)] public static partial nint write(int fd, void* buf, nuint count);
    [LibraryImport("libc")] public static partial int close(int fd);
    public const int EFD_NONBLOCK = 0x800, EFD_CLOEXEC = 0x80000;

    /// <summary>Un eventfd per svegliare un ciclo bloccato in <see cref="poll"/> (azioni in coda, chiusura).</summary>
    public sealed class Waker : IDisposable
    {
        public int Fd { get; } = eventfd(0, EFD_NONBLOCK | EFD_CLOEXEC);

        public void Wake()
        {
            ulong one = 1;
            write(Fd, &one, 8);
        }

        public void Drain()
        {
            ulong v;
            read(Fd, &v, 8);
        }

        public void Dispose() => close(Fd);
    }
}
