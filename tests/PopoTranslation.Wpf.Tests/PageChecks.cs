using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using popotranslation.Views;

internal static class PageChecks
{
    public static void Run()
    {
        var page = new SettingsPage(
            systemIsDark: () => false,
            reportMissingLocalization: text => throw new InvalidOperationException($"Unexpected localization miss: {text}"));
        try
        {
            var saveButton = Get<Button>(page, "SaveButton");
            var apiKeyBox = Get<PasswordBox>(page, "ApiKeyBox");
            var secondaryKeyBox = Get<PasswordBox>(page, "SecondaryKeyBox");
            CheckLabeledBy(page, "NameBox", "NameLabel");
            CheckLabeledBy(page, "ProtocolBox", "ProtocolLabel");
            CheckLabeledBy(page, "BaseUrlBox", "BaseUrlLabel");
            CheckLabeledBy(page, "ApiKeyBox", "ApiKeyLabel");
            CheckLabeledBy(page, "SecondaryKeyBox", "SecondaryKeyLabel");
            CheckLabeledBy(page, "TimeoutBox", "TimeoutLabel");
            var apiKeyLabel = Get<TextBlock>(page, "ApiKeyLabel");
            Check(apiKeyLabel.Text == "API Key", "AI API Key 输入标签应提供准确的可访问名称");
            var resultBox = Get<TextBox>(page, "ResultBox");
            Check(resultBox.IsReadOnly && AutomationProperties.GetName(resultBox) == "翻译结果",
                "只读结果框应带有明确的自动化名称");

            page.LoadSettings(Form("OpenAiChatCompletions", hasApiKey: true,
                headers: "{\"X-Test\":\"fixture\"}", body: "{\"temperature\":0.2}"));
            Check(Get<Expander>(page, "AdvancedSettings").Visibility == Visibility.Visible,
                "AI 协议应显示高级请求设置");
            Check(Get<TextBox>(page, "ModelBox").Visibility == Visibility.Visible &&
                  Get<TextBox>(page, "StyleBox").Visibility == Visibility.Visible,
                "AI 协议应显示模型和翻译风格");
            Check(Get<ComboBox>(page, "MachineSourceLanguageBox").Visibility == Visibility.Collapsed &&
                  secondaryKeyBox.Visibility == Visibility.Collapsed,
                "AI 协议不应显示机器语言或辅助密钥字段");

            SettingsForm? savedAi = null;
            page.SaveRequested = form =>
            {
                savedAi = form;
                return Task.FromResult(new SettingsActionResult(true, "设置已保存。连接测试需要手动触发。"));
            };
            saveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, saveButton));
            Check(savedAi is not null, "AI 保存按钮应调用 mock SaveRequested");
            Check(savedAi!.ApiKey.Length == 0 && savedAi.HasSavedApiKey,
                "空白 API Key 应保留已保存凭据标记且不得传递凭据原文");
            Check(savedAi.CustomHeadersJson == "{\"X-Test\":\"fixture\"}" &&
                  savedAi.CustomBodyJson == "{\"temperature\":0.2}",
                "高级请求头/请求体 JSON 应从表单原样保留");
            Check(apiKeyBox.Password.Length == 0 && secondaryKeyBox.Password.Length == 0,
                "虚构保存过程不应向密码框填入凭据");

            page.LoadSettings(Form("DeepLTranslate", hasApiKey: true));
            Check(Get<TextBox>(page, "ModelBox").Visibility == Visibility.Collapsed &&
                  Get<TextBox>(page, "StyleBox").Visibility == Visibility.Collapsed &&
                  Get<TextBlock>(page, "MachineStyleHint").Visibility == Visibility.Visible &&
                  Get<ComboBox>(page, "MachineSourceLanguageBox").Visibility == Visibility.Visible,
                "机器翻译应隐藏模型/风格并显示机器翻译语言和说明");
            Check(Get<Expander>(page, "AdvancedSettings").Visibility == Visibility.Collapsed,
                "机器翻译不应显示 AI 高级请求设置");

            page.LoadSettings(Form("YoudaoTranslate", hasApiKey: true, hasSecondary: true));
            Check(secondaryKeyBox.Visibility == Visibility.Visible && secondaryKeyBox.Password.Length == 0,
                "有道应显示空白辅助密钥框以保留保存凭据");
            SettingsForm? savedMachine = null;
            page.SaveRequested = form =>
            {
                savedMachine = form;
                return Task.FromResult(new SettingsActionResult(true, "设置已保存。连接测试需要手动触发。"));
            };
            saveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, saveButton));
            Check(savedMachine is { ApiKey.Length: 0, HasSavedApiKey: true,
                    SecondaryCredential.Length: 0, HasSavedSecondaryCredential: true },
                "空白 API Key/辅助密钥保存时都应保留其已保存标记");

            const string qwenUrl = "https://dashscope.aliyuncs.com/compatible-mode/v1";
            page.LoadSettings(Form("QwenMt", baseUrl: qwenUrl, model: "qwen-mt-flash", hasApiKey: true));
            var qwenModelBox = Get<ComboBox>(page, "QwenModelBox");
            var qwenRegionBox = Get<ComboBox>(page, "QwenRegionBox");
            Check(qwenModelBox.Visibility == Visibility.Visible && qwenRegionBox.Visibility == Visibility.Visible,
                "Qwen-MT 应显示模型和地域选择");
            Check(((ComboBoxItem)qwenModelBox.SelectedItem).Tag as string == "qwen-mt-flash" &&
                  ((ComboBoxItem)qwenRegionBox.SelectedItem).Tag as string == qwenUrl &&
                  Get<TextBox>(page, "BaseUrlBox").Text == qwenUrl,
                "Qwen-MT 加载后模型、地域和 Base URL 应稳定匹配");
            page.ApplyApplicationSettings("en-US", "Dark", notificationsEnabled: true, verifyReplacement: true);
            Check(((ComboBoxItem)qwenModelBox.SelectedItem).Tag as string == "qwen-mt-flash" &&
                  ((ComboBoxItem)qwenRegionBox.SelectedItem).Tag as string == qwenUrl,
                "切换语言或主题不得改变 Qwen-MT 已选模型/地域");

            CheckBusyStateRestored(page, saveButton);
        }
        finally
        {
            page.Cleanup();
        }
    }

    private static SettingsForm Form(
        string protocol,
        string baseUrl = "",
        string model = "fixture-model",
        bool hasApiKey = false,
        bool hasSecondary = false,
        string headers = "",
        string body = "") => new(
        ProfileId: "fixture-profile",
        Name: "fixture service",
        Protocol: protocol,
        BaseUrl: baseUrl,
        ModelId: model,
        ApiKey: "",
        HasSavedApiKey: hasApiKey,
        TimeoutSeconds: 30,
        SourceLanguage: null,
        TargetLanguage: "English",
        Style: "fixture style",
        SelectionHotkey: "Ctrl+Alt+F8",
        WholeControlHotkey: string.Join("+", new[] { "Ctrl", "Alt", "F9" }),
        SecondaryCredential: "",
        HasSavedSecondaryCredential: hasSecondary,
        CustomHeadersJson: headers,
        CustomBodyJson: body);

    private static void CheckBusyStateRestored(SettingsPage page, Button saveButton)
    {
        var completion = new TaskCompletionSource<SettingsActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        page.SaveRequested = _ => completion.Task;
        var dispatcher = Dispatcher.CurrentDispatcher;
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var timedOut = false;
        try
        {
            saveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, saveButton));
            Check(!saveButton.IsEnabled && Get<ProgressBar>(page, "BusyIndicator").Visibility == Visibility.Visible,
                "等待 mock 保存时页面应进入 busy 状态");

            var frame = new DispatcherFrame();
            var started = Environment.TickCount64;
            dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                completion.SetResult(new SettingsActionResult(true, "设置已保存。连接测试需要手动触发。"))));
            void Poll()
            {
                if (saveButton.IsEnabled)
                {
                    frame.Continue = false;
                    return;
                }
                if (Environment.TickCount64 - started > 5000)
                {
                    timedOut = true;
                    frame.Continue = false;
                    return;
                }
                dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Poll));
            }
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Poll));
            Dispatcher.PushFrame(frame);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }

        Check(!timedOut && saveButton.IsEnabled &&
              Get<ProgressBar>(page, "BusyIndicator").Visibility == Visibility.Collapsed,
            "mock 保存结束后页面应退出 busy 状态并恢复控件");
    }

    private static void CheckLabeledBy(SettingsPage page, string controlName, string labelName)
    {
        var control = Get<FrameworkElement>(page, controlName);
        var label = Get<FrameworkElement>(page, labelName);
        Check(ReferenceEquals(AutomationProperties.GetLabeledBy(control), label),
            $"控件 {controlName} 应通过 LabeledBy 关联标签 {labelName}");
    }

    private static T Get<T>(SettingsPage page, string name) where T : class =>
        page.FindName(name) as T ?? throw new InvalidOperationException($"找不到控件 {name}。");

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
