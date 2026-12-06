using System.Runtime.InteropServices;
using Varco.Core;

namespace Varco.Unix.Mac;

/// <summary>
/// DDC/CI sui Mac con Apple Silicon: ogni uscita video esterna ha un "DCPAVServiceProxy" nel registro di IOKit, e con
/// IOAVServiceWriteI2C/ReadI2C (funzioni non documentate, le stesse usate da MonitorControl e m1ddc) si parla con il
/// monitor all'indirizzo 0x37. Sui Mac Intel il canale è un altro (IOFramebuffer) e qui non c'è: i monitor restano accesi.
/// </summary>
internal static unsafe partial class AvServiceMonitors
{
    private const string IOKit = "/System/Library/Frameworks/IOKit.framework/IOKit";
    private static bool _explained;

    [LibraryImport(IOKit, StringMarshalling = StringMarshalling.Utf8)] private static partial nint IOServiceMatching(string name);
    [LibraryImport(IOKit)] private static partial int IOServiceGetMatchingServices(uint mainPort, nint matching, out uint iterator);
    [LibraryImport(IOKit)] private static partial uint IOIteratorNext(uint iterator);
    [LibraryImport(IOKit)] private static partial int IOObjectRelease(uint obj);
    [LibraryImport(IOKit)] private static partial nint IORegistryEntryCreateCFProperty(uint entry, nint key, nint allocator, uint options);
    [LibraryImport(IOKit)] private static partial nint IOAVServiceCreateWithService(nint allocator, uint service);
    [LibraryImport(IOKit)] private static partial int IOAVServiceWriteI2C(nint service, uint chipAddress, uint dataAddress, byte* data, uint size);
    [LibraryImport(IOKit)] private static partial int IOAVServiceReadI2C(nint service, uint chipAddress, uint offset, byte* data, uint size);
    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static partial nint CFStringGetCStringPtr(nint s, uint encoding);
    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool CFStringGetCString(nint s, byte* buffer, nint size, uint encoding);

    public static List<IDdcMonitor> Enumerate()
    {
        var list = new List<IDdcMonitor>();
        if (RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
        {
            Explain("standby dei monitor via DDC/CI disponibile solo sui Mac con Apple Silicon");
            return list;
        }
        try
        {
            if (IOServiceGetMatchingServices(0, IOServiceMatching("DCPAVServiceProxy"), out var iter) != 0) return list;
            var location = Mac.CFString("Location");
            try
            {
                uint entry;
                while ((entry = IOIteratorNext(iter)) != 0)
                {
                    try
                    {
                        var loc = IORegistryEntryCreateCFProperty(entry, location, 0, 0);
                        var external = loc != 0 && CFToString(loc) == "External";
                        if (loc != 0) Mac.CFRelease(loc);
                        if (!external) continue;
                        var service = IOAVServiceCreateWithService(0, entry);
                        if (service != 0) list.Add(new Monitor(service, $"monitor esterno {list.Count + 1}"));
                    }
                    finally { IOObjectRelease(entry); }
                }
            }
            finally
            {
                Mac.CFRelease(location);
                IOObjectRelease(iter);
            }
        }
        catch (EntryPointNotFoundException ex)
        {
            Explain($"IOAVService non disponibile su questa versione di macOS ({ex.Message})");
        }
        if (list.Count == 0) Explain("nessun monitor esterno con DDC/CI trovato");
        return list;
    }

    private static void Explain(string text)
    {
        if (_explained) return;
        _explained = true;
        Log.Info($"Standby dei monitor: {text}");
    }

    private static string? CFToString(nint s)
    {
        var p = CFStringGetCStringPtr(s, Mac.kCFStringEncodingUTF8);
        if (p != 0) return Marshal.PtrToStringUTF8(p);
        var buf = stackalloc byte[256];
        return CFStringGetCString(s, buf, 256, Mac.kCFStringEncodingUTF8) ? Marshal.PtrToStringUTF8((nint)buf) : null;
    }

    private sealed class Monitor(nint service, string name) : IDdcMonitor
    {
        private nint _service = service;
        public string Name { get; } = name;

        /// <summary>L'indirizzo dati 0x51 è il primo byte del pacchetto: IOAVService lo manda da sé.</summary>
        public bool Write(ReadOnlySpan<byte> payload)
        {
            fixed (byte* p = payload) return IOAVServiceWriteI2C(_service, 0x37, 0x51, p, (uint)payload.Length) == 0;
        }

        public bool Read(Span<byte> reply)
        {
            fixed (byte* p = reply) return IOAVServiceReadI2C(_service, 0x37, 0x51, p, (uint)reply.Length) == 0;
        }

        public void Dispose()
        {
            var s = Interlocked.Exchange(ref _service, 0);
            if (s != 0) Mac.CFRelease(s);
        }

        public override string ToString() => Name;
    }
}
