using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace popotranslation.Services;

// Per-user Run entries start unpackaged desktop apps at sign-in.
// https://learn.microsoft.com/en-us/windows/win32/setupapi/run-and-runonce-registry-keys (2026-11-17)
internal static class StartupRegistration
{
    internal const string SilentArgument = "--startup-silent";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "PopoTranslation";
    private static string ExecutablePath => Environment.ProcessPath
        ?? throw new InvalidOperationException("Cannot identify the application executable.");

    internal static string CreateCommand(string path, bool silent)
    {
        if (string.IsNullOrEmpty(path) || !string.Equals(Path.GetFileName(path), "popotranslation.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Cannot identify the application executable.");
        var command = $"\"{path}\"" + (silent ? " " + SilentArgument : "");
        if (command.Length > 260) throw new InvalidOperationException("Startup command is too long.");
        return command;
    }

    internal static bool TryReadOwnedCommand(object? value, string path, out bool silent)
    {
        var normal = CreateCommand(path, false);
        silent = value is string text && string.Equals(text, normal + " " + SilentArgument, StringComparison.OrdinalIgnoreCase);
        return silent || value is string command && string.Equals(command, normal, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsSilentLaunch(IReadOnlyList<string> arguments)
    {
        for (var i = 1; i < arguments.Count; i++)
            if (string.Equals(arguments[i], SilentArgument, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static bool IsEnabled(out bool silent)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return TryReadOwnedCommand(key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames), ExecutablePath, out silent);
    }

    public static void SetEnabled(bool enabled, bool silent = false)
    {
        var path = ExecutablePath;
        _ = CreateCommand(path, enabled && silent);
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, true)
            ?? throw new InvalidOperationException("Cannot open startup settings.");
        Update(enabled, silent, path,
            () => key.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames),
            command => key.SetValue(ValueName, command, RegistryValueKind.String),
            () => key.DeleteValue(ValueName, false));
    }

    internal static void Update(bool enabled, bool silent, string path,
        Func<object?> read, Action<string> write, Action delete)
    {
        var command = CreateCommand(path, enabled && silent);
        var current = read();
        if (current is not null && !TryReadOwnedCommand(current, path, out _))
            throw new InvalidOperationException("A different startup entry already exists.");
        if (enabled) write(command);
        else delete();
        var actualEnabled = TryReadOwnedCommand(read(), path, out var actualSilent);
        if (actualEnabled != enabled || (enabled && actualSilent != silent))
            throw new InvalidOperationException("Startup setting could not be verified.");
    }
}
