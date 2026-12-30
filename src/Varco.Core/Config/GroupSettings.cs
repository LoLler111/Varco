using Varco.Core.Protocol;

namespace Varco.Core.Config;

/// <summary>
/// «Applica a tutti i PC»: una fotografia delle opzioni di <i>Avanzate</i> di un PC, mandata a tutto il gruppo con
/// <see cref="GroupSettingsMsg"/>. Ogni PC la applica una volta sola e poi resta libero di cambiare le proprie opzioni:
/// non è un'impostazione che si tiene allineata, è un'azione. I PC spenti in quel momento la ricevono appena si collegano,
/// da qualunque PC del gruppo che l'ha già applicata. Fra due fotografie vince la più recente (a parità, l'autore con ID
/// maggiore, come per la disposizione).
/// <para>
/// In rete le opzioni sono bit: <see cref="Mask"/> dice quali ci sono, <see cref="Values"/> se sono accese. Un PC applica
/// solo i bit che conosce, quindi le versioni future possono aggiungere opzioni senza rompere quelle di adesso.
/// </para>
/// </summary>
public sealed class GroupSettings
{
    /// <summary>Il PC dove l'utente ha premuto «Applica a tutti i PC».</summary>
    public Guid Author { get; set; }
    public DateTime ChangedUtc { get; set; }
    public uint Mask { get; set; }
    public uint Values { get; set; }
    /// <summary>
    /// I PC del gruppo quando è stata fatta la fotografia, anche quelli spenti: solo loro la applicano. Un PC abbinato dopo
    /// la riceve e la passa agli altri, ma tiene le sue opzioni (nessuno gliele ha chieste).
    /// </summary>
    public List<Guid> Targets { get; set; } = [];

    /// <summary>Bit delle opzioni che, cambiando, chiedono qualcosa in più (annunciare le funzioni, cercare aggiornamenti).</summary>
    public const int ShareClipboardBit = 0, AutoUpdateBit = 10;

    /// <summary>Un'opzione che si può applicare a tutto il gruppo: bit in rete, nome per il log, lettura e scrittura.</summary>
    public sealed record Option(int Bit, string Name, Func<VarcoConfig, bool> Get, Action<VarcoConfig, bool> Set);

    /// <summary>
    /// Le opzioni che passano. I bit non cambiano mai significato: un'opzione nuova prende il bit libero successivo.
    /// Restano fuori quelle che riguardano solo questo PC (connessione disattivata, indirizzi, audio fra i PC, che è già
    /// un'impostazione di gruppo per conto suo).
    /// </summary>
    public static readonly IReadOnlyList<Option> Options =
    [
        new(ShareClipboardBit, "appunti condivisi", c => c.ShareClipboard, (c, v) => c.ShareClipboard = v),
        new(1, "standby dei monitor", c => c.MonitorStandby, (c, v) => c.MonitorStandby = v),
        new(2, "schermo acceso con la musica", c => c.KeepScreenOnWithAudio, (c, v) => c.KeepScreenOnWithAudio = v),
        new(3, "angoli dei bordi", c => c.EdgeCorners, (c, v) => c.EdgeCorners = v),
        new(4, "sosta sul bordo", c => c.EdgeDelay, (c, v) => c.EdgeDelay = v),
        new(5, "bordo fermo a schermo intero", c => c.EdgeBlockFullscreen, (c, v) => c.EdgeBlockFullscreen = v),
        new(6, "Bloc Scorr ferma il cursore", c => c.EdgeScrollLock, (c, v) => c.EdgeScrollLock = v),
        new(7, "blocco di gruppo", c => c.GroupLock, (c, v) => c.GroupLock = v),
        new(8, "play/pausa e cambio brano al PC che suona", c => c.MediaKeysFollowAudio, (c, v) => c.MediaKeysFollowAudio = v),
        new(9, "scala dello schermo", c => c.PointerScaleCompensation, (c, v) => c.PointerScaleCompensation = v),
        new(AutoUpdateBit, "aggiornamenti automatici", c => c.AutoUpdate, (c, v) => c.AutoUpdate = v),
    ];

    /// <summary>Tutti i bit conosciuti da questa versione.</summary>
    public static uint KnownMask => Options.Aggregate(0u, (m, o) => m | 1u << o.Bit);

    /// <summary>
    /// Fotografia delle opzioni di questo PC. L'ora è sempre successiva a quella della fotografia precedente, anche con
    /// l'orologio di questo PC indietro: altrimenti gli altri PC la ignorerebbero.
    /// </summary>
    public static GroupSettings Capture(VarcoConfig cfg, GroupSettings? previous, DateTime nowUtc)
    {
        var targets = cfg.KnownPeers.Select(p => p.Id).Where(id => id != cfg.MachineId).Distinct().ToList();
        var values = 0u;
        foreach (var o in Options)
            if (o.Get(cfg)) values |= 1u << o.Bit;
        var after = previous?.ChangedUtc ?? DateTime.MinValue;
        return new GroupSettings
        {
            Author = cfg.MachineId,
            ChangedUtc = nowUtc > after ? nowUtc : after.AddTicks(1),
            Mask = KnownMask,
            Values = values,
            Targets = targets,
        };
    }

    /// <summary>La fotografia va applicata su <paramref name="pc"/>? Solo sui PC che erano nel gruppo (l'autore ce l'ha già).</summary>
    public bool AppliesTo(Guid pc) => pc != Author && Targets.Contains(pc);

    /// <summary>Questa fotografia sostituisce <paramref name="current"/>? Solo se è più recente.</summary>
    public bool IsNewerThan(GroupSettings? current) =>
        current is null
        || ChangedUtc > current.ChangedUtc
        || ChangedUtc == current.ChangedUtc && Author.CompareTo(current.Author) > 0;

    /// <summary>Scrive le opzioni nella configurazione. Restituisce quelle cambiate, con il valore nuovo.</summary>
    public List<(Option Option, bool Value)> ApplyTo(VarcoConfig cfg)
    {
        var changed = new List<(Option, bool)>();
        foreach (var o in Options)
        {
            var bit = 1u << o.Bit;
            if ((Mask & bit) == 0) continue;
            var value = (Values & bit) != 0;
            if (o.Get(cfg) == value) continue;
            o.Set(cfg, value);
            changed.Add((o, value));
        }
        return changed;
    }

    /// <summary>Il valore di un'opzione nella fotografia; null se non c'è.</summary>
    public bool? ValueOf(Option o) => (Mask & 1u << o.Bit) == 0 ? null : (Values & 1u << o.Bit) != 0;

    public GroupSettingsMsg ToMessage() => new(Author, ChangedUtc.Ticks, Mask, Values, Targets.ToArray());

    public static GroupSettings FromMessage(GroupSettingsMsg m) => new()
    {
        Author = m.Author,
        ChangedUtc = new DateTime(Math.Clamp(m.ChangedUtcTicks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks), DateTimeKind.Utc),
        Mask = m.Mask,
        Values = m.Values & m.Mask,
        Targets = m.Targets.Distinct().ToList(),
    };

    public GroupSettings Clone() => new() { Author = Author, ChangedUtc = ChangedUtc, Mask = Mask, Values = Values, Targets = Targets.ToList() };
}
