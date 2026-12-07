using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using cn.johnny.CraftBoard.Core;
using cn.johnny.CraftBoard.Services;

namespace cn.johnny.CraftBoard;

/// <summary>Edits the shared settings while keeping active text and caret positions intact.</summary>
public partial class SettingsWindow : Window
{
    private readonly WidgetSettings _settings;
    private readonly WeatherService _weatherService;
    private readonly StartupService _startupService = new();
    private readonly ScoreboardView _preview;
    private readonly HashSet<TextBox> _invalidEditors = new();
    private IReadOnlyDictionary<string, string> _previewValues = new Dictionary<string, string>();
    private TextBox? _lastEditor;
    private CancellationTokenSource? _citySearchCancellation;
    private int _searchGeneration;
    private bool _ready;
    private bool _suppress;
    private bool _allowClose;
    private bool _closed;
    private bool _fittedToWorkArea;
    private string _weatherStatus = string.Empty;

    public event EventHandler? SettingsChanged;
    public event EventHandler? WeatherRefreshRequested;
    public event EventHandler? ResetPositionRequested;
    public event EventHandler? VisibilityToggleRequested;
    public event EventHandler? LockToggleRequested;

    public SettingsWindow(WidgetSettings settings, WeatherService weatherService)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _weatherService = weatherService ?? throw new ArgumentNullException(nameof(weatherService));
        InitializeComponent();
        _preview = new ScoreboardView();
        PreviewHost.Content = _preview;
        _lastEditor = ContentEditor;
        _suppress = true;
        TitleEditor.Text = settings.Title;
        ContentEditor.Text = settings.Content;
        FontCombo.Text = settings.FontFamily;
        BackgroundColorEditor.Text = settings.BackgroundColor;
        ScoreColorEditor.Text = settings.ScoreColor;
        ShadowCheck.IsChecked = settings.TextShadow;
        ScoresCheck.IsChecked = settings.ShowScores;
        WeatherEnabledCheck.IsChecked = settings.WeatherEnabled;
        LayerCombo.SelectedIndex = settings.Layer == LayerMode.Desktop ? 1 : 0;
        LeftEditor.Text = Number(settings.Left);
        TopEditor.Text = Number(settings.Top);
        CitySearchEditor.Text = settings.WeatherCity;
        LeftEditor.MaxLength = 18;
        TopEditor.MaxLength = 18;
        SyncSliders();
        BuildColorPalette();
        FontCombo.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(Font_TextChanged));
        _suppress = false;
        _ready = true;
        Loaded += Window_Loaded;
        Activated += (_, _) => RefreshStartupSetting();
        SizeChanged += (_, _) => UpdateResponsiveLayout();
        ShowPage(0);
        UpdateContentCount();
        RefreshStartupSetting();
        RefreshPreview(_previewValues, true, string.Empty);
    }

    /// <summary>Updates only preview/status and idle geometry controls; never replaces an active editor.</summary>
    public void RefreshPreview(IReadOnlyDictionary<string, string> values, bool visible, string status)
    {
        if (_closed) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => RefreshPreview(values, visible, status)));
            return;
        }

        _previewValues = values;
        _weatherStatus = status;
        _preview.Update(_settings, values);
        _suppress = true;
        try
        {
            SyncSliders();
            SyncIdlePosition(LeftEditor, _settings.Left);
            SyncIdlePosition(TopEditor, _settings.Top);
            if (!LayerCombo.IsKeyboardFocusWithin && !LayerCombo.IsDropDownOpen)
                LayerCombo.SelectedIndex = _settings.Layer == LayerMode.Desktop ? 1 : 0;
            WeatherEnabledCheck.IsChecked = _settings.WeatherEnabled;
            ShadowCheck.IsChecked = _settings.TextShadow;
            ScoresCheck.IsChecked = _settings.ShowScores;
        }
        finally { _suppress = false; }

        PreviewDimensionsText.Text = $"{Number(_settings.Width)} × {Number(_settings.Height)}";
        PreviewStateText.Text = visible ? "已显示" : "已隐藏";
        PreviewStateDot.Fill = ResourceBrush(visible ? "AccentBrush" : "MutedBrush");
        PreviewStateText.Foreground = ResourceBrush(visible ? "AccentBrush" : "MutedBrush");
        RuntimeStatusText.Text = status;
        RuntimeStatusText.ToolTip = status;
        PreviewHintText.Text = !visible
            ? "计分板当前已隐藏。可在“显示与交互”中显示，也可使用通知区域菜单。"
            : _settings.Layer == LayerMode.Desktop
                ? "仅当前台为 Windows 桌面时显示；切换到其他应用会自动隐藏。"
                : _settings.Locked
                    ? "桌面计分板已锁定，鼠标可穿透。按 Ctrl + Alt + L 即可解锁。"
                    : "桌面计分板已同步。解锁时可在桌面拖动它，或从右下角调整大小。";
        LockButton.Content = _settings.Locked ? "已锁定 · 点击解锁" : "未锁定 · 点击锁定";
        LockButton.ToolTip = _settings.Locked ? "解锁后可拖动和调整大小" : "锁定后鼠标操作穿透计分板";
        VisibilityButton.Content = visible ? "隐藏桌面计分板" : "显示桌面计分板";
        UpdateLayerHint();
        UpdateWeatherSummary();
    }

    public void AllowClose() => _allowClose = true;

    private void RefreshStartupSetting()
    {
        if (!_ready || _closed) return;
        var readable = _startupService.TryRead(out var enabled, out var currentLocation, out var error);
        var previousSuppress = _suppress;
        _suppress = true;
        try { StartupCheck.IsChecked = readable ? enabled : null; }
        finally { _suppress = previousSuppress; }
        StartupCheck.IsEnabled = readable;
        StartupStatusText.Text = !readable ? error ?? "无法读取开机启动项，请重新打开设置后重试。"
            : !enabled ? "已关闭。开启后会在登录时后台启动，只显示计分板，不弹出设置。"
            : currentLocation ? "已为当前用户注册。登录后会在后台启动，不弹出设置窗口。"
            : "已有其他位置的启动项。关闭后重新开启，可改为当前程序路径。";
        StartupStatusText.Foreground = ResourceBrush(readable ? "MutedBrush" : "ErrorBrush");
    }

    private void Startup_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _suppress) return;
        var success = _startupService.TrySetEnabled(StartupCheck.IsChecked == true, out var error);
        RefreshStartupSetting();
        if (!success)
        {
            StartupStatusText.Text = error ?? "开机启动设置未能保存，请重试。";
            StartupStatusText.Foreground = ResourceBrush("ErrorBrush");
        }
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_fittedToWorkArea) return;
        _fittedToWorkArea = true;
        var area = SystemParameters.WorkArea;
        var availableWidth = Math.Max(320, area.Width - 24);
        var availableHeight = Math.Max(320, area.Height - 24);
        MinWidth = Math.Min(MinWidth, availableWidth);
        MinHeight = Math.Min(MinHeight, availableHeight);
        var resized = Width > availableWidth || Height > availableHeight;
        Width = Math.Min(Width, availableWidth);
        Height = Math.Min(Height, availableHeight);
        if (resized)
        {
            Left = area.Left + (area.Width - Width) / 2;
            Top = area.Top + (area.Height - Height) / 2;
        }
        UpdateResponsiveLayout();
    }

    private void UpdateResponsiveLayout()
    {
        var compact = ActualWidth < 850;
        PreviewCard.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        PreviewColumn.Width = new GridLength(compact ? 0 : ActualWidth < 1020 ? 270 : 320);
        PreviewGapColumn.Width = new GridLength(compact ? 0 : ActualWidth < 1020 ? 18 : 26);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            CancelCitySearch();
            Hide();
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        CancelCitySearch();
        base.OnClosed(e);
    }

    private void Navigation_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not RadioButton { Tag: string tag }
            || !int.TryParse(tag, out var page)) return;
        ShowPage(page);
    }

    private void ShowPage(int page)
    {
        ContentPage.Visibility = page == 0 ? Visibility.Visible : Visibility.Collapsed;
        AppearancePage.Visibility = page == 1 ? Visibility.Visible : Visibility.Collapsed;
        DisplayPage.Visibility = page == 2 ? Visibility.Visible : Visibility.Collapsed;
        WeatherPage.Visibility = page == 3 ? Visibility.Visible : Visibility.Collapsed;
        EditorScroll.ScrollToTop();
    }

    private void Editor_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox editor) _lastEditor = editor;
    }

    private void Content_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _suppress) return;
        _settings.Title = TitleEditor.Text;
        _settings.Content = ContentEditor.Text;
        UpdateContentCount();
        SignalChange();
    }

    private void UpdateContentCount()
    {
        var text = ContentEditor.Text;
        var lines = 1;
        foreach (var character in text)
            if (character == '\n') lines++;
        ContentCountText.Text = $"{lines} 行 · {text.Length} 字符";
    }

    private void BuildColorPalette()
    {
        (string Code, string Color, string Name)[] colors =
        {
            ("0", "#000000", "黑色"), ("1", "#0000AA", "深蓝"), ("2", "#00AA00", "深绿"), ("3", "#00AAAA", "深青"),
            ("4", "#AA0000", "深红"), ("5", "#AA00AA", "紫色"), ("6", "#FFAA00", "金色"), ("7", "#AAAAAA", "灰色"),
            ("8", "#555555", "深灰"), ("9", "#5555FF", "蓝色"), ("a", "#55FF55", "绿色"), ("b", "#55FFFF", "青色"),
            ("c", "#FF5555", "红色"), ("d", "#FF55FF", "粉色"), ("e", "#FFFF55", "黄色"), ("f", "#FFFFFF", "白色")
        };
        foreach (var color in colors)
        {
            var button = new Button
            {
                Tag = "&" + color.Code,
                Width = 22,
                Height = 22,
                MinHeight = 22,
                Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 7, 7),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color.Color)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(112, 112, 112)),
                ToolTip = $"{color.Name} · &{color.Code}"
            };
            System.Windows.Automation.AutomationProperties.SetName(button, $"插入{color.Name}颜色代码 &{color.Code}");
            button.Click += Insert_Click;
            ColorPalette.Children.Add(button);
        }
    }

    private void Insert_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string code }) return;
        var editor = _lastEditor ?? ContentEditor;
        var available = editor.MaxLength - (editor.Text.Length - editor.SelectionLength);
        if (available < code.Length) return;
        var start = editor.SelectionStart;
        editor.Focus();
        editor.SelectedText = code;
        editor.CaretIndex = start + code.Length;
        editor.SelectionLength = 0;
    }

    private void Appearance_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready || _suppress || sender is not Slider { Tag: string property }) return;
        var value = property is "Opacity" or "BackgroundOpacity" ? Math.Round(e.NewValue, 2) : Math.Round(e.NewValue);
        switch (property)
        {
            case "Width": _settings.Width = value; break;
            case "Height": _settings.Height = value; break;
            case "FontSize": _settings.FontSize = value; break;
            case "LineSpacing": _settings.LineSpacing = value; break;
            case "Opacity": _settings.Opacity = value; break;
            case "BackgroundOpacity": _settings.BackgroundOpacity = value; break;
            case "CornerRadius": _settings.CornerRadius = value; break;
        }
        UpdateAppearanceLabels();
        SignalChange();
    }

    private void SyncSliders()
    {
        SyncSlider(WidthSlider, _settings.Width);
        SyncSlider(HeightSlider, _settings.Height);
        SyncSlider(FontSizeSlider, _settings.FontSize);
        SyncSlider(LineSpacingSlider, _settings.LineSpacing);
        SyncSlider(OpacitySlider, _settings.Opacity);
        SyncSlider(BackgroundOpacitySlider, _settings.BackgroundOpacity);
        SyncSlider(RadiusSlider, _settings.CornerRadius);
        UpdateAppearanceLabels();
    }

    private static void SyncSlider(Slider slider, double value)
    {
        if (!slider.IsMouseCaptureWithin && !slider.IsKeyboardFocusWithin)
            slider.Value = Math.Clamp(value, slider.Minimum, slider.Maximum);
    }

    private void UpdateAppearanceLabels()
    {
        WidthValueText.Text = Number(_settings.Width) + " DIP";
        HeightValueText.Text = Number(_settings.Height) + " DIP";
        FontSizeValueText.Text = Number(_settings.FontSize) + " DIP";
        LineSpacingValueText.Text = Number(_settings.LineSpacing) + " DIP";
        OpacityValueText.Text = _settings.Opacity.ToString("P0", CultureInfo.CurrentCulture);
        BackgroundOpacityValueText.Text = _settings.BackgroundOpacity.ToString("P0", CultureInfo.CurrentCulture);
        RadiusValueText.Text = Number(_settings.CornerRadius) + " DIP";
    }

    private void Font_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _suppress || FontCombo.SelectedItem is not ComboBoxItem { Content: string font }) return;
        ApplyFont(font);
    }

    private void Font_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _suppress || e.OriginalSource is not TextBox editor) return;
        ApplyFont(editor.Text);
    }

    private void Font_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_ready && !_suppress) ApplyFont(FontCombo.Text);
    }

    private void ApplyFont(string font)
    {
        font = font.Trim();
        if (font.Length is 0 or > 128 || _settings.FontFamily == font) return;
        foreach (var character in font)
            if (char.IsControl(character)) return;
        _settings.FontFamily = font;
        SignalChange();
    }

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _suppress) return;
        _settings.TextShadow = ShadowCheck.IsChecked == true;
        _settings.ShowScores = ScoresCheck.IsChecked == true;
        SignalChange();
    }

    private void Color_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _suppress || sender is not TextBox editor) return;
        var valid = IsHexColor(editor.Text);
        SetEditorValid(editor, valid);
        var allValid = IsHexColor(BackgroundColorEditor.Text) && IsHexColor(ScoreColorEditor.Text);
        ColorValidationText.Text = allValid ? "输入 #RRGGBB 格式，例如 #101216。" : "请输入完整的 #RRGGBB 颜色；当前预览保留上次有效颜色。";
        ColorValidationText.Foreground = ResourceBrush(allValid ? "MutedBrush" : "ErrorBrush");
        if (!valid) return;
        if (ReferenceEquals(editor, BackgroundColorEditor)) _settings.BackgroundColor = editor.Text.ToUpperInvariant();
        else _settings.ScoreColor = editor.Text.ToUpperInvariant();
        SignalChange();
    }

    private static bool IsHexColor(string text)
    {
        if (text.Length != 7 || text[0] != '#') return false;
        for (var index = 1; index < text.Length; index++)
            if (!Uri.IsHexDigit(text[index])) return false;
        return true;
    }

    private void Position_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _suppress || sender is not TextBox editor) return;
        var valid = TryCoordinate(editor.Text, out var value);
        SetEditorValid(editor, valid);
        var allValid = TryCoordinate(LeftEditor.Text, out _) && TryCoordinate(TopEditor.Text, out _);
        PositionValidationText.Text = allValid
            ? "坐标以屏幕左上角为原点，单位为 DIP。"
            : "请输入 -100000 至 100000 之间的有效数字。";
        PositionValidationText.Foreground = ResourceBrush(allValid ? "MutedBrush" : "ErrorBrush");
        if (!valid) return;
        if (ReferenceEquals(editor, LeftEditor)) _settings.Left = value;
        else _settings.Top = value;
        SignalChange();
    }

    private static bool TryCoordinate(string text, out double value) =>
        (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
         || double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
        && double.IsFinite(value) && value is >= -100000 and <= 100000;

    private void SetEditorValid(TextBox editor, bool valid)
    {
        if (valid) _invalidEditors.Remove(editor);
        else _invalidEditors.Add(editor);
        editor.BorderBrush = ResourceBrush(valid ? "BorderBrush" : "ErrorBrush");
        System.Windows.Automation.AutomationProperties.SetHelpText(editor, valid ? string.Empty : "输入值无效，请检查格式。");
    }

    private void SyncIdlePosition(TextBox editor, double value)
    {
        if (!editor.IsKeyboardFocusWithin && !_invalidEditors.Contains(editor))
        {
            var text = Number(value);
            if (editor.Text != text) editor.Text = text;
        }
    }

    private void Layer_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _suppress) return;
        _settings.Layer = LayerCombo.SelectedIndex == 1 ? LayerMode.Desktop : LayerMode.Topmost;
        UpdateLayerHint();
        SignalChange();
    }

    private void UpdateLayerHint() => LayerHintText.Text = _settings.Layer == LayerMode.Desktop
        ? "当前台为桌面时显示；打开其他应用后自动隐藏。返回桌面即可再次看到。"
        : "显示在普通应用和窗口化游戏上方。计分板不会主动获取焦点；独占全屏游戏可能遮挡它。";

    private void Lock_Click(object sender, RoutedEventArgs e) => LockToggleRequested?.Invoke(this, EventArgs.Empty);
    private void Visibility_Click(object sender, RoutedEventArgs e) => VisibilityToggleRequested?.Invoke(this, EventArgs.Empty);
    private void ResetPosition_Click(object sender, RoutedEventArgs e)
    {
        _invalidEditors.Remove(LeftEditor);
        _invalidEditors.Remove(TopEditor);
        LeftEditor.BorderBrush = ResourceBrush("BorderBrush");
        TopEditor.BorderBrush = ResourceBrush("BorderBrush");
        PositionValidationText.Text = "坐标以屏幕左上角为原点，单位为 DIP。";
        PositionValidationText.Foreground = ResourceBrush("MutedBrush");
        ResetPositionRequested?.Invoke(this, EventArgs.Empty);
    }

    private void WeatherEnabled_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _suppress) return;
        _settings.WeatherEnabled = WeatherEnabledCheck.IsChecked == true;
        UpdateWeatherSummary();
        SignalChange();
        if (_settings.WeatherEnabled) WeatherRefreshRequested?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateWeatherSummary()
    {
        SelectedCityText.Text = _settings.WeatherCity;
        var latitude = Math.Abs(_settings.WeatherLatitude).ToString("0.####", CultureInfo.InvariantCulture);
        var longitude = Math.Abs(_settings.WeatherLongitude).ToString("0.####", CultureInfo.InvariantCulture);
        CoordinatesText.Text = $"{latitude}° {(_settings.WeatherLatitude < 0 ? "S" : "N")}  /  {longitude}° {(_settings.WeatherLongitude < 0 ? "W" : "E")}";
        WeatherRefreshButton.IsEnabled = _settings.WeatherEnabled;
        WeatherTemperatureText.Text = _settings.WeatherEnabled && _previewValues.TryGetValue("temperature", out var temperature) ? temperature : "--°C";
        WeatherDescriptionText.Text = _settings.WeatherEnabled && _previewValues.TryGetValue("weather", out var weather) ? weather : "天气未启用";
        WeatherStatusText.Text = !_settings.WeatherEnabled ? "开启后即可在计分板中显示天气和气温。"
            : string.IsNullOrWhiteSpace(_weatherStatus) ? "等待天气数据；你也可以点击刷新。" : _weatherStatus;
    }

    private void CitySearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _suppress) return;
        CancelCitySearch();
        CityResultsList.ItemsSource = null;
        CityResultsList.Visibility = Visibility.Collapsed;
        CitySearchStatusText.Text = "输入城市名称，搜索后从结果中选择。";
        CitySearchStatusText.Foreground = ResourceBrush("MutedBrush");
    }

    private void CitySearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        SearchCities();
    }

    private void CitySearch_Click(object sender, RoutedEventArgs e) => SearchCities();

    private async void SearchCities()
    {
        var query = CitySearchEditor.Text.Trim();
        CancelCitySearch();
        if (query.Length == 0)
        {
            CitySearchStatusText.Text = "请先输入城市名称。";
            CitySearchEditor.Focus();
            return;
        }
        var generation = ++_searchGeneration;
        var cancellation = new CancellationTokenSource();
        _citySearchCancellation = cancellation;
        CitySearchButton.IsEnabled = false;
        CitySearchButton.Content = "搜索中…";
        CitySearchStatusText.Text = "正在查找城市…";
        CitySearchStatusText.Foreground = ResourceBrush("MutedBrush");
        CityResultsList.Visibility = Visibility.Collapsed;
        try
        {
            var cities = await _weatherService.SearchCitiesAsync(query, cancellation.Token);
            if (_closed || generation != _searchGeneration || cancellation.IsCancellationRequested) return;
            CityResultsList.ItemsSource = cities;
            CityResultsList.Visibility = cities.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            CitySearchStatusText.Text = cities.Count > 0
                ? $"找到 {cities.Count} 个城市，点击选择。"
                : "未找到城市或服务暂不可用；请尝试城市的英文名，或稍后重试。";
            CitySearchStatusText.Foreground = ResourceBrush(cities.Count > 0 ? "MutedBrush" : "ErrorBrush");
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!_closed && generation == _searchGeneration)
            {
                CitySearchStatusText.Text = "城市搜索暂不可用，请检查网络后重试。";
                CitySearchStatusText.Foreground = ResourceBrush("ErrorBrush");
            }
        }
        finally
        {
            if (ReferenceEquals(_citySearchCancellation, cancellation)) _citySearchCancellation = null;
            cancellation.Dispose();
            if (!_closed && generation == _searchGeneration)
            {
                CitySearchButton.IsEnabled = true;
                CitySearchButton.Content = "搜索";
            }
        }
    }

    private void CancelCitySearch()
    {
        _searchGeneration++;
        _citySearchCancellation?.Cancel();
        _citySearchCancellation = null;
        if (!_ready || _closed) return;
        CitySearchButton.IsEnabled = true;
        CitySearchButton.Content = "搜索";
    }

    private void CityResults_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _suppress || CityResultsList.SelectedItem is not GeoCity city) return;
        _settings.WeatherCity = city.Name;
        _settings.WeatherLatitude = city.Latitude;
        _settings.WeatherLongitude = city.Longitude;
        _settings.WeatherEnabled = true;
        _suppress = true;
        WeatherEnabledCheck.IsChecked = true;
        _suppress = false;
        CitySearchStatusText.Text = "已选择 " + city;
        CitySearchStatusText.Foreground = ResourceBrush("AccentBrush");
        CityResultsList.Visibility = Visibility.Collapsed;
        UpdateWeatherSummary();
        SignalChange();
        WeatherRefreshRequested?.Invoke(this, EventArgs.Empty);
    }

    private void WeatherRefresh_Click(object sender, RoutedEventArgs e)
    {
        WeatherStatusText.Text = "正在刷新天气…";
        WeatherRefreshRequested?.Invoke(this, EventArgs.Empty);
    }

    private void SignalChange()
    {
        _preview.Update(_settings, _previewValues);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private Brush ResourceBrush(string key) => (Brush)FindResource(key);
    private static string Number(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);
}
