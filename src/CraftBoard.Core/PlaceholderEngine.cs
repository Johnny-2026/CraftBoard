using System.Globalization;
using System.Text.RegularExpressions;

namespace cn.johnny.CraftBoard.Core;

public static class PlaceholderEngine
{
    private static readonly Regex Tokens = new(@"\{(?<name>[a-z]+)\}|%(?<name>[a-z]+)%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    public static string Expand(string text, DateTime now, IReadOnlyDictionary<string, string>? values = null)
    {
        var replacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["date"] = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["data"] = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["time"] = now.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            ["datetime"] = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            ["weekday"] = "星期" + "日一二三四五六"[(int)now.DayOfWeek],
            ["username"] = Environment.UserName,
            ["city"] = "北京",
            ["weather"] = "未启用",
            ["temperature"] = "--"
        };
        if (values is not null)
            foreach (var pair in values)
                if (replacements.ContainsKey(pair.Key)) replacements[pair.Key] = pair.Value ?? string.Empty;
        // Evaluator results are appended literally, so supplied values cannot cause recursive expansion.
        return Tokens.Replace(text, match => replacements.TryGetValue(match.Groups["name"].Value, out var value) ? value : match.Value);
    }
}
