using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace DeepSigma.FileEdit.Internal;

/// <summary>
/// A text file decoded into memory: its text (without BOM), how to encode it back byte-for-byte
/// (encoding and BOM), and a line index. Line endings are kept exactly as they are in <see cref="Text"/>.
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
    private readonly int[] _lineStarts;

    private TextDocument(string text, Encoding encoding, bool hasBom)
    {
        Text = text;
        _encoding = encoding;
        HasBom = hasBom;
        _lineStarts = ComputeLineStarts(text);
        DominantNewline = FindDominantNewline(text);
    }

    /// <summary>The decoded text, without the BOM.</summary>
    public string Text { get; }

    /// <summary>Whether the file starts with a byte-order mark.</summary>
    public bool HasBom { get; }

    /// <summary>The encoding's name, for messages and tests (e.g. "utf-8", "utf-16BE").</summary>
    public string EncodingName => _encoding.WebName;

    /// <summary>
    /// The most common line ending ("\r\n", "\n" or "\r"); on a tie, the one that appears first.
    /// Null when the text has no line endings.
    /// </summary>
    public string? DominantNewline { get; }

    /// <summary>The number of lines. "" has 0; "a", "a\n" have 1; "a\nb" and "a\nb\n" have 2.</summary>
    public int LineCount => _lineStarts.Length;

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

    /// <summary>The 1-based line that contains <paramref name="offset"/>.</summary>
    public int LineOf(int offset)
    {
        int index = Array.BinarySearch(_lineStarts, offset);
        return (index >= 0 ? index : ~index - 1) + 1;
    }

    /// <summary>The offset of the first character of 1-based <paramref name="line"/>.</summary>
    public int LineStart(int line) => _lineStarts[line - 1];

    /// <summary>The offset just past 1-based <paramref name="line"/>, including its line ending.</summary>
    public int LineEnd(int line) => line < _lineStarts.Length ? _lineStarts[line] : Text.Length;

    /// <summary>The offset just past the content of 1-based <paramref name="line"/>, before its line ending.</summary>
    public int LineContentEnd(int line)
    {
        int end = LineEnd(line);
        if (end > 0 && Text[end - 1] == '\n') end--;
        if (end > LineStart(line) && Text[end - 1] == '\r') end--;
        return end;
    }

    /// <summary>The line ending of 1-based <paramref name="line"/>: "\r\n", "\n", "\r", or "" for a last line without one.</summary>
    public string LineEnding(int line) => Text[LineContentEnd(line)..LineEnd(line)];

    /// <summary>The text of 1-based <paramref name="line"/>, without its line ending.</summary>
    public string LineContent(int line) => Text[LineStart(line)..LineContentEnd(line)];

    /// <summary>Whether the text ends with a line ending. False for empty text.</summary>
    public bool EndsWithNewline => Text.Length > 0 && Text[^1] is '\n' or '\r';

    /// <summary>
    /// The offset where each line starts. The one definition of a line used everywhere: a line ends at "\r\n",
    /// "\n" or "\r", and a final line ending does not start a new (empty) line.
    /// </summary>
    internal static int[] ComputeLineStarts(string text)
    {
        if (text.Length == 0)
            return [];

        List<int> starts = [0];
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                i++;
            else if (c != '\r' && c != '\n')
                continue;

            if (i + 1 < text.Length)
                starts.Add(i + 1);
        }
        return [.. starts];
    }

    /// <summary>
    /// Converts every line ending in <paramref name="text"/> to <paramref name="newline"/>.
    /// Returns the text unchanged when <paramref name="newline"/> is null.
    /// </summary>
    internal static string NormalizeNewlines(string text, string? newline)
    {
        if (newline is null || text.AsSpan().IndexOfAny('\r', '\n') < 0)
            return text;

        var builder = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
                builder.Append(newline);
            }
            else if (c == '\n')
            {
                builder.Append(newline);
            }
            else
            {
                builder.Append(c);
            }
        }
        return builder.ToString();
    }

    private static string? FindDominantNewline(string text)
    {
        int crlf = 0, lf = 0, cr = 0;
        string? first = null;
        for (int i = 0; i < text.Length; i++)
        {
            string? found = null;
            if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n') { crlf++; i++; found = "\r\n"; }
                else { cr++; found = "\r"; }
            }
            else if (text[i] == '\n')
            {
                lf++;
                found = "\n";
            }
            first ??= found;
        }

        int max = Math.Max(crlf, Math.Max(lf, cr));
        if (max == 0)
            return null;

        int CountOf(string newline) => newline switch { "\r\n" => crlf, "\n" => lf, _ => cr };
        if (CountOf(first!) == max)
            return first;
        return crlf == max ? "\r\n" : lf == max ? "\n" : "\r";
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
