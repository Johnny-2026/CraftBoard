using System.Text;

namespace cn.johnny.CraftBoard.Core;

public sealed record FormattedRun(string Text, string Color, bool Bold = false, bool Italic = false, bool Underline = false, bool Strikethrough = false, bool Obfuscated = false);

public static class MinecraftText
{
    private static readonly string[] Colors =
    [
        "#000000", "#0000AA", "#00AA00", "#00AAAA", "#AA0000", "#AA00AA", "#FFAA00", "#AAAAAA",
        "#555555", "#5555FF", "#55FF55", "#55FFFF", "#FF5555", "#FF55FF", "#FFFF55", "#FFFFFF"
    ];

    public static IReadOnlyList<FormattedRun> Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return Array.Empty<FormattedRun>();
        var result = new List<FormattedRun>();
        var buffer = new StringBuilder();
        var style = new FormattedRun(string.Empty, "#FFFFFF");
        var bufferedStyle = style;

        void Flush()
        {
            if (buffer.Length == 0) return;
            result.Add(bufferedStyle with { Text = buffer.ToString() });
            buffer.Clear();
        }

        void Append(char literal)
        {
            // Style-only transitions are deferred until text arrives. This coalesces equivalent runs
            // without repeatedly concatenating an ever-growing string for repeated formatting codes.
            if (bufferedStyle != style) Flush();
            bufferedStyle = style;
            buffer.Append(literal);
        }

        for (var i = 0; i < text.Length; i++)
        {
            var current = text[i];
            if ((current != '&' && current != '§') || i + 1 >= text.Length)
            {
                Append(current);
                continue;
            }
            if (current == '&' && text[i + 1] == '&')
            {
                Append('&'); i++; continue;
            }

            var code = char.ToLowerInvariant(text[i + 1]);
            var colorIndex = "0123456789abcdef".IndexOf(code);
            FormattedRun? next = null;
            var consumed = 1;
            if (colorIndex >= 0) next = new FormattedRun(string.Empty, Colors[colorIndex]);
            else if (code == '#' && i + 7 < text.Length && text.AsSpan(i + 2, 6).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0)
            {
                next = new FormattedRun(string.Empty, "#" + text.Substring(i + 2, 6).ToUpperInvariant());
                consumed = 7;
            }
            else
            {
                next = code switch
                {
                    'l' => style with { Bold = true },
                    'o' => style with { Italic = true },
                    'n' => style with { Underline = true },
                    'm' => style with { Strikethrough = true },
                    'k' => style with { Obfuscated = true },
                    'r' => new FormattedRun(string.Empty, "#FFFFFF"),
                    _ => null
                };
            }
            if (next is null) { Append(current); continue; }
            style = next;
            i += consumed;
        }
        Flush();
        return result;
    }
}
