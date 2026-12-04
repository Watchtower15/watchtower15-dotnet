using System.Text;

namespace WatchTower15.Internal;

/// <summary>A log string made fit to send (D16): a lone surrogate replaced with U+FFFD, a text cut on a character boundary by its UTF-8 bytes.</summary>
internal static class Utf8Text
{
    /// <summary>The text with each lone surrogate (one not in a high-low pair) replaced with U+FFFD; the same string when it has none.</summary>
    internal static string Whole(string text)
    {
        StringBuilder? fixedText = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                fixedText?.Append(c).Append(text[i + 1]);
                i++;
                continue;
            }

            if (char.IsSurrogate(c))
            {
                fixedText ??= new StringBuilder(text, 0, i, text.Length);
                fixedText.Append('�');
                continue;
            }

            fixedText?.Append(c);
        }

        return fixedText?.ToString() ?? text;
    }

    /// <summary>
    /// At most <paramref name="maxBytes"/> UTF-8 bytes of a whole text (<see cref="Whole"/>), never ending inside a character or between the two
    /// halves of a surrogate pair (PHP's <c>Utf8::cut</c>, <c>mb_strcut</c>).
    /// </summary>
    internal static string Cut(string text, int maxBytes)
    {
        if (text.Length <= maxBytes / 3 || Encoding.UTF8.GetByteCount(text) <= maxBytes)
        {
            return text;
        }

        var bytes = 0;
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            int width;
            int chars;
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                width = 4;
                chars = 2;
            }
            else
            {
                width = c < 0x80 ? 1 : c < 0x800 ? 2 : 3;
                chars = 1;
            }

            if (bytes + width > maxBytes)
            {
                break;
            }

            bytes += width;
            i += chars;
        }

        return text.Substring(0, i);
    }
}
