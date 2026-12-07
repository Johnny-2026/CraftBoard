using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using cn.johnny.CraftBoard.Core;

namespace cn.johnny.CraftBoard;

/// <summary>The same bounded scoreboard surface is used by the widget and the live preview.</summary>
public sealed class ScoreboardView : Border
{
    private const double ContentPadding = 14;
    private const string ObfuscationCharacters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789#$%?";
    private readonly Dictionary<string, string> _obfuscationCandidates = new(StringComparer.Ordinal);
    private string _fontKey = string.Empty;

    public ScoreboardView()
    {
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        IsHitTestVisible = false;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
    }

    public void Update(WidgetSettings settings, IReadOnlyDictionary<string, string>? values = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Width = settings.Width;
        Height = settings.Height;
        Opacity = settings.Opacity;
        CornerRadius = new CornerRadius(settings.CornerRadius);
        Background = Brush(settings.BackgroundColor, settings.BackgroundOpacity, Color.FromRgb(16, 18, 22));

        var font = new FontFamily(string.IsNullOrWhiteSpace(settings.FontFamily) ? "Consolas" : settings.FontFamily);
        var fontKey = font.Source + "|" + settings.FontSize.ToString(CultureInfo.InvariantCulture);
        if (_fontKey != fontKey)
        {
            _fontKey = fontKey;
            _obfuscationCandidates.Clear();
        }

        var now = DateTime.Now;
        var lineHeight = Math.Max(settings.LineSpacing, settings.FontSize * 1.2);
        var layout = new Grid { ClipToBounds = true };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var title = TextSurface(PlaceholderEngine.Expand(settings.Title, now, values), font, settings,
            TextAlignment.Center, now.Second);
        var titleBand = new Border
        {
            Background = Brush("#FFFFFF", settings.BackgroundOpacity * .07, Colors.White),
            Padding = new Thickness(ContentPadding, 9, ContentPadding, 9),
            MinHeight = lineHeight + 16,
            Child = title,
            ClipToBounds = true
        };
        layout.Children.Add(titleBand);

        var rows = new StackPanel
        {
            Margin = new Thickness(ContentPadding, 6, ContentPadding, ContentPadding),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top
        };
        var viewport = new Border { ClipToBounds = true, Child = rows };
        Grid.SetRow(viewport, 1);
        layout.Children.Add(viewport);

        // There is no need to materialize invisible rows in the one-second refresh path.
        var maximumVisibleRows = (int)Math.Ceiling(settings.Height / lineHeight) + 1;
        var content = PlaceholderEngine.Expand(settings.Content, now, values);
        foreach (var row in BoardContent.Parse(content).Take(maximumVisibleRows))
        {
            var rowLayout = new Grid { Height = lineHeight, ClipToBounds = true };
            rowLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowLayout.Children.Add(TextSurface(row.Text, font, settings, TextAlignment.Left, now.Second));
            if (settings.ShowScores && row.Score.HasValue)
            {
                rowLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var score = TextSurface(row.Score.Value.ToString(CultureInfo.InvariantCulture), font, settings,
                    TextAlignment.Right, now.Second, settings.ScoreColor);
                score.Margin = new Thickness(12, 0, 0, 0);
                Grid.SetColumn(score, 1);
                rowLayout.Children.Add(score);
            }

            rows.Children.Add(rowLayout);
        }

        Child = layout;
        SizeChanged -= UpdateCornerClip;
        SizeChanged += UpdateCornerClip;
        ApplyCornerClip();
    }

    private Grid TextSurface(string text, FontFamily font, WidgetSettings settings,
        TextAlignment alignment, int seed, string? plainColor = null)
    {
        IReadOnlyList<FormattedRun> formatted = plainColor is null
            ? MinecraftText.Parse(text)
            : new[] { new FormattedRun(text, plainColor) };
        var runs = formatted.Select(run => run.Obfuscated
            ? run with { Text = Obfuscate(run, font, settings.FontSize, seed) }
            : run).ToArray();

        var surface = new Grid { ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center };
        if (settings.TextShadow)
        {
            var shadow = TextBlock(runs, font, settings.FontSize, alignment, true);
            shadow.RenderTransform = new TranslateTransform(1.5, 1.5);
            surface.Children.Add(shadow);
        }

        surface.Children.Add(TextBlock(runs, font, settings.FontSize, alignment, false));
        return surface;
    }

    private static TextBlock TextBlock(IEnumerable<FormattedRun> runs, FontFamily font, double size,
        TextAlignment alignment, bool shadow)
    {
        var block = new TextBlock
        {
            FontFamily = font,
            FontSize = size,
            TextAlignment = alignment,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ClipToBounds = true,
            Padding = new Thickness(0, 0, 2, 2),
            Foreground = Brushes.White
        };
        foreach (var formatted in runs)
        {
            var color = ParseColor(formatted.Color, Colors.White);
            if (shadow)
            {
                color = Color.FromArgb(color.A, (byte)(color.R / 4), (byte)(color.G / 4), (byte)(color.B / 4));
            }

            var inline = new Run(formatted.Text)
            {
                Foreground = new SolidColorBrush(color),
                FontWeight = formatted.Bold ? FontWeights.Bold : FontWeights.Normal,
                FontStyle = formatted.Italic ? FontStyles.Italic : FontStyles.Normal
            };
            if (formatted.Underline || formatted.Strikethrough)
            {
                var decorations = new TextDecorationCollection();
                if (formatted.Underline) decorations.Add(System.Windows.TextDecorations.Underline[0]);
                if (formatted.Strikethrough) decorations.Add(System.Windows.TextDecorations.Strikethrough[0]);
                inline.TextDecorations = decorations;
            }

            block.Inlines.Add(inline);
        }

        return block;
    }

    private string Obfuscate(FormattedRun run, FontFamily font, double size, int seed)
    {
        var text = new StringBuilder(run.Text.Length);
        var typeface = new Typeface(font, run.Italic ? FontStyles.Italic : FontStyles.Normal,
            run.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        for (var index = 0; index < run.Text.Length; index++)
        {
            var character = run.Text[index];
            // Preserve whitespace and full-width glyphs. Substitutions must retain their advance width.
            if (character < '!' || character > '~')
            {
                text.Append(character);
                continue;
            }

            var key = character + "|" + run.Bold + "|" + run.Italic;
            if (!_obfuscationCandidates.TryGetValue(key, out var candidates))
            {
                var advance = GlyphWidth(character, typeface, size);
                candidates = new string(ObfuscationCharacters.Where(candidate =>
                    Math.Abs(GlyphWidth(candidate, typeface, size) - advance) < .08).ToArray());
                _obfuscationCandidates.Add(key, candidates);
            }

            text.Append(candidates.Length == 0 ? character : candidates[(seed * 17 + index * 13 + character) % candidates.Length]);
        }

        return text.ToString();
    }

    private double GlyphWidth(char character, Typeface typeface, double size) =>
        new FormattedText(character.ToString(), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            typeface, size, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip).WidthIncludingTrailingWhitespace;

    private void UpdateCornerClip(object sender, SizeChangedEventArgs e) => ApplyCornerClip();

    private void ApplyCornerClip()
    {
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : Height;
        Clip = new RectangleGeometry(new Rect(0, 0, width, height), CornerRadius.TopLeft, CornerRadius.TopLeft);
    }

    private static SolidColorBrush Brush(string color, double opacity, Color fallback)
    {
        var brush = new SolidColorBrush(ParseColor(color, fallback)) { Opacity = Math.Clamp(opacity, 0, 1) };
        brush.Freeze();
        return brush;
    }

    private static Color ParseColor(string color, Color fallback)
    {
        try { return (Color)ColorConverter.ConvertFromString(color); }
        catch (FormatException) { return fallback; }
        catch (NotSupportedException) { return fallback; }
    }
}
