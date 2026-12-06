using System.Runtime.InteropServices;
using Varco.Core;
using Varco.Core.Update;

namespace Varco.Unix;

/// <summary>
/// Aggiornamenti automatici su Linux e macOS: lo stesso <see cref="Updater"/> di Windows (release su GitHub, firma
/// verificata con la chiave di Varco), con il file di questa piattaforma (varco-linux-x64, varco-macos-arm64…).
///
/// Installare vuol dire sostituire l'eseguibile e uscire: systemd (Restart=always) o launchd (KeepAlive) riavviano
/// subito quello nuovo. La sostituzione è un rename nella stessa cartella, quindi atomica: chi lancia varco in quel
/// momento trova il vecchio o il nuovo, mai un file a metà. Il processo in corso tiene il vecchio finché non esce.
///
/// Su macOS si installa solo su richiesta (varco update, o «Aggiorna subito» da un altro PC): l'eseguibile nuovo è
/// un altro programma per macOS, che chiede di nuovo i permessi di Monitoraggio input e Accessibilità. Fatto di notte
/// da solo, al mattino mouse e tastiera non passerebbero più senza che nessuno sappia perché.
/// </summary>
internal static class UnixUpdate
{
    public static string AssetName => UpdateSignature.AssetNameFor(RuntimeInformation.RuntimeIdentifier);

    public static bool AutoInstall => !OperatingSystem.IsMacOS();

    public const string MacWaitingMessage =
        "Pronta da installare: «varco update». Dopo, macOS chiede di nuovo i permessi di Monitoraggio input e Accessibilità.";

    /// <summary>Si può aggiornare da soli solo se l'eseguibile si può sostituire (non in /usr/bin o simili).</summary>
    public static string? CannotUpdateReason()
    {
        var exe = Environment.ProcessPath;
        if (exe is null) return "percorso dell'eseguibile sconosciuto";
        if (Path.GetFileNameWithoutExtension(exe) is "dotnet") return "avviato con dotnet (sviluppo)";
        var dir = Path.GetDirectoryName(exe)!;
        return access(dir, W_OK) == 0 ? null : $"la cartella {dir} non è scrivibile";
    }

    /// <summary>Sostituisce l'eseguibile con <paramref name="downloaded"/> (già verificato) e chiede l'uscita.</summary>
    public static void Install(string downloaded, Action exit)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("percorso dell'eseguibile sconosciuto");
        var tmp = Path.Combine(Path.GetDirectoryName(exe)!, $".varco-update-{Environment.ProcessId}");
        try
        {
            File.Copy(downloaded, tmp, overwrite: true);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                      UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                                      UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            File.Move(tmp, exe, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
        try { File.Delete(downloaded); } catch { }
        Log.Info($"Eseguibile aggiornato ({exe}): riavvio");
        if (OperatingSystem.IsMacOS())
            Platform.Notify("Varco aggiornato",
                "Se mouse e tastiera non passano più, ridai a varco i permessi in Impostazioni di Sistema › Privacy e sicurezza.");
        exit();
    }

    private const int W_OK = 2;

    [DllImport("libc", SetLastError = true)]
    private static extern int access(string path, int mode);
}
