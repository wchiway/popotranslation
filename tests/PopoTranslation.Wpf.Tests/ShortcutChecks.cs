using System;
using System.Windows.Input;
using popotranslation.Views;

internal static class ShortcutChecks
{
    public static void Run()
    {
        Accepted(Key.A, ModifierKeys.Control, Key.None, 0x41, 2, "Ctrl+A");
        Accepted(Key.D7, ModifierKeys.Alt, Key.None, 0x37, 1, "Alt+7");
        Accepted(Key.F24, ModifierKeys.Shift, Key.None, 0x87, 4, "Shift+F24");
        Accepted(Key.System, ModifierKeys.Alt, Key.F4, 0x73, 1, "Alt+F4 系统键路径");

        var modifierCases = new (ModifierKeys Wpf, uint Native)[]
        {
            (ModifierKeys.Control, 2), (ModifierKeys.Alt, 1), (ModifierKeys.Shift, 4),
            (ModifierKeys.Control | ModifierKeys.Alt, 3),
            (ModifierKeys.Control | ModifierKeys.Shift, 6),
            (ModifierKeys.Alt | ModifierKeys.Shift, 5),
            (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift, 7)
        };
        foreach (var modifiers in modifierCases)
        {
            for (var key = Key.A; key <= Key.Z; key++)
                Accepted(key, modifiers.Wpf, Key.None, (uint)(0x41 + key - Key.A), modifiers.Native, $"字母 {key}");
            for (var key = Key.D0; key <= Key.D9; key++)
                Accepted(key, modifiers.Wpf, Key.None, (uint)(0x30 + key - Key.D0), modifiers.Native, $"数字 {key}");
            for (var key = Key.F1; key <= Key.F24; key++)
            {
                if (key == Key.F12)
                {
                    Ignored(key, modifiers.Wpf, Key.None, isRepeat: false, "F12");
                    continue;
                }
                Accepted(key, modifiers.Wpf, Key.None, (uint)(0x70 + key - Key.F1), modifiers.Native, $"功能键 {key}");
            }
        }

        Ignored(Key.A, ModifierKeys.None, Key.None, isRepeat: false, "无修饰键");
        Ignored(Key.A, ModifierKeys.Windows | ModifierKeys.Control, Key.None, isRepeat: false, "Win 修饰键");
        Ignored(Key.LeftCtrl, ModifierKeys.Control, Key.None, isRepeat: false, "纯修饰键");
        Ignored(Key.A, ModifierKeys.Control, Key.None, isRepeat: true, "自动重复");
        Ignored(Key.System, ModifierKeys.Alt, Key.None, isRepeat: false, "缺少系统键值");

        Check(ShortcutRecorder.ProcessKey(Key.Escape, ModifierKeys.None, Key.None, false).Status == ShortcutRecordingStatus.Cancelled,
            "Esc 应返回取消状态");
        Check(ShortcutRecorder.ProcessKey(Key.Tab, ModifierKeys.None, Key.None, false).Status == ShortcutRecordingStatus.Navigate,
            "Tab 应保留焦点导航");
        Check(ShortcutRecorder.ProcessKey(Key.Tab, ModifierKeys.Shift, Key.None, false).Status == ShortcutRecordingStatus.Navigate,
            "Shift+Tab 应保留反向焦点导航");
    }

    private static void Accepted(Key key, ModifierKeys modifiers, Key systemKey, uint vk, uint flags, string label)
    {
        var result = ShortcutRecorder.ProcessKey(key, modifiers, systemKey, isRepeat: false);
        Check(result.Status == ShortcutRecordingStatus.Accepted, $"{label} 应可录制");
        Check(result.VirtualKey == vk && result.Modifiers == flags, $"{label} 必须转换为原生 VK/修饰位");
    }

    private static void Ignored(Key key, ModifierKeys modifiers, Key systemKey, bool isRepeat, string label)
    {
        Check(ShortcutRecorder.ProcessKey(key, modifiers, systemKey, isRepeat).Status == ShortcutRecordingStatus.Ignored,
            $"{label} 应忽略");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
