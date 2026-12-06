using System.Diagnostics;
using System.Runtime.InteropServices;
using Varco.Core;

namespace Varco.Unix;

/// <summary>Le piccole cose del desktop che si fanno con i programmi di sistema: notifiche, blocco dello schermo.</summary>
internal static class Platform
{
    public static string Describe() => $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})" +
        (OperatingSystem.IsLinux() ? $", sessione {Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") ?? "?"}" : "");

    /// <summary>
    /// Su Linux serve una sessione X11 (Xorg). In una sessione Wayland i programmi non possono né vedere né simulare mouse
    /// e tastiera delle altre finestre: XWayland vede solo le finestre X11, quindi Varco funzionerebbe a metà.
    /// </summary>
    public static void EnsureX11()
    {
        var display = Environment.GetEnvironmentVariable("DISPLAY");
        var session = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
        var forced = Environment.GetEnvironmentVariable("VARCO_FORCE_X11") == "1";
        if (string.Equals(session, "wayland", StringComparison.OrdinalIgnoreCase) && !forced)
            throw new InvalidOperationException(
                "Questa è una sessione Wayland: Varco su Linux funziona solo con X11 (Xorg). " +
                "Nella schermata di accesso scegli la sessione «su Xorg» (GNOME) o «X11» (KDE Plasma), poi riavvia Varco.");
        if (string.IsNullOrEmpty(display))
            throw new InvalidOperationException("Nessun display X11 ($DISPLAY vuota): Varco va avviato nella sessione grafica.");
    }

    /// <summary>Blocca lo schermo (blocco di gruppo, chiesto da un altro PC).</summary>
    public static void LockScreen()
    {
        if (OperatingSystem.IsMacOS())
        {
            // Spegne lo schermo: con «Richiedi la password subito» (l'impostazione predefinita) il Mac è bloccato.
            Run("pmset", "displaysleepnow");
            return;
        }
        if (!Run("loginctl", "lock-session")) Run("xdg-screensaver", "lock");
    }

    public static void Notify(string title, string text)
    {
        if (OperatingSystem.IsMacOS())
        {
            static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            Run("osascript", "-e", $"display notification {Quote(text)} with title {Quote(title)}");
            return;
        }
        Run("notify-send", "--app-name=Varco", title, text);
    }

    /// <summary>L'uscita di un programma di sistema (al massimo 5 secondi), o null se non c'è o fallisce.</summary>
    public static string? Output(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(5000)) { p.Kill(); return null; }
            return p.ExitCode == 0 ? output.Result : null;
        }
        catch (Exception ex)
        {
            Log.Debug($"{file} non disponibile: {ex.Message}");
            return null;
        }
    }

    /// <summary>Esegue un programma di sistema senza aspettare troppo. False se non c'è o fallisce.</summary>
    public static bool Run(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return false;
            if (!p.WaitForExit(5000)) { p.Kill(); return false; }
            if (p.ExitCode != 0) Log.Debug($"{file}: uscito con {p.ExitCode}: {p.StandardError.ReadToEnd().Trim()}");
            return p.ExitCode == 0;
        }
        catch (Exception ex)
        {
            Log.Debug($"{file} non disponibile: {ex.Message}");
            return false;
        }
    }
}
