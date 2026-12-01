using System;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using popotranslation.Views;

internal static class LocalizationChecks
{
    public static void Run()
    {
        var page = new SettingsPage(
            systemIsDark: () => false,
            reportMissingLocalization: text => throw new InvalidOperationException($"Unexpected localization miss: {text}"));
        try
        {
            var saveButton = Get<Button>(page, "SaveButton");
            var statusText = Get<TextBlock>(page, "StatusText");
            var resultBox = Get<TextBox>(page, "ResultBox");
            var selectionShortcutBox = Get<TextBox>(page, "SelectionHotkeyBox");
            Check((string)saveButton.Content == "保存设置", "简体中文初始静态文案错误");
            Check(statusText.Text == "保存设置后，使用快捷键开始翻译。", "简体中文初始动态状态错误");
            Check(AutomationProperties.GetName(resultBox) == "翻译结果" &&
                  AutomationProperties.GetHelpText(selectionShortcutBox) == "聚焦后按下快捷键组合；按 Tab 移动焦点。",
                "简体中文下的 UIA 名称/帮助文案错误");
            CheckAboutLinks(page, "项目主页", "许可证全文");

            page.ApplyApplicationSettings("en-US", "Light", notificationsEnabled: true, verifyReplacement: true);
            Check((string)saveButton.Content == "Save settings", "静态按钮文案未切换为英文");
            Check(AutomationProperties.GetName(resultBox) == "Translation result" &&
                  AutomationProperties.GetHelpText(selectionShortcutBox) == "Focus this field and press a shortcut. Press Tab to move focus.",
                "英文下的 UIA 名称/帮助文案未本地化");
            CheckAboutLinks(page, "Project website", "Full license");
            page.SetStatus("设置已保存。连接测试需要手动触发。");
            Check(statusText.Text == "Settings saved. Run the connection test manually.", "动态状态未切换为英文");
            Check(page.Localize("翻译服务") == "Translation service", "已映射的静态文案英文查询错误");
            foreach (var identifier in new[] { "API Key", "AccessKey ID", "APP ID" })
                Check(page.Localize(identifier) == identifier, $"纯标识 {identifier} 应原样返回且不得报告缺失文案");

            page.ApplyApplicationSettings("zh-CN", "Light", notificationsEnabled: true, verifyReplacement: true);
            Check((string)saveButton.Content == "保存设置", "简体中文静态文案未恢复");
            Check(AutomationProperties.GetName(resultBox) == "翻译结果" &&
                  AutomationProperties.GetHelpText(selectionShortcutBox) == "聚焦后按下快捷键组合；按 Tab 移动焦点。",
                "中英文往返后 UIA 名称/帮助文案未恢复");
            CheckAboutLinks(page, "项目主页", "许可证全文");
            page.SetStatus("设置已保存。连接测试需要手动触发。");
            Check(statusText.Text == "设置已保存。连接测试需要手动触发。", "动态状态未恢复为简体中文");

            string? persistedTheme = null;
            page.ApplicationSettingsChanged += (_, theme, _, _) => persistedTheme = theme;
            var themeBox = Get<ComboBox>(page, "AppThemeBox");
            themeBox.SelectedIndex = 2;
            Check(persistedTheme == "Dark", "主题选择未发出稳定的 Dark 持久值");
            page.ApplyApplicationSettings("en-US", "Dark", notificationsEnabled: true, verifyReplacement: true);
            Check(((ComboBoxItem)themeBox.SelectedItem).Tag as string == "Dark", "英文界面改变主题持久值");
            Check(((ComboBoxItem)Get<ComboBox>(page, "AppLanguageBox").SelectedItem).Tag as string == "en-US",
                "界面语言显示切换时必须保留稳定的语言持久值");
            Check(((SolidColorBrush)System.Windows.Application.Current.FindResource("TextBrush")).Color != default,
                "主题资源应已从测试资源字典加载");
        }
        finally
        {
            page.Cleanup();
        }
    }

    private static void CheckAboutLinks(SettingsPage page, string homeText, string licenseText)
    {
        var aboutPage = Get<StackPanel>(page, "AboutPage");
        var links = aboutPage.Children.OfType<TextBlock>()
            .SelectMany(text => text.Inlines.OfType<Hyperlink>())
            .ToArray();
        Check(links.Length == 2, "About 区域应始终保留两个超链接");
        Check(links[0].NavigateUri?.AbsoluteUri == "https://github.com/wchiway/popotranslation" &&
              LinkText(links[0]) == homeText,
            "项目主页链接的 URI 或本地化文字发生变化");
        Check(links[1].NavigateUri?.AbsoluteUri == "https://github.com/wchiway/popotranslation/blob/main/LICENSE" &&
              LinkText(links[1]) == licenseText,
            "许可证链接的 URI 或本地化文字发生变化");
    }

    private static string LinkText(Hyperlink link) =>
        string.Concat(link.Inlines.OfType<Run>().Select(run => run.Text));

    private static T Get<T>(SettingsPage page, string name) where T : class =>
        page.FindName(name) as T ?? throw new InvalidOperationException($"找不到控件 {name}。");

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
