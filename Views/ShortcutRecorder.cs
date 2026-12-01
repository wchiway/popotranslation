using System.Windows.Input;

namespace popotranslation.Views;

internal enum ShortcutRecordingStatus
{
    Ignored,
    Navigate,
    Cancelled,
    Accepted
}

internal readonly record struct ShortcutRecordingResult(ShortcutRecordingStatus Status, uint VirtualKey = 0, uint Modifiers = 0);

internal static class ShortcutRecorder
{
    // Persisted as PopoTranslation.Windows.Hotkeys.HotkeyModifiers: Alt=1, Control=2, Shift=4.
    internal static ShortcutRecordingResult ProcessKey(Key key, ModifierKeys modifiers, Key systemKey, bool isRepeat)
    {
        if (isRepeat) return new(ShortcutRecordingStatus.Ignored);

        if (key == Key.Tab && modifiers is ModifierKeys.None or ModifierKeys.Shift)
            return new(ShortcutRecordingStatus.Navigate);
        if (key == Key.Escape && modifiers == ModifierKeys.None)
            return new(ShortcutRecordingStatus.Cancelled);

        if ((modifiers & ModifierKeys.Windows) != 0 ||
            (modifiers & ~(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift | ModifierKeys.Windows)) != 0)
            return new(ShortcutRecordingStatus.Ignored);

        var virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key == Key.System ? systemKey : key);
        var isLetter = virtualKey is >= 0x41 and <= 0x5A;
        var isDigit = virtualKey is >= 0x30 and <= 0x39;
        var isFunctionKey = virtualKey is >= 0x70 and <= 0x87;
        if ((!isLetter && !isDigit && !isFunctionKey) || virtualKey == 0x7B || modifiers == ModifierKeys.None)
            return new(ShortcutRecordingStatus.Ignored);

        uint nativeModifiers = 0;
        if ((modifiers & ModifierKeys.Alt) != 0) nativeModifiers |= 1;
        if ((modifiers & ModifierKeys.Control) != 0) nativeModifiers |= 2;
        if ((modifiers & ModifierKeys.Shift) != 0) nativeModifiers |= 4;
        return new(ShortcutRecordingStatus.Accepted, virtualKey, nativeModifiers);
    }
}
