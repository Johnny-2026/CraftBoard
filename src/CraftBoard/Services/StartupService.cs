using System;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace cn.johnny.CraftBoard.Services;

/// <summary>Registers only this user's explicit choice; JSON settings do not override Windows.</summary>
public sealed class StartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "cn.johnny.CraftBoard";

    public bool TryRead(out bool enabled, out bool currentLocation, out string? error)
    {
        enabled = false;
        currentLocation = false;
        error = null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var value = key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            // A stale registration must still be removable after the portable application is moved.
            enabled = value is not null;
            currentLocation = value is string command && TryBuildCommand(out var expected, out _)
                && string.Equals(command, expected, StringComparison.OrdinalIgnoreCase);
            return true;
        }
        catch (Exception exception) when (IsRegistryFailure(exception))
        {
            error = "无法读取开机启动项：" + exception.Message;
            return false;
        }
    }

    public bool TrySetEnabled(bool enabled, out string? error)
    {
        error = null;
        try
        {
            if (enabled)
            {
                if (!TryBuildCommand(out var command, out error)) return false;
                using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
                if (key is null) throw new IOException("无法打开当前用户的启动项设置。");
                key.SetValue(ValueName, command, RegistryValueKind.String);
            }
            else
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
                key?.DeleteValue(ValueName, throwOnMissingValue: false);
            }
            return true;
        }
        catch (Exception exception) when (IsRegistryFailure(exception))
        {
            error = "无法修改开机启动项：" + exception.Message;
            return false;
        }
    }

    private static bool TryBuildCommand(out string command, out string? error)
    {
        command = string.Empty;
        error = null;
        var executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable)
            || !string.Equals(Path.GetExtension(executable), ".exe", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase)
            || !Path.IsPathFullyQualified(executable) || !File.Exists(executable))
        {
            error = "请通过发布包中的 CraftBoard.exe 设置开机启动。";
            return false;
        }

        command = "\"" + executable + "\" --background";
        if (command.Length <= 260) return true;
        error = "程序路径过长，请将程序移到较短的固定目录后再开启。";
        command = string.Empty;
        return false;
    }

    private static bool IsRegistryFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or SecurityException
            or ArgumentException or NotSupportedException or InvalidOperationException;
}
