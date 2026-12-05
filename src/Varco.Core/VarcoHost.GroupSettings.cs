using Varco.Core.Config;
using Varco.Core.Control;
using Varco.Core.Protocol;

namespace Varco.Core;

/// <summary>
/// «Applica a tutti i PC» (vedi <see cref="GroupSettings"/>): le opzioni di <i>Avanzate</i> di questo PC vanno su tutti
/// i PC del gruppo, anche quelli spenti, che le ricevono appena si collegano.
/// </summary>
public sealed partial class VarcoHost
{
    /// <summary>Per i test: scatta dopo aver applicato le opzioni arrivate da un altro PC.</summary>
    internal event Action<GroupSettings>? GroupSettingsApplied;

    /// <summary>L'utente ha premuto «Applica a tutti i PC» su questo PC.</summary>
    public GroupSettings ApplySettingsToGroup(DateTime nowUtc)
    {
        GroupSettings? snapshot = null;
        _store.Update(c => c.SharedSettings = snapshot = GroupSettings.Capture(c, c.SharedSettings, nowUtc), immediate: true);
        var peers = ConnectedPeers().Select(p => p.Item2).ToList();
        Log.Info($"Opzioni di questo PC applicate a tutto il gruppo ({snapshot!.Targets.Count} PC); " +
                 (peers.Count == 0 ? "nessun altro PC collegato adesso" : $"mando subito a {string.Join(", ", peers)}"));
        _net.Broadcast(snapshot.ToMessage());
        return snapshot;
    }

    /// <summary>Nuova connessione: se il gruppo ha opzioni applicate a tutti, le passo (l'altro PC poteva essere spento).</summary>
    private void SendGroupSettings(Guid peer)
    {
        if (_store.Current.SharedSettings is { } s) _net.Send(peer, s.ToMessage());
    }

    private void OnGroupSettings(Guid from, GroupSettingsMsg m)
    {
        var incoming = GroupSettings.FromMessage(m);
        var self = _store.Current.MachineId;
        List<(GroupSettings.Option Option, bool Value)>? changed = null;
        var newer = false;
        _store.Update(c =>
        {
            if (!incoming.IsNewerThan(c.SharedSettings)) return;
            newer = true;
            if (incoming.AppliesTo(self)) changed = incoming.ApplyTo(c);
            c.SharedSettings = incoming.Clone();
        }, immediate: true);
        if (!newer) return;

        var author = NameOf(incoming.Author);
        if (changed is null)
            Log.Info($"Opzioni applicate a tutto il gruppo da {author} (arrivate da {NameOf(from)}): " +
                     "questo PC non era ancora nel gruppo, tiene le sue");
        else if (changed.Count == 0)
            Log.Info($"Opzioni applicate a tutto il gruppo da {author}: qui erano già così");
        else
            Log.Info($"Opzioni applicate a tutto il gruppo da {author}: " +
                     string.Join(", ", changed.Select(x => $"{x.Option.Name} {(x.Value ? "attivato" : "disattivato")}")));

        if (changed is { Count: > 0 })
        {
            // Le stesse conseguenze dei comandi della finestra, per le opzioni che ne hanno.
            if (changed.Any(x => x.Option.Bit == GroupSettings.ShareClipboardBit)) Clipboard?.AnnounceCaps();
            if (changed.Any(x => x.Option.Bit == GroupSettings.AutoUpdateBit && x.Value)) Updater?.CheckSoon();
        }

        // Ai PC collegati qui ma non a chi l'ha mandata. Chi l'ha già ignora un doppione (non è più recente).
        var msg = incoming.ToMessage();
        foreach (var (id, _) in ConnectedPeers())
            if (id != from) _net.Send(id, msg);

        try { GroupSettingsApplied?.Invoke(incoming); } catch { }
    }

    private ControlResponse ApplyToGroupCommand()
    {
        ApplySettingsToGroup(DateTime.UtcNow);
        return new ControlResponse { Status = GetStatus() };
    }

    /// <summary>Per la finestra: chi ha applicato per ultimo le opzioni a tutto il gruppo, e quando.</summary>
    private (string? Author, DateTime? When) GroupSettingsInfo()
    {
        var s = _store.Current.SharedSettings;
        return s is null ? (null, null) : (NameOf(s.Author), s.ChangedUtc);
    }
}
