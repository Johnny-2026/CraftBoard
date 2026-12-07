using System.Text;
using cn.johnny.CraftBoard.Core;

var tests = new (string Name, Action Body)[]
{
    ("color codes reset all accumulated formatting", () =>
    {
        var runs = MinecraftText.Parse("&l&o&n&m&kA&cB&rC");
        Equal(3, runs.Count);
        Equal(new FormattedRun("A", "#FFFFFF", true, true, true, true, true), runs[0]);
        Equal(new FormattedRun("B", "#FF5555"), runs[1]);
        Equal(new FormattedRun("C", "#FFFFFF"), runs[2]);
    }),
    ("section signs and uppercase codes share Minecraft semantics", () =>
    {
        var runs = MinecraftText.Parse("§A绿§L粗&9蓝");
        Sequence(new[] { new FormattedRun("绿", "#55FF55"), new FormattedRun("粗", "#55FF55", true), new FormattedRun("蓝", "#5555FF") }, runs);
    }),
    ("escaped introducers remain literal and hex colors reset style", () =>
    {
        var runs = MinecraftText.Parse("&&a &l粗&#12aBcD彩");
        Sequence(new[] { new FormattedRun("&a ", "#FFFFFF"), new FormattedRun("粗", "#FFFFFF", true), new FormattedRun("彩", "#12ABCD") }, runs);
    }),
    ("invalid formatting is preserved without losing characters", () =>
    {
        var input = "&z &#12xx34 & §q &#123 &";
        Sequence(new[] { new FormattedRun(input, "#FFFFFF") }, MinecraftText.Parse(input));
        Equal(0, MinecraftText.Parse(null).Count);
        Equal(0, MinecraftText.Parse("&l&c").Count);
    }),
    ("each standard Minecraft color renders its expected RGB value", () =>
    {
        var colors = new[] { "#000000", "#0000AA", "#00AA00", "#00AAAA", "#AA0000", "#AA00AA", "#FFAA00", "#AAAAAA", "#555555", "#5555FF", "#55FF55", "#55FFFF", "#FF5555", "#FF55FF", "#FFFF55", "#FFFFFF" };
        const string codes = "0123456789abcdef";
        for (var i = 0; i < codes.Length; i++) Equal(new FormattedRun("x", colors[i]), MinecraftText.Parse("&" + codes[i] + "x")[0]);
    }),
    ("repeated equivalent formatting does not allocate quadratic text copies", () =>
    {
        var input = string.Concat(Enumerable.Repeat("&la", 10000));
        var before = GC.GetAllocatedBytesForCurrentThread();
        var runs = MinecraftText.Parse(input);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Equal(1, runs.Count); Equal(10000, runs[0].Text.Length); True(runs[0].Bold, "format was lost");
        True(allocated < 4_000_000, $"formatting a 30 KB line allocated {allocated} bytes");
        Sequence(new[] { new FormattedRun("ab", "#FFFFFF") }, MinecraftText.Parse("a&l&rb"));
    }),
    ("optional scores use the last delimiter and signed integers", () =>
    {
        Sequence(new[] { new ScoreRow("a | b", -12), new ScoreRow("点数", 7), new ScoreRow("", 0) }, BoardContent.Parse("a | b | -12\r\n点数 | +7\r|0"));
    }),
    ("malformed and overflowing scores retain the complete source line", () =>
    {
        Sequence(new[] { new ScoreRow("a | no", null), new ScoreRow("b | 2147483648", null), new ScoreRow(" c ", null), new ScoreRow("d|", null) }, BoardContent.Parse("a | no\nb | 2147483648\n c \nd|"));
    }),
    ("blank rows including the final newline are preserved", () =>
    {
        Sequence(new[] { new ScoreRow("", null), new ScoreRow("", null), new ScoreRow("x", null), new ScoreRow("", null) }, BoardContent.Parse("\r\nx\r".Insert(0, "\n")));
        Sequence(new[] { new ScoreRow("", null) }, BoardContent.Parse(null));
    }),
    ("fixed clock expands dates aliases time and Chinese weekday", () =>
    {
        var now = new DateTime(2026, 12, 7, 8, 9, 10);
        Equal("2026-12-07/2026-12-07/08:09:10/2026-12-07 08:09:10/星期一", PlaceholderEngine.Expand("{date}/%DATA%/{TIME}/%datetime%/{weekday}", now));
    }),
    ("placeholder overrides ignore key casing and do not recurse", () =>
    {
        var values = new Dictionary<string, string> { ["CITY"] = "上海", ["Weather"] = "晴", ["temperature"] = "18°C", ["username"] = "{time}%city%" };
        Equal("上海 晴 18°C {time}%city% {unknown}", PlaceholderEngine.Expand("{city} %WEATHER% {temperature} {USERNAME} {unknown}", DateTime.MinValue, values));
    }),
    ("weather placeholders have useful offline defaults", () =>
    {
        Equal(Environment.UserName + " 北京 未启用 --", PlaceholderEngine.Expand("{username} {city} {weather} {temperature}", DateTime.MinValue));
    }),
    ("geometry and opacity normalize finite outliers and NaN", () =>
    {
        var value = new WidgetSettings { Width = double.NaN, Height = -100, Left = double.PositiveInfinity, Top = -999999, FontSize = 500, LineSpacing = double.NaN, Opacity = double.NaN, BackgroundOpacity = 7, CornerRadius = -1, WeatherLatitude = 200, WeatherLongitude = double.NegativeInfinity, Layer = (LayerMode)99 };
        value.Normalize();
        Equal(360d, value.Width); Equal(90d, value.Height); Equal(80d, value.Left); Equal(-100000d, value.Top);
        Equal(96d, value.FontSize); Equal(30d, value.LineSpacing); Equal(.95, value.Opacity); Equal(1d, value.BackgroundOpacity); Equal(0d, value.CornerRadius);
        Equal(90d, value.WeatherLatitude); Equal(116.4, value.WeatherLongitude); Equal(LayerMode.Topmost, value.Layer);
        value.Width = 99999; value.Height = 99999; value.Opacity = -2; value.BackgroundOpacity = -2; value.Normalize();
        Equal(2560d, value.Width); Equal(1800d, value.Height); Equal(.1, value.Opacity); Equal(0d, value.BackgroundOpacity);
    }),
    ("normalization handles JSON nulls invalid fonts colors and long content", () =>
    {
        var value = new WidgetSettings { Title = null!, Content = new string('x', 40000), FontFamily = "bad\nfont", WeatherCity = null!, ScoreColor = "red;invalid", BackgroundColor = "#abcdef" };
        value.Normalize();
        Equal("&6&lCRAFT &e&lBOARD", value.Title); Equal(32768, value.Content.Length); Equal("Consolas", value.FontFamily); Equal("北京", value.WeatherCity); Equal("#FF5555", value.ScoreColor); Equal("#ABCDEF", value.BackgroundColor);
    }),
    ("cloning isolates edits made in the settings window", () =>
    {
        var original = new WidgetSettings { Title = "before", Content = "row", FontSize = 22 };
        var copy = original.Clone(); copy.Title = "after"; copy.Content = "changed"; copy.FontSize = 44;
        Equal("before", original.Title); Equal("row", original.Content); Equal(22d, original.FontSize);
    }),
    ("save and replacement round trip normalized settings atomically", () => InTemporaryDirectory(directory =>
    {
        var store = new SettingsStore(directory);
        var settings = new WidgetSettings { Title = "&a自定义", Content = "金币 | 18", Width = 450, Layer = LayerMode.Desktop, WeatherCity = "苏州", Locked = true };
        store.Save(settings);
        Equal(null, store.LastError); True(File.Exists(store.FilePath), "settings file was not written");
        var loaded = store.Load(); Equal("&a自定义", loaded.Title); Equal("金币 | 18", loaded.Content); Equal(450d, loaded.Width); Equal(LayerMode.Desktop, loaded.Layer); True(loaded.Locked, "lock state was not persisted"); Equal("苏州", loaded.WeatherCity);
        settings.Title = "第二次"; settings.Width = -20; store.Save(settings); Equal("第二次", store.Load().Title); Equal(140d, store.Load().Width); Equal(-20d, settings.Width);
        Sequence(new[] { "settings.json" }, Directory.GetFiles(directory).Select(Path.GetFileName));
    })),
    ("corrupt JSON is preserved and defaults recover", () => InTemporaryDirectory(directory =>
    {
        var store = new SettingsStore(directory);
        const string corrupt = "{ \"Title\": broken 中文";
        File.WriteAllText(store.FilePath, corrupt, Encoding.UTF8);
        var value = store.Load(); Equal("&6&lCRAFT &e&lBOARD", value.Title); True(!string.IsNullOrWhiteSpace(store.LastError), "corruption was not reported");
        var backups = Directory.GetFiles(directory, "*.broken"); Equal(1, backups.Length); Equal(corrupt, File.ReadAllText(backups[0]));
        store.Save(value); Equal(null, store.LastError); Equal("&6&lCRAFT &e&lBOARD", store.Load().Title);
    })),
    ("oversized settings are rejected before deserialization", () => InTemporaryDirectory(directory =>
    {
        var store = new SettingsStore(directory);
        File.WriteAllText(store.FilePath, new string(' ', 1048577));
        Equal("Consolas", store.Load().FontFamily); True(store.LastError is not null, "oversized input was accepted"); Equal(1, Directory.GetFiles(directory, "*.broken").Length);
    })),
    ("a delayed save preserves corruption after a temporary backup failure", () => InTemporaryDirectory(directory =>
    {
        var store = new SettingsStore(directory);
        const string corrupt = "{ invalid locked original";
        File.WriteAllText(store.FilePath, corrupt);
        using (var held = File.Open(store.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            store.Load(); True(store.LastError is not null, "backup sharing failure was not reported");
        }
        store.Save(new WidgetSettings { Title = "recovered" }); Equal(null, store.LastError);
        var backups = Directory.GetFiles(directory, "*.broken"); Equal(1, backups.Length); Equal(corrupt, File.ReadAllText(backups[0]));
        Equal("recovered", store.Load().Title);
    })),
    ("IO failures report errors without destroying the previous file", () => InTemporaryDirectory(directory =>
    {
        var store = new SettingsStore(directory); store.Save(new WidgetSettings { Title = "saved" });
        True(File.Exists(store.FilePath), "initial settings missing");
        using (var held = File.Open(store.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            store.Save(new WidgetSettings { Title = "blocked" });
            True(store.LastError is not null, "write sharing error was not reported");
        }
        Equal("saved", store.Load().Title); Equal(null, store.LastError);
        Equal(0, Directory.GetFiles(directory, "*.tmp").Length);
    }))
};

var failures = 0;
foreach (var (name, body) in tests)
{
    try { body(); Console.WriteLine("PASS " + name); }
    catch (Exception error) { failures++; Console.WriteLine("FAIL " + name + ": " + error.Message); }
}
Console.WriteLine($"{tests.Length - failures}/{tests.Length} tests passed");
return failures == 0 ? 0 : 1;

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"expected <{expected}>, actual <{actual}>");
}
static void True(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
static void Sequence<T>(IEnumerable<T> expected, IEnumerable<T> actual)
{
    if (!expected.SequenceEqual(actual)) throw new InvalidOperationException($"expected [{string.Join(", ", expected)}], actual [{string.Join(", ", actual)}]");
}
static void InTemporaryDirectory(Action<string> test)
{
    var directory = Path.Combine(Path.GetTempPath(), "CraftBoardTests-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try { test(directory); }
    finally { Directory.Delete(directory, recursive: true); }
}
