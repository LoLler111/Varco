using System.Text.Json.Serialization;
using Varco.Core.Protocol;

namespace Varco.Core.Input;

/// <summary>
/// Un PC nella disposizione: rettangolo nello spazio virtuale condiviso (X verso destra, Y verso il basso).
/// Width/Height sono le dimensioni del desktop del PC in pixel fisici (le comunica il PC stesso),
/// così i rettangoli sono proporzionali alla risoluzione come in Impostazioni → Schermo di Windows.
/// </summary>
public sealed class LayoutEntry
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>
    /// I monitor del PC come li dispone Windows, relativi all'angolo in alto a sinistra del rettangolo.
    /// Vuota (PC con una versione precedente): un unico monitor grande quanto il rettangolo.
    /// </summary>
    public List<LayoutMonitor> Monitors { get; set; } = [];

    [JsonIgnore] public int Right => X + Width;
    [JsonIgnore] public int Bottom => Y + Height;

    /// <summary>I monitor in coordinate virtuali (almeno uno).</summary>
    public List<Rect> Screens()
    {
        if (Monitors.Count == 0) return [new Rect(X, Y, Right, Bottom)];
        return Monitors.Select(m => new Rect(X + m.X, Y + m.Y, X + m.X + m.Width, Y + m.Y + m.Height)).ToList();
    }

    public LayoutEntry Clone() => new() { Id = Id, Name = Name, X = X, Y = Y, Width = Width, Height = Height, Monitors = Monitors.ToList() };
}

/// <summary>Un monitor di un PC, relativo all'angolo in alto a sinistra del suo desktop (pixel fisici).</summary>
public sealed record LayoutMonitor(int X, int Y, int Width, int Height)
{
    /// <summary>I monitor riportati all'angolo in alto a sinistra del desktop (il primario non è sempre lì).</summary>
    public static List<LayoutMonitor> From(IReadOnlyList<Rect> monitors)
    {
        var b = ScreenGeometry.Bounds(monitors);
        return monitors.Select(m => new LayoutMonitor(m.Left - b.Left, m.Top - b.Top, m.Width, m.Height)).ToList();
    }
}

/// <summary>Il PC raggiunto attraversando un bordo e la posizione (0..1) lungo il suo bordo d'ingresso.</summary>
public readonly record struct LayoutHop(Guid Id, float Ratio);

/// <summary>
/// Disposizione 2D dei PC, come i monitor in Impostazioni → Schermo.
/// È condivisa da tutto il gruppo: vince la versione più alta (a parità, l'autore con ID maggiore).
/// </summary>
public sealed class Layout
{
    /// <summary>Dimensione usata finché un PC non ha comunicato la sua.</summary>
    public const int DefaultWidth = 1920, DefaultHeight = 1080;
    /// <summary>Distanza massima (pixel virtuali) perché due rettangoli si considerino a contatto.</summary>
    public const int EdgeTolerance = 4;

    public long Version { get; set; }
    public Guid Author { get; set; }
    public List<LayoutEntry> Entries { get; set; } = [];

    public bool IsNewerThan(Layout other) =>
        Version > other.Version || (Version == other.Version && Author.CompareTo(other.Author) > 0);

    public LayoutEntry? Find(Guid id) => Entries.FirstOrDefault(e => e.Id == id);

    /// <summary>
    /// Il cursore esce da <paramref name="from"/> attraverso <paramref name="edge"/> alla posizione <paramref name="ratio"/> (0..1 lungo quel bordo):
    /// restituisce il PC il cui rettangolo tocca quel punto del bordo e la posizione corrispondente lungo il suo bordo d'ingresso.
    /// Null se in quel punto non c'è nessun PC accanto (il cursore resta dov'è, come fa Windows).
    /// </summary>
    public LayoutHop? Cross(Guid from, Edge edge, float ratio)
    {
        var f = Find(from);
        if (f is null) return null;
        ratio = Math.Clamp(ratio, 0f, 1f);
        var sideways = edge is Edge.Left or Edge.Right;
        double along = sideways ? f.Y + ratio * f.Height : f.X + ratio * f.Width;
        bool Spans(Rect r) => sideways ? along >= r.Top && along < r.Bottom : along >= r.Left && along < r.Right;

        // Il monitor da cui esce il cursore: il più esterno in quella direzione, a quell'altezza.
        var mine = f.Screens().Where(Spans).ToList();
        if (mine.Count == 0) mine = [new Rect(f.X, f.Y, f.Right, f.Bottom)];
        var src = edge switch
        {
            Edge.Right => mine.MaxBy(r => r.Right),
            Edge.Left => mine.MinBy(r => r.Left),
            Edge.Bottom => mine.MaxBy(r => r.Bottom),
            _ => mine.MinBy(r => r.Top),
        };

        // Il PC con un monitor che tocca quel tratto di bordo.
        LayoutEntry? best = null;
        int bestGap = int.MaxValue;
        foreach (var n in Entries)
        {
            if (n.Id == from || n.Width <= 0 || n.Height <= 0) continue;
            foreach (var m in n.Screens())
            {
                if (!Spans(m)) continue;
                // gap > 0: spazio vuoto fra i due; gap < 0: si sovrappongono (es. dopo un cambio di risoluzione).
                var (gap, beyond) = edge switch
                {
                    Edge.Right => (m.Left - src.Right, m.Right > src.Right),
                    Edge.Left => (src.Left - m.Right, m.Left < src.Left),
                    Edge.Bottom => (m.Top - src.Bottom, m.Bottom > src.Bottom),
                    _ => (src.Top - m.Bottom, m.Top < src.Top),
                };
                if (gap > EdgeTolerance || !beyond) continue;
                if (Math.Abs(gap) < bestGap) { bestGap = Math.Abs(gap); best = n; }
            }
        }
        if (best is null) return null;
        var r = sideways ? (along - best.Y) / best.Height : (along - best.X) / best.Width;
        return new LayoutHop(best.Id, Math.Clamp((float)r, 0f, 1f));
    }

    /// <summary>
    /// Porta il layout al formato attuale: le versioni precedenti salvavano una griglia (X,Y = colonna, riga) senza dimensioni.
    /// </summary>
    public void Normalize()
    {
        if (Entries.Count > 0 && Entries.All(e => e.Width <= 0 && e.Height <= 0))
        {
            foreach (var e in Entries)
            {
                e.X *= DefaultWidth;
                e.Y *= DefaultHeight;
            }
        }
        foreach (var e in Entries)
        {
            if (e.Width <= 0) e.Width = DefaultWidth;
            if (e.Height <= 0) e.Height = DefaultHeight;
        }
    }

    /// <summary>Cambia le dimensioni di un PC lasciando fermo l'angolo in alto a sinistra (vedi <see cref="Reframe"/>).</summary>
    public void Resize(LayoutEntry e, int width, int height) => Reframe(e, e.X, e.Y, width, height);

    /// <summary>
    /// Porta un PC al nuovo rettangolo mantenendo la disposizione: chi gli sta accanto (a destra, a sinistra, sopra o sotto,
    /// affiancato almeno in parte) si sposta quanto il bordo che toccava, così continua a toccarlo.
    /// Chi non gli è affiancato resta fermo: se si muovesse, rimpicciolire e poi ingrandire non lo riporterebbe dov'era.
    /// </summary>
    public void Reframe(LayoutEntry e, int x, int y, int width, int height)
    {
        int dl = x - e.X, dt = y - e.Y, dr = x + width - e.Right, db = y + height - e.Bottom;
        foreach (var n in Entries)
        {
            if (n == e) continue;
            bool sideBySide = n.Y < e.Bottom - EdgeTolerance && n.Bottom > e.Y + EdgeTolerance;
            bool stacked = n.X < e.Right - EdgeTolerance && n.Right > e.X + EdgeTolerance;
            if (sideBySide)
            {
                if (n.X >= e.Right - EdgeTolerance) n.X += dr;
                else if (n.Right <= e.X + EdgeTolerance) n.X += dl;
            }
            if (stacked)
            {
                if (n.Y >= e.Bottom - EdgeTolerance) n.Y += db;
                else if (n.Bottom <= e.Y + EdgeTolerance) n.Y += dt;
            }
        }
        e.X = x;
        e.Y = y;
        e.Width = width;
        e.Height = height;
    }

    /// <summary>
    /// True se almeno un monitor di <paramref name="a"/> tocca un monitor di <paramref name="b"/> lungo un bordo
    /// (entro <see cref="EdgeTolerance"/>), con un tratto in comune: il cursore può passare dall'uno all'altro.
    /// </summary>
    public static bool Touch(LayoutEntry a, LayoutEntry b)
    {
        foreach (var r in a.Screens())
        foreach (var o in b.Screens())
        {
            var side = Math.Min(r.Bottom, o.Bottom) - Math.Max(r.Top, o.Top) > EdgeTolerance
                       && (Math.Abs(r.Right - o.Left) <= EdgeTolerance || Math.Abs(o.Right - r.Left) <= EdgeTolerance);
            var stacked = Math.Min(r.Right, o.Right) - Math.Max(r.Left, o.Left) > EdgeTolerance
                          && (Math.Abs(r.Bottom - o.Top) <= EdgeTolerance || Math.Abs(o.Bottom - r.Top) <= EdgeTolerance);
            if (side || stacked) return true;
        }
        return false;
    }

    /// <summary>Sposta <paramref name="e"/> nel punto più vicino in cui tocca un altro PC senza sovrapporsi (vedi <see cref="LayoutSnap"/>).</summary>
    public void Reattach(LayoutEntry e)
    {
        var others = Entries.Where(o => o != e && o.Width > 0 && o.Height > 0).SelectMany(o => o.Screens()).ToList();
        var mine = e.Screens().Select(r => new Rect(r.Left - e.X, r.Top - e.Y, r.Right - e.X, r.Bottom - e.Y)).ToList();
        (e.X, e.Y) = LayoutSnap.Snap(others, mine, e.X, e.Y, 0);
    }

    /// <summary>Riassunto leggibile per il log: versione e rettangolo di ogni PC.</summary>
    public string Describe() =>
        $"v{Version}: " + string.Join("; ", Entries.Select(e =>
            $"{e.Name} {e.X},{e.Y} {e.Width}x{e.Height}" + (e.Monitors.Count > 1 ? $" ({e.Monitors.Count} monitor)" : "")));

    /// <summary>Sposta tutto perché l'angolo in alto a sinistra sia (0,0): non cambia chi tocca chi.</summary>
    public void ToOrigin()
    {
        if (Entries.Count == 0) return;
        int minX = Entries.Min(e => e.X), minY = Entries.Min(e => e.Y);
        foreach (var e in Entries) { e.X -= minX; e.Y -= minY; }
    }

    public Layout Clone() => new()
    {
        Version = Version,
        Author = Author,
        Entries = Entries.Select(e => e.Clone()).ToList(),
    };
}

/// <summary>Aggancio dei rettangoli mentre l'utente li trascina (come i monitor in Impostazioni → Schermo).</summary>
public static class LayoutSnap
{
    /// <summary>Lunghezza minima (pixel virtuali) del tratto di bordo in comune, perché il mouse possa passare.</summary>
    public const int MinShared = 120;

    /// <summary>Come l'altra, per un PC con un solo monitor <paramref name="w"/>×<paramref name="h"/>.</summary>
    public static (int X, int Y) Snap(IReadOnlyList<Rect> others, int w, int h, int x, int y, int align) =>
        Snap(others, [new Rect(0, 0, w, h)], x, y, align);

    /// <summary>
    /// La posizione più vicina a (<paramref name="x"/>,<paramref name="y"/>) in cui un PC con i monitor <paramref name="mine"/>
    /// (relativi al suo angolo in alto a sinistra) tocca con almeno un monitor uno dei monitor <paramref name="others"/>
    /// lungo un bordo, senza sovrapporsi a nessuno. I bordi vicini entro <paramref name="align"/> si allineano
    /// (stessa altezza in alto o in basso, stessa posizione a sinistra o a destra); 0 = nessun allineamento.
    /// </summary>
    public static (int X, int Y) Snap(IReadOnlyList<Rect> others, IReadOnlyList<Rect> mine, int x, int y, int align)
    {
        if (others.Count == 0 || mine.Count == 0) return (x, y);
        (int X, int Y)? best = null;
        long bestDist = long.MaxValue;

        foreach (var m in mine)
        foreach (var o in others)
        {
            // accanto (a sinistra o a destra)
            var mY = Math.Max(1, Math.Min(MinShared, Math.Min(m.Height, o.Height) / 2));
            var cy = Math.Clamp(y + m.Top, o.Top - m.Height + mY, o.Bottom - mY);
            cy = Align(cy, m.Height, o.Top, o.Bottom, align) - m.Top;
            Consider(o.Left - m.Right, cy);
            Consider(o.Right - m.Left, cy);

            // sopra o sotto
            var mX = Math.Max(1, Math.Min(MinShared, Math.Min(m.Width, o.Width) / 2));
            var cx = Math.Clamp(x + m.Left, o.Left - m.Width + mX, o.Right - mX);
            cx = Align(cx, m.Width, o.Left, o.Right, align) - m.Left;
            Consider(cx, o.Top - m.Bottom);
            Consider(cx, o.Bottom - m.Top);
        }
        return best ?? (x, y);

        void Consider(int cx, int cy)
        {
            foreach (var m in mine)
            {
                var r = new Rect(cx + m.Left, cy + m.Top, cx + m.Right, cy + m.Bottom);
                foreach (var o in others)
                    if (r.Left < o.Right && o.Left < r.Right && r.Top < o.Bottom && o.Top < r.Bottom) return;
            }
            long dx = cx - x, dy = cy - y;
            var d = dx * dx + dy * dy;
            if (d < bestDist) { bestDist = d; best = (cx, cy); }
        }
    }

    private static int Align(int pos, int size, int start, int end, int align)
    {
        if (align <= 0) return pos;
        if (Math.Abs(pos - start) <= align) return start;
        if (Math.Abs(pos + size - end) <= align) return end - size;
        return pos;
    }
}

/// <summary>Mantiene il layout coerente fra i PC: unione dei membri, dimensioni aggiornate, versioni crescenti.</summary>
public sealed class LayoutManager
{
    private readonly object _gate = new();
    private readonly Guid _self;
    private readonly string _selfName;
    private (int W, int H)? _selfSize;
    private List<LayoutMonitor>? _selfMonitors;
    // Monitor principale di Windows (quello in 0,0), relativo all'angolo in alto a sinistra del desktop.
    private LayoutMonitor? _selfPrimary;
    private Layout _current;
    // La disposizione com'era all'ultima scelta dell'utente o all'ultimo layout ricevuto, prima dei cambi di monitor
    // di questo PC venuti dopo. Ogni cambio di monitor riparte da qui: quando Windows riaccende i monitor dopo una
    // serie di configurazioni di passaggio (monitor in standby, driver video che riparte), la disposizione torna
    // com'era, invece di accumulare gli spostamenti di ogni passaggio fino a staccare i PC vicini.
    private Layout _anchor;

    /// <summary>Il layout è cambiato: va salvato e inviato agli altri.</summary>
    public event Action<Layout>? Changed;

    public LayoutManager(Guid self, string selfName, Layout initial)
    {
        _self = self;
        _selfName = selfName;
        _current = initial.Clone();
        _current.Normalize();
        _anchor = _current.Clone();
        EnsureMembers([]);
    }

    public Layout Current { get { lock (_gate) return _current.Clone(); } }

    /// <summary>Vedi <see cref="Layout.Cross"/>.</summary>
    public LayoutHop? Cross(Guid from, Edge edge, float ratio)
    {
        lock (_gate) return _current.Cross(from, edge, ratio);
    }

    /// <summary>Applica un layout ricevuto se più recente. Restituisce true se è stato adottato.</summary>
    public bool Merge(Layout incoming, IEnumerable<(Guid Id, string Name)> connected)
    {
        bool adopted;
        lock (_gate)
        {
            adopted = incoming.IsNewerThan(_current);
            if (adopted)
            {
                _current = incoming.Clone();
                _current.Normalize();
                _anchor = _current.Clone();
            }
        }
        // Se il layout adottato non contiene me o i PC connessi (o ha la mia dimensione sbagliata) lo correggo e riparte la propagazione.
        var bumped = EnsureMembers(connected);
        if (adopted && !bumped) Raise($"ricevuta da {AuthorName(incoming)}");
        return adopted;
    }

    /// <summary>
    /// Aggiunge a destra i PC mancanti e aggiorna la dimensione di questo PC. Restituisce true se ha modificato il layout.
    /// </summary>
    public bool EnsureMembers(IEnumerable<(Guid Id, string Name)> members)
    {
        var reasons = new List<string>();
        lock (_gate)
        {
            foreach (var (id, name) in members.Prepend((_self, _selfName)))
            {
                if (_current.Find(id) is not null) continue;
                var (w, h) = id == _self && _selfSize is { } s ? s : (Layout.DefaultWidth, Layout.DefaultHeight);
                AddAtRight(_current, id, name, w, h);
                if (_anchor.Find(id) is null) AddAtRight(_anchor, id, name, w, h);
                reasons.Add($"aggiunto {name}");
            }
            if (_selfSize is { } size && _selfMonitors is { } mons && _current.Find(_self) is { } cur
                && (cur.Width != size.W || cur.Height != size.H || !cur.Monitors.SequenceEqual(mons)))
            {
                var before = $"{cur.X},{cur.Y} {cur.Width}x{cur.Height}";
                // Si riparte dalla disposizione di riferimento (vedi _anchor), se ha gli stessi PC di quella attuale.
                var basis = _anchor.Find(_self) is not null && _anchor.Entries.Count == _current.Entries.Count
                            && _current.Entries.All(e => _anchor.Find(e.Id) is not null)
                    ? _anchor.Clone() : _current.Clone();
                var me = basis.Find(_self)!;
                var touching = basis.Entries.Where(n => n != me && Layout.Touch(n, me)).Select(n => n.Id).ToList();
                // Il monitor principale resta dov'era nella disposizione: collegando un monitor sopra o a sinistra
                // il rettangolo cresce da quella parte, invece di spingere in giù (o a destra) lo schermo del PC.
                var (dx, dy) = PrimaryShift(me, _selfPrimary);
                basis.Reframe(me, me.X + dx, me.Y + dy, size.W, size.H);
                me.Monitors = mons.ToList();
                // Un PC che toccava questo e ora non tocca più nessuno resterebbe irraggiungibile: lo si riattacca
                // nel punto più vicino. Se i monitor tornano come prima, si riparte comunque da _anchor.
                foreach (var id in touching)
                    if (basis.Find(id) is { } n && !basis.Entries.Any(o => o != n && Layout.Touch(n, o)))
                        basis.Reattach(n);
                basis.ToOrigin();
                basis.Version = _current.Version;
                basis.Author = _current.Author;
                _current = basis;
                reasons.Add($"monitor di questo PC cambiati ({before} → {me.Width}x{me.Height}, {Math.Max(1, mons.Count)} monitor)");
            }
            if (reasons.Count > 0) Bump();
        }
        if (reasons.Count > 0) Raise(string.Join(", ", reasons));
        return reasons.Count > 0;
    }

    private static void AddAtRight(Layout l, Guid id, string name, int w, int h)
    {
        var last = l.Entries.MaxBy(e => e.Right);
        l.Entries.Add(new LayoutEntry { Id = id, Name = name, X = last?.Right ?? 0, Y = last?.Y ?? 0, Width = w, Height = h });
    }

    /// <summary>
    /// Di quanto spostare il rettangolo di questo PC perché il monitor principale resti nello stesso punto: lo si cerca
    /// fra i monitor di prima (stessa dimensione; a parità, nella stessa posizione). Se non c'era (risoluzione cambiata)
    /// resta fermo l'angolo in alto a sinistra.
    /// </summary>
    private static (int Dx, int Dy) PrimaryShift(LayoutEntry me, LayoutMonitor? primary)
    {
        if (primary is null) return (0, 0);
        IReadOnlyList<LayoutMonitor> old = me.Monitors.Count > 0 ? me.Monitors : [new LayoutMonitor(0, 0, me.Width, me.Height)];
        var same = old.Where(m => m.Width == primary.Width && m.Height == primary.Height).ToList();
        var match = same.FirstOrDefault(m => m.X == primary.X && m.Y == primary.Y) ?? same.FirstOrDefault();
        return match is null ? (0, 0) : (match.X - primary.X, match.Y - primary.Y);
    }

    /// <summary>Dimensione attuale del desktop di questo PC, con un solo monitor.</summary>
    public void SetSelfSize(int width, int height) => SetSelfMonitors([new Rect(0, 0, width, height)]);

    /// <summary>
    /// Monitor attuali di questo PC (coordinate di Windows). Se sono cambiati (risoluzione, monitor collegato o spostato
    /// in Impostazioni → Schermo) il layout viene aggiornato e propagato.
    /// </summary>
    public void SetSelfMonitors(IReadOnlyList<Rect> monitors)
    {
        if (monitors.Count == 0) return;
        var b = ScreenGeometry.Bounds(monitors);
        if (b.Width <= 0 || b.Height <= 0) return;
        // Un solo monitor coincide con il rettangolo: lista vuota, come la scrivono le versioni precedenti (niente versioni in più).
        var rel = monitors.Count == 1 ? [] : LayoutMonitor.From(monitors);
        var p = monitors.FirstOrDefault(m => m.Left == 0 && m.Top == 0, monitors.FirstOrDefault(m => m.Contains(0, 0), monitors[0]));
        var primary = new LayoutMonitor(p.Left - b.Left, p.Top - b.Top, p.Width, p.Height);
        lock (_gate)
        {
            if (_selfSize == (b.Width, b.Height) && _selfMonitors is { } cur && cur.SequenceEqual(rel)) return;
            _selfSize = (b.Width, b.Height);
            _selfMonitors = rel;
            _selfPrimary = primary;
        }
        EnsureMembers([]);
    }

    /// <summary>Riparte da zero (es. ingresso in un altro gruppo): la versione 0 perde contro qualsiasi layout del gruppo.</summary>
    public void Reset()
    {
        lock (_gate) _current = _anchor = new Layout();
        EnsureMembers([]);
        lock (_gate) { _current.Version = 0; _current.Author = Guid.Empty; }
        Raise("azzerata");
    }

    /// <summary>Scelta dell'utente: nuove posizioni (pixel virtuali, angolo in alto a sinistra) dei PC indicati.</summary>
    public void SetPositions(IEnumerable<(Guid Id, int X, int Y)> positions)
    {
        lock (_gate)
        {
            foreach (var (id, x, y) in positions)
            {
                if (_current.Find(id) is not { } e) continue;
                e.X = x;
                e.Y = y;
            }
            _current.ToOrigin();
            Bump();
            _anchor = _current.Clone();
        }
        Raise("spostata dall'utente");
    }

    /// <summary>Toglie dalla disposizione i PC indicati (mai questo), lasciando gli altri dove sono.</summary>
    public void Remove(IReadOnlyCollection<Guid> ids)
    {
        lock (_gate)
        {
            if (_current.Entries.RemoveAll(e => e.Id != _self && ids.Contains(e.Id)) == 0) return;
            _current.ToOrigin();
            Bump();
            _anchor = _current.Clone();
        }
        Raise("rimossi dei PC");
    }

    /// <summary>PC in fila da sinistra a destra, allineati in alto.</summary>
    public void SetRow(IReadOnlyList<(Guid Id, string Name)> order)
    {
        lock (_gate)
        {
            var old = _current.Entries.ToDictionary(e => e.Id);
            var row = order.Append((_self, _selfName)).DistinctBy(p => p.Item1).ToList();
            var x = 0;
            _current.Entries = row.Select(p =>
            {
                var size = old.TryGetValue(p.Item1, out var prev) ? (prev.Width, prev.Height) : (Layout.DefaultWidth, Layout.DefaultHeight);
                var e = new LayoutEntry { Id = p.Item1, Name = p.Item2, X = x, Y = 0, Width = size.Item1, Height = size.Item2 };
                x += e.Width;
                return e;
            }).ToList();
            Bump();
            _anchor = _current.Clone();
        }
        Raise("PC messi in fila dall'utente");
    }

    private void Bump()
    {
        _current.Version++;
        _current.Author = _self;
    }

    private static string AuthorName(Layout l) =>
        l.Find(l.Author)?.Name ?? (l.Author == Guid.Empty ? "un PC" : l.Author.ToString()[..8]);

    private void Raise(string reason)
    {
        var snapshot = Current;
        Log.Info($"Disposizione {reason}: {snapshot.Describe()}");
        try { Changed?.Invoke(snapshot); }
        catch (Exception ex) { Log.Error("Layout.Changed", ex); }
    }
}
