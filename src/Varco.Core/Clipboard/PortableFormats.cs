using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Varco.Core.Clipboard;

/// <summary>
/// In rete gli appunti viaggiano nei formati di Windows (vedi <see cref="ClipFormat"/>). Linux e macOS usano tipi MIME e
/// UTI: qui le conversioni, senza dipendenze esterne.
///  • "CF_UNICODETEXT": UTF-16LE terminato da due zeri, a capo \r\n.
///  • "HTML Format": il CF_HTML di Windows, HTML in UTF-8 preceduto da un'intestazione con le posizioni in byte.
///  • "PNG": il file PNG così com'è.
///  • "CF_DIB": BITMAPINFOHEADER seguito dai pixel (è il formato delle schermate fatte con Stamp).
/// </summary>
public static class PortableFormats
{
    public const string Text = "CF_UNICODETEXT", Html = "HTML Format", Png = "PNG", Dib = "CF_DIB";

    // ───────────────────────────── testo ─────────────────────────────

    /// <summary>Testo per un PC Windows: a capo \r\n e due zeri in fondo.</summary>
    public static byte[] ToUnicodeText(string text)
    {
        var crlf = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
        var bytes = Encoding.Unicode.GetBytes(crlf);
        return [.. bytes, 0, 0];
    }

    /// <summary>Testo arrivato da un PC Windows, con gli a capo di Linux e macOS (\n). Si ferma al primo carattere nullo.</summary>
    public static string FromUnicodeText(byte[] data)
    {
        var s = Encoding.Unicode.GetString(data, 0, data.Length & ~1);
        var nul = s.IndexOf('\0');
        if (nul >= 0) s = s[..nul];
        return s.Replace("\r\n", "\n");
    }

    // ───────────────────────────── HTML ─────────────────────────────

    private const string HtmlHeader =
        "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
    private const string StartMarker = "<!--StartFragment-->", EndMarker = "<!--EndFragment-->";

    /// <summary>
    /// HTML (come lo danno i browser su Linux e macOS: di solito un frammento, a volte una pagina intera) nel CF_HTML di
    /// Windows. Il frammento è tutto il contenuto del body, o tutto l'HTML se non c'è un body.
    /// </summary>
    public static byte[] ToCfHtml(string html)
    {
        string doc;
        var body = html.IndexOf("<body", StringComparison.OrdinalIgnoreCase);
        var bodyOpenEnd = body >= 0 ? html.IndexOf('>', body) : -1;
        var bodyClose = html.LastIndexOf("</body", StringComparison.OrdinalIgnoreCase);
        if (bodyOpenEnd >= 0 && bodyClose > bodyOpenEnd)
            doc = html[..(bodyOpenEnd + 1)] + StartMarker + html[(bodyOpenEnd + 1)..bodyClose] + EndMarker + html[bodyClose..];
        else
            doc = "<html><body>" + StartMarker + html + EndMarker + "</body></html>";

        var headerLength = Encoding.ASCII.GetByteCount(string.Format(CultureInfo.InvariantCulture, HtmlHeader, 0, 0, 0, 0));
        var startFragment = headerLength + Encoding.UTF8.GetByteCount(doc[..(doc.IndexOf(StartMarker, StringComparison.Ordinal) + StartMarker.Length)]);
        var endFragment = headerLength + Encoding.UTF8.GetByteCount(doc[..doc.IndexOf(EndMarker, StringComparison.Ordinal)]);
        var endHtml = headerLength + Encoding.UTF8.GetByteCount(doc);
        var header = string.Format(CultureInfo.InvariantCulture, HtmlHeader, headerLength, endHtml, startFragment, endFragment);
        return [.. Encoding.ASCII.GetBytes(header), .. Encoding.UTF8.GetBytes(doc)];
    }

    /// <summary>L'HTML contenuto in un CF_HTML (null se non lo è): il frammento, se le posizioni tornano, o tutto il documento.</summary>
    public static string? FromCfHtml(byte[] data)
    {
        int? Offset(string key)
        {
            // L'intestazione è ASCII e corta: la cerco nei primi byte.
            var head = Encoding.ASCII.GetString(data, 0, Math.Min(data.Length, 512));
            var i = head.IndexOf(key + ":", StringComparison.Ordinal);
            if (i < 0) return null;
            var j = i + key.Length + 1;
            var k = j;
            while (k < head.Length && char.IsAsciiDigit(head[k])) k++;
            return int.TryParse(head.AsSpan(j, k - j), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;
        }

        var startHtml = Offset("StartHTML");
        var endHtml = Offset("EndHTML");
        if (startHtml is not int sh || sh < 0 || sh > data.Length) return null;
        var eh = endHtml is int e && e >= sh && e <= data.Length ? e : data.Length;
        if (Offset("StartFragment") is int sf && Offset("EndFragment") is int ef && sf >= sh && ef >= sf && ef <= eh)
            return Encoding.UTF8.GetString(data, sf, ef - sf);
        return Encoding.UTF8.GetString(data, sh, eh - sh).TrimEnd('\0');
    }

    // ───────────────────────────── immagini ─────────────────────────────

    /// <summary>Oltre questa dimensione (pixel) le immagini non si convertono: restano nel formato in cui sono arrivate.</summary>
    public const long MaxPixels = 64L * 1024 * 1024;

    /// <summary>
    /// CF_DIB a 24 o 32 bit (BI_RGB o BI_BITFIELDS con i canali standard) in PNG; null per gli altri formati.
    /// A 32 bit con il canale alfa tutto a zero (il caso comune: alfa non usato) l'immagine è opaca.
    /// </summary>
    public static byte[]? DibToPng(byte[] dib)
    {
        if (dib.Length < 40) return null;
        var span = dib.AsSpan();
        var headerSize = BinaryPrimitives.ReadInt32LittleEndian(span);
        var width = BinaryPrimitives.ReadInt32LittleEndian(span[4..]);
        var rawHeight = BinaryPrimitives.ReadInt32LittleEndian(span[8..]);
        var bits = BinaryPrimitives.ReadUInt16LittleEndian(span[14..]);
        var compression = BinaryPrimitives.ReadUInt32LittleEndian(span[16..]);
        var colorsUsed = BinaryPrimitives.ReadUInt32LittleEndian(span[32..]);
        if (headerSize < 40 || headerSize > dib.Length || width <= 0 || rawHeight == 0 || rawHeight == int.MinValue) return null;
        if (bits is not (24 or 32) || compression is not (0 or 3) || colorsUsed > 256) return null;
        var height = Math.Abs(rawHeight);
        var topDown = rawHeight < 0;
        if ((long)width * height > MaxPixels) return null;

        // Dopo l'intestazione: le maschere dei canali (solo con l'intestazione corta, le altre le contengono) e una
        // eventuale tavolozza, che a 24 e 32 bit non serve ma occupa posto.
        var offset = headerSize + (compression == 3 && headerSize == 40 ? 12 : 0) + (int)colorsUsed * 4;
        if (compression == 3)
        {
            // Solo i canali nell'ordine di sempre (BGRA in memoria): gli altri sono rari e non vale la pena.
            // Le maschere stanno subito dopo i primi 40 byte, dentro o fuori dall'intestazione.
            const int masksAt = 40;
            if (dib.Length < masksAt + 12) return null;
            var r = BinaryPrimitives.ReadUInt32LittleEndian(span[masksAt..]);
            var g = BinaryPrimitives.ReadUInt32LittleEndian(span[(masksAt + 4)..]);
            var b = BinaryPrimitives.ReadUInt32LittleEndian(span[(masksAt + 8)..]);
            if (r != 0x00FF0000 || g != 0x0000FF00 || b != 0x000000FF) return null;
        }
        var stride = (int)(((long)width * bits + 31) / 32 * 4);
        if ((long)offset + (long)stride * height > dib.Length) return null;

        var bpp = bits / 8;
        var rgba = new byte[(long)width * height * 4];
        var anyAlpha = false;
        for (var y = 0; y < height; y++)
        {
            var src = offset + (topDown ? y : height - 1 - y) * stride;
            var dst = (long)y * width * 4;
            for (var x = 0; x < width; x++, src += bpp, dst += 4)
            {
                rgba[dst] = dib[src + 2];
                rgba[dst + 1] = dib[src + 1];
                rgba[dst + 2] = dib[src];
                var a = bpp == 4 ? dib[src + 3] : (byte)255;
                rgba[dst + 3] = a;
                if (bpp == 4 && a != 0) anyAlpha = true;
            }
        }
        if (bpp == 4 && !anyAlpha)
            for (long i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
        return EncodePng(width, height, rgba);
    }

    /// <summary>
    /// PNG in CF_DIB a 32 bit (dal basso in alto, come lo vogliono i programmi di Windows), per Paint e i programmi che non
    /// leggono il PNG. Solo PNG a 8 bit per canale RGB o RGBA non interlacciati (le schermate di Linux e macOS lo sono); null
    /// per gli altri: allora passa solo il PNG.
    /// </summary>
    public static byte[]? PngToDib(byte[] png)
    {
        if (DecodePng(png) is not var (width, height, rgba)) return null;
        var stride = width * 4;
        var dib = new byte[40 + (long)stride * height];
        var span = dib.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(span, 40);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], width);
        BinaryPrimitives.WriteInt32LittleEndian(span[8..], height); // positivo: dal basso in alto
        BinaryPrimitives.WriteUInt16LittleEndian(span[12..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(span[14..], 32);
        BinaryPrimitives.WriteUInt32LittleEndian(span[20..], (uint)(stride * height));
        for (var y = 0; y < height; y++)
        {
            var src = (long)y * stride;
            var dst = 40 + (long)(height - 1 - y) * stride;
            for (var x = 0; x < width; x++, src += 4, dst += 4)
            {
                dib[dst] = rgba[src + 2];
                dib[dst + 1] = rgba[src + 1];
                dib[dst + 2] = rgba[src];
                dib[dst + 3] = rgba[src + 3];
            }
        }
        return dib;
    }

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>PNG RGBA a 8 bit, righe senza filtro.</summary>
    internal static byte[] EncodePng(int width, int height, byte[] rgba)
    {
        using var ms = new MemoryStream();
        ms.Write(PngSignature);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8; // bit per canale
        ihdr[9] = 6; // RGBA
        WriteChunk(ms, "IHDR", ihdr);

        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Fastest, leaveOpen: true))
        {
            var stride = width * 4;
            for (var y = 0; y < height; y++)
            {
                z.WriteByte(0);
                z.Write(rgba, y * stride, stride);
            }
        }
        WriteChunk(ms, "IDAT", raw.ToArray());
        WriteChunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        Span<byte> four = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(four, data.Length);
        s.Write(four);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);
        var crc = Crc32(Crc32(0xFFFFFFFF, typeBytes), data) ^ 0xFFFFFFFF;
        BinaryPrimitives.WriteUInt32BigEndian(four, crc);
        s.Write(four);
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private static uint Crc32(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    /// <summary>Pixel RGBA di un PNG a 8 bit RGB o RGBA non interlacciato; null per gli altri.</summary>
    internal static (int Width, int Height, byte[] Rgba)? DecodePng(byte[] png)
    {
        try
        {
            if (png.Length < 33 || !png.AsSpan(0, 8).SequenceEqual(PngSignature)) return null;
            int width = 0, height = 0, channels = 0;
            using var idat = new MemoryStream();
            var pos = 8;
            while (pos + 8 <= png.Length)
            {
                var len = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(pos));
                var type = Encoding.ASCII.GetString(png, pos + 4, 4);
                if (len < 0 || pos + 12L + len > png.Length) return null;
                var data = png.AsSpan(pos + 8, len);
                switch (type)
                {
                    case "IHDR":
                        width = BinaryPrimitives.ReadInt32BigEndian(data);
                        height = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
                        var depth = data[8];
                        var colorType = data[9];
                        var interlace = data[12];
                        if (depth != 8 || interlace != 0 || colorType is not (2 or 6)) return null;
                        channels = colorType == 6 ? 4 : 3;
                        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels) return null;
                        break;
                    case "IDAT":
                        idat.Write(data);
                        break;
                    case "IEND":
                        pos = png.Length;
                        continue;
                }
                pos += 12 + len;
            }
            if (channels == 0) return null;

            var stride = width * channels;
            var raw = new byte[(long)(stride + 1) * height];
            idat.Position = 0;
            using (var z = new ZLibStream(idat, CompressionMode.Decompress))
            {
                var read = 0;
                while (read < raw.Length)
                {
                    var n = z.Read(raw, read, raw.Length - read);
                    if (n == 0) return null;
                    read += n;
                }
            }

            var rgba = new byte[(long)width * height * 4];
            var prev = new byte[stride];
            var line = new byte[stride];
            for (var y = 0; y < height; y++)
            {
                var filter = raw[(long)y * (stride + 1)];
                Array.Copy(raw, (long)y * (stride + 1) + 1, line, 0, stride);
                Unfilter(filter, line, prev, channels);
                for (var x = 0; x < width; x++)
                {
                    var d = ((long)y * width + x) * 4;
                    rgba[d] = line[x * channels];
                    rgba[d + 1] = line[x * channels + 1];
                    rgba[d + 2] = line[x * channels + 2];
                    rgba[d + 3] = channels == 4 ? line[x * channels + 3] : (byte)255;
                }
                (prev, line) = (line, prev);
            }
            return (width, height, rgba);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    private static void Unfilter(byte filter, byte[] line, byte[] prev, int bpp)
    {
        switch (filter)
        {
            case 0: return;
            case 1: for (var i = bpp; i < line.Length; i++) line[i] += line[i - bpp]; return;
            case 2: for (var i = 0; i < line.Length; i++) line[i] += prev[i]; return;
            case 3:
                for (var i = 0; i < line.Length; i++)
                    line[i] += (byte)(((i >= bpp ? line[i - bpp] : 0) + prev[i]) / 2);
                return;
            case 4:
                for (var i = 0; i < line.Length; i++)
                {
                    int a = i >= bpp ? line[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                    int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                    line[i] += (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
                }
                return;
            default: throw new InvalidDataException($"Filtro PNG {filter}");
        }
    }
}
