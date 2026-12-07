namespace cn.johnny.CraftBoard.Core;

public enum LayerMode { Topmost, Desktop }

public sealed class WidgetSettings
{
    public string Title { get; set; } = "&6&lCRAFT &e&lBOARD";
    public string Content { get; set; } = "&7{date} &8| &f{time}\n\n&f玩家 &a{username} | 8\n&f城市 &b{city} | 7\n&f天气 &e{weather} | 6\n&f气温 &6{temperature} | 5\n\n&e每一天都是新的冒险 | 1";
    public string FontFamily { get; set; } = "Consolas";
    public double FontSize { get; set; } = 18;
    public double LineSpacing { get; set; } = 30;
    public double Width { get; set; } = 360;
    public double Height { get; set; } = 330;
    public double Left { get; set; } = 80;
    public double Top { get; set; } = 100;
    public double Opacity { get; set; } = .95;
    public double BackgroundOpacity { get; set; } = .66;
    public bool ShowScores { get; set; } = true;
    public bool TextShadow { get; set; } = true;
    public bool Locked { get; set; }
    public LayerMode Layer { get; set; } = LayerMode.Topmost;
    public string WeatherCity { get; set; } = "北京";
    public double WeatherLatitude { get; set; } = 39.9;
    public double WeatherLongitude { get; set; } = 116.4;
    public bool WeatherEnabled { get; set; }
    public string ScoreColor { get; set; } = "#FF5555";
    public string BackgroundColor { get; set; } = "#101216";
    public double CornerRadius { get; set; }

    public WidgetSettings Clone() => (WidgetSettings)MemberwiseClone();

    /// <summary>Keeps persisted/user-entered values safe for the native window and text renderer.</summary>
    public void Normalize()
    {
        var defaults = new WidgetSettings();
        Title = Limit(Title ?? defaults.Title, 512);
        Content = Limit(Content ?? defaults.Content, 32768);
        FontFamily = string.IsNullOrWhiteSpace(FontFamily) || FontFamily.Length > 128 || FontFamily.Any(char.IsControl)
            ? defaults.FontFamily : FontFamily.Trim();
        WeatherCity = string.IsNullOrWhiteSpace(WeatherCity) || WeatherCity.Any(char.IsControl)
            ? defaults.WeatherCity : Limit(WeatherCity.Trim(), 80);
        Width = FiniteClamp(Width, 140, 2560, defaults.Width);
        Height = FiniteClamp(Height, 90, 1800, defaults.Height);
        Left = FiniteClamp(Left, -100000, 100000, defaults.Left);
        Top = FiniteClamp(Top, -100000, 100000, defaults.Top);
        FontSize = FiniteClamp(FontSize, 8, 96, defaults.FontSize);
        LineSpacing = FiniteClamp(LineSpacing, 12, 160, defaults.LineSpacing);
        Opacity = FiniteClamp(Opacity, .1, 1, defaults.Opacity);
        BackgroundOpacity = FiniteClamp(BackgroundOpacity, 0, 1, defaults.BackgroundOpacity);
        CornerRadius = FiniteClamp(CornerRadius, 0, 80, defaults.CornerRadius);
        WeatherLatitude = FiniteClamp(WeatherLatitude, -90, 90, defaults.WeatherLatitude);
        WeatherLongitude = FiniteClamp(WeatherLongitude, -180, 180, defaults.WeatherLongitude);
        if (!Enum.IsDefined(Layer)) Layer = LayerMode.Topmost;
        ScoreColor = NormalizeColor(ScoreColor, defaults.ScoreColor);
        BackgroundColor = NormalizeColor(BackgroundColor, defaults.BackgroundColor);
    }

    private static double FiniteClamp(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    private static string Limit(string value, int length) => value.Length <= length ? value : value[..length];

    private static string NormalizeColor(string? value, string fallback) =>
        value is { Length: 7 } && value[0] == '#' && value.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0
            ? value.ToUpperInvariant() : fallback;
}
