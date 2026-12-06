using Varco.Core;
using Varco.Core.Config;
using Varco.Core.Control;

namespace Varco.Unix;

/// <summary>
/// varco: l'agent di Linux e macOS e la riga di comando per comandarlo (al posto della finestra di Windows).
/// </summary>
internal static class Program
{
    private const string Help = """
        Varco: un solo mouse e una sola tastiera per più PC (Windows, Linux con X11, macOS).

        Uso: varco <comando> [opzioni]

          agent                 avvia l'agent (di solito lo avvia il sistema: vedi install)
          install | uninstall   avvio automatico a ogni accesso (systemd --user / LaunchAgent)
          start                 avvia o riavvia l'agent installato
          status                PC collegati, trovati nella rete, richieste in attesa
          pair <nome|indirizzo> collega un PC trovato nella rete o un indirizzo IP
          accept | reject       risponde alla richiesta di collegamento di un altro PC
          layout <PC> <PC> ...  ordine dei PC da sinistra a destra (il nome "." è questo PC)
          set <opzione> on|off  clipboard, corners, delay, fullscreen, scrolllock, grouplock,
                                mediakeys, pointerscale, standby, keepscreen, autoupdate
          apply-to-group        applica le opzioni di questo PC a tutti i PC del gruppo
          audio <centrale> <PC> ...   l'audio dei PC indicati si sente dal PC centrale (audio off: spento)
          address add|remove <indirizzo>   indirizzi cercati sempre
          forget <PC>           rimuove un PC spento dal gruppo
          pause | resume        disattiva o riattiva la connessione
          reconnect             riapre subito tutte le connessioni
          update [--all]        installa subito la nuova versione (con --all anche sugli altri PC)
          logs                  cartella dei log
          version

        Opzioni: --config <cartella>  --pipe <percorso socket>
        Solo per agent: --port <n> --discovery-port <n> --console --verbose --no-input

        Ctrl+Alt+Esc (o Ctrl+Alt+F12 dove arriva) riporta sempre mouse e tastiera sul PC fisico.
        """;

    public static async Task<int> Main(string[] args)
    {
        var configDir = Arg(args, "--config") is { } c ? Path.GetFullPath(c) : ConfigStore.DefaultDirectory;
        var pipe = Arg(args, "--pipe") ?? (Arg(args, "--config") is not null ? Path.Combine(configDir, "control.sock") : ControlProtocol.DefaultPipeName);
        var words = Positional(args);
        var cmd = words.Count > 0 ? words[0] : "help";
        try
        {
            return cmd switch
            {
                "agent" => await UnixAgent.RunAsync(new UnixAgent.Options(configDir, pipe,
                    Arg(args, "--port") is { } p ? int.Parse(p) : null,
                    Arg(args, "--discovery-port") is { } d ? int.Parse(d) : null,
                    Console: args.Contains("--console") || !Console.IsOutputRedirected && Environment.GetEnvironmentVariable("INVOCATION_ID") is null,
                    NoInput: args.Contains("--no-input"),
                    Verbose: args.Contains("--verbose"),
                    Installed: args.Contains("--installed"))),
                "install" => Autostart.Install(),
                "uninstall" => Autostart.Uninstall(),
                "start" => Autostart.Start(),
                "version" or "--version" => Print(VarcoHost.CurrentVersion.ToString(3)),
                "logs" => Print(Path.Combine(configDir, "logs")),
                "help" or "--help" or "-h" => Print(Help),
                _ => await new Cli(pipe).RunAsync(cmd, words.Skip(1).ToList()),
            };
        }
        catch (CliException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int Print(string s)
    {
        Console.WriteLine(s);
        return 0;
    }

    private static readonly string[] ValueOptions = ["--config", "--pipe", "--port", "--discovery-port"];

    private static List<string> Positional(string[] args)
    {
        var list = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (ValueOptions.Contains(args[i])) { i++; continue; }
            if (args[i].StartsWith("--")) continue;
            list.Add(args[i]);
        }
        return list;
    }

    private static string? Arg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}

internal sealed class CliException(string message) : Exception(message);
