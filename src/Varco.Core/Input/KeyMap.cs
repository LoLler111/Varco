using Varco.Core.Protocol;

namespace Varco.Core.Input;

/// <summary>Un tasto come lo vede Windows: virtual key, scancode (set 1) e prefisso E0.</summary>
public readonly record struct PcKey(ushort Vk, ushort Scan, bool Extended)
{
    public KeyFlags Flags(bool up) => (Extended ? KeyFlags.Extended : KeyFlags.None) | (up ? KeyFlags.Up : KeyFlags.None);
}

/// <summary>
/// In rete i tasti viaggiano come li vede Windows (VK, scancode set 1, prefisso E0): lo scancode dice quale tasto fisico è,
/// il VK serve al coordinatore per riconoscere Ctrl, Alt, F12, i tasti di blocco e quelli multimediali.
/// Qui la traduzione verso i codici di Linux (evdev, quelli di /usr/include/linux/input-event-codes.h; in X11 il keycode è
/// evdev + 8) e di macOS (kVK_* di HIToolbox). Si traduce per posizione, non per carattere: è il layout del PC che riceve
/// a decidere cosa scrive il tasto, come quando si collega una tastiera USB.
/// <para>
/// I VK sono quelli del layout USA: bastano, perché il PC Windows che riceve inietta per scancode (vedi
/// <see cref="KeyCodes.InjectByVk"/>) e usa il VK solo per i tasti che non dipendono dal layout.
/// </para>
/// </summary>
public static class KeyMap
{
    private const int None = -1;

    /// <summary>Un tasto: scancode, E0, VK, codice evdev, keycode macOS (<see cref="None"/> = non esiste lì).</summary>
    private readonly record struct Entry(ushort Scan, bool Ext, ushort Vk, int Evdev, int Mac);

    private static readonly Entry[] Table =
    [
        // riga dei numeri
        new(0x01, false, 0x1B, 1, 0x35),   // Esc
        new(0x02, false, 0x31, 2, 0x12),   // 1
        new(0x03, false, 0x32, 3, 0x13),   // 2
        new(0x04, false, 0x33, 4, 0x14),   // 3
        new(0x05, false, 0x34, 5, 0x15),   // 4
        new(0x06, false, 0x35, 6, 0x17),   // 5
        new(0x07, false, 0x36, 7, 0x16),   // 6
        new(0x08, false, 0x37, 8, 0x1A),   // 7
        new(0x09, false, 0x38, 9, 0x1C),   // 8
        new(0x0A, false, 0x39, 10, 0x19),  // 9
        new(0x0B, false, 0x30, 11, 0x1D),  // 0
        new(0x0C, false, 0xBD, 12, 0x1B),  // -
        new(0x0D, false, 0xBB, 13, 0x18),  // =
        new(0x0E, false, 0x08, 14, 0x33),  // Backspace
        // prima riga di lettere
        new(0x0F, false, 0x09, 15, 0x30),  // Tab
        new(0x10, false, 0x51, 16, 0x0C),  // Q
        new(0x11, false, 0x57, 17, 0x0D),  // W
        new(0x12, false, 0x45, 18, 0x0E),  // E
        new(0x13, false, 0x52, 19, 0x0F),  // R
        new(0x14, false, 0x54, 20, 0x11),  // T
        new(0x15, false, 0x59, 21, 0x10),  // Y
        new(0x16, false, 0x55, 22, 0x20),  // U
        new(0x17, false, 0x49, 23, 0x22),  // I
        new(0x18, false, 0x4F, 24, 0x1F),  // O
        new(0x19, false, 0x50, 25, 0x23),  // P
        new(0x1A, false, 0xDB, 26, 0x21),  // [
        new(0x1B, false, 0xDD, 27, 0x1E),  // ]
        new(0x1C, false, 0x0D, 28, 0x24),  // Invio
        new(0x1D, false, 0xA2, 29, 0x3B),  // Ctrl sinistro
        // seconda riga
        new(0x1E, false, 0x41, 30, 0x00),  // A
        new(0x1F, false, 0x53, 31, 0x01),  // S
        new(0x20, false, 0x44, 32, 0x02),  // D
        new(0x21, false, 0x46, 33, 0x03),  // F
        new(0x22, false, 0x47, 34, 0x05),  // G
        new(0x23, false, 0x48, 35, 0x04),  // H
        new(0x24, false, 0x4A, 36, 0x26),  // J
        new(0x25, false, 0x4B, 37, 0x28),  // K
        new(0x26, false, 0x4C, 38, 0x25),  // L
        new(0x27, false, 0xBA, 39, 0x29),  // ;
        new(0x28, false, 0xDE, 40, 0x27),  // '
        new(0x29, false, 0xC0, 41, 0x32),  // ` (a sinistra di 1; \ nella tastiera italiana)
        new(0x2A, false, 0xA0, 42, 0x38),  // Maiusc sinistro
        new(0x2B, false, 0xDC, 43, 0x2A),  // \
        // terza riga
        new(0x2C, false, 0x5A, 44, 0x06),  // Z
        new(0x2D, false, 0x58, 45, 0x07),  // X
        new(0x2E, false, 0x43, 46, 0x08),  // C
        new(0x2F, false, 0x56, 47, 0x09),  // V
        new(0x30, false, 0x42, 48, 0x0B),  // B
        new(0x31, false, 0x4E, 49, 0x2D),  // N
        new(0x32, false, 0x4D, 50, 0x2E),  // M
        new(0x33, false, 0xBC, 51, 0x2B),  // ,
        new(0x34, false, 0xBE, 52, 0x2F),  // .
        new(0x35, false, 0xBF, 53, 0x2C),  // /
        new(0x36, false, 0xA1, 54, 0x3C),  // Maiusc destro
        new(0x37, false, 0x6A, 55, 0x43),  // * del tastierino
        new(0x38, false, 0xA4, 56, 0x3A),  // Alt sinistro (Option)
        new(0x39, false, 0x20, 57, 0x31),  // Spazio
        new(0x3A, false, 0x14, 58, 0x39),  // Bloc Maiusc
        // F1–F10
        new(0x3B, false, 0x70, 59, 0x7A),
        new(0x3C, false, 0x71, 60, 0x78),
        new(0x3D, false, 0x72, 61, 0x63),
        new(0x3E, false, 0x73, 62, 0x76),
        new(0x3F, false, 0x74, 63, 0x60),
        new(0x40, false, 0x75, 64, 0x61),
        new(0x41, false, 0x76, 65, 0x62),
        new(0x42, false, 0x77, 66, 0x64),
        new(0x43, false, 0x78, 67, 0x65),
        new(0x44, false, 0x79, 68, 0x6D),
        // Bloc Num e Pausa hanno tutti e due lo scancode 45: l'hook di Windows segnala Bloc Num come esteso.
        new(0x45, true, 0x90, 69, 0x47),   // Bloc Num (Clear sul Mac)
        new(0x45, false, 0x13, 119, None), // Pausa
        new(0x46, false, 0x91, 70, None),  // Bloc Scorr
        // tastierino numerico
        new(0x47, false, 0x67, 71, 0x59),  // 7
        new(0x48, false, 0x68, 72, 0x5B),  // 8
        new(0x49, false, 0x69, 73, 0x5C),  // 9
        new(0x4A, false, 0x6D, 74, 0x4E),  // -
        new(0x4B, false, 0x64, 75, 0x56),  // 4
        new(0x4C, false, 0x65, 76, 0x57),  // 5
        new(0x4D, false, 0x66, 77, 0x58),  // 6
        new(0x4E, false, 0x6B, 78, 0x45),  // +
        new(0x4F, false, 0x61, 79, 0x53),  // 1
        new(0x50, false, 0x62, 80, 0x54),  // 2
        new(0x51, false, 0x63, 81, 0x55),  // 3
        new(0x52, false, 0x60, 82, 0x52),  // 0
        new(0x53, false, 0x6E, 83, 0x41),  // ,
        new(0x56, false, 0xE2, 86, 0x0A),  // < > (tasto in più delle tastiere europee)
        new(0x57, false, 0x7A, 87, 0x67),  // F11
        new(0x58, false, 0x7B, 88, 0x6F),  // F12
        // F13–F24
        new(0x64, false, 0x7C, 183, 0x69),
        new(0x65, false, 0x7D, 184, 0x6B),
        new(0x66, false, 0x7E, 185, 0x71),
        new(0x67, false, 0x7F, 186, 0x6A),
        new(0x68, false, 0x80, 187, 0x40),
        new(0x69, false, 0x81, 188, 0x4F),
        new(0x6A, false, 0x82, 189, 0x50),
        new(0x6B, false, 0x83, 190, 0x5A),
        new(0x6C, false, 0x84, 191, None),
        new(0x6D, false, 0x85, 192, None),
        new(0x6E, false, 0x86, 193, None),
        new(0x76, false, 0x87, 194, None),
        // tasti con il prefisso E0
        new(0x1C, true, 0x0D, 96, 0x4C),   // Invio del tastierino
        new(0x1D, true, 0xA3, 97, 0x3E),   // Ctrl destro
        new(0x35, true, 0x6F, 98, 0x4B),   // / del tastierino
        new(0x37, true, 0x2C, 99, None),   // Stamp
        new(0x38, true, 0xA5, 100, 0x3D),  // Alt destro, AltGr (Option destro)
        new(0x47, true, 0x24, 102, 0x73),  // Home
        new(0x48, true, 0x26, 103, 0x7E),  // Su
        new(0x49, true, 0x21, 104, 0x74),  // Pag su
        new(0x4B, true, 0x25, 105, 0x7B),  // Sinistra
        new(0x4D, true, 0x27, 106, 0x7C),  // Destra
        new(0x4F, true, 0x23, 107, 0x77),  // Fine
        new(0x50, true, 0x28, 108, 0x7D),  // Giù
        new(0x51, true, 0x22, 109, 0x79),  // Pag giù
        new(0x52, true, 0x2D, 110, 0x72),  // Ins (Help sul Mac)
        new(0x53, true, 0x2E, 111, 0x75),  // Canc
        new(0x5B, true, 0x5B, 125, 0x37),  // Windows sinistro (Command)
        new(0x5C, true, 0x5C, 126, 0x36),  // Windows destro (Command destro)
        new(0x5D, true, 0x5D, 127, None),  // Menu
        // multimediali (sul Mac play e brani non sono tasti ma eventi di sistema)
        new(0x20, true, 0xAD, 113, 0x4A),  // Muto
        new(0x2E, true, 0xAE, 114, 0x49),  // Volume giù
        new(0x30, true, 0xAF, 115, 0x48),  // Volume su
        new(0x19, true, 0xB0, 163, None),  // Brano successivo
        new(0x10, true, 0xB1, 165, None),  // Brano precedente
        new(0x24, true, 0xB2, 166, None),  // Stop
        new(0x22, true, 0xB3, 164, None),  // Play/pausa
    ];

    private static readonly Dictionary<(ushort, bool), Entry> ByScan = Table.ToDictionary(e => (e.Scan, e.Ext));
    private static readonly Dictionary<int, Entry> ByEvdev = Table.Where(e => e.Evdev != None).ToDictionary(e => e.Evdev);
    private static readonly Dictionary<int, Entry> ByMac = Table.Where(e => e.Mac != None).ToDictionary(e => e.Mac);
    /// <summary>
    /// Per VK, solo i tasti che Windows può mandare senza scancode (multimediali) o che riconosce per VK (Bloc Num, Pausa).
    /// </summary>
    private static readonly Dictionary<ushort, Entry> ByVk = Table
        .Where(e => KeyCodes.IsMediaKey(e.Vk) || e.Vk is KeyCodes.VK_NUMLOCK or KeyCodes.VK_PAUSE)
        .ToDictionary(e => e.Vk);

    /// <summary>Il tasto mandato da un PC Windows: per VK quando conta il VK (vedi <see cref="KeyCodes.InjectByVk"/>), se no per scancode.</summary>
    private static Entry? Find(ushort vk, ushort scan, KeyFlags flags)
    {
        if (ByVk.TryGetValue(vk, out var byVk)) return byVk;
        if (scan == 0) return null;
        var ext = KeyCodes.ForInjection(vk, scan, flags).HasFlag(KeyFlags.Extended);
        if (ByScan.TryGetValue((scan, ext), out var e)) return e;
        // Un tasto esteso che qui non c'è (es. il Maiusc "finto" E0 2A): meglio il tasto base che niente.
        return ext && ByScan.TryGetValue((scan, false), out var plain) ? plain : null;
    }

    /// <summary>Il tasto Windows corrispondente a uno scancode (con il VK del layout USA); null se sconosciuto.</summary>
    public static PcKey? FromScan(ushort scan, bool extended) =>
        ByScan.TryGetValue((scan, extended), out var e) ? new PcKey(e.Vk, e.Scan, e.Ext) : null;

    /// <summary>Codice evdev di Linux per un tasto mandato da un altro PC; null se Linux non ce l'ha.</summary>
    public static int? ToEvdev(ushort vk, ushort scan, KeyFlags flags) => Find(vk, scan, flags) is { Evdev: not None } e ? e.Evdev : null;

    /// <summary>Il tasto Windows corrispondente a un codice evdev; null se sconosciuto.</summary>
    public static PcKey? FromEvdev(int code) => ByEvdev.TryGetValue(code, out var e) ? new PcKey(e.Vk, e.Scan, e.Ext) : null;

    /// <summary>
    /// Keycode macOS (kVK_*) per un tasto mandato da un altro PC; null se il Mac non ce l'ha.
    /// <paramref name="iso"/>: tastiera Apple ISO, dove il Mac scambia i codici dei due tasti `/§ e &lt;/&gt;.
    /// </summary>
    public static int? ToMac(ushort vk, ushort scan, KeyFlags flags, bool iso = false)
    {
        if (Find(vk, scan, flags) is not { Mac: not None } e) return null;
        return iso ? SwapIso(e.Mac) : e.Mac;
    }

    /// <summary>Il tasto Windows corrispondente a un keycode macOS; null se sconosciuto.</summary>
    public static PcKey? FromMac(int keyCode, bool iso = false) =>
        ByMac.TryGetValue(iso ? SwapIso(keyCode) : keyCode, out var e) ? new PcKey(e.Vk, e.Scan, e.Ext) : null;

    /// <summary>
    /// Sulle tastiere Apple ISO il tasto a sinistra dell'1 (§) manda kVK_ISO_Section (0x0A) e quello accanto al Maiusc
    /// sinistro (&lt;) manda kVK_ANSI_Grave (0x32): il contrario delle posizioni ANSI della tabella.
    /// </summary>
    private static int SwapIso(int mac) => mac switch { 0x0A => 0x32, 0x32 => 0x0A, _ => mac };

    /// <summary>Tutti i tasti conosciuti (per i test).</summary>
    internal static IEnumerable<PcKey> All => Table.Select(e => new PcKey(e.Vk, e.Scan, e.Ext));
}
