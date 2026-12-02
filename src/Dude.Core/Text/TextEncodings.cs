using System.Text;

namespace Dude.Core.Text;

/// <summary>An encoding offered in pickers.</summary>
public sealed record EncodingOption(string Name, int CodePage, string DisplayName);

/// <summary>
/// File encodings for non-Latin data: the list shown in pickers, byte-order-mark detection, and reading
/// and writing text with an explicit or detected encoding. Legacy code pages (Windows-125x, ISO-8859-x,
/// Shift-JIS, GBK, Big5, EUC-KR, KOI8-R...) come from the code pages provider.
/// </summary>
public static class TextEncodings
{
    private static readonly string[] Common =
    [
        "utf-8", "utf-16", "utf-16BE", "utf-32", "us-ascii", "iso-8859-1", "iso-8859-2", "iso-8859-5", "iso-8859-15",
        "windows-1250", "windows-1251", "windows-1252", "windows-1253", "windows-1254", "windows-1256",
        "koi8-r", "shift_jis", "euc-jp", "gb2312", "gbk", "gb18030", "big5", "euc-kr", "ibm437", "ibm850",
    ];

    /// <summary>Encodings offered in pickers, the common ones first.</summary>
    public static IReadOnlyList<EncodingOption> Available { get; }

    static TextEncodings()
    {
        // Static field initialisers run before this constructor, so registration and the list both live here.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Available = [.. Common.Select(Resolve).Select(e => new EncodingOption(e.WebName, e.CodePage, e.EncodingName))];
    }

    /// <summary>Finds an encoding by web name, alias or code page number ("utf-8", "latin1", "1252").</summary>
    public static Encoding Resolve(string nameOrCodePage)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nameOrCodePage);
        return int.TryParse(nameOrCodePage, out var codePage) ? Encoding.GetEncoding(codePage) : Encoding.GetEncoding(nameOrCodePage);
    }

    /// <summary>The encoding announced by a byte-order mark, and the mark's length; null without one.</summary>
    public static (Encoding Encoding, int BomLength)? DetectBom(ReadOnlySpan<byte> bytes) => bytes switch
    {
        [0xEF, 0xBB, 0xBF, ..] => (new UTF8Encoding(true), 3),
        [0xFF, 0xFE, 0x00, 0x00, ..] => (new UTF32Encoding(false, true), 4),
        [0x00, 0x00, 0xFE, 0xFF, ..] => (new UTF32Encoding(true, true), 4),
        [0xFF, 0xFE, ..] => (new UnicodeEncoding(false, true), 2),
        [0xFE, 0xFF, ..] => (new UnicodeEncoding(true, true), 2),
        _ => null,
    };

    /// <summary>True when the bytes are valid UTF-8.</summary>
    public static bool IsValidUtf8(ReadOnlySpan<byte> bytes) => System.Text.Unicode.Utf8.IsValid(bytes);

    /// <summary>
    /// Decodes bytes: a byte-order mark wins; otherwise valid UTF-8 is read as UTF-8, and anything else
    /// with <paramref name="fallbackEncoding"/>.
    /// </summary>
    public static (string Text, Encoding Encoding) Decode(byte[] bytes, string fallbackEncoding = "windows-1252")
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (DetectBom(bytes) is var (bomEncoding, length))
        {
            return (bomEncoding.GetString(bytes, length, bytes.Length - length), bomEncoding);
        }

        var encoding = IsValidUtf8(bytes) ? new UTF8Encoding(false) : Resolve(fallbackEncoding);
        return (encoding.GetString(bytes), encoding);
    }

    public static (string Text, Encoding Encoding) ReadAllText(string file, string fallbackEncoding = "windows-1252") =>
        Decode(File.ReadAllBytes(file), fallbackEncoding);

    /// <summary>Writes text in the named encoding, with a byte-order mark for UTF encodings when asked.</summary>
    public static void WriteAllText(string file, string text, string encodingName, bool writeBom)
    {
        var encoding = Resolve(encodingName);
        encoding = encoding.CodePage switch
        {
            65001 => new UTF8Encoding(writeBom),
            1200 => new UnicodeEncoding(false, writeBom),
            1201 => new UnicodeEncoding(true, writeBom),
            12000 => new UTF32Encoding(false, writeBom),
            _ => encoding,
        };
        File.WriteAllText(file, text, encoding);
    }
}
