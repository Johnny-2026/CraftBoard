using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using cn.johnny.CraftBoard.Core;
using cn.johnny.CraftBoard.Services;
using Forms = System.Windows.Forms;

namespace cn.johnny.CraftBoard;

public partial class App : Application
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
    private SettingsStore _store = null!;
    private WidgetSettings _settings = null!;
    private WidgetWindow _widget = null!;
    private SettingsWindow? _editor;
    private readonly WeatherService _weather = new();
    private Forms.NotifyIcon? _tray;
    private Forms.ToolStripMenuItem? _lockItem;
    private Forms.ToolStripMenuItem? _visibleItem;
    private DispatcherTimer? _clock;
    private DispatcherTimer? _saveTimer;
    private Mutex? _instance;
    private bool _ownsMutex;
    private EventWaitHandle? _showSignal;
    private RegisteredWaitHandle? _signalRegistration;
    private CancellationTokenSource? _weatherCancellation;
    private string _weatherKey = "";
    private string _weatherStatus = "天气未启用";
    private string _saveStatus = "所有更改自动保存";
    private DateTime _nextWeatherUpdate = DateTime.MinValue;
    private bool _weatherBusy;
    private bool _visible = true;
    private bool _exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            SetCurrentProcessExplicitAppUserModelID("cn.johnny.CraftBoard");
            var dataDirectory = Argument(e.Args, "--data-dir");
            var suffix = dataDirectory is null ? "" : "." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataDirectory))))[..12];
            var identity = "Local\\cn.johnny.CraftBoard" + suffix;
            _instance = new Mutex(true, identity, out _ownsMutex);
            if (!_ownsMutex)
            {
                if (Array.IndexOf(e.Args, "--background") < 0)
                {
                    try { using var signal = EventWaitHandle.OpenExisting(identity + ".Show"); signal.Set(); }
                    catch (WaitHandleCannotBeOpenedException) { }
                }
                Shutdown();
                return;
            }

            _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, identity + ".Show");
            _signalRegistration = ThreadPool.RegisterWaitForSingleObject(_showSignal, (_, _) => Dispatcher.BeginInvoke(new Action(ShowSettings)), null, Timeout.Infinite, false);
            _store = new SettingsStore(dataDirectory);
            _settings = _store.Load();
            if (_store.LastError is not null) _saveStatus = _store.LastError;
            _values["city"] = _settings.WeatherCity;
            _values["weather"] = _settings.WeatherEnabled ? "正在获取" : "未启用";
            _values["temperature"] = "--°C";

            _widget = new WidgetWindow();
            _widget.GeometryChanged += (_, _) =>
            {
                _settings.Left = _widget.Left;
                _settings.Top = _widget.Top;
                _settings.Width = _widget.Width;
                _settings.Height = _widget.Height;
                QueueSave();
            };
            _widget.SettingsRequested += (_, _) => ShowSettings();
            _widget.LockRequested += (_, _) => ToggleLock();
            _widget.ApplySettings(_settings, _values, _visible);
            _widget.Controller.KeepOnScreen();
            _widget.Controller.RegisterHotkeys(ShowSettings, ToggleLock);
            CreateTray();

            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
            _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); Save(); };
            _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _clock.Tick += (_, _) =>
            {
                Render();
                if (!_weatherBusy && DateTime.UtcNow >= _nextWeatherUpdate) _ = UpdateWeatherAsync(false);
            };
            _clock.Start();
            DispatcherUnhandledException += (_, exception) =>
            {
                WriteError(exception.Exception);
                exception.Handled = true;
                _saveStatus = "发生错误，详情已记录到本地日志";
                _tray?.ShowBalloonTip(4000, "CraftBoard", "操作未完成，请重新打开设置。错误详情已记录。", Forms.ToolTipIcon.Warning);
            };
            if (Array.IndexOf(e.Args, "--background") < 0) ShowSettings();
            _ = UpdateWeatherAsync(false);
        }
        catch (Exception exception)
        {
            WriteError(exception);
            MessageBox.Show("CraftBoard 无法启动：\n" + exception.Message, "CraftBoard", MessageBoxButton.OK, MessageBoxImage.Error);
            ExitApplication();
        }
    }

    private static string? Argument(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        Save();
        base.OnSessionEnding(e);
    }

    private void ShowSettings()
    {
        if (_exiting || _settings is null) return;
        if (_editor is null)
        {
            _editor = new SettingsWindow(_settings, _weather);
            _editor.SettingsChanged += (_, _) =>
            {
                QueueSave();
                Render();
                _ = UpdateWeatherAsync(false);
            };
            _editor.LockToggleRequested += (_, _) => ToggleLock();
            _editor.VisibilityToggleRequested += (_, _) => ToggleVisible();
            _editor.WeatherRefreshRequested += (_, _) => _ = UpdateWeatherAsync(true);
            _editor.ResetPositionRequested += (_, _) =>
            {
                _settings.Left = SystemParameters.WorkArea.Right - _settings.Width - 32;
                _settings.Top = SystemParameters.WorkArea.Top + 80;
                Render();
                _widget.Controller.KeepOnScreen();
                QueueSave();
            };
        }
        Render();
        _editor.Show();
        if (_editor.WindowState == WindowState.Minimized) _editor.WindowState = WindowState.Normal;
        _editor.Activate(); // Explicit user action opens the independent settings window.
    }

    private void Render()
    {
        if (_exiting || _widget is null) return;
        _values["city"] = _settings.WeatherCity;
        _widget.ApplySettings(_settings, _values, _visible);
        var warning = _widget.Controller.HotkeyWarning;
        var status = _saveStatus + "  ·  " + _weatherStatus;
        if (!string.IsNullOrWhiteSpace(warning)) status += "  ·  " + warning;
        _editor?.RefreshPreview(_values, _visible, status);
        if (_lockItem is not null)
        {
            _lockItem.Text = _settings.Locked ? "解锁计分板    Ctrl+Alt+L" : "锁定计分板    Ctrl+Alt+L";
            _lockItem.Checked = _settings.Locked;
        }
        if (_visibleItem is not null) _visibleItem.Text = _visible ? "隐藏计分板" : "显示计分板";
    }

    private void ToggleLock()
    {
        _settings.Locked = !_settings.Locked;
        QueueSave();
        Render();
    }

    private void ToggleVisible()
    {
        _visible = !_visible;
        Render();
    }

    private void QueueSave()
    {
        if (_exiting || _saveTimer is null) return;
        _saveStatus = "正在保存…";
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void Save()
    {
        if (_settings is null || _store is null) return;
        try
        {
            _store.Save(_settings);
            _saveStatus = _store.LastError is null ? "所有更改已保存" : "保存失败，请检查用户目录写入权限";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _saveStatus = "保存失败，请检查用户目录写入权限";
            WriteError(exception);
        }
    }

    private async Task UpdateWeatherAsync(bool force)
    {
        if (_exiting) return;
        var key = _settings.WeatherEnabled + ":" + _settings.WeatherLatitude.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + ":" + _settings.WeatherLongitude.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        if (key != _weatherKey)
        {
            _weatherKey = key;
            _weatherCancellation?.Cancel();
            _weatherBusy = false;
            _nextWeatherUpdate = DateTime.MinValue;
            _values["weather"] = _settings.WeatherEnabled ? "正在获取" : "未启用";
            _values["temperature"] = "--°C";
        }
        if (!_settings.WeatherEnabled)
        {
            _weatherStatus = "天气未启用";
            _nextWeatherUpdate = DateTime.MaxValue;
            Render();
            return;
        }
        if (_weatherBusy || (!force && DateTime.UtcNow < _nextWeatherUpdate)) return;
        _weatherCancellation?.Dispose();
        var cancellation = _weatherCancellation = new CancellationTokenSource();
        var requestKey = key;
        _weatherBusy = true;
        _weatherStatus = "正在更新天气…";
        try
        {
            var snapshot = await _weather.GetWeatherAsync(_settings.WeatherLatitude, _settings.WeatherLongitude, force, cancellation.Token);
            if (_exiting || cancellation.IsCancellationRequested || requestKey != _weatherKey) return;
            _values["weather"] = snapshot.Weather;
            _values["temperature"] = snapshot.Temperature;
            _weatherStatus = snapshot.Error is null ? "天气更新于 " + snapshot.UpdatedAt.ToLocalTime().ToString("HH:mm") : "天气暂不可用，稍后自动重试";
            _nextWeatherUpdate = DateTime.UtcNow.AddMinutes(snapshot.Error is null ? 15 : 2);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (requestKey == _weatherKey)
            {
                _weatherStatus = "天气暂不可用，稍后自动重试";
                _nextWeatherUpdate = DateTime.UtcNow.AddMinutes(2);
            }
            WriteError(exception);
        }
        finally
        {
            if (ReferenceEquals(cancellation, _weatherCancellation)) _weatherBusy = false;
            if (!_exiting) Render();
        }
    }

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开设置    Ctrl+Alt+S", null, (_, _) => ShowSettings());
        menu.Items.Add(new Forms.ToolStripSeparator());
        _lockItem = new Forms.ToolStripMenuItem("锁定计分板", null, (_, _) => ToggleLock());
        _visibleItem = new Forms.ToolStripMenuItem("隐藏计分板", null, (_, _) => ToggleVisible());
        menu.Items.Add(_lockItem);
        menu.Items.Add(_visibleItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出 CraftBoard", null, (_, _) => ExitApplication());
        _tray = new Forms.NotifyIcon { Text = "CraftBoard · 桌面计分板", Icon = CreateIcon(), ContextMenuStrip = menu, Visible = true };
        _tray.DoubleClick += (_, _) => ShowSettings();
    }

    private static Icon CreateIcon()
    {
        using var bitmap = new Bitmap(32, 32);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var top = new SolidBrush(Color.FromArgb(245, 245, 245));
        using var left = new SolidBrush(Color.FromArgb(180, 180, 180));
        using var right = new SolidBrush(Color.FromArgb(110, 110, 110));
        graphics.FillPolygon(top, new[] { new System.Drawing.Point(16, 2), new System.Drawing.Point(29, 9), new System.Drawing.Point(16, 16), new System.Drawing.Point(3, 9) });
        graphics.FillPolygon(left, new[] { new System.Drawing.Point(3, 10), new System.Drawing.Point(15, 17), new System.Drawing.Point(15, 30), new System.Drawing.Point(3, 23) });
        graphics.FillPolygon(right, new[] { new System.Drawing.Point(17, 17), new System.Drawing.Point(29, 10), new System.Drawing.Point(29, 23), new System.Drawing.Point(17, 30) });
        var handle = bitmap.GetHicon();
        try { using var icon = Icon.FromHandle(handle); return (Icon)icon.Clone(); }
        finally { DestroyIcon(handle); }
    }

    private void ExitApplication()
    {
        if (_exiting) return;
        _exiting = true;
        _clock?.Stop();
        _saveTimer?.Stop();
        Save();
        _weatherCancellation?.Cancel();
        _signalRegistration?.Unregister(null);
        _showSignal?.Dispose();
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Icon?.Dispose();
            _tray.ContextMenuStrip?.Dispose();
            _tray.Dispose();
        }
        _editor?.AllowClose();
        _editor?.Close();
        _widget?.Controller.Dispose();
        _widget?.Close();
        _weather.Dispose();
        if (_ownsMutex) { _instance?.ReleaseMutex(); _ownsMutex = false; }
        _instance?.Dispose();
        Shutdown();
    }

    private static void WriteError(Exception exception)
    {
        try
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CraftBoard");
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, "error.log"), DateTimeOffset.Now + Environment.NewLine + exception + Environment.NewLine);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
}
