using System.Globalization;

namespace cn.johnny.CraftBoard.Core;

public sealed record ScoreRow(string Text, int? Score);

public static class BoardContent
{
    public static IReadOnlyList<ScoreRow> Parse(string? text)
    {
        var lines = (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var result = new ScoreRow[lines.Length];
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var separator = line.LastIndexOf('|');
            result[i] = separator >= 0 && int.TryParse(line.AsSpan(separator + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var score)
                ? new ScoreRow(line[..separator].TrimEnd(), score)
                : new ScoreRow(line, null);
        }
        return result;
    }
}
