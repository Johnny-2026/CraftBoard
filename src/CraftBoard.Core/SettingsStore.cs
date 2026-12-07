using System.Security;
using System.Text.Json;

namespace cn.johnny.CraftBoard.Core;

public sealed class SettingsStore
{
    private const int MaximumFileBytes = 1024 * 1024;
    private readonly object gate = new();
    private string? backupPendingExtension;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        MaxDepth = 16
    };

    public SettingsStore(string? directory = null) => FilePath = Path.Combine(
        string.IsNullOrWhiteSpace(directory) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CraftBoard") : directory,
        "settings.json");

    public string FilePath { get; }
    public string? LastError { get; private set; }

    public WidgetSettings Load()
    {
        lock (gate)
        {
            LastError = null;
            try
            {
                using var file = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (file.Length > MaximumFileBytes) throw new InvalidDataException("配置文件过大");
                var settings = JsonSerializer.Deserialize<WidgetSettings>(file, JsonOptions) ?? throw new JsonException("配置内容为空");
                settings.Normalize();
                backupPendingExtension = null;
                return settings;
            }
            catch (FileNotFoundException) { backupPendingExtension = null; return new WidgetSettings(); }
            catch (DirectoryNotFoundException) { backupPendingExtension = null; return new WidgetSettings(); }
            catch (Exception error) when (error is JsonException or InvalidDataException)
            {
                backupPendingExtension = "broken";
                PreserveOriginalFile(error);
            }
            catch (Exception error) when (IsFileError(error))
            {
                // Defaults are only a temporary fallback; the unread original must survive a later save.
                backupPendingExtension ??= "unread";
                LastError = "无法读取设置：" + error.Message;
            }
            return new WidgetSettings();
        }
    }

    public void Save(WidgetSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (gate)
        {
            LastError = null;
            string? temporary = null;
            try
            {
                if (backupPendingExtension is not null)
                {
                    if (!PreserveOriginalFile(new IOException("之前未能读取的原配置仍需备份"))) return;
                    LastError = null;
                }
                var copy = settings.Clone();
                copy.Normalize();
                var directory = Path.GetDirectoryName(Path.GetFullPath(FilePath))!;
                Directory.CreateDirectory(directory);
                temporary = Path.Combine(directory, "settings." + Guid.NewGuid().ToString("N") + ".tmp");
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    JsonSerializer.Serialize(file, copy, JsonOptions);
                    file.Flush(flushToDisk: true);
                }
                // A replacement never exposes a half-written destination or deletes the old file first.
                if (File.Exists(FilePath)) File.Replace(temporary, FilePath, null);
                else File.Move(temporary, FilePath);
            }
            catch (Exception error) when (IsFileError(error) || error is JsonException)
            {
                LastError = "无法保存设置：" + error.Message;
            }
            finally
            {
                if (temporary is not null)
                {
                    try { File.Delete(temporary); }
                    catch (Exception error) when (IsFileError(error)) { /* The original settings are already safe. */ }
                }
            }
        }
    }

    private bool PreserveOriginalFile(Exception cause)
    {
        try
        {
            var extension = backupPendingExtension ?? "unread";
            var backup = Path.Combine(Path.GetDirectoryName(FilePath) ?? string.Empty,
                "settings." + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", System.Globalization.CultureInfo.InvariantCulture) + "." + Guid.NewGuid().ToString("N") + "." + extension);
            File.Move(FilePath, backup);
            backupPendingExtension = null;
            LastError = "已保留原配置 ." + extension + " 备份并恢复默认设置：" + cause.Message;
            return true;
        }
        catch (FileNotFoundException) { backupPendingExtension = null; return true; }
        catch (DirectoryNotFoundException) { backupPendingExtension = null; return true; }
        catch (Exception error) when (IsFileError(error))
        {
            LastError = "无法备份原配置，已停止保存：" + error.Message;
            return false;
        }
    }

    private static bool IsFileError(Exception error) => error is IOException or UnauthorizedAccessException or SecurityException or NotSupportedException;
}
