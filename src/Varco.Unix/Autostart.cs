using System.Security;

namespace Varco.Unix;

/// <summary>
/// Avvio automatico all'accesso, con riavvio se l'agent cade (come il servizio su Windows), senza diritti di amministratore.
///  • Linux: un servizio systemd dell'utente, più una voce di avvio automatico del desktop che gli passa $DISPLAY: non
///    tutti i desktop la danno a systemd da soli.
///  • macOS: un LaunchAgent (~/Library/LaunchAgents) con KeepAlive.
/// L'eseguibile resta dov'è: conviene metterlo prima in un posto fisso (es. ~/.local/bin/varco).
/// </summary>
internal static class Autostart
{
    private const string Unit = "varco.service";
    private const string Label = "com.github.loller111.varco";

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static string Exe => Environment.ProcessPath ?? throw new InvalidOperationException("Percorso dell'eseguibile sconosciuto");

    private static string ConfigHome
    {
        get
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            return string.IsNullOrEmpty(xdg) || !Path.IsPathRooted(xdg) ? Path.Combine(Home, ".config") : xdg;
        }
    }

    private static string UnitPath => Path.Combine(ConfigHome, "systemd", "user", Unit);
    private static string DesktopEntryPath => Path.Combine(ConfigHome, "autostart", "varco.desktop");
    private static string PlistPath => Path.Combine(Home, "Library", "LaunchAgents", Label + ".plist");

    public static int Install()
    {
        if (OperatingSystem.IsMacOS()) return InstallMac();
        Directory.CreateDirectory(Path.GetDirectoryName(UnitPath)!);
        File.WriteAllText(UnitPath, $"""
            [Unit]
            Description=Varco: un mouse e una tastiera per più PC
            After=graphical-session.target
            PartOf=graphical-session.target

            [Service]
            ExecStart="{Exe}" agent --installed
            Restart=always
            RestartSec=2

            [Install]
            WantedBy=graphical-session.target
            """ + "\n");
        Directory.CreateDirectory(Path.GetDirectoryName(DesktopEntryPath)!);
        File.WriteAllText(DesktopEntryPath, $"""
            [Desktop Entry]
            Type=Application
            Name=Varco
            Comment=Un mouse e una tastiera per più PC
            Exec="{Exe}" start
            NoDisplay=true
            X-GNOME-Autostart-enabled=true
            """ + "\n");
        Platform.Run("systemctl", "--user", "daemon-reload");
        Platform.Run("systemctl", "--user", "enable", Unit);
        var started = Start() == 0;
        Console.WriteLine($"Varco partirà a ogni accesso ({UnitPath}).");
        Console.WriteLine(started ? "Agent avviato. Prova con: varco status" : "Avvialo ora con: varco start (o riaccedi).");
        return 0;
    }

    /// <summary>Linux: passa a systemd l'ambiente della sessione grafica e avvia il servizio (dalla voce di avvio automatico).</summary>
    public static int Start()
    {
        if (OperatingSystem.IsMacOS())
            return Platform.Run("launchctl", "kickstart", "-k", $"gui/{GetUid()}/{Label}") ? 0 : 1;
        Platform.Run("systemctl", "--user", "import-environment", "DISPLAY", "XAUTHORITY", "XDG_SESSION_TYPE", "XDG_CURRENT_DESKTOP");
        return Platform.Run("systemctl", "--user", "restart", Unit) ? 0 : 1;
    }

    public static int Uninstall()
    {
        if (OperatingSystem.IsMacOS())
        {
            Platform.Run("launchctl", "bootout", $"gui/{GetUid()}/{Label}");
            File.Delete(PlistPath);
        }
        else
        {
            Platform.Run("systemctl", "--user", "disable", "--now", Unit);
            File.Delete(UnitPath);
            File.Delete(DesktopEntryPath);
            Platform.Run("systemctl", "--user", "daemon-reload");
        }
        Console.WriteLine("Avvio automatico tolto. La configurazione resta: per collegarsi di nuovo basta riavviare l'agent.");
        return 0;
    }

    private static int InstallMac()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PlistPath)!);
        var logs = Path.Combine(Varco.Core.Config.ConfigStore.DefaultDirectory, "logs");
        Directory.CreateDirectory(logs);
        File.WriteAllText(PlistPath, $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>Label</key><string>{Label}</string>
              <key>ProgramArguments</key>
              <array><string>{SecurityElement.Escape(Exe)}</string><string>agent</string><string>--installed</string></array>
              <key>RunAtLoad</key><true/>
              <key>KeepAlive</key><true/>
              <key>ProcessType</key><string>Interactive</string>
              <key>StandardErrorPath</key><string>{SecurityElement.Escape(Path.Combine(logs, "launchd.log"))}</string>
            </dict>
            </plist>
            """ + "\n");
        Platform.Run("launchctl", "bootout", $"gui/{GetUid()}/{Label}");
        var ok = Platform.Run("launchctl", "bootstrap", $"gui/{GetUid()}", PlistPath);
        Console.WriteLine($"Varco partirà a ogni accesso ({PlistPath}).");
        Console.WriteLine("La prima volta macOS chiede i permessi «Monitoraggio dell'input» e «Accessibilità» per varco: " +
                          "concedili in Impostazioni di sistema › Privacy e sicurezza, poi esegui: varco start");
        return ok ? 0 : 1;
    }

    [System.Runtime.InteropServices.DllImport("libc")]
    private static extern uint getuid();

    private static uint GetUid() => getuid();
}
