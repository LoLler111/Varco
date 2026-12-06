using System.Text;
using Varco.Core.Clipboard;
using Varco.Core.Input;
using Varco.Core.Protocol;

namespace Varco.Tests;

public class KeyMapTests
{
    [Fact]
    public void Every_key_survives_the_round_trip_through_linux()
    {
        foreach (var k in KeyMap.All)
        {
            var code = KeyMap.ToEvdev(k.Vk, k.Scan, k.Flags(up: false));
            Assert.NotNull(code);
            Assert.Equal(k, KeyMap.FromEvdev(code!.Value));
        }
    }

    [Fact]
    public void Keys_the_mac_has_survive_the_round_trip_on_ansi_and_iso_keyboards()
    {
        foreach (var iso in new[] { false, true })
            foreach (var k in KeyMap.All)
                if (KeyMap.ToMac(k.Vk, k.Scan, k.Flags(false), iso) is int mac)
                    Assert.Equal(k, KeyMap.FromMac(mac, iso));
    }

    [Fact]
    public void Linux_codes_match_the_kernel_for_well_known_keys()
    {
        // input-event-codes.h
        Assert.Equal(30, KeyMap.ToEvdev(0x41, 0x1E, KeyFlags.None)); // KEY_A
        Assert.Equal(97, KeyMap.ToEvdev(0xA3, 0x1D, KeyFlags.Extended)); // KEY_RIGHTCTRL
        Assert.Equal(100, KeyMap.ToEvdev(0xA5, 0x38, KeyFlags.Extended)); // KEY_RIGHTALT (AltGr)
        Assert.Equal(86, KeyMap.ToEvdev(0xE2, 0x56, KeyFlags.None)); // KEY_102ND, il tasto < > italiano
        Assert.Equal(111, KeyMap.ToEvdev(0x2E, 0x53, KeyFlags.Extended)); // KEY_DELETE
        Assert.Equal(83, KeyMap.ToEvdev(0x6E, 0x53, KeyFlags.None)); // KEY_KPDOT: stesso scancode, senza E0
        Assert.Equal(125, KeyMap.ToEvdev(0x5B, 0x5B, KeyFlags.Extended)); // KEY_LEFTMETA
    }

    [Fact]
    public void Num_lock_pause_and_media_keys_go_by_vk_like_windows_injects_them()
    {
        Assert.Equal(69, KeyMap.ToEvdev(KeyCodes.VK_NUMLOCK, 0x45, KeyFlags.Extended)); // KEY_NUMLOCK
        Assert.Equal(119, KeyMap.ToEvdev(KeyCodes.VK_PAUSE, 0x45, KeyFlags.None)); // KEY_PAUSE
        Assert.Equal(164, KeyMap.ToEvdev(0xB3, 0, KeyFlags.None)); // play/pausa senza scancode: KEY_PLAYPAUSE
        Assert.Equal(115, KeyMap.ToEvdev(0xAF, 0, KeyFlags.None)); // KEY_VOLUMEUP
        Assert.Null(KeyMap.ToEvdev(0xFF, 0, KeyFlags.None));
    }

    [Fact]
    public void Real_right_shift_flagged_extended_by_the_hook_is_still_right_shift()
    {
        // Vedi KeyCodes.ForInjection: l'hook segnala il Maiusc destro vero come esteso.
        Assert.Equal(54, KeyMap.ToEvdev(KeyCodes.VK_RSHIFT, 0x36, KeyFlags.Extended)); // KEY_RIGHTSHIFT
    }

    [Fact]
    public void Linux_keys_carry_the_vk_the_coordinator_looks_for()
    {
        Assert.Equal(new PcKey(0xA2, 0x1D, false), KeyMap.FromEvdev(29)); // Ctrl sinistro
        Assert.Equal(new PcKey(0xA4, 0x38, false), KeyMap.FromEvdev(56)); // Alt sinistro
        Assert.Equal(new PcKey(0x7B, 0x58, false), KeyMap.FromEvdev(88)); // F12 (via di fuga)
        Assert.Equal(new PcKey(0x23, 0x4F, true), KeyMap.FromEvdev(107)); // Fine (Ctrl+Alt+Fine)
        Assert.Equal(new PcKey(0x14, 0x3A, false), KeyMap.FromEvdev(58)); // Bloc Maiusc
    }

    [Fact]
    public void Mac_keys_are_positional_and_the_iso_quirk_is_swapped()
    {
        Assert.Equal(0x00, KeyMap.ToMac(0x41, 0x1E, KeyFlags.None)); // A
        Assert.Equal(0x37, KeyMap.ToMac(0x5B, 0x5B, KeyFlags.Extended)); // Windows → Command
        Assert.Equal(0x3A, KeyMap.ToMac(0xA4, 0x38, KeyFlags.None)); // Alt → Option
        Assert.Equal(0x0A, KeyMap.ToMac(0xE2, 0x56, KeyFlags.None)); // < > su ANSI
        Assert.Equal(0x32, KeyMap.ToMac(0xE2, 0x56, KeyFlags.None, iso: true)); // < > su ISO
        Assert.Equal(new PcKey(0xC0, 0x29, false), KeyMap.FromMac(0x0A, iso: true)); // § su ISO è il tasto a sinistra dell'1
        Assert.Null(KeyMap.ToMac(0xB3, 0x22, KeyFlags.Extended)); // play/pausa: sul Mac non è un tasto
    }

    [Fact]
    public void Scancodes_give_the_us_vk()
    {
        Assert.Equal(new PcKey(0x51, 0x10, false), KeyMap.FromScan(0x10, false)); // Q
        Assert.Equal(new PcKey(0x26, 0x48, true), KeyMap.FromScan(0x48, true)); // freccia su
        Assert.Equal(new PcKey(0x68, 0x48, false), KeyMap.FromScan(0x48, false)); // 8 del tastierino
        Assert.Null(KeyMap.FromScan(0x7F, true));
    }
}

public class PortableFormatsTests
{
    [Fact]
    public void Text_goes_to_windows_with_crlf_and_comes_back_with_lf()
    {
        var bytes = PortableFormats.ToUnicodeText("riga 1\nriga 2 è\r\nfine");
        Assert.Equal("riga 1\r\nriga 2 è\r\nfine\0", Encoding.Unicode.GetString(bytes));
        Assert.Equal("riga 1\nriga 2 è\nfine", PortableFormats.FromUnicodeText(bytes));
        // Dopo il terminatore Windows può lasciare spazzatura: si ignora.
        Assert.Equal("ok", PortableFormats.FromUnicodeText([.. Encoding.Unicode.GetBytes("ok\0xx"), 0]));
    }

    [Fact]
    public void Html_fragment_round_trips_through_cf_html()
    {
        var cf = PortableFormats.ToCfHtml("<b>ciao</b> è <i>così</i>");
        var text = Encoding.UTF8.GetString(cf);
        Assert.StartsWith("Version:0.9\r\nStartHTML:", text);
        Assert.Equal("<b>ciao</b> è <i>così</i>", PortableFormats.FromCfHtml(cf));

        // Le posizioni sono in byte (UTF-8), non in caratteri: controllo che puntino davvero ai marcatori.
        int Field(string name) => int.Parse(text.Split("\r\n").First(l => l.StartsWith(name + ":"))[(name.Length + 1)..]);
        Assert.Equal("<html>", Encoding.UTF8.GetString(cf, Field("StartHTML"), 6));
        Assert.Equal("<!--EndFragment-->", Encoding.UTF8.GetString(cf, Field("EndFragment"), 18));
        Assert.Equal(cf.Length, Field("EndHTML"));
    }

    [Fact]
    public void Html_page_keeps_its_head_and_the_fragment_is_the_body()
    {
        var page = "<html><head><meta charset=\"utf-8\"></head><body class=\"x\"><p>uno</p></body></html>";
        var cf = PortableFormats.ToCfHtml(page);
        Assert.Contains("<meta charset", Encoding.UTF8.GetString(cf));
        Assert.Equal("<p>uno</p>", PortableFormats.FromCfHtml(cf));
    }

    [Fact]
    public void Cf_html_written_by_windows_is_read()
    {
        const string body = "<html><body>\r\n<!--StartFragment--><span>Testo</span><!--EndFragment-->\r\n</body></html>";
        const string header = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        var h = string.Format(header, 0, 0, 0, 0).Length;
        var start = h + body.IndexOf("<span>");
        var end = h + body.IndexOf("<!--EndFragment");
        var cf = Encoding.UTF8.GetBytes(string.Format(header, h, h + body.Length, start, end) + body);
        Assert.Equal("<span>Testo</span>", PortableFormats.FromCfHtml(cf));
        Assert.Null(PortableFormats.FromCfHtml(Encoding.UTF8.GetBytes("<b>non è CF_HTML</b>")));
    }

    private static byte[] Dib(int w, int h, int bits, bool topDown = false, bool zeroAlpha = true)
    {
        var stride = (w * bits + 31) / 32 * 4;
        var dib = new byte[40 + stride * h];
        BitConverter.GetBytes(40).CopyTo(dib, 0);
        BitConverter.GetBytes(w).CopyTo(dib, 4);
        BitConverter.GetBytes(topDown ? -h : h).CopyTo(dib, 8);
        BitConverter.GetBytes((ushort)1).CopyTo(dib, 12);
        BitConverter.GetBytes((ushort)bits).CopyTo(dib, 14);
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                // Riga dall'alto: y. In memoria dal basso se non è topDown.
                var row = topDown ? y : h - 1 - y;
                var p = 40 + row * stride + x * bits / 8;
                dib[p] = (byte)(x * 10);      // B
                dib[p + 1] = (byte)(y * 20);  // G
                dib[p + 2] = 200;             // R
                if (bits == 32) dib[p + 3] = zeroAlpha ? (byte)0 : (byte)128;
            }
        return dib;
    }

    [Theory]
    [InlineData(24, false)]
    [InlineData(32, false)]
    [InlineData(32, true)]
    public void Screenshot_dib_becomes_a_png_with_the_same_pixels(int bits, bool topDown)
    {
        const int w = 5, h = 3; // larghezza dispari: a 24 bit le righe hanno il riempimento
        var png = PortableFormats.DibToPng(Dib(w, h, bits, topDown))!;
        var (pw, ph, rgba) = PortableFormats.DecodePng(png)!.Value;
        Assert.Equal((w, h), (pw, ph));
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                Assert.Equal([200, (byte)(y * 20), (byte)(x * 10), 255], rgba[i..(i + 4)]);
            }
    }

    [Fact]
    public void Alpha_is_kept_when_the_dib_uses_it()
    {
        var png = PortableFormats.DibToPng(Dib(2, 2, 32, zeroAlpha: false))!;
        Assert.Equal(128, PortableFormats.DecodePng(png)!.Value.Rgba[3]);
    }

    [Fact]
    public void Png_becomes_a_bottom_up_dib_and_back()
    {
        var dib = Dib(4, 3, 32, zeroAlpha: false);
        var png = PortableFormats.DibToPng(dib)!;
        var back = PortableFormats.PngToDib(png)!;
        Assert.Equal(3, BitConverter.ToInt32(back, 8)); // altezza positiva: dal basso in alto
        Assert.Equal(dib[40..], back[40..]);
    }

    [Fact]
    public void Filtered_png_rows_are_decoded()
    {
        // Righe con i filtri Sub, Up, Average e Paeth, come le scrivono libpng e macOS.
        const int w = 3, h = 4, ch = 3;
        var rows = new byte[h][];
        var pixels = new byte[h, w * ch];
        var rnd = new Random(5);
        for (var y = 0; y < h; y++) for (var i = 0; i < w * ch; i++) pixels[y, i] = (byte)rnd.Next(256);
        using var raw = new MemoryStream();
        for (var y = 0; y < h; y++)
        {
            var filter = (byte)(y + 1);
            raw.WriteByte(filter);
            for (var i = 0; i < w * ch; i++)
            {
                int a = i >= ch ? pixels[y, i - ch] : 0, b = y > 0 ? pixels[y - 1, i] : 0, c = i >= ch && y > 0 ? pixels[y - 1, i - ch] : 0;
                int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                var pred = filter switch { 1 => a, 2 => b, 3 => (a + b) / 2, _ => pa <= pb && pa <= pc ? a : pb <= pc ? b : c };
                raw.WriteByte((byte)(pixels[y, i] - pred));
            }
        }
        var png = BuildPng(w, h, colorType: 2, raw.ToArray());
        var (_, _, rgba) = PortableFormats.DecodePng(png)!.Value;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                for (var k = 0; k < 3; k++)
                    Assert.Equal(pixels[y, x * ch + k], rgba[(y * w + x) * 4 + k]);
    }

    [Fact]
    public void Unsupported_images_are_left_alone()
    {
        Assert.Null(PortableFormats.DibToPng(Dib(2, 2, 8)));
        Assert.Null(PortableFormats.DibToPng([1, 2, 3]));
        Assert.Null(PortableFormats.PngToDib(Encoding.ASCII.GetBytes("non è un png, proprio no, per niente")));
        var interlaced = BuildPng(1, 1, colorType: 6, [0, 1, 2, 3, 4], interlace: 1);
        Assert.Null(PortableFormats.PngToDib(interlaced));
    }

    private static byte[] BuildPng(int w, int h, byte colorType, byte[] raw, byte interlace = 0)
    {
        // Usa l'encoder per firma e CRC, poi sostituisce IHDR e IDAT: basta che il decoder li legga.
        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr, w);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), h);
        ihdr[8] = 8; ihdr[9] = colorType; ihdr[12] = interlace;
        Chunk(ms, "IHDR", ihdr);
        using var z = new MemoryStream();
        using (var zs = new System.IO.Compression.ZLibStream(z, System.IO.Compression.CompressionLevel.Fastest, true)) zs.Write(raw);
        Chunk(ms, "IDAT", z.ToArray());
        Chunk(ms, "IEND", []);
        return ms.ToArray();

        static void Chunk(Stream s, string type, byte[] data)
        {
            var len = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
            s.Write(len);
            s.Write(Encoding.ASCII.GetBytes(type));
            s.Write(data);
            s.Write(new byte[4]); // CRC non controllato dal decoder
        }
    }
}
