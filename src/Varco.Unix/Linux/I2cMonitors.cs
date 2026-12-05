using System.Runtime.InteropServices;
using System.Text;
using Varco.Core;

namespace Varco.Unix.Linux;

/// <summary>
/// DDC/CI su Linux: i monitor collegati si trovano in /sys/class/drm (un connettore per uscita video, con il suo bus
/// I²C), e si parla con loro da /dev/i2c-N. Serve il modulo i2c-dev e il permesso di aprire quei file: il gruppo i2c, o
/// la regola udev che installa il pacchetto ddcutil.
/// </summary>
internal static partial class I2cMonitors
{
    private static bool _explained;

    public static List<IDdcMonitor> Enumerate()
    {
        var list = new List<IDdcMonitor>();
        var problems = new List<string>();
        foreach (var (connector, bus, name) in Connectors())
        {
            var dev = $"/dev/i2c-{bus}";
            if (!File.Exists(dev))
            {
                problems.Add($"{connector}: {dev} non c'è (modulo i2c-dev non caricato: sudo modprobe i2c-dev)");
                continue;
            }
            var fd = open(dev, O_RDWR);
            if (fd < 0)
            {
                var errno = Marshal.GetLastPInvokeError();
                problems.Add(errno == EACCES
                    ? $"{connector}: nessun permesso su {dev} (aggiungi l'utente al gruppo i2c o installa ddcutil, poi riaccedi)"
                    : $"{connector}: {dev} non si apre (errore {errno})");
                continue;
            }
            if (ioctl(fd, I2C_SLAVE, 0x37) < 0)
            {
                problems.Add($"{connector}: indirizzo DDC/CI non impostabile (errore {Marshal.GetLastPInvokeError()})");
                close(fd);
                continue;
            }
            list.Add(new Monitor(fd, name ?? connector));
        }
        if (problems.Count > 0 && !_explained)
        {
            _explained = true;
            Log.Info($"Standby dei monitor: {string.Join("; ", problems)}");
        }
        return list;
    }

    /// <summary>Connettori accesi con un monitor esterno: nome (es. card1-DP-2), numero del bus I²C, nome del monitor.</summary>
    private static IEnumerable<(string Connector, int Bus, string? Name)> Connectors()
    {
        const string drm = "/sys/class/drm";
        if (!Directory.Exists(drm)) yield break;
        foreach (var dir in Directory.EnumerateDirectories(drm, "card*-*"))
        {
            var connector = Path.GetFileName(dir);
            // Lo schermo dei portatili non ha DDC/CI.
            if (connector.Contains("-eDP") || connector.Contains("-LVDS") || connector.Contains("-DSI")) continue;
            if (Read(Path.Combine(dir, "status")) != "connected") continue;
            if (Read(Path.Combine(dir, "enabled")) is "disabled") continue;
            var bus = BusOf(dir);
            if (bus is null) continue;
            yield return (connector, bus.Value, MonitorName(Path.Combine(dir, "edid")));
        }
    }

    /// <summary>Il bus I²C del connettore: il collegamento "ddc" (HDMI, DVI, VGA) o la cartella i2c-N (DisplayPort).</summary>
    private static int? BusOf(string dir)
    {
        try
        {
            var ddc = Path.Combine(dir, "ddc");
            if (new FileInfo(ddc).LinkTarget is { } target && ParseBus(Path.GetFileName(target)) is { } b) return b;
            foreach (var sub in Directory.EnumerateDirectories(dir, "i2c-*"))
                if (ParseBus(Path.GetFileName(sub)) is { } n) return n;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    private static int? ParseBus(string name) => name.StartsWith("i2c-") && int.TryParse(name[4..], out var n) ? n : null;

    private static string? Read(string path)
    {
        try { return File.ReadAllText(path).Trim(); }
        catch { return null; }
    }

    /// <summary>Il nome dall'EDID (descrittore 0xFC), per il log.</summary>
    internal static string? MonitorName(string edidPath)
    {
        byte[] edid;
        try { edid = File.ReadAllBytes(edidPath); }
        catch { return null; }
        if (edid.Length < 128) return null;
        for (var off = 54; off + 18 <= 126; off += 18)
        {
            if (edid[off] != 0 || edid[off + 1] != 0 || edid[off + 3] != 0xFC) continue;
            var text = Encoding.ASCII.GetString(edid, off + 5, 13);
            var end = text.IndexOf('\n');
            return (end >= 0 ? text[..end] : text).Trim();
        }
        return null;
    }

    private sealed class Monitor(int fd, string name) : IDdcMonitor
    {
        private int _fd = fd;
        public string Name { get; } = name;

        public unsafe bool Write(ReadOnlySpan<byte> payload)
        {
            Span<byte> buf = stackalloc byte[payload.Length + 1];
            buf[0] = 0x51;
            payload.CopyTo(buf[1..]);
            fixed (byte* p = buf) return write(_fd, p, (nuint)buf.Length) == buf.Length;
        }

        public unsafe bool Read(Span<byte> reply)
        {
            fixed (byte* p = reply) return read(_fd, p, (nuint)reply.Length) == reply.Length;
        }

        public void Dispose()
        {
            var fd = Interlocked.Exchange(ref _fd, -1);
            if (fd >= 0) close(fd);
        }

        public override string ToString() => Name;
    }

    private const int O_RDWR = 2, EACCES = 13;
    private const nuint I2C_SLAVE = 0x0703;

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int open(string path, int flags);
    [LibraryImport("libc", SetLastError = true)] private static partial int close(int fd);
    [LibraryImport("libc", SetLastError = true)] private static partial int ioctl(int fd, nuint request, nint arg);
    [LibraryImport("libc", SetLastError = true)] private static unsafe partial nint read(int fd, byte* buf, nuint count);
    [LibraryImport("libc", SetLastError = true)] private static unsafe partial nint write(int fd, byte* buf, nuint count);
}
