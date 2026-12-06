using Varco.Core;
using Varco.Core.Input;

namespace Varco.Unix;

/// <summary>Un monitor esterno raggiungibile con DDC/CI (il canale I²C del cavo video, indirizzo 0x37).</summary>
internal interface IDdcMonitor : IDisposable
{
    string Name { get; }
    /// <summary>Scrive un pacchetto DDC/CI: i byte dopo l'indirizzo del mittente (0x51), checksum compreso.</summary>
    bool Write(ReadOnlySpan<byte> payload);
    /// <summary>Legge la risposta del monitor, a partire dal suo indirizzo (0x6E).</summary>
    bool Read(Span<byte> reply);
}

/// <summary>I due comandi DDC/CI che servono: leggere e scrivere un codice VCP (MCCS).</summary>
internal static class DdcCi
{
    private const byte HostAddress = 0x51, MonitorWriteAddress = 0x6E, ReplyChecksumSeed = 0x50;

    /// <summary>Set VCP Feature (0x03).</summary>
    public static bool SetVcp(IDdcMonitor m, byte code, ushort value)
    {
        Span<byte> p = [0x84, 0x03, code, (byte)(value >> 8), (byte)value, 0];
        p[5] = Checksum((byte)(MonitorWriteAddress ^ HostAddress), p[..5]);
        return m.Write(p);
    }

    /// <summary>Get VCP Feature (0x01): valore attuale, o -1 se il monitor non risponde o la risposta non torna.</summary>
    public static long GetVcp(IDdcMonitor m, byte code)
    {
        Span<byte> p = [0x82, 0x01, code, 0];
        p[3] = Checksum((byte)(MonitorWriteAddress ^ HostAddress), p[..3]);
        if (!m.Write(p)) return -1;
        Thread.Sleep(40); // MCCS: almeno 40 ms prima di leggere la risposta
        Span<byte> r = stackalloc byte[11];
        if (!m.Read(r)) return -1;
        return ParseVcpReply(r, code);
    }

    internal static long ParseVcpReply(ReadOnlySpan<byte> r, byte code)
    {
        // 6E 88 02 risultato codice tipo maxH maxL curH curL checksum
        if (r.Length < 11 || r[0] != MonitorWriteAddress || (r[1] & 0x7F) != 8 || r[2] != 0x02 || r[3] != 0 || r[4] != code) return -1;
        if (Checksum(ReplyChecksumSeed, r[..10]) != r[10]) return -1;
        return (r[8] << 8) | r[9];
    }

    internal static byte Checksum(byte seed, ReadOnlySpan<byte> bytes)
    {
        var x = seed;
        foreach (var b in bytes) x ^= b;
        return x;
    }
}

/// <summary>
/// Monitor in standby mentre si comanda un altro PC, come MonitorStandby dell'agent di Windows (stessa logica, stessi
/// tempi e lo stesso <see cref="MonitorStandbyPolicy"/>): con DDC/CI, codice VCP D6 (alimentazione), 4 = spento in
/// attesa di un comando, 1 = acceso. Il sistema non sa niente di questo standby, quindi l'input mandato all'altro PC
/// non lo interrompe (con il DPMS di X11 o pmset si riaccenderebbero al primo tasto).
///
/// Ogni comando si ripete fino a 3 volte a 40 ms di distanza, con almeno 60 ms fra due comandi allo stesso monitor: i
/// monitor in standby rispondono a singhiozzo. Finché ci sono monitor spenti esiste un file segnaposto, così un agent
/// ripartito dopo una chiusura brusca li riaccende.
/// </summary>
internal sealed class MonitorStandby : IDisposable
{
    private const int CheckMs = 5000;
    private const byte VcpPowerMode = 0xD6;
    private const ushort PowerOn = 1, PowerOff = 4;
    private const int WakeAttempts = 30, WakeSettleMs = 1200, WakeRetryDelayMs = 300;
    private const int DdcTries = 3, DdcRetryGapMs = 40, DdcMinGapMs = 60;

    private readonly MonitorStandbyPolicy _policy = new();
    private readonly Func<List<IDdcMonitor>> _enumerate;
    private readonly IDesktop _desktop;
    private readonly Func<bool> _enabled, _audioKeepsOn, _playing;
    private readonly string _markerPath;
    private readonly AutoResetEvent _signal = new(false);
    private readonly Thread _thread;
    private readonly Dictionary<IDdcMonitor, long> _lastCommand = [];
    private volatile bool _stop;
    private List<IDdcMonitor> _asleep = [];
    private bool _heldByAudio;

    /// <param name="enumerate">I monitor esterni con DDC/CI adesso (da chiudere con Dispose).</param>
    /// <param name="playing">Esce del suono da qui (l'ultimo controllo di <see cref="DesktopWatch"/>).</param>
    public MonitorStandby(Func<List<IDdcMonitor>> enumerate, IDesktop desktop, Func<bool> enabled, Func<bool> audioKeepsOn,
        Func<bool> playing, string markerPath)
    {
        _enumerate = enumerate;
        _desktop = desktop;
        _enabled = enabled;
        _audioKeepsOn = audioKeepsOn;
        _playing = playing;
        _markerPath = markerPath;
        _thread = new Thread(Run) { IsBackground = true, Name = "Varco.MonitorStandby" };
        _thread.Start();
    }

    /// <summary>Dal coordinatore, con il suo lock: non blocca.</summary>
    public void OnModeChanged(InputMode mode, Guid? _)
    {
        _policy.OnModeChanged(mode, Environment.TickCount64);
        if (mode != InputMode.Controlling) _signal.Set();
    }

    private void Run()
    {
        try { WakeLeftovers(); } catch (Exception ex) { Log.Error("Standby dei monitor", ex); }
        while (!_stop)
        {
            _signal.WaitOne(CheckMs);
            if (_stop) break;
            try { Tick(); } catch (Exception ex) { Log.Error("Standby dei monitor", ex); }
        }
        try { if (_asleep.Count > 0) Wake("chiusura dell'agent"); } catch (Exception ex) { Log.Error("Standby dei monitor", ex); }
    }

    private void Tick()
    {
        var enabled = _enabled();
        var timeout = enabled ? _desktop.DisplayTimeoutSeconds() : 0;
        var action = _policy.Decide(Environment.TickCount64, timeout, enabled && _desktop.DisplayRequired(), enabled);
        var playing = action == StandbyAction.Standby && _audioKeepsOn() && (_playing() || _desktop.IsAudioPlaying(() => _stop));
        if (playing && !_heldByAudio)
            Log.Info("Si sta comandando un altro PC, ma su questo suona musica o un video: i monitor restano accesi");
        _heldByAudio = playing;
        if (playing) return;
        switch (action)
        {
            case StandbyAction.Standby: Standby(); break;
            case StandbyAction.Wake: Wake("il controllo è tornato su questo PC"); break;
        }
    }

    private void Standby()
    {
        var names = new List<string>();
        var skipped = new List<string>();
        var monitors = _enumerate();
        foreach (var m in monitors)
        {
            var mode = GetPowerMode(m);
            if (mode >= 1 && TrySet(m, PowerOff))
            {
                _asleep.Add(m);
                names.Add(m.Name);
            }
            else
            {
                skipped.Add(mode < 0 ? $"{m.Name} (nessuna risposta DDC/CI)" : $"{m.Name} (comando rifiutato)");
                Close(m);
            }
        }
        var rest = skipped.Count > 0 ? $"; restano accesi: {string.Join(", ", skipped)}" : "";
        if (names.Count > 0)
        {
            WriteMarker(names);
            Log.Info($"Si sta comandando un altro PC: monitor in standby ({string.Join(", ", names)}){rest}");
        }
        else if (monitors.Count == 0)
            Log.Info("Si sta comandando un altro PC, ma nessun monitor esterno risponde al DDC/CI (vedi il log dell'avvio)");
        else Log.Info($"Si sta comandando un altro PC, ma nessun monitor accetta lo standby via DDC/CI{rest}");
        _policy.Applied(StandbyAction.Standby, names.Count > 0);
    }

    private void Wake(string why)
    {
        var asleep = _asleep;
        _asleep = [];
        var left = WakeWithRetries(asleep, WakeAttempts);
        foreach (var m in asleep) Close(m);
        if (left.Count > 0)
        {
            var fresh = _enumerate();
            left = WakeWithRetries(fresh, WakeAttempts / 3);
            foreach (var m in fresh) Close(m);
        }
        if (left.Count == 0) Log.Info($"Monitor riaccesi ({why})");
        else Log.Warn($"Monitor che non confermano la riaccensione ({why}): {string.Join(", ", left)}");
        DeleteMarker();
        _policy.Applied(StandbyAction.Wake);
    }

    /// <summary>Manda "acceso" finché ogni monitor non lo conferma. Restituisce i nomi di quelli che non l'hanno fatto.</summary>
    private List<string> WakeWithRetries(List<IDdcMonitor> monitors, int attempts)
    {
        var pending = new List<IDdcMonitor>(monitors);
        for (var attempt = 1; attempt <= attempts && pending.Count > 0; attempt++)
        {
            foreach (var m in pending) TrySet(m, PowerOn);
            Thread.Sleep(WakeSettleMs);
            foreach (var m in pending.ToArray())
            {
                if (GetPowerMode(m) != PowerOn) continue;
                pending.Remove(m);
                if (attempt > 1) Log.Info($"Monitor {m.Name} riacceso al tentativo {attempt}");
            }
            if (pending.Count > 0) Thread.Sleep(WakeRetryDelayMs);
        }
        return pending.Select(m => m.Name).ToList();
    }

    private bool TrySet(IDdcMonitor m, ushort value)
    {
        for (var i = 0; i < DdcTries; i++)
        {
            Pace(m);
            var ok = DdcCi.SetVcp(m, VcpPowerMode, value);
            _lastCommand[m] = Environment.TickCount64;
            if (ok) return true;
            Thread.Sleep(DdcRetryGapMs);
        }
        return false;
    }

    /// <summary>1 acceso, 2-5 standby o spento, -1 nessuna risposta.</summary>
    private long GetPowerMode(IDdcMonitor m)
    {
        for (var i = 0; i < DdcTries; i++)
        {
            Pace(m);
            var mode = DdcCi.GetVcp(m, VcpPowerMode);
            _lastCommand[m] = Environment.TickCount64;
            if (mode >= 0) return mode;
            Thread.Sleep(DdcRetryGapMs);
        }
        return -1;
    }

    private void Pace(IDdcMonitor m)
    {
        if (!_lastCommand.TryGetValue(m, out var last)) return;
        var wait = DdcMinGapMs - (int)(Environment.TickCount64 - last);
        if (wait > 0) Thread.Sleep(wait);
    }

    private void Close(IDdcMonitor m)
    {
        _lastCommand.Remove(m);
        m.Dispose();
    }

    private void WakeLeftovers()
    {
        if (!File.Exists(_markerPath)) return;
        Log.Info("Monitor lasciati in standby da un agent chiuso male: li riaccendo");
        var monitors = _enumerate();
        var left = WakeWithRetries(monitors, WakeAttempts);
        foreach (var m in monitors) Close(m);
        if (left.Count > 0) Log.Warn($"Monitor che non confermano la riaccensione: {string.Join(", ", left)}");
        DeleteMarker();
    }

    private void WriteMarker(List<string> names)
    {
        try { File.WriteAllLines(_markerPath, names); }
        catch (Exception ex) { Log.Warn($"File segnaposto dello standby non scritto: {ex.Message}"); }
    }

    private void DeleteMarker()
    {
        try { File.Delete(_markerPath); }
        catch (Exception ex) { Log.Warn($"File segnaposto dello standby non cancellato: {ex.Message}"); }
    }

    public void Dispose()
    {
        _stop = true;
        _signal.Set();
        _thread.Join(15_000);
    }
}
