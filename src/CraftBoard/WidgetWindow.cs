using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using cn.johnny.CraftBoard.Core;
using cn.johnny.CraftBoard.Native;

namespace cn.johnny.CraftBoard;

/// <summary>A nonactivating desktop surface; the settings window is deliberately independent.</summary>
public sealed class WidgetWindow : Window
{
    private static readonly Brush InputSurface = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
    private readonly ScoreboardView _board = new();
    private readonly Grid _surface = new() { Background = InputSurface, ClipToBounds = true };
    private readonly Border _resizeGrip;
    private readonly ContextMenu _menu;
    private readonly MenuItem _lockMenu;
    private bool _applying;
    private bool _hasApplied;
    private bool _locked;
    private bool _isInteracting;

    public WidgetWindow()
    {
        Title = "CraftBoard 小组件";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        // The native SC_SIZE loop needs a sizing style; WindowStyle.None keeps the surface frameless.
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        MinWidth = 140;
        MinHeight = 90;
        MaxWidth = 2560;
        MaxHeight = 1800;
        UseLayoutRounding = true;

        _surface.Children.Add(_board);
        _resizeGrip = CreateResizeGrip();
        _surface.Children.Add(_resizeGrip);
        Content = _surface;

        _menu = new ContextMenu
        {
            Background = new SolidColorBrush(Color.FromRgb(25, 30, 36)),
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(52, 61, 72)),
            BorderThickness = new Thickness(1)
        };
        var settingsMenu = new MenuItem { Header = "打开设置" };
        settingsMenu.Click += (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty);
        _lockMenu = new MenuItem { Header = "锁定小组件", IsCheckable = true };
        _lockMenu.Click += (_, _) => LockRequested?.Invoke(this, EventArgs.Empty);
        _menu.Items.Add(settingsMenu);
        _menu.Items.Add(new Separator());
        _menu.Items.Add(_lockMenu);

        Controller = new WindowController(this);
        _surface.MouseLeftButtonDown += MoveWidget;
        _resizeGrip.MouseLeftButtonDown += ResizeWidget;
        LocationChanged += (_, _) => OnGeometryChanged();
        SizeChanged += (_, args) =>
        {
            if (_hasApplied && !_applying)
            {
                _board.Width = args.NewSize.Width;
                _board.Height = args.NewSize.Height;
                OnGeometryChanged();
            }
        };
        Closed += (_, _) => Controller.Dispose();
    }

    public WindowController Controller { get; }
    public event EventHandler? GeometryChanged;
    public event EventHandler? SettingsRequested;
    public event EventHandler? LockRequested;

    public void ApplySettings(WidgetSettings settings, IReadOnlyDictionary<string, string>? values = null, bool visible = true)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _applying = true;
        try
        {
            _locked = settings.Locked;
            _board.Update(settings, values);
            if (_isInteracting)
            {
                _board.Width = ActualWidth;
                _board.Height = ActualHeight;
            }
            else
            {
                if (!CloseEnough(Width, settings.Width)) Width = settings.Width;
                if (!CloseEnough(Height, settings.Height)) Height = settings.Height;
                if (!CloseEnough(Left, settings.Left)) Left = settings.Left;
                if (!CloseEnough(Top, settings.Top)) Top = settings.Top;
            }

            _resizeGrip.Visibility = settings.Locked ? Visibility.Collapsed : Visibility.Visible;
            _surface.Background = settings.Locked ? Brushes.Transparent : InputSurface;
            _surface.ContextMenu = settings.Locked ? null : _menu;
            _surface.Cursor = settings.Locked ? Cursors.Arrow : Cursors.SizeAll;
            _surface.ToolTip = settings.Locked ? null : "拖动移动 · 右下角调整大小 · 右键打开设置";
            _lockMenu.IsChecked = settings.Locked;
            _hasApplied = true;
            if (!_isInteracting) Controller.Apply(settings.Locked, settings.Layer, visible);
        }
        finally { _applying = false; }
    }

    private void MoveWidget(object sender, MouseButtonEventArgs e)
    {
        if (_locked || e.ChangedButton != MouseButton.Left) return;
        e.Handled = true;
        Interact(Controller.BeginMove);
    }

    private void ResizeWidget(object sender, MouseButtonEventArgs e)
    {
        if (_locked || e.ChangedButton != MouseButton.Left) return;
        e.Handled = true;
        Interact(Controller.BeginResize);
    }

    private void Interact(Action interaction)
    {
        _isInteracting = true;
        try { interaction(); }
        finally
        {
            _isInteracting = false;
            OnGeometryChanged();
        }
    }

    private void OnGeometryChanged()
    {
        if (_hasApplied && !_applying) GeometryChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool CloseEnough(double actual, double expected) =>
        double.IsFinite(actual) && Math.Abs(actual - expected) < .1;

    private static Border CreateResizeGrip()
    {
        var drawing = new Canvas { Width = 22, Height = 22, IsHitTestVisible = false };
        for (var offset = 0; offset < 3; offset++)
        {
            drawing.Children.Add(new Line
            {
                X1 = 9 + offset * 4,
                Y1 = 20,
                X2 = 20,
                Y2 = 9 + offset * 4,
                Stroke = new SolidColorBrush(Color.FromArgb(150, 220, 229, 239)),
                StrokeThickness = 1
            });
        }

        return new Border
        {
            Width = 28,
            Height = 28,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = InputSurface,
            Cursor = Cursors.SizeNWSE,
            ToolTip = "拖动调整宽度和高度",
            Child = drawing
        };
    }
}
