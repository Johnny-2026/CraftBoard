using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using cn.johnny.CraftBoard.Core;

namespace cn.johnny.CraftBoard.Native;

/// <summary>Owns the widget's nonactivating HWND behavior without parenting it to Explorer.</summary>
public sealed class WindowController : IDisposable
{
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020;
    private const long WsExToolWindow = 0x00000080;
    private const long WsExAppWindow = 0x00040000;
    private const long WsExNoActivate = 0x08000000;
    private const long WsExTopmost = 0x00000008;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpHideWindow = 0x0080;
    private const int SettingsHotkeyId = 0x53B1;
    private const int LockHotkeyId = 0x53B2;
    private static readonly IntPtr HwndTopmost = new(-1);
    private static readonly IntPtr HwndNotTopmost = new(-2);

    private readonly Window _window;
    private readonly IntPtr _handle;
    private readonly HwndSource? _source;
    private readonly DispatcherTimer _poller;
    private readonly WinEventCallback _foregroundCallback;
    private IntPtr _foregroundHook;
    private Action? _openSettings;
    private Action? _toggleLock;
    private bool _settingsHotkeyRegistered;
    private bool _lockHotkeyRegistered;
    private bool _locked = true;
    private LayerMode _layer;
    private bool _desiredVisible;
    private bool _hasShown;
    private bool _effectiveVisible;
    private bool _updatingVisibility;
    private bool _disposed;
    private int _interactionDepth;
    private int _foregroundCheckQueued;
    private int _screenCheckQueued;

    public WindowController(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        _window = window;
        _window.Dispatcher.VerifyAccess();
        _window.ShowActivated = false;
        _window.ShowInTaskbar = false;
        _handle = new WindowInteropHelper(_window).EnsureHandle();
        _source = HwndSource.FromHwnd(_handle);
        _source?.AddHook(WindowProc);
        ApplyStyles();

        _foregroundCallback = OnForegroundChanged;
        // Do not skip our own process: the independent settings window must hide desktop mode too.
        _foregroundHook = SetWinEventHook(0x0003, 0x0003, IntPtr.Zero,
            _foregroundCallback, 0, 0, 0);
        _poller = new DispatcherTimer(DispatcherPriority.Background, _window.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(350)
        };
        _poller.Tick += PollVisibility;
        _poller.Start();
        _window.Closed += WindowClosed;
    }

    public string? HotkeyWarning { get; private set; }

    /// <summary>Fires when the native widget visibility changes, including desktop foreground changes.</summary>
    public event Action? EffectiveVisibilityChanged;

    public void Apply(bool locked, LayerMode layer, bool visible)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _window.Dispatcher.VerifyAccess();
        bool styleChanged = _locked != locked;
        _locked = locked;
        _layer = layer;
        _desiredVisible = visible;
        if (styleChanged)
            ApplyStyles();
        UpdateVisibility();
    }

    public void RegisterHotkeys(Action settings, Action toggleLock)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _window.Dispatcher.VerifyAccess();
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(toggleLock);
        UnregisterHotkeys();
        _openSettings = settings;
        _toggleLock = toggleLock;
        var warnings = new List<string>();
        const uint modifiers = 0x0001 | 0x0002 | 0x4000; // Alt, Control, no repeat.
        _settingsHotkeyRegistered = RegisterHotKey(_handle, SettingsHotkeyId, modifiers, 0x53);
        if (!_settingsHotkeyRegistered)
            warnings.Add("Ctrl+Alt+S 注册失败（可能已被其他程序占用）");
        _lockHotkeyRegistered = RegisterHotKey(_handle, LockHotkeyId, modifiers, 0x4C);
        if (!_lockHotkeyRegistered)
            warnings.Add("Ctrl+Alt+L 注册失败（可能已被其他程序占用）");
        HotkeyWarning = warnings.Count == 0 ? null : string.Join("；", warnings) + "。可继续使用托盘菜单。";
    }

    /// <summary>Moves an unlocked widget using the system move loop, preserving the foreground window.</summary>
    public void BeginMove() => BeginInteraction(0xF010 | 0x0002); // SC_MOVE | HTCAPTION.

    /// <summary>Resizes from the bottom-right corner using the system sizing loop.</summary>
    public void BeginResize() => BeginInteraction(0xF000 | 0x0008); // SC_SIZE | WMSZ_BOTTOMRIGHT.

    public void KeepOnScreen()
    {
        if (_disposed)
            return;
        _window.Dispatcher.VerifyAccess();
        if (!GetWindowRect(_handle, out NativeRect bounds))
            return;
        IntPtr monitor = MonitorFromWindow(_handle, 2); // MONITOR_DEFAULTTONEAREST.
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
            return;

        // App manifest uses PerMonitorV2. Keep all values in native monitor pixels; scaling the
        // virtual screen origin as WPF DIPs would corrupt negative/mixed-DPI monitor positions.
        int workWidth = info.Work.Right - info.Work.Left;
        int workHeight = info.Work.Bottom - info.Work.Top;
        if (workWidth <= 0 || workHeight <= 0)
            return;
        int width = Math.Clamp(bounds.Right - bounds.Left, 1, workWidth);
        int height = Math.Clamp(bounds.Bottom - bounds.Top, 1, workHeight);
        int left = Math.Clamp(bounds.Left, info.Work.Left, info.Work.Right - width);
        int top = Math.Clamp(bounds.Top, info.Work.Top, info.Work.Bottom - height);
        if (left != bounds.Left || top != bounds.Top ||
            width != bounds.Right - bounds.Left || height != bounds.Bottom - bounds.Top)
        {
            SetWindowPos(_handle, IntPtr.Zero, left, top, width, height,
                SwpNoActivate | SwpNoZOrder);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        if (!_window.Dispatcher.CheckAccess() && !_window.Dispatcher.HasShutdownStarted)
        {
            try
            {
                _window.Dispatcher.Invoke(Dispose);
                return;
            }
            catch (InvalidOperationException) { }
            catch (System.Threading.Tasks.TaskCanceledException) { }
        }

        _disposed = true;
        // Native resources are released even if the WPF source has already been destroyed.
        TryCleanup(() => _poller.Stop());
        TryCleanup(() => _poller.Tick -= PollVisibility);
        TryCleanup(() => _window.Closed -= WindowClosed);
        UnregisterHotkeys();
        if (_foregroundHook != IntPtr.Zero)
        {
            UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
        }
        TryCleanup(() => _source?.RemoveHook(WindowProc));
        _openSettings = null;
        _toggleLock = null;
        EffectiveVisibilityChanged = null;
        GC.KeepAlive(_foregroundCallback);
    }

    private void ApplyStyles()
    {
        long previous = GetWindowLongPtr(_handle, GwlExStyle).ToInt64();
        long style = (previous | WsExNoActivate | WsExToolWindow) & ~WsExAppWindow;
        style = _locked ? style | WsExTransparent : style & ~WsExTransparent;
        if (style == previous)
            return;
        Marshal.SetLastPInvokeError(0);
        IntPtr result = SetWindowLongPtr(_handle, GwlExStyle, new IntPtr(style));
        int error = Marshal.GetLastPInvokeError();
        if (result == IntPtr.Zero && error != 0)
            throw new Win32Exception(error, "无法设置计分板窗口样式。");
        SetWindowPos(_handle, IntPtr.Zero, 0, 0, 0, 0,
            SwpNoActivate | SwpNoZOrder | SwpNoMove | SwpNoSize | SwpFrameChanged);
    }

    private void UpdateVisibility()
    {
        if (_disposed || _updatingVisibility)
            return;
        _updatingVisibility = true;
        try
        {
            bool shouldShow = _desiredVisible &&
                (_layer == LayerMode.Topmost || IsDesktopForeground());
            if (shouldShow && !_hasShown)
            {
                // Show initializes WPF rendering. Its native positioning is additionally guarded
                // in WM_WINDOWPOSCHANGING before the HWND can ever become visible.
                _window.Show();
                _hasShown = true;
                ApplyStyles();
            }

            // Explorer's Show Desktop can minimize an existing tool window without clearing
            // WS_VISIBLE. SWP_SHOWWINDOW alone would leave that widget stuck minimized.
            if (shouldShow && IsIconic(_handle))
                ShowWindow(_handle, 4); // SW_SHOWNOACTIVATE; WINDOWPOS is guarded by our hook.
            bool isVisible = IsWindowVisible(_handle) && !IsIconic(_handle);
            bool isTopmost = (GetWindowLongPtr(_handle, GwlExStyle).ToInt64() & WsExTopmost) != 0;
            if (shouldShow && (!isVisible || !isTopmost))
            {
                // Desktop mode uses topmost only while the actual desktop is foreground.
                // HWND_BOTTOM can place the widget behind Explorer's wallpaper surface.
                SetWindowPos(_handle, HwndTopmost, 0, 0, 0, 0,
                    SwpNoActivate | SwpNoMove | SwpNoSize | SwpShowWindow);
            }
            else if (!shouldShow && (isVisible || isTopmost))
            {
                SetWindowPos(_handle, HwndNotTopmost, 0, 0, 0, 0,
                    SwpNoActivate | SwpNoMove | SwpNoSize | SwpHideWindow);
            }

            bool effectiveVisible = IsWindowVisible(_handle) && !IsIconic(_handle);
            if (_effectiveVisible != effectiveVisible)
            {
                _effectiveVisible = effectiveVisible;
                EffectiveVisibilityChanged?.Invoke();
            }
        }
        finally
        {
            _updatingVisibility = false;
        }
    }

    private bool IsDesktopForeground()
    {
        if (!_locked && _interactionDepth > 0)
            return true;
        IntPtr foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero)
            return false;
        if (!_locked && IsWidgetOwnedWindow(foreground))
            return true;
        IntPtr shell = GetShellWindow();
        if (shell != IntPtr.Zero && foreground == shell)
            return true;
        var name = new StringBuilder(128);
        GetClassName(foreground, name, name.Capacity);
        return name.ToString() is "Progman" or "WorkerW";
    }

    private bool IsWidgetOwnedWindow(IntPtr window)
    {
        for (int depth = 0; window != IntPtr.Zero && depth < 16; depth++)
        {
            if (window == _handle)
                return true;
            window = GetWindow(window, 4); // GW_OWNER; not the same-process settings window.
        }
        return false;
    }

    private void BeginInteraction(int command)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _window.Dispatcher.VerifyAccess();
        if (_locked || !IsWindowVisible(_handle))
            return;
        _interactionDepth++;
        try
        {
            ReleaseCapture();
            SendMessage(_handle, 0x0112, new IntPtr(command), IntPtr.Zero);
        }
        finally
        {
            _interactionDepth--;
            KeepOnScreen();
            UpdateVisibility();
        }
    }

    private IntPtr WindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (message)
        {
            case 0x0021: // WM_MOUSEACTIVATE. Receive unlocked input without changing foreground.
                handled = true;
                return new IntPtr(3); // MA_NOACTIVATE.
            case 0x0046: // WM_WINDOWPOSCHANGING: includes WPF bounds updates and system move loops.
                if (lParam != IntPtr.Zero)
                {
                    WindowPosition position = Marshal.PtrToStructure<WindowPosition>(lParam);
                    position.Flags |= SwpNoActivate;
                    Marshal.StructureToPtr(position, lParam, false);
                }
                break;
            case 0x0312: // WM_HOTKEY.
                if (wParam.ToInt64() == SettingsHotkeyId && _settingsHotkeyRegistered)
                {
                    handled = true;
                    _openSettings?.Invoke();
                }
                else if (wParam.ToInt64() == LockHotkeyId && _lockHotkeyRegistered)
                {
                    handled = true;
                    _toggleLock?.Invoke();
                }
                break;
            case 0x007E: // WM_DISPLAYCHANGE.
            case 0x02E0: // WM_DPICHANGED. Let WPF apply the suggested DPI rectangle first.
                QueueScreenRecovery();
                break;
            case 0x001A: // WM_SETTINGCHANGE / SPI_SETWORKAREA.
                if (wParam.ToInt64() == 0x002F)
                    QueueScreenRecovery();
                break;
        }
        return IntPtr.Zero;
    }

    private void OnForegroundChanged(IntPtr hook, uint eventType, IntPtr window,
        int objectId, int childId, uint thread, uint time)
    {
        if (_disposed || Interlocked.Exchange(ref _foregroundCheckQueued, 1) != 0)
            return;
        try
        {
            _window.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
            {
                Interlocked.Exchange(ref _foregroundCheckQueued, 0);
                UpdateVisibility();
            }));
        }
        catch (InvalidOperationException)
        {
            Interlocked.Exchange(ref _foregroundCheckQueued, 0);
        }
    }

    private void QueueScreenRecovery()
    {
        if (_disposed || Interlocked.Exchange(ref _screenCheckQueued, 1) != 0)
            return;
        try
        {
            _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                Interlocked.Exchange(ref _screenCheckQueued, 0);
                KeepOnScreen();
                UpdateVisibility();
            }));
        }
        catch (InvalidOperationException)
        {
            Interlocked.Exchange(ref _screenCheckQueued, 0);
        }
    }

    private void PollVisibility(object? sender, EventArgs args) => UpdateVisibility();
    private void WindowClosed(object? sender, EventArgs args) => Dispose();

    private void UnregisterHotkeys()
    {
        if (_settingsHotkeyRegistered)
            UnregisterHotKey(_handle, SettingsHotkeyId);
        if (_lockHotkeyRegistered)
            UnregisterHotKey(_handle, LockHotkeyId);
        _settingsHotkeyRegistered = false;
        _lockHotkeyRegistered = false;
    }

    private static void TryCleanup(Action cleanup)
    {
        try { cleanup(); }
        catch (Exception exception) { Debug.WriteLine(exception); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPosition
    {
        public IntPtr Window;
        public IntPtr InsertAfter;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public uint Flags;
    }

    private delegate void WinEventCallback(IntPtr hook, uint eventType, IntPtr window,
        int objectId, int childId, uint thread, uint time);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int maxCount);
    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module,
        WinEventCallback callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
}
