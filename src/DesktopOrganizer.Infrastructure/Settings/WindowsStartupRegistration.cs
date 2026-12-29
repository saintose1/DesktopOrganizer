using DesktopOrganizer.Core.Localization;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace DesktopOrganizer.Infrastructure.Settings;

/// <summary>One current-user Run value. Never modifies other applications or machine-wide settings.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsStartupRegistration(string executablePath, ILogger<WindowsStartupRegistration> logger) : IStartupRegistration
{
    public const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "DesktopOrganizer";
    public string Command => CreateCommand(executablePath);
    public Func<bool, bool>? ConfirmRebind { private get; init; }
    internal enum Owner { Absent, Ours, Stale, Other }

    public static string CreateCommand(string executablePath)
    {
        if (!Path.IsPathFullyQualified(executablePath) || executablePath.Contains('"') ||
            executablePath.Any(char.IsControl) || !executablePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(Texts.T("Требуется абсолютный путь к исполняемому файлу приложения."), nameof(executablePath));
        var command = $"\"{Path.GetFullPath(executablePath)}\" --StartInTray=true";
        if (command.Length > 260) throw new ArgumentException(Texts.T("Путь слишком длинный для Windows Run. Переместите приложение в папку с более коротким путём."), nameof(executablePath));
        return command;
    }
    internal static Owner Identify(string? current, string command)
    {
        if (current is null) return Owner.Absent;
        if (current.Equals(command, StringComparison.OrdinalIgnoreCase)) return Owner.Ours;
        const string suffix = "\" --StartInTray=true";
        if (current.StartsWith('"') && current.Length > suffix.Length + 1 &&
            current.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            var path = current[1..^suffix.Length];
            if (path.Length > 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' &&
                path.EndsWith(@"\DesktopOrganizer.App.exe", StringComparison.OrdinalIgnoreCase) &&
                !path.Contains('"') && !File.Exists(path)) return Owner.Stale;
        }
        return Owner.Other;
    }

    private static string? Read(RegistryKey? key)
    {
        if (key is null || !key.GetValueNames().Contains(ValueName, StringComparer.OrdinalIgnoreCase)) return null;
        if (key.GetValueKind(ValueName) != RegistryValueKind.String ||
            key.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string command)
            throw new IOException(Texts.T("Значение автозапуска имеет другой формат."));
        return command;
    }

    public bool IsEnabled()
    {
        var command = Command;
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        return string.Equals(Read(key), command, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool AllowChange(bool enable, string? current, string command, Func<bool, bool>? confirm)
    {
        var owner = Identify(current, command);
        if (!enable) return owner == Owner.Ours;
        return owner == Owner.Absent || ((owner is Owner.Stale or Owner.Other) && confirm?.Invoke(owner == Owner.Stale) == true);
    }

    public void SetEnabled(bool enabled)
    {
        var command = Command;
        string? previous;
        using (var read = Registry.CurrentUser.OpenSubKey(KeyPath)) previous = Read(read);
        if (!AllowChange(enabled, previous, command, ConfirmRebind)) return;
        if (enabled && !File.Exists(command[1..command.IndexOf('"', 1)]))
            throw new FileNotFoundException(Texts.T("Исполняемый файл приложения не найден."));
        using var key = enabled ? Registry.CurrentUser.CreateSubKey(KeyPath, writable: true)
            : Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
        if (key is null || Read(key) != previous) throw new IOException(Texts.T("Настройка автозапуска изменилась. Обновите её и повторите попытку."));
        if (enabled) key.SetValue(ValueName, command, RegistryValueKind.String);
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
        if (IsEnabled() != enabled) throw new IOException(Texts.T("Windows не сохранила настройку автозапуска."));
        logger.LogInformation("Current-user autostart {State}", enabled ? "enabled" : "disabled");
    }
}
