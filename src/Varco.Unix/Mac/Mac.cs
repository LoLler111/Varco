using System.Runtime.InteropServices;

namespace Varco.Unix.Mac;

/// <summary>Le funzioni di CoreGraphics, CoreFoundation e del runtime Objective-C che servono a Varco su macOS.</summary>
internal static unsafe partial class Mac
{
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string ApplicationServices = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const string HIToolbox = "/System/Library/Frameworks/Carbon.framework/Frameworks/HIToolbox.framework/HIToolbox";

    [StructLayout(LayoutKind.Sequential)] public struct CGPoint { public double X, Y; public CGPoint(double x, double y) { X = x; Y = y; } }
    [StructLayout(LayoutKind.Sequential)] public struct CGSize { public double Width, Height; }
    [StructLayout(LayoutKind.Sequential)] public struct CGRect { public CGPoint Origin; public CGSize Size; }

    // tipi di evento (CGEventType)
    public const uint LeftMouseDown = 1, LeftMouseUp = 2, RightMouseDown = 3, RightMouseUp = 4, MouseMoved = 5,
        LeftMouseDragged = 6, RightMouseDragged = 7, KeyDown = 10, KeyUp = 11, FlagsChanged = 12, ScrollWheel = 22,
        OtherMouseDown = 25, OtherMouseUp = 26, OtherMouseDragged = 27,
        TapDisabledByTimeout = 0xFFFFFFFE, TapDisabledByUserInput = 0xFFFFFFFF;

    // campi (CGEventField)
    public const int MouseEventClickState = 1, MouseEventButtonNumber = 3, MouseEventDeltaX = 4, MouseEventDeltaY = 5,
        KeyboardEventKeycode = 9, ScrollWheelEventDeltaAxis1 = 11, ScrollWheelEventDeltaAxis2 = 12,
        EventSourceUserData = 42, ScrollWheelEventIsContinuous = 88,
        ScrollWheelEventPointDeltaAxis1 = 96, ScrollWheelEventPointDeltaAxis2 = 97;

    // modificatori (CGEventFlags), indipendenti e dipendenti dal lato
    public const ulong FlagAlphaShift = 0x10000, FlagShift = 0x20000, FlagControl = 0x40000, FlagAlternate = 0x80000,
        FlagCommand = 0x100000, FlagNumericPad = 0x200000, FlagSecondaryFn = 0x800000;
    public const ulong DevLCtl = 0x01, DevLShift = 0x02, DevRShift = 0x04, DevLCmd = 0x08, DevRCmd = 0x10, DevLAlt = 0x20,
        DevRAlt = 0x40, DevRCtl = 0x2000;

    public const uint HIDEventTap = 0, SessionEventTap = 1, HeadInsertEventTap = 0, TapOptionDefault = 0;
    public const int EventSourceStateHIDSystemState = 1;
    public const uint ScrollUnitPixel = 0, ScrollUnitLine = 1;

    [LibraryImport(CoreGraphics)] public static partial nint CGEventTapCreate(uint tap, uint place, uint options, ulong mask, nint callback, nint userInfo);
    [LibraryImport(CoreGraphics)] public static partial void CGEventTapEnable(nint tap, [MarshalAs(UnmanagedType.U1)] bool enable);
    [LibraryImport(CoreGraphics)] public static partial CGPoint CGEventGetLocation(nint ev);
    [LibraryImport(CoreGraphics)] public static partial long CGEventGetIntegerValueField(nint ev, int field);
    [LibraryImport(CoreGraphics)] public static partial void CGEventSetIntegerValueField(nint ev, int field, long value);
    [LibraryImport(CoreGraphics)] public static partial ulong CGEventGetFlags(nint ev);
    [LibraryImport(CoreGraphics)] public static partial void CGEventSetFlags(nint ev, ulong flags);
    [LibraryImport(CoreGraphics)] public static partial void CGEventSetType(nint ev, uint type);
    [LibraryImport(CoreGraphics)] public static partial nint CGEventCreate(nint source);
    [LibraryImport(CoreGraphics)] public static partial nint CGEventCreateMouseEvent(nint source, uint type, CGPoint position, uint button);
    [LibraryImport(CoreGraphics)] public static partial nint CGEventCreateKeyboardEvent(nint source, ushort keycode, [MarshalAs(UnmanagedType.U1)] bool down);
    /// <summary>La versione non variadica: quella variadica non si può chiamare in modo affidabile da .NET su Apple Silicon.</summary>
    [LibraryImport(CoreGraphics)] public static partial nint CGEventCreateScrollWheelEvent2(nint source, uint units, uint wheelCount, int wheel1, int wheel2, int wheel3);
    [LibraryImport(CoreGraphics)] public static partial void CGEventPost(uint tap, nint ev);
    [LibraryImport(CoreGraphics)] public static partial nint CGEventSourceCreate(int stateId);
    [LibraryImport(CoreGraphics)] public static partial ulong CGEventSourceFlagsState(int stateId);
    [LibraryImport(CoreGraphics)] public static partial int CGWarpMouseCursorPosition(CGPoint p);
    [LibraryImport(CoreGraphics)] public static partial int CGAssociateMouseAndMouseCursorPosition([MarshalAs(UnmanagedType.U1)] bool connected);
    [LibraryImport(CoreGraphics)] public static partial int CGDisplayHideCursor(uint display);
    [LibraryImport(CoreGraphics)] public static partial int CGDisplayShowCursor(uint display);
    [LibraryImport(CoreGraphics)] public static partial uint CGMainDisplayID();
    [LibraryImport(CoreGraphics)] public static partial int CGGetActiveDisplayList(uint max, uint* displays, out uint count);
    [LibraryImport(CoreGraphics)] public static partial CGRect CGDisplayBounds(uint display);
    [LibraryImport(CoreGraphics)] [return: MarshalAs(UnmanagedType.U1)] public static partial bool CGPreflightListenEventAccess();
    [LibraryImport(CoreGraphics)] [return: MarshalAs(UnmanagedType.U1)] public static partial bool CGRequestListenEventAccess();
    [LibraryImport(CoreGraphics)] [return: MarshalAs(UnmanagedType.U1)] public static partial bool CGPreflightPostEventAccess();
    [LibraryImport(CoreGraphics)] [return: MarshalAs(UnmanagedType.U1)] public static partial bool CGRequestPostEventAccess();
    // Private, ma usate da tutti i programmi di questo tipo: senza, un processo in background non può nascondere il cursore.
    [LibraryImport(CoreGraphics)] public static partial int _CGSDefaultConnection();
    [LibraryImport(CoreGraphics)] public static partial int CGSSetConnectionProperty(int cid, int targetCid, nint key, nint value);

    [LibraryImport(CoreFoundation)] public static partial void CFRelease(nint obj);
    [LibraryImport(CoreFoundation)] public static partial nint CFMachPortCreateRunLoopSource(nint allocator, nint port, nint order);
    [LibraryImport(CoreFoundation)] public static partial nint CFRunLoopGetCurrent();
    [LibraryImport(CoreFoundation)] public static partial void CFRunLoopAddSource(nint rl, nint source, nint mode);
    [LibraryImport(CoreFoundation)] public static partial void CFRunLoopRun();
    [LibraryImport(CoreFoundation)] public static partial void CFRunLoopStop(nint rl);
    [LibraryImport(CoreFoundation, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint CFStringCreateWithCString(nint allocator, string s, uint encoding);
    public const uint kCFStringEncodingUTF8 = 0x08000100;

    [LibraryImport(ApplicationServices)] [return: MarshalAs(UnmanagedType.U1)] public static partial bool AXIsProcessTrusted();

    [LibraryImport(HIToolbox)] public static partial byte LMGetKbdType();
    [LibraryImport(HIToolbox)] public static partial uint KBGetLayoutType(short keyboardType);
    public const uint KeyboardISO = 0x49534F20; // 'ISO '

    // Objective-C
    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)] public static partial nint objc_getClass(string name);
    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)] public static partial nint sel_registerName(string name);
    [LibraryImport(ObjC)] public static partial nint objc_autoreleasePoolPush();
    [LibraryImport(ObjC)] public static partial void objc_autoreleasePoolPop(nint pool);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] public static partial nint Send(nint receiver, nint selector);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] public static partial nint Send(nint receiver, nint selector, nint arg);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] public static partial nint Send(nint receiver, nint selector, nint arg1, nint arg2);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] public static partial nint Send(nint receiver, nint selector, void* bytes, nuint length);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] public static partial nuint SendUInt(nint receiver, nint selector);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] public static partial nint SendIndex(nint receiver, nint selector, nuint index);

    /// <summary>Un simbolo globale (costante) esportato da una libreria di sistema, per esempio kCFRunLoopCommonModes.</summary>
    public static nint Global(string library, string symbol)
    {
        var lib = NativeLibrary.Load(library);
        return *(nint*)NativeLibrary.GetExport(lib, symbol);
    }

    public static nint CommonModes => Global(CoreFoundation, "kCFRunLoopCommonModes");
    public static nint BooleanTrue => Global(CoreFoundation, "kCFBooleanTrue");

    /// <summary>Carica AppKit, che contiene NSPasteboard (un processo senza interfaccia non la carica da solo).</summary>
    public static void LoadAppKit() => NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
}
