using System.Globalization;
using System.Text.RegularExpressions;
using Varco.Core;

namespace Varco.Unix.Linux;

/// <summary>
/// Blocco dello schermo, tempi di spegnimento e audio su Linux, con gli strumenti presenti in ogni distribuzione:
///  • blocco: il LockedHint di systemd-logind, che GNOME, KDE, Cinnamon, Xfce (light-locker, xfce4-screensaver) e i
///    blocchi più diffusi tengono aggiornato;
///  • spegnimento dello schermo: l'impostazione del desktop (GNOME e derivati, Cinnamon, MATE, Xfce, KDE), altrimenti
///    i tempi DPMS o del salvaschermo del server X;
///  • audio: PulseAudio o PipeWire (vedi <see cref="Pulse"/>).
/// </summary>
internal sealed partial class LinuxDesktop(X11Input x11) : IDesktop
{
    private string? _session;
    private long _sessionCheckedAt = long.MinValue;
    private bool _noLockedHint;
    private int _failures;
    private (int Seconds, long At) _timeout = (0, long.MinValue);

    public bool? IsLocked()
    {
        if (_noLockedHint || Session() is not { } id) return null;
        var value = Platform.Output("loginctl", "show-session", id, "-p", "LockedHint", "--value")?.Trim();
        switch (value)
        {
            case "yes": _failures = 0; return true;
            case "no": _failures = 0; return false;
            case null:
                // Sessione chiusa (o logind non risponde): la ricerco; dopo molti tentativi lascio perdere.
                _session = null;
                if (++_failures < 30) return null;
                break;
        }
        _noLockedHint = true;
        Log.Info("Blocco di gruppo: logind non dice se lo schermo è bloccato; questo PC segue il blocco degli altri ma non lo avvia");
        return null;
    }

    /// <summary>
    /// La sessione grafica dell'utente. Sotto systemd --user $XDG_SESSION_ID non c'è: la si chiede a logind (la sessione
    /// "Display" dell'utente, quella con lo schermo).
    /// </summary>
    private string? Session()
    {
        var now = Environment.TickCount64;
        if (_session is not null || now - _sessionCheckedAt < 60_000) return _session;
        _sessionCheckedAt = now;
        var env = Environment.GetEnvironmentVariable("XDG_SESSION_ID");
        _session = !string.IsNullOrEmpty(env) ? env
            : Platform.Output("loginctl", "show-user", Environment.UserName, "-p", "Display", "--value")?.Trim() is { Length: > 0 } d ? d : null;
        if (_session is not null) Log.Info($"Blocco di gruppo: sessione logind {_session}");
        return _session;
    }

    public void KeepAwake() => x11.PokeIdle();

    public int DisplayTimeoutSeconds()
    {
        var now = Environment.TickCount64;
        if (now - _timeout.At < 60_000) return _timeout.Seconds;
        var seconds = 0;
        try { seconds = DesktopTimeout() ?? x11.ScreenSaverTimeoutSeconds(); }
        catch (Exception ex) { Log.Debug($"Tempo di spegnimento dello schermo non leggibile: {ex.Message}"); }
        _timeout = (seconds, now);
        return seconds;
    }

    /// <summary>L'impostazione del desktop, se la si conosce: null = non è uno di questi desktop.</summary>
    private static int? DesktopTimeout()
    {
        var desktop = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").ToUpperInvariant();
        if (desktop.Contains("CINNAMON"))
            return Gsettings("org.cinnamon.settings-daemon.plugins.power", "sleep-display-ac")
                   ?? Gsettings("org.cinnamon.desktop.session", "idle-delay");
        if (desktop.Contains("MATE"))
            return Gsettings("org.mate.power-manager", "sleep-display-ac");
        if (desktop.Contains("XFCE"))
            return Platform.Output("xfconf-query", "-c", "xfce4-power-manager", "-p", "/xfce4-power-manager/dpms-on-ac-off")
                is { } m && int.TryParse(m.Trim(), out var minutes) ? minutes * 60 : null;
        if (desktop.Contains("KDE"))
            foreach (var tool in new[] { "kreadconfig6", "kreadconfig5" })
                if (Platform.Output(tool, "--file", "powermanagementprofilesrc", "--group", "AC", "--group", "DPMSControl", "--key", "idleTime")
                    is { } k && int.TryParse(k.Trim(), out var s))
                    return s;
        if (desktop.Contains("GNOME") || desktop.Contains("UNITY") || desktop.Contains("BUDGIE") || desktop.Contains("PANTHEON"))
            return Gsettings("org.gnome.desktop.session", "idle-delay");
        return null;
    }

    /// <summary>Un numero da gsettings ("uint32 300" o "300"), o null.</summary>
    private static int? Gsettings(string schema, string key)
    {
        var text = Platform.Output("gsettings", "get", schema, key);
        if (text is null) return null;
        var m = NumberRegex().Match(text);
        return m.Success && int.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex NumberRegex();

    /// <summary>
    /// Non si sa senza parlare con il desktop su D-Bus: i lettori video chiedono di tenere acceso lo schermo a lui, non al
    /// server X. Lo standby dei monitor aspetta comunque la fine della musica (vedi MonitorStandby).
    /// </summary>
    public bool DisplayRequired() => false;

    public bool IsAudioPlaying(Func<bool> stop) => Pulse.IsPlaying(stop);
}
