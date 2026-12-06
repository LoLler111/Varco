using Varco.Core.Control;

namespace Varco.Unix;

/// <summary>I comandi della riga di comando: parlano con l'agent sulla pipe di controllo, come la finestra di Windows.</summary>
internal sealed class Cli(string pipe)
{
    private async Task<ControlResponse> Send(ControlRequest req, int timeoutMs = 5000)
    {
        ControlResponse r;
        try { r = await ControlClient.SendAsync(req, timeoutMs, pipe); }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException
                                       or System.Net.Sockets.SocketException)
        {
            throw new CliException("L'agent Varco non risponde. Avvialo con «varco start» (se installato) o «varco agent».");
        }
        if (!r.Ok) throw new CliException(r.Error ?? "Errore sconosciuto");
        return r;
    }

    private async Task<StatusDto> Status() => (await Send(new ControlRequest { Cmd = "status" })).Status!;

    public async Task<int> RunAsync(string cmd, List<string> args)
    {
        switch (cmd)
        {
            case "status":
                PrintStatus(await Status());
                return 0;

            case "pair":
                return await Pair(Need(args, "pair <nome del PC o indirizzo IP>"));

            case "accept":
            case "reject":
            {
                var s = await Status();
                if (s.IncomingPair is not { } req) throw new CliException("Nessuna richiesta di collegamento in attesa.");
                await Send(new ControlRequest { Cmd = "pairAnswer", RequestId = req.RequestId, Accept = cmd == "accept" });
                Console.WriteLine(cmd == "accept" ? $"Collegato a {req.PeerName} (codice {req.Code})." : $"Richiesta di {req.PeerName} rifiutata.");
                return 0;
            }

            case "layout":
            {
                if (args.Count < 2) throw new CliException("Uso: varco layout <PC a sinistra> <PC a destra> ... (\".\" = questo PC)");
                var s = await Status();
                var order = args.Select(name => FindPc(s, name)).ToList();
                await Send(new ControlRequest { Cmd = "setRow", Order = order });
                Console.WriteLine("Disposizione: " + string.Join("  |  ", args));
                return 0;
            }

            case "set":
            {
                if (args.Count < 2 || args[1] is not ("on" or "off"))
                    throw new CliException("Uso: varco set <opzione> on|off");
                var on = args[1] == "on";
                var req = args[0].ToLowerInvariant() switch
                {
                    "clipboard" => new ControlRequest { Cmd = "setClipboard" },
                    "standby" => new ControlRequest { Cmd = "setMonitorStandby" },
                    "keepscreen" => new ControlRequest { Cmd = "setKeepScreenOnWithAudio" },
                    "autoupdate" => new ControlRequest { Cmd = "setAutoUpdate" },
                    "corners" => new ControlRequest { Cmd = "setEdgeOption", Option = "corners" },
                    "delay" => new ControlRequest { Cmd = "setEdgeOption", Option = "delay" },
                    "fullscreen" => new ControlRequest { Cmd = "setEdgeOption", Option = "fullscreen" },
                    "scrolllock" => new ControlRequest { Cmd = "setEdgeOption", Option = "scrollLock" },
                    "grouplock" => new ControlRequest { Cmd = "setInputOption", Option = "groupLock" },
                    "mediakeys" => new ControlRequest { Cmd = "setInputOption", Option = "mediaKeys" },
                    "pointerscale" => new ControlRequest { Cmd = "setInputOption", Option = "pointerScale" },
                    _ => throw new CliException($"Opzione sconosciuta: {args[0]}"),
                };
                req.Enabled = on;
                await Send(req);
                Console.WriteLine($"{args[0]}: {(on ? "attivato" : "disattivato")}");
                return 0;
            }

            case "apply-to-group":
            {
                var r = await Send(new ControlRequest { Cmd = "applyToGroup" });
                var s = r.Status!;
                var others = s.Peers.Where(p => p.Id != s.MachineId).ToList();
                var offline = others.Where(p => p.State != "Connected").Select(p => p.Name).ToList();
                Console.WriteLine($"Opzioni di questo PC applicate a {others.Count} PC." +
                    (offline.Count > 0 ? $" {string.Join(", ", offline)} le riceverà appena si collega." : ""));
                return 0;
            }

            case "address":
            {
                if (args.Count < 2 || args[0] is not ("add" or "remove")) throw new CliException("Uso: varco address add|remove <indirizzo>");
                await Send(new ControlRequest { Cmd = args[0] == "add" ? "addAddress" : "removeAddress", Address = args[1] });
                Console.WriteLine(args[0] == "add" ? $"{args[1]} aggiunto." : $"{args[1]} tolto.");
                return 0;
            }

            case "forget":
            {
                var s = await Status();
                var id = FindPc(s, Need(args, "forget <PC>"));
                if (s.Peers.Any(p => p.Id == id && p.State == "Connected"))
                    throw new CliException("Si possono rimuovere solo i PC spenti o scollegati.");
                await Send(new ControlRequest { Cmd = "forget", Id = id });
                Console.WriteLine("PC rimosso dal gruppo.");
                return 0;
            }

            case "pause":
            case "resume":
                await Send(new ControlRequest { Cmd = "setPaused", Enabled = cmd == "pause" });
                Console.WriteLine(cmd == "pause" ? "Connessione disattivata." : "Connessione riattivata.");
                return 0;

            case "audio":
            {
                if (args.Count == 1 && args[0] == "off")
                {
                    await Send(new ControlRequest { Cmd = "setAudio" });
                    Console.WriteLine("Audio fra i PC spento.");
                    return 0;
                }
                if (args.Count < 2) throw new CliException("Uso: varco audio <PC centrale> <PC che manda> ...  oppure  varco audio off");
                var s = await Status();
                var hub = FindPc(s, args[0]);
                var sources = args.Skip(1).Select(n => FindPc(s, n)).Where(id => id != hub).Distinct().ToList();
                await Send(new ControlRequest { Cmd = "setAudio", Id = hub, Sources = sources });
                Console.WriteLine($"L'audio di {string.Join(", ", args.Skip(1))} si sente da {args[0]}.");
                return 0;
            }

            case "update":
            {
                var all = args.Contains("--all");
                var s = (await Send(new ControlRequest { Cmd = all ? "installUpdateNow" : "installUpdateHere" })).Status!;
                var u = s.Update;
                Console.WriteLine(u?.Latest is { } v && u.State != "UpToDate"
                    ? $"Installo Varco {v}{(all ? " su tutti i PC collegati" : "")}: l'agent si riavvia da solo."
                    : "Controllo la nuova versione: se c'è la installo subito (varco status per vedere a che punto è).");
                return 0;
            }

            case "reconnect":
                await Send(new ControlRequest { Cmd = "reconnect" });
                Console.WriteLine("Riconnessione in corso.");
                return 0;

            default:
                throw new CliException($"Comando sconosciuto: {cmd}. Scrivi «varco help».");
        }
    }

    private static string Need(List<string> args, string usage) =>
        args.Count > 0 ? string.Join(' ', args) : throw new CliException($"Uso: varco {usage}");

    private static Guid FindPc(StatusDto s, string name)
    {
        if (name == ".") return s.MachineId;
        var all = s.Layout.Select(e => (e.Id, e.Name))
            .Concat(s.Peers.Where(p => p.Id is not null).Select(p => (p.Id!.Value, p.Name)))
            .Append((s.MachineId, s.MachineName))
            .DistinctBy(x => x.Item1).ToList();
        var match = all.Where(x => string.Equals(x.Item2, name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (match.Count == 1) return match[0].Item1;
        throw new CliException(match.Count == 0
            ? $"Nessun PC si chiama «{name}». PC del gruppo: {string.Join(", ", all.Select(x => x.Item2))}"
            : $"Più PC si chiamano «{name}».");
    }

    private async Task<int> Pair(string target)
    {
        var s = await Status();
        var found = s.Discovered.FirstOrDefault(d => string.Equals(d.Name, target, StringComparison.OrdinalIgnoreCase));
        await Send(found is not null ? new ControlRequest { Cmd = "pair", Id = found.Id } : new ControlRequest { Cmd = "pair", Address = target });
        Console.WriteLine($"Collegamento a {found?.Name ?? target}…");
        string? shownCode = null;
        var until = DateTime.UtcNow.AddMinutes(2);
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(300);
            var p = (await Status()).OutgoingPair;
            if (p is null) continue;
            if (p.Code is { } code && code != shownCode)
            {
                shownCode = code;
                Console.WriteLine($"Codice: {code}. Sull'altro PC deve comparire lo stesso codice: lì premi Accetta (o «varco accept»).");
            }
            switch (p.State)
            {
                case "Done":
                    Console.WriteLine($"Collegato a {p.PeerName}.");
                    return 0;
                case "Rejected":
                    throw new CliException($"{p.PeerName} ha rifiutato il collegamento.");
                case "Failed":
                    throw new CliException($"Collegamento non riuscito: {p.Message}");
            }
        }
        await Send(new ControlRequest { Cmd = "pairCancel" });
        throw new CliException("Nessuna risposta dall'altro PC entro 2 minuti.");
    }

    private static void PrintStatus(StatusDto s)
    {
        Console.WriteLine($"Varco {s.Version} su {s.MachineName}{(s.Paused ? " (connessione disattivata)" : "")}, porta {s.ListenPort}");
        Console.WriteLine(s.Mode switch
        {
            "Controlling" => $"Mouse e tastiera di questo PC comandano {s.ActivePeerName}. Ctrl+Alt+Esc per tornare qui.",
            "Controlled" => $"Questo PC è comandato da {s.ActivePeerName}.",
            _ => s.ControllerName is { } m ? $"Il PC usato per ultimo è {m}." : "Mouse e tastiera lavorano qui.",
        });
        var others = s.Peers.Where(p => p.Id != s.MachineId).ToList();
        Console.WriteLine();
        if (others.Count == 0) Console.WriteLine("Nessun PC collegato.");
        foreach (var p in others)
        {
            var state = p.State switch
            {
                "Connected" => p.Via is { } via ? $"collegato tramite {via}" : $"collegato{(p.Link is { } l ? $" ({l})" : "")}{(p.RttMs >= 0 ? $", {p.RttMs:0.#} ms" : "")}",
                "Connecting" => "in collegamento",
                "Paused" => "connessione disattivata",
                _ => "non raggiungibile" + (p.LastError is { } e ? $" ({e})" : ""),
            };
            Console.WriteLine($"  {p.Name,-20} {state}");
        }
        if (s.Layout.Count > 1)
            Console.WriteLine($"\nDisposizione: {string.Join("  |  ", s.Layout.OrderBy(e => e.Y).ThenBy(e => e.X).Select(e => e.Name))}");
        if (s.Discovered.Count > 0)
        {
            Console.WriteLine("\nPC trovati nella rete (collega con «varco pair <nome>»):");
            foreach (var d in s.Discovered) Console.WriteLine($"  {d.Name,-20} {d.Address}");
        }
        if (s.IncomingPair is { } req)
            Console.WriteLine($"\n{req.PeerName} vuole collegarsi, codice {req.Code}: «varco accept» se è uguale a quello sull'altro PC, «varco reject» se no.");
        if (s.OutgoingPair is { State: not ("Done" or "Failed" or "Rejected") } op)
            Console.WriteLine($"\nCollegamento a {op.PeerName} in corso{(op.Code is { } code ? $", codice {code}" : "")}.");
        if (s.AudioHub != Guid.Empty)
        {
            string Name(Guid id) => id == s.MachineId ? s.MachineName
                : s.Layout.FirstOrDefault(e => e.Id == id)?.Name ?? s.Peers.FirstOrDefault(p => p.Id == id)?.Name ?? id.ToString()[..8];
            Console.WriteLine($"\nAudio fra i PC: {string.Join(", ", s.AudioSources.Select(Name))} → {Name(s.AudioHub)}" +
                (s.AudioSending ? " (questo PC sta mandando il suo audio)" : "") +
                (s.AudioReceiving.Count > 0 ? $" (arriva da {string.Join(", ", s.AudioReceiving.Select(Name))})" : ""));
        }
        if (s.Update is { } up && up.State is not ("UpToDate" or null))
            Console.WriteLine($"\nAggiornamento: {up.State switch
            {
                "Checking" => "controllo in corso",
                "Downloading" => $"scarico la {up.Latest}",
                "Waiting" => $"{up.Latest} pronta. {up.Message}",
                "Installing" => $"installo la {up.Latest}",
                "Error" => $"non riuscito ({up.Message})",
                _ => up.State,
            }}");
        if (s.GroupSettingsBy is { } by && s.GroupSettingsUtc is { } when)
            Console.WriteLine($"\nOpzioni applicate a tutto il gruppo da {by}, {when.ToLocalTime():g}.");
    }
}
