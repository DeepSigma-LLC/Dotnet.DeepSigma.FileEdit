using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace DeepSigma.FileEdit.Internal;

/// <summary>
/// A text file decoded into memory: its text (without BOM), how to encode it back byte-for-byte
/// (encoding and BOM), and its line index. Line endings are kept exactly as they are in <see cref="Text"/>.
/// </summary>
internal sealed class TextDocument
{
    // Strict encodings: invalid bytes throw instead of silently becoming U+FFFD.
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly Encoding Utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);
    private static readonly Encoding Utf16LE = new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true);
    private static readonly Encoding Utf16BE = new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true);
    private static readonly Encoding Utf32LE = new UTF32Encoding(bigEndian: false, byteOrderMark: true, throwOnInvalidCharacters: true);
    private static readonly Encoding Utf32BE = new UTF32Encoding(bigEndian: true, byteOrderMark: true, throwOnInvalidCharacters: true);

    private readonly Encoding _encoding;

    private TextDocument(string text, Encoding encoding, bool hasBom)
    {
        Text = text;
        _encoding = encoding;
        HasBom = hasBom;
        Lines = new LineIndex(text);
        DominantNewline = text.FindDominantNewline();
    }

    /// <summary>The decoded text, without the BOM.</summary>
    public string Text { get; }

    /// <summary>Whether the file starts with a byte-order mark.</summary>
    public bool HasBom { get; }

    /// <summary>The encoding's name, for messages and tests (e.g. "utf-8", "utf-16BE").</summary>
    public string EncodingName => _encoding.WebName;

    /// <summary>Where each line starts, numbered as in reads and line edits.</summary>
    public LineIndex Lines { get; }

    /// <summary>
    /// The most common line ending ("\r\n", "\n" or "\r"); on a tie, the one that appears first.
    /// Null when the text has no line endings.
    /// </summary>
    public string? DominantNewline { get; }

    /// <summary>A new, empty document that encodes as UTF-8 without a BOM: the format for files this library creates.</summary>
    public static TextDocument ForNewFile(string text) => new(text, Utf8NoBom, hasBom: false);

    /// <summary>
    /// Decodes file bytes. The encoding comes from the BOM (UTF-8, UTF-16, UTF-32); without one the bytes must be
    /// valid UTF-8. Fails for undecodable bytes and for binary content (any NUL character).
    /// </summary>
    public static bool TryDecode(byte[] bytes, [NotNullWhen(true)] out TextDocument? document, [NotNullWhen(false)] out string? error)
    {
        var (encoding, bomLength) = DetectEncoding(bytes);
        string text;
        try
        {
            text = encoding.GetString(bytes, bomLength, bytes.Length - bomLength);
        }
        catch (DecoderFallbackException)
        {
            document = null;
            error = bomLength > 0
                ? $"The file is not valid {encoding.WebName} despite its byte-order mark."
                : "The file is not valid UTF-8 and has no byte-order mark; it may be binary or use a legacy encoding.";
            return false;
        }

        if (text.Contains('\0'))
        {
            document = null;
            error = "The file appears to be binary (it contains NUL characters).";
            return false;
        }

        document = new TextDocument(text, encoding, bomLength > 0);
        error = null;
        return true;
    }

    /// <summary>
    /// Encodes <paramref name="text"/> the way this file was encoded, BOM included.
    /// Throws <see cref="EncoderFallbackException"/> for text with unpaired surrogates.
    /// </summary>
    public byte[] Encode(string text)
    {
        ReadOnlySpan<byte> preamble = HasBom ? _encoding.Preamble : [];
        var bytes = new byte[preamble.Length + _encoding.GetByteCount(text)];
        preamble.CopyTo(bytes);
        _encoding.GetBytes(text, 0, text.Length, bytes, preamble.Length);
        return bytes;
    }

    private static (Encoding Encoding, int BomLength) DetectEncoding(ReadOnlySpan<byte> bytes) => bytes switch
    {
        [0xEF, 0xBB, 0xBF, ..] => (Utf8Bom, 3),
        [0xFF, 0xFE, 0x00, 0x00, ..] => (Utf32LE, 4), // before UTF-16 LE, which shares the first two bytes
        [0x00, 0x00, 0xFE, 0xFF, ..] => (Utf32BE, 4),
        [0xFF, 0xFE, ..] => (Utf16LE, 2),
        [0xFE, 0xFF, ..] => (Utf16BE, 2),
        _ => (Utf8NoBom, 0),
    };
}
