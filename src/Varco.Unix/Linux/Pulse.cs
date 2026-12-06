using System.Diagnostics;
using System.Runtime.InteropServices;
using Varco.Core;

namespace Varco.Unix.Linux;

/// <summary>
/// L'audio su Linux passa da PulseAudio, o da PipeWire che parla lo stesso protocollo (pipewire-pulse, il predefinito
/// delle distribuzioni recenti). Per leggere e scrivere i campioni basta l'API "simple" di libpulse; per elencare i
/// flussi e spostarli fra le uscite si usa pactl, che c'è ovunque ci sia PulseAudio o pipewire-pulse.
/// </summary>
internal static unsafe partial class Pulse
{
    private const string LibSimple = "libpulse-simple.so.0";
    private const string Lib = "libpulse.so.0";

    public const int StreamPlayback = 1, StreamRecord = 2;
    public const int SampleFloat32LE = 5;

    [StructLayout(LayoutKind.Sequential)]
    public struct SampleSpec
    {
        public int Format;
        public uint Rate;
        public byte Channels;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BufferAttr
    {
        public uint MaxLength, TLength, PreBuf, MinReq, FragSize;
    }

    [LibraryImport(LibSimple, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint pa_simple_new(string? server, string name, int dir, string? dev, string streamName,
        SampleSpec* spec, nint channelMap, BufferAttr* attr, out int error);
    [LibraryImport(LibSimple)] private static partial int pa_simple_read(nint s, void* data, nuint bytes, out int error);
    [LibraryImport(LibSimple)] private static partial int pa_simple_write(nint s, void* data, nuint bytes, out int error);
    [LibraryImport(LibSimple)] private static partial void pa_simple_free(nint s);
    [LibraryImport(Lib)] private static partial nint pa_strerror(int error);

    private static string Error(int code) => Marshal.PtrToStringUTF8(pa_strerror(code)) ?? $"errore {code}";

    /// <summary>Un flusso audio di PulseAudio in un senso solo, float a 32 bit.</summary>
    public sealed class Stream : IDisposable
    {
        private nint _s;

        /// <param name="device">Uscita o ingresso (es. "nome.monitor" per sentire ciò che esce da un'uscita); null = predefinito.</param>
        /// <param name="fragmentMs">Pezzi piccoli = poco ritardo.</param>
        public Stream(int direction, string? device, string streamName, uint rate, byte channels, int fragmentMs)
        {
            var spec = new SampleSpec { Format = SampleFloat32LE, Rate = rate, Channels = channels };
            var bytes = (uint)(rate * channels * sizeof(float) * fragmentMs / 1000);
            var attr = direction == StreamRecord
                ? new BufferAttr { MaxLength = uint.MaxValue, TLength = uint.MaxValue, PreBuf = uint.MaxValue, MinReq = uint.MaxValue, FragSize = bytes }
                : new BufferAttr { MaxLength = uint.MaxValue, TLength = bytes * 3, PreBuf = bytes, MinReq = bytes, FragSize = uint.MaxValue };
            _s = pa_simple_new(null, "Varco", direction, device, streamName, &spec, 0, &attr, out var err);
            if (_s == 0) throw new IOException($"PulseAudio: {Error(err)}");
        }

        public void Read(Span<float> dest)
        {
            fixed (float* p = dest)
                if (pa_simple_read(_s, p, (nuint)(dest.Length * sizeof(float)), out var err) < 0) throw new IOException($"PulseAudio: {Error(err)}");
        }

        public void Write(ReadOnlySpan<float> src)
        {
            fixed (float* p = src)
                if (pa_simple_write(_s, p, (nuint)(src.Length * sizeof(float)), out var err) < 0) throw new IOException($"PulseAudio: {Error(err)}");
        }

        public void Dispose()
        {
            var s = Interlocked.Exchange(ref _s, 0);
            if (s != 0) pa_simple_free(s);
        }
    }

    // ───────────────────────────── pactl ─────────────────────────────

    /// <summary>Un flusso che esce verso le casse (sink input).</summary>
    public sealed record SinkInput(int Id, int Sink, bool Corked, int? Pid, string App);

    /// <summary>pactl in inglese (l'uscita va letta), al massimo 5 secondi. Null se non c'è o fallisce.</summary>
    public static string? Ctl(params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo("pactl") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            psi.Environment["LC_ALL"] = "C";
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(5000)) { p.Kill(); return null; }
            if (p.ExitCode != 0)
            {
                Log.Debug($"pactl {string.Join(' ', args)}: {p.StandardError.ReadToEnd().Trim()}");
                return null;
            }
            return output.Result;
        }
        catch (Exception ex)
        {
            Log.Debug($"pactl non disponibile: {ex.Message}");
            return null;
        }
    }

    public static List<SinkInput>? SinkInputs() => Ctl("list", "sink-inputs") is { } text ? ParseSinkInputs(text) : null;

    internal static List<SinkInput> ParseSinkInputs(string text)
    {
        var list = new List<SinkInput>();
        int id = -1, sink = -1;
        bool corked = false;
        int? pid = null;
        var app = "";
        void Flush()
        {
            if (id >= 0) list.Add(new SinkInput(id, sink, corked, pid, app));
            id = -1; sink = -1; corked = false; pid = null; app = "";
        }
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("Sink Input #", StringComparison.Ordinal))
            {
                Flush();
                int.TryParse(line["Sink Input #".Length..], out id);
            }
            else if (line.StartsWith("Sink:", StringComparison.Ordinal)) int.TryParse(line[5..].Trim(), out sink);
            else if (line.StartsWith("Corked:", StringComparison.Ordinal)) corked = line.EndsWith("yes", StringComparison.Ordinal);
            else if (line.StartsWith("application.process.id = ", StringComparison.Ordinal))
                pid = int.TryParse(line["application.process.id = ".Length..].Trim('"'), out var p) ? p : null;
            else if (line.StartsWith("application.name = ", StringComparison.Ordinal))
                app = line["application.name = ".Length..].Trim('"');
        }
        Flush();
        return list;
    }

    /// <summary>Uscite: indice → nome (da "pactl list short sinks").</summary>
    public static Dictionary<int, string> Sinks()
    {
        var map = new Dictionary<int, string>();
        foreach (var line in (Ctl("list", "short", "sinks") ?? "").Split('\n'))
        {
            var parts = line.Split('\t');
            if (parts.Length >= 2 && int.TryParse(parts[0], out var idx)) map[idx] = parts[1];
        }
        return map;
    }

    public static string? DefaultSink() => Ctl("get-default-sink")?.Trim() is { Length: > 0 } s ? s : null;

    // ───────────────────────────── c'è del suono? ─────────────────────────────

    private const float AudibleLevel = 0.0005f;

    /// <summary>
    /// Esce del suono da questo PC, non contando quello di Varco (l'audio degli altri PC sul centrale)? Prima si guarda se
    /// c'è almeno un flusso non in pausa di un altro programma (pactl, veloce), poi si ascolta per circa un secondo ciò che
    /// esce da quella uscita: un lettore in pausa può tenere il flusso aperto, ma manda silenzio. Il secondo passo apre un
    /// flusso solo quando un'uscita è già attiva, così non sveglia la scheda audio in standby ogni due secondi.
    /// </summary>
    public static bool IsPlaying(Func<bool>? stop = null)
    {
        var playing = SinkInputs()?.Where(s => !s.Corked && s.Pid != Environment.ProcessId).ToList();
        if (playing is not { Count: > 0 }) return false;
        var sinks = Sinks();
        foreach (var sinkIndex in playing.Select(s => s.Sink).Distinct())
        {
            if (!sinks.TryGetValue(sinkIndex, out var name)) continue;
            try
            {
                using var s = new Stream(StreamRecord, name + ".monitor", "Varco: c'è suono?", 8000, 1, 50);
                var buf = new float[400]; // 50 ms
                for (var i = 0; i < 20; i++)
                {
                    s.Read(buf);
                    foreach (var v in buf)
                        if (Math.Abs(v) > AudibleLevel) return true;
                    if (stop?.Invoke() == true) return false;
                }
            }
            catch (Exception ex) when (ex is IOException or DllNotFoundException)
            {
                // Senza libpulse o senza monitor: basta il flusso aperto e non in pausa.
                Log.Debug($"Livello dell'audio non leggibile ({ex.Message}): conta il flusso aperto");
                return true;
            }
        }
        return false;
    }
}
