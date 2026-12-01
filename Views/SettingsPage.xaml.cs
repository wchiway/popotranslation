using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using popotranslation.Services;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PopoTranslation.Core;
using PopoTranslation.Windows.Diagnostics;

namespace popotranslation.Views;

// The key is transient input. An empty key means retain the existing credential.
public sealed record SettingsForm(
    string ProfileId,
    string Name,
    string Protocol,
    string BaseUrl,
    string ModelId,
    string ApiKey,
    bool HasSavedApiKey,
    int TimeoutSeconds,
    string? SourceLanguage,
    string TargetLanguage,
    string? Style,
    string SelectionHotkey,
    string WholeControlHotkey,
    string SecondaryCredential = "",
    bool HasSavedSecondaryCredential = false,
    string CustomHeadersJson = "",
    string CustomBodyJson = "")
{
    public override string ToString() => "SettingsForm { credentials redacted }";
}

public sealed record SettingsActionResult(bool Success, string Message);
public sealed record ProfileOption(string Id, string Name);

public sealed record HistoryDisplayItem(DateTimeOffset CreatedAt, string SourceText, string TranslatedText)
{
    public override string ToString() => "HistoryDisplayItem { text redacted }";
}

public sealed partial class SettingsPage : Page
{
    private static readonly HashSet<string> ReportedLocalizationMisses = new(StringComparer.Ordinal);

    private string _profileId = Guid.NewGuid().ToString("N");
    private bool _hasSavedApiKey;
    private bool _hasSavedSecondaryCredential;
    private string? _loadedProtocol;
    private string? _loadedBaseUrl;
    private readonly Dictionary<string, string> _protocolEndpoints = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Headers, string Body)> _protocolAdvanced = new(StringComparer.Ordinal);
    private bool _loadingSettings;
    private bool _busy;
    private bool _applyingResult;
    private bool _updatingProfiles;
    private string? _selectedProfileId;
    private Draft? _baseline;
    private ComboBoxItem? _savedTargetLanguageItem;
    private ComboBoxItem? _savedQwenModelItem;
    private bool _updatingApplicationSettings = true;
    private bool _updatingStartup;
    private string _language = "zh-CN";
    private string _statusMessage = "保存设置后，使用快捷键开始翻译。";
    private readonly List<(Action<string> Set, string Original)> _localizedProperties = [];
    private readonly HashSet<Window> _activeDialogs = [];
    private bool _historyBusy;
    private int _historyGeneration;
    private bool _historyRefreshPending;
    private IReadOnlyList<HistoryDisplayItem> _visibleHistory = [];
    private const int MaxVisibleHistory = 50;
    private const int HistoryPreviewLength = 120;

    private bool _disposed;
    private readonly ThemeResources _themeResources;
    private readonly Action<string> _reportMissingLocalization;
    private CancellationTokenSource? _updateCancellation;
    private Window? _ownerWindow;

    public event Action<string, string, bool, bool>? ApplicationSettingsChanged;
    public event Action<bool>? ShortcutRecordingChanged;
    public Action? ExitForUpdate { get; set; }

    // Values are stable persistence identifiers, independent of the displayed language.
    public void ApplyApplicationSettings(string language, string theme, bool notificationsEnabled, bool verifyReplacement) =>
        ApplyApplicationSettingsCore(language, theme, notificationsEnabled, verifyReplacement, true);

    private void ApplyApplicationSettingsCore(string language, string theme, bool notificationsEnabled, bool verifyReplacement, bool enableControls)
    {
        _updatingApplicationSettings = true;
        try
        {
            _language = language == "en-US" ? "en-US" : "zh-CN";
            AppLanguageBox.SelectedIndex = _language == "en-US" ? 1 : 0;
            AppThemeBox.SelectedIndex = theme switch { "Light" => 1, "Dark" => 2, _ => 0 };
            NotificationsToggle.IsChecked = notificationsEnabled;
            VerifyReplacementToggle.IsChecked = verifyReplacement;
            AppLanguageBox.IsEnabled = enableControls;
            AppThemeBox.IsEnabled = enableControls;
            NotificationsToggle.IsEnabled = enableControls;
            VerifyReplacementToggle.IsEnabled = enableControls;
            _themeResources.SetTheme(theme);
            RefreshLanguage();
        }
        finally { _updatingApplicationSettings = false; }
    }

    private static void ReportMissingLocalization(string chinese)
    {
        lock (ReportedLocalizationMisses)
        {
            if (!ReportedLocalizationMisses.Add(chinese)) return;
        }
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(chinese)))[..12];
        DiagnosticLog.Write($"event=localization-miss digest={digest} length={chinese.Length}");
    }

    public string Localize(string chinese)
    {
        if (_language != "en-US") return chinese;
        if (UiLocalization.English.TryGetValue(chinese, out var translated)) return translated;
        // Protocol/credential identifiers are displayed verbatim, not missing UI translations.
        if (!chinese.Any(static character => character >= 0x3400 && character <= 0x9fff)) return chinese;
        const string prefix = "UIA 将 ";
        const string protectedSuffix = " 标记为受保护；请确认焦点在聊天输入框，而不是密码或支付输入框。";
        const string unknownPrefix = "UIA 无法确认 ";
        const string unknownSuffix = " 是否受保护；请把光标放进聊天输入框后重试。";
        if (chinese.StartsWith(prefix, StringComparison.Ordinal) && chinese.EndsWith(protectedSuffix, StringComparison.Ordinal))
            return $"UIA marks {chinese[prefix.Length..^protectedSuffix.Length]} as protected. Ensure focus is in a chat input box, not a credential or payment field.";
        if (chinese.StartsWith(unknownPrefix, StringComparison.Ordinal) && chinese.EndsWith(unknownSuffix, StringComparison.Ordinal))
            return $"UIA cannot determine whether {chinese[unknownPrefix.Length..^unknownSuffix.Length]} is protected. Put the cursor in a chat input box and try again.";
        _reportMissingLocalization(chinese);
        return chinese;
    }

    private void AboutLink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        if (_disposed || e.Uri.Scheme != Uri.UriSchemeHttps) return;
        try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception) { SetStatus("无法打开项目主页，请重试。", true); }
        e.Handled = true;
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _disposed || _updateCancellation is not null) return;
        var cancellation = new CancellationTokenSource();
        _updateCancellation = cancellation;
        CheckUpdateButton.IsEnabled = false;
        try
        {
            var service = new ReleaseUpdateService();
            _ = Task.Run(() => ReleaseUpdateService.CleanUpStaleDownloads(TimeSpan.FromDays(1)));
            SetStatus("正在检查更新…");
            var check = await service.CheckForUpdateAsync(AboutVersion.Text, cancellation.Token);
            if (_disposed || cancellation.IsCancellationRequested) return;
            if (!check.IsUpdateAvailable) { SetStatus("当前已是最新版本。"); return; }
            if (!await ConfirmAsync(Localize("发现新版本") + " " + check.Release.Version,
                    Localize("有新的正式版可用。是否下载安装程序？"), Localize("下载"), "取消")) return;
            if (HasUnsavedChanges() || _busy) { SetStatus("请先保存未完成的设置。", true); return; }
            SetStatus("正在下载安装程序…");
            var download = await service.DownloadInstallerAsync(check.Release, cancellationToken: cancellation.Token);
            var installerStarted = false;
            try
            {
                if (_disposed || cancellation.IsCancellationRequested) return;
                SetStatus("安装程序已下载。");
                if (HasUnsavedChanges() || _busy) { SetStatus("请先保存未完成的设置。", true); return; }
                if (!await ConfirmAsync(Localize("安装更新？"),
                    Localize("下载完成。应用将退出，安装程序可能请求管理员权限。安装包未签名，请确认来源后继续。"), Localize("安装"), "取消")) return;
                if (HasUnsavedChanges() || _busy) { SetStatus("请先保存未完成的设置。", true); return; }
                try
                {
                    if (ExitForUpdate is null) throw new InvalidOperationException();
                    using var installer = Process.Start(new ProcessStartInfo(download.FilePath) { UseShellExecute = true, Arguments = "/UPDATE=1" }) ?? throw new InvalidOperationException();
                    installerStarted = true;
                    ExitForUpdate();
                }
                catch (Exception) { SetStatus("无法启动安装程序，请重试。", true); }
            }
            finally
            {
                if (!installerStarted) ReleaseUpdateService.DeleteDownload(download);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception) { SetStatus("无法检查或下载更新，请检查网络后重试。", true); }
        finally
        {
            if (ReferenceEquals(_updateCancellation, cancellation)) _updateCancellation = null;
            cancellation.Dispose();
            if (!_disposed) CheckUpdateButton.IsEnabled = true;
        }
    }

    private void RefreshStartup()
    {
        _updatingStartup = true;
        try
        {
            var enabled = StartupRegistration.IsEnabled(out var silent);
            StartupToggle.IsChecked = enabled;
            StartupSilentToggle.IsChecked = silent;
            StartupToggle.IsEnabled = true;
            StartupSilentToggle.IsEnabled = enabled;
        }
        catch (Exception)
        {
            StartupToggle.IsEnabled = false;
            StartupSilentToggle.IsEnabled = false;
            SetStatus("无法读取开机自启动设置。", true);
        }
        finally { _updatingStartup = false; }
    }

    private void Startup_Toggled(object sender, RoutedEventArgs e)
    {
        if (_updatingStartup) return;
        try
        {
            StartupRegistration.SetEnabled(StartupToggle.IsChecked == true, StartupSilentToggle.IsChecked == true);
            RefreshStartup();
        }
        catch (Exception)
        {
            RefreshStartup();
            SetStatus("无法更改开机自启动设置；请检查 Windows 设置或已有启动项。", true);
        }
    }

    private void AppSettings_SelectionChanged(object sender, SelectionChangedEventArgs e) => OnApplicationSettingsChanged();
    private void AppSettings_Toggled(object sender, RoutedEventArgs e) => OnApplicationSettingsChanged();

    private void OnApplicationSettingsChanged()
    {
        if (_updatingApplicationSettings || AppLanguageBox?.SelectedItem is not ComboBoxItem language || AppThemeBox?.SelectedItem is not ComboBoxItem theme || NotificationsToggle is null || VerifyReplacementToggle is null) return;
        var languageValue = (string)language.Tag;
        var themeValue = (string)theme.Tag;
        var notificationsEnabled = NotificationsToggle.IsChecked == true;
        var verifyReplacement = VerifyReplacementToggle.IsChecked == true;
        ApplyApplicationSettings(languageValue, themeValue, notificationsEnabled, verifyReplacement);
        ApplicationSettingsChanged?.Invoke(languageValue, themeValue, notificationsEnabled, verifyReplacement);
    }

    private void CaptureLocalizedProperties(object? node)
    {
        if (node is null) return;
        void Add(string? value, Action<string> setter)
        {
            if (!string.IsNullOrEmpty(value) && UiLocalization.English.ContainsKey(value))
                _localizedProperties.Add((setter, value));
        }
        if (node is DependencyObject dependency)
        {
            var toolTip = ToolTipService.GetToolTip(dependency) as string;
            Add(toolTip, value => ToolTipService.SetToolTip(dependency, value));
            Add(AutomationProperties.GetName(dependency), value => AutomationProperties.SetName(dependency, value));
            Add(AutomationProperties.GetHelpText(dependency), value => AutomationProperties.SetHelpText(dependency, value));
        }
        if (node is HeaderedContentControl headered && headered.Header is string header)
            Add(header, value => headered.Header = value);
        if (node is TextBlock text)
        {
            if (text.Inlines.Count == 0) Add(text.Text, value => text.Text = value);
            else foreach (var inline in text.Inlines) CaptureLocalizedInline(inline, Add);
        }
        if (node is ContentControl control && control.Content is string label)
            Add(label, value => control.Content = value);
        if (node is ComboBox combo)
            foreach (var item in combo.Items) CaptureLocalizedProperties(item);
        if (node is Panel panel)
            foreach (var child in panel.Children) CaptureLocalizedProperties(child);
        if (node is Decorator decorator) CaptureLocalizedProperties(decorator.Child);
        if (node is ContentControl content && content.Content is not string)
            CaptureLocalizedProperties(content.Content);
        if (node is ItemsControl items && node is not ComboBox)
            foreach (var item in items.Items) CaptureLocalizedProperties(item);
    }

    private static void CaptureLocalizedInline(Inline inline, Action<string?, Action<string>> add)
    {
        if (inline is Run run) add(run.Text, value => run.Text = value);
        else if (inline is Span span)
            foreach (var child in span.Inlines) CaptureLocalizedInline(child, add);
    }

    private void RefreshLanguage()
    {
        foreach (var (set, original) in _localizedProperties) set(Localize(original));
        StatusText.Text = Localize(_statusMessage);
        if (!_loadingSettings) UpdateProtocolFields();
        RenderHistory();
    }

    private sealed record Draft(string Name, string Protocol, string BaseUrl, string ModelId, string Timeout,
        string SourceLanguage, string TargetLanguage, string Style, string SelectionHotkey, string WholeControlHotkey,
        string Advanced)
    {
        public override string ToString() => "Draft { sensitive values redacted }";
    }

    public Func<SettingsForm, Task<SettingsActionResult>>? SaveRequested { get; set; }
    public Func<SettingsForm, Task<SettingsActionResult>>? TestConnectionRequested { get; set; }
    public event Action<string>? ResultCopied;
    public Func<string, Task<SettingsActionResult>>? ApplyResultRequested { get; set; }
    public Func<string, Task<SettingsActionResult>>? SelectProfileRequested { get; set; }
    public Func<Task<SettingsActionResult>>? AddProfileRequested { get; set; }
    public Func<string, Task<SettingsActionResult>>? DeleteProfileRequested { get; set; }
    public Func<Task<IReadOnlyList<HistoryDisplayItem>>>? LoadHistoryAsync { get; set; }
    public Func<Task<SettingsActionResult>>? ClearHistoryAsync { get; set; }
    public Func<Task<SettingsActionResult>>? ClearCacheAsync { get; set; }

    public SettingsPage() : this(null) { }

    internal SettingsPage(Func<bool>? systemIsDark, Action<string>? reportMissingLocalization = null)
    {
        _reportMissingLocalization = reportMissingLocalization ?? ReportMissingLocalization;
        InitializeComponent();
        _themeResources = new ThemeResources(Application.Current.Dispatcher, Application.Current.Resources,
            systemIsDark, observeSystemEvents: systemIsDark is null,
            isHighContrast: systemIsDark is null ? null : static () => false);
        CaptureLocalizedProperties(Content);
        var version = typeof(SettingsPage).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        AboutVersion.Text = version?.Split('+')[0] ?? typeof(SettingsPage).Assembly.GetName().Version?.ToString() ?? "—";
        SelectionHotkeyBox.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(Hotkey_KeyDown), true);
        WholeHotkeyBox.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(Hotkey_KeyDown), true);
        SelectionHotkeyBox.GotKeyboardFocus += ShortcutFocusChanged;
        SelectionHotkeyBox.LostKeyboardFocus += ShortcutFocusChanged;
        WholeHotkeyBox.GotKeyboardFocus += ShortcutFocusChanged;
        WholeHotkeyBox.LostKeyboardFocus += ShortcutFocusChanged;
        IsVisibleChanged += Page_IsVisibleChanged;
        Loaded += Page_Loaded;
        Unloaded += Page_Unloaded;
        Navigation.SelectedItem = ServiceNavigation;
        ServiceActions.Visibility = Visibility.Visible;
        ApplyApplicationSettingsCore("zh-CN", "System", true, true, false);
        TimeoutBox.Text = "30";
    }

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        if (_disposed) return;
        var window = Window.GetWindow(this);
        if (ReferenceEquals(window, _ownerWindow)) return;
        DetachOwnerWindow();
        if (window is null) return;
        _ownerWindow = window;
        _ownerWindow.Activated += OwnerWindow_Activated;
        _ownerWindow.Deactivated += OwnerWindow_Deactivated;
        _ownerWindow.Closed += OwnerWindow_Closed;
        NotifyShortcutRecordingState();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        CancelShortcutRecording();
        DetachOwnerWindow();
    }

    private void DetachOwnerWindow()
    {
        if (_ownerWindow is null) return;
        _ownerWindow.Activated -= OwnerWindow_Activated;
        _ownerWindow.Deactivated -= OwnerWindow_Deactivated;
        _ownerWindow.Closed -= OwnerWindow_Closed;
        _ownerWindow = null;
    }

    private void OwnerWindow_Activated(object? sender, EventArgs e) => NotifyShortcutRecordingState();
    private void OwnerWindow_Deactivated(object? sender, EventArgs e) => CancelShortcutRecording();
    private void OwnerWindow_Closed(object? sender, EventArgs e) => CancelShortcutRecording();

    private void CancelShortcutRecording()
    {
        try
        {
            if (SelectionHotkeyBox.IsKeyboardFocusWithin || WholeHotkeyBox.IsKeyboardFocusWithin)
                Keyboard.ClearFocus();
        }
        catch (InvalidOperationException) { }
        ShortcutRecordingChanged?.Invoke(false);
    }

    private void ServiceDetails_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (CredentialsCard is null) return;
        var sideBySide = args.NewSize.Width >= 600;
        if (Grid.GetColumn(CredentialsCard) == (sideBySide ? 1 : 0)) return;
        ServiceDetailsGrid.ColumnDefinitions[0].Width = new GridLength(sideBySide ? 3 : 1, GridUnitType.Star);
        ServiceDetailsGrid.ColumnDefinitions[1].Width = sideBySide ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(CredentialsCard, sideBySide ? 1 : 0);
        Grid.SetRow(CredentialsCard, sideBySide ? 0 : 1);
        CredentialsCard.Margin = sideBySide ? new Thickness(16, 0, 0, 0) : new Thickness(0, 16, 0, 0);
    }

    private void Navigation_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (Navigation.SelectedItem is TabItem item && item.Tag is string page)
        {
            if (page == "app") RefreshStartup();
            if (page == "history") _ = RefreshHistoryAsync();
            else { _historyGeneration++; _historyRefreshPending = false; }
            ServiceActions.Visibility = page is "service" or "translation" ? Visibility.Visible : Visibility.Collapsed;
            if (page != "translation") CancelShortcutRecording();
            else NotifyShortcutRecordingState();
        }
    }

    public void ShowResultPage() => Navigation.SelectedItem = ResultNavigation;

    // Call on the UI thread. A refresh requested during an operation is coalesced.
    public async Task RefreshHistoryAsync()
    {
        if (!ReferenceEquals(Navigation.SelectedItem, HistoryNavigation)) return;
        if (_historyBusy) { _historyRefreshPending = true; _historyGeneration++; return; }
        var load = LoadHistoryAsync;
        if (load is null) { SetStatus("历史记录功能尚未连接。", true); return; }
        var generation = ++_historyGeneration;
        SetHistoryBusy(true);
        try
        {
            var records = await load();
            if (generation != _historyGeneration || !ReferenceEquals(Navigation.SelectedItem, HistoryNavigation)) return;
            _visibleHistory = records.Take(MaxVisibleHistory).ToArray();
            RenderHistory();
        }
        catch (Exception)
        {
            if (generation == _historyGeneration && ReferenceEquals(Navigation.SelectedItem, HistoryNavigation))
                SetStatus("无法加载历史记录，请重试。", true);
        }
        finally
        {
            SetHistoryBusy(false);
            if (_historyRefreshPending && ReferenceEquals(Navigation.SelectedItem, HistoryNavigation))
            {
                _historyRefreshPending = false;
                await RefreshHistoryAsync();
            }
        }
    }

    private void RenderHistory()
    {
        HistoryItems.Children.Clear();
        HistoryEmptyText.Visibility = _visibleHistory.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in _visibleHistory)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            panel.Children.Add(new TextBlock
            {
                Text = item.CreatedAt.ToLocalTime().ToString("g"),
                Style = (Style)FindResource("MutedText"),
                Margin = new Thickness(0, 0, 0, 10)
            });
            panel.Children.Add(new TextBlock { Text = Localize("原文") + "：" + HistoryPreview(item.SourceText), TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock { Text = Localize("译文") + "：" + HistoryPreview(item.TranslatedText), TextWrapping = TextWrapping.Wrap });
            var copy = new Button
            {
                Content = Localize("复制译文"),
                IsEnabled = !string.IsNullOrEmpty(item.TranslatedText),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 12, 0, 0)
            };
            copy.Click += (_, _) => CopyHistory(item.TranslatedText);
            panel.Children.Add(copy);
            HistoryItems.Children.Add(new Border
            {
                Style = (Style)FindResource("Card"),
                Margin = new Thickness(0, 0, 0, 12),
                Child = panel
            });
        }
    }

    private static string HistoryPreview(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var length = Math.Min(text.Length, HistoryPreviewLength);
        if (length < text.Length && char.IsHighSurrogate(text[length - 1]) && char.IsLowSurrogate(text[length])) length--;
        return text[..length].Replace('\r', ' ').Replace('\n', ' ') + (length < text.Length ? "…" : string.Empty);
    }

    private void CopyHistory(string text)
    {
        try
        {
            Clipboard.SetText(text);
            SetStatus("译文已复制到剪贴板。");
        }
        catch (Exception) { SetStatus("无法复制译文，请重试。", true); }
    }

    private void SetHistoryBusy(bool busy)
    {
        if (_disposed) return;
        _historyBusy = busy;
        RefreshHistoryButton.IsEnabled = !busy;
        ClearHistoryButton.IsEnabled = !busy;
        ClearCacheButton.IsEnabled = !busy;
    }

    private async void RefreshHistory_Click(object sender, RoutedEventArgs e) => await RefreshHistoryAsync();
    private async void ClearHistory_Click(object sender, RoutedEventArgs e) => await ClearHistoryOrCacheAsync(true);
    private async void ClearCache_Click(object sender, RoutedEventArgs e) => await ClearHistoryOrCacheAsync(false);

    private async Task ClearHistoryOrCacheAsync(bool history)
    {
        if (_historyBusy) return;
        var action = history ? ClearHistoryAsync : ClearCacheAsync;
        if (action is null) { SetStatus("此功能尚未连接。", true); return; }
        SetHistoryBusy(true);
        try
        {
            if (!await ConfirmAsync(Localize(history ? "清空历史记录？" : "清空翻译缓存？"),
                    Localize(history ? "这会删除所有历史记录，不会清空翻译缓存。" : "这会清空翻译缓存，不会删除历史记录。"), "清空", "取消")) return;
            var result = await action();
            if (result.Success && history)
            {
                _historyGeneration++;
                _visibleHistory = [];
                RenderHistory();
            }
            SetStatus(result.Success ? (history ? "历史记录已清空。" : "翻译缓存已清空。") : (history ? "无法清空历史记录，请重试。" : "无法清空翻译缓存，请重试。"), !result.Success);
        }
        catch (Exception) { SetStatus(history ? "无法清空历史记录，请重试。" : "无法清空翻译缓存，请重试。", true); }
        finally
        {
            SetHistoryBusy(false);
            if (_historyRefreshPending && ReferenceEquals(Navigation.SelectedItem, HistoryNavigation))
            {
                _historyRefreshPending = false;
                await RefreshHistoryAsync();
            }
        }
    }

    public void LoadSettings(SettingsForm settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!string.IsNullOrWhiteSpace(settings.ProfileId)) _profileId = settings.ProfileId;
        _selectedProfileId = _profileId;
        _loadingSettings = true;
        _loadedProtocol = settings.Protocol;
        _loadedBaseUrl = settings.BaseUrl;
        _protocolEndpoints.Clear();
        _protocolEndpoints[settings.Protocol] = settings.BaseUrl;
        _protocolAdvanced.Clear();
        if (IsAdvancedProtocol(settings.Protocol))
            _protocolAdvanced[settings.Protocol] = (settings.CustomHeadersJson ?? string.Empty, settings.CustomBodyJson ?? string.Empty);
        CustomHeadersBox.Text = IsAdvancedProtocol(settings.Protocol) ? settings.CustomHeadersJson ?? string.Empty : string.Empty;
        CustomBodyBox.Text = IsAdvancedProtocol(settings.Protocol) ? settings.CustomBodyJson ?? string.Empty : string.Empty;
        _hasSavedApiKey = settings.HasSavedApiKey;
        _hasSavedSecondaryCredential = settings.HasSavedSecondaryCredential;
        NameBox.Text = settings.Name;
        ProtocolBox.SelectedIndex = -1;
        foreach (ComboBoxItem item in ProtocolBox.Items)
        {
            if (item.Tag as string == settings.Protocol)
            {
                ProtocolBox.SelectedItem = item;
                break;
            }
        }
        BaseUrlBox.Text = settings.BaseUrl;
        ModelBox.Text = settings.ModelId;
        SelectQwenModel(settings.Protocol == "QwenMt" ? settings.ModelId : string.Empty);
        SelectQwenRegion(settings.BaseUrl);
        ApiKeyBox.Password = string.Empty;
        SecondaryKeyBox.Password = string.Empty;
        UpdateKeyHint();
        TimeoutBox.Text = settings.TimeoutSeconds.ToString();
        SourceLanguageBox.Text = settings.SourceLanguage ?? string.Empty;
        SelectMachineSourceLanguage(settings.SourceLanguage);
        SelectTargetLanguage(settings.TargetLanguage);
        StyleBox.Text = settings.Style ?? string.Empty;
        SelectionHotkeyBox.Text = settings.SelectionHotkey;
        WholeHotkeyBox.Text = settings.WholeControlHotkey;
        _loadingSettings = false;
        UpdateProtocolFields();
        _baseline = CaptureForm(currentOnly: true);
    }

    public void SetProfiles(IReadOnlyList<ProfileOption> profiles, string? activeProfileId)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        _updatingProfiles = true;
        try
        {
            ProfilesBox.Items.Clear();
            foreach (var profile in profiles)
                ProfilesBox.Items.Add(new ComboBoxItem { Content = profile.Name, Tag = profile.Id });
            _selectedProfileId = activeProfileId;
            SelectProfileItem(activeProfileId);
        }
        finally { _updatingProfiles = false; }
    }

    private void SelectProfileItem(string? id)
    {
        ProfilesBox.SelectedItem = ProfilesBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals(item.Tag as string, id, StringComparison.Ordinal));
    }

    private void SelectTargetLanguage(string language)
    {
        if (_savedTargetLanguageItem is not null)
        {
            TargetLanguageBox.Items.Remove(_savedTargetLanguageItem);
            _savedTargetLanguageItem = null;
        }

        var selected = TargetLanguageBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals(item.Tag as string, language, StringComparison.Ordinal));
        if (selected is null && !string.IsNullOrWhiteSpace(language))
        {
            // Keep a previously saved free-form language available without changing its value.
            selected = _savedTargetLanguageItem = new ComboBoxItem { Content = $"{language}{Localize("（已保存）")}", Tag = language };
            TargetLanguageBox.Items.Add(selected);
        }
        TargetLanguageBox.SelectedItem = selected;
    }

    private string SelectedProtocol => (ProtocolBox.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
    private static bool IsMachine(string protocol) => protocol is "AlibabaTranslate" or "BaiduTranslate" or "YoudaoTranslate" or "DeepLTranslate" or "QwenMt";
    private static bool IsAdvancedProtocol(string protocol) => protocol is "OpenAiChatCompletions" or "OpenAiResponses" or "AnthropicMessages" or "GeminiGenerateContent";
    private static bool NeedsModel(string protocol) => !IsMachine(protocol) || protocol == "QwenMt";
    private string SelectedModel => SelectedProtocol == "QwenMt"
        ? (QwenModelBox.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty
        : ModelBox.Text;
    private static bool NeedsSecondary(string protocol) => protocol is "AlibabaTranslate" or "BaiduTranslate" or "YoudaoTranslate";
    private bool CanUseSavedCredential => SelectedProtocol == _loadedProtocol &&
        (SelectedProtocol != "QwenMt" || ProviderCredentialPolicy.CanReuse(ApiProtocol.QwenMt, _loadedBaseUrl, BaseUrlBox.Text));
    private string SelectedSourceLanguage => IsMachine(SelectedProtocol)
        ? (MachineSourceLanguageBox.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty
        : SourceLanguageBox.Text;

    private void SelectMachineSourceLanguage(string? language)
    {
        var value = language ?? string.Empty;
        var item = MachineSourceLanguageBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(x => string.Equals(x.Tag as string, value, StringComparison.Ordinal));
        if (item is null && value.Length != 0)
        {
            item = new ComboBoxItem { Content = $"{value}{Localize("（已保存）")}", Tag = value };
            MachineSourceLanguageBox.Items.Add(item);
        }
        MachineSourceLanguageBox.SelectedItem = item;
    }

    private void SelectQwenModel(string model)
    {
        if (_savedQwenModelItem is not null)
        {
            QwenModelBox.Items.Remove(_savedQwenModelItem);
            _savedQwenModelItem = null;
        }
        var item = QwenModelBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(x => string.Equals(x.Tag as string, model, StringComparison.Ordinal));
        if (item is null && !string.IsNullOrWhiteSpace(model))
        {
            item = _savedQwenModelItem = new ComboBoxItem { Content = $"{model}{Localize("（已保存）")}", Tag = model };
            QwenModelBox.Items.Add(item);
        }
        QwenModelBox.SelectedItem = item ?? QwenModelBox.Items[0];
    }

    private void SelectQwenRegion(string baseUrl)
    {
        var item = QwenRegionBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(x => string.Equals(x.Tag as string, baseUrl, StringComparison.OrdinalIgnoreCase));
        QwenRegionBox.SelectedItem = item ?? QwenRegionBox.Items[2];
    }

    private void BaseUrl_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingSettings || SelectedProtocol != "QwenMt" || QwenRegionBox is null) return;
        if (ApiKeyBox is not null) ApiKeyBox.Password = string.Empty;
        SelectQwenRegion(BaseUrlBox.Text);
        UpdateKeyHint();
    }

    private void QwenRegion_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings || SelectedProtocol != "QwenMt" || BaseUrlBox is null) return;
        var url = (QwenRegionBox.SelectedItem as ComboBoxItem)?.Tag as string;
        if (url is not null && url != "custom") BaseUrlBox.Text = url;
    }

    private void Protocol_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings || ApiKeyBox is null || SecondaryKeyBox is null || MachineSourceLanguageBox is null || BaseUrlBox is null || CustomHeadersBox is null || CustomBodyBox is null) return;
        // Keep endpoints per protocol; never carry transient credentials across protocols.
        var previousProtocol = (e.RemovedItems.OfType<ComboBoxItem>().FirstOrDefault()?.Tag as string) ?? string.Empty;
        if (previousProtocol.Length != 0) _protocolEndpoints[previousProtocol] = BaseUrlBox.Text;
        if (IsAdvancedProtocol(previousProtocol))
            _protocolAdvanced[previousProtocol] = (CustomHeadersBox.Text, CustomBodyBox.Text);
        var advanced = _protocolAdvanced.GetValueOrDefault(SelectedProtocol, (string.Empty, string.Empty));
        CustomHeadersBox.Text = advanced.Item1;
        CustomBodyBox.Text = advanced.Item2;
        ApiKeyBox.Password = string.Empty;
        SecondaryKeyBox.Password = string.Empty;
        BaseUrlBox.Text = _protocolEndpoints.GetValueOrDefault(SelectedProtocol, string.Empty);
        if (SelectedProtocol == "QwenMt")
        {
            if (QwenModelBox.SelectedItem is null) SelectQwenModel(string.Empty);
            if (string.IsNullOrWhiteSpace(BaseUrlBox.Text))
                BaseUrlBox.Text = (QwenRegionBox.Items[0] as ComboBoxItem)?.Tag as string ?? string.Empty;
            SelectQwenRegion(BaseUrlBox.Text);
        }
        if (IsMachine(SelectedProtocol) && !IsMachine(previousProtocol)) SelectMachineSourceLanguage(SourceLanguageBox.Text);
        else if (!IsMachine(SelectedProtocol) && IsMachine(previousProtocol))
            SourceLanguageBox.Text = (MachineSourceLanguageBox.SelectedItem as ComboBoxItem)?.Tag as string ?? SourceLanguageBox.Text;
        UpdateProtocolFields();
    }

    private void UpdateProtocolFields()
    {
        var protocol = SelectedProtocol;
        var machine = IsMachine(protocol);
        var secondary = NeedsSecondary(protocol);
        var qwen = protocol == "QwenMt";
        AdvancedSettings.Visibility = IsAdvancedProtocol(protocol) ? Visibility.Visible : Visibility.Collapsed;
        ModelLabel.Visibility = machine ? Visibility.Collapsed : Visibility.Visible;
        ModelBox.Visibility = machine ? Visibility.Collapsed : Visibility.Visible;
        QwenModelLabel.Visibility = qwen ? Visibility.Visible : Visibility.Collapsed;
        QwenModelBox.Visibility = qwen ? Visibility.Visible : Visibility.Collapsed;
        QwenRegionLabel.Visibility = qwen ? Visibility.Visible : Visibility.Collapsed;
        QwenRegionBox.Visibility = qwen ? Visibility.Visible : Visibility.Collapsed;
        QwenRegionHint.Visibility = qwen ? Visibility.Visible : Visibility.Collapsed;
        StyleLabel.Visibility = machine ? Visibility.Collapsed : Visibility.Visible;
        StyleBox.Visibility = machine ? Visibility.Collapsed : Visibility.Visible;
        MachineStyleHint.Visibility = machine ? Visibility.Visible : Visibility.Collapsed;
        MachineStyleHint.Text = Localize(protocol == "AlibabaTranslate"
            ? "机器翻译不使用翻译风格设置；阿里云暂不支持繁體中文。"
            : "机器翻译不使用翻译风格设置。");
        SourceLanguageBox.Visibility = machine ? Visibility.Collapsed : Visibility.Visible;
        MachineSourceLanguageBox.Visibility = machine ? Visibility.Visible : Visibility.Collapsed;
        SecondaryKeyLabel.Visibility = secondary ? Visibility.Visible : Visibility.Collapsed;
        SecondaryKeyBox.Visibility = secondary ? Visibility.Visible : Visibility.Collapsed;
        SecondaryKeyHint.Visibility = secondary ? Visibility.Visible : Visibility.Collapsed;
        ApiKeyLabel.Text = Localize(protocol switch
        {
            "AlibabaTranslate" => "AccessKey ID",
            "BaiduTranslate" => "APP ID",
            "YoudaoTranslate" => "应用 ID",
            _ => "API Key"
        });
        SecondaryKeyLabel.Text = Localize(protocol == "AlibabaTranslate" ? "AccessKey Secret" : "应用密钥");
        ApiKeyHint.Text = Localize(protocol switch
        {
            "AlibabaTranslate" => "API Key 与地域须一致；也可使用业务空间专属 Base URL。",
            _ when CanUseSavedCredential && _hasSavedApiKey => "已保存凭据；留空可继续使用，输入新值可替换。",
            _ => "凭据会在保存时交由应用安全存储。"
        });
        SecondaryKeyHint.Text = Localize(CanUseSavedCredential && _hasSavedSecondaryCredential ? "已保存密钥；留空可继续使用，输入新值可替换。" : "密钥会在保存时交由应用安全存储。");
    }

    private string SelectedTargetLanguage => (TargetLanguageBox.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;

    private Draft CaptureForm(bool currentOnly = false)
    {
        var advanced = currentOnly
            ? new Dictionary<string, (string Headers, string Body)>(StringComparer.Ordinal)
            : new Dictionary<string, (string Headers, string Body)>(_protocolAdvanced, StringComparer.Ordinal);
        if (IsAdvancedProtocol(SelectedProtocol))
            advanced[SelectedProtocol] = (CustomHeadersBox.Text, CustomBodyBox.Text);
        var snapshot = JsonSerializer.Serialize(advanced.Where(pair => pair.Value.Headers.Length != 0 || pair.Value.Body.Length != 0)
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new[] { pair.Key, pair.Value.Headers, pair.Value.Body }));
        return new Draft(NameBox.Text, SelectedProtocol, BaseUrlBox.Text, SelectedModel, TimeoutBox.Text, SelectedSourceLanguage,
            SelectedTargetLanguage, StyleBox.Text, SelectionHotkeyBox.Text, WholeHotkeyBox.Text, snapshot);
    }

    private bool HasUnsavedChanges()
    {
        if (_baseline is null) return true;
        return !string.IsNullOrEmpty(ApiKeyBox.Password) || !string.IsNullOrEmpty(SecondaryKeyBox.Password) || CaptureForm() != _baseline;
    }

    public void SetStatus(string message, bool isError = false)
    {
        if (_disposed) return;
        _statusMessage = message;
        StatusText.Text = Localize(message);
        StatusBar.SetResourceReference(Border.BorderBrushProperty, isError ? "ErrorBrush" : "BorderBrush");
        StatusBar.SetResourceReference(Border.BackgroundProperty, isError ? "ErrorSurfaceBrush" : "StatusBrush");
        StatusText.SetResourceReference(TextBlock.ForegroundProperty, isError ? "ErrorBrush" : "SecondaryTextBrush");
        StatusIcon.Visibility = isError ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetResult(string? text)
    {
        if (_disposed) return;
        ResultBox.Text = text ?? string.Empty;
        CopyButton.IsEnabled = !string.IsNullOrEmpty(text);
        ApplyButton.IsEnabled = !_applyingResult && !string.IsNullOrEmpty(text);
    }

    public void SetApplyAvailable(bool available)
    {
        if (_disposed) return;
        ApplyButton.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        ApplyButton.IsEnabled = available && !_applyingResult && !string.IsNullOrEmpty(ResultBox.Text);
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(SaveRequested, true);
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(TestConnectionRequested, false);
    }

    private async Task RunActionAsync(Func<SettingsForm, Task<SettingsActionResult>>? action, bool saving)
    {
        if (_busy) return;
        if (action is null)
        {
            SetStatus("此功能尚未连接。", true);
            return;
        }
        if (!TryGetForm(out var form, out var error))
        {
            Navigation.SelectedItem = error switch
            {
                "阿里云机器翻译暂不支持所选的繁體中文；请选择其他语言或服务。" or
                "快捷键须包含 Ctrl、Alt 或 Shift 和一个字母、数字或 F1–F24 功能键；F12 及 Win 组合不可用。" or
                "两个翻译快捷键不能相同。" => TranslationNavigation,
                "请填写服务名称、目标语言，选择服务类型；AI 服务还需填写模型。" when string.IsNullOrEmpty(SelectedTargetLanguage) => TranslationNavigation,
                _ => ServiceNavigation
            };
            if (error is "自定义请求头必须为空或有效的 JSON 对象。" or "自定义请求体必须为空或有效的 JSON 对象。")
                AdvancedSettings.IsExpanded = true;
            SetStatus(error, true);
            return;
        }

        SetBusy(true);
        SetStatus(saving ? "正在保存设置…" : "正在测试连接…");
        try
        {
            var result = await action(form!);
            if (_disposed) return;
            if (saving && result.Success)
            {
                _loadedProtocol = form!.Protocol;
                _loadedBaseUrl = form.BaseUrl;
                _hasSavedApiKey = true;
                _hasSavedSecondaryCredential = NeedsSecondary(form.Protocol);
                ApiKeyBox.Password = string.Empty;
                SecondaryKeyBox.Password = string.Empty;
                UpdateKeyHint();
                _baseline = CaptureForm(currentOnly: true);
            }
            if (!result.Success && result.Message == "高级请求设置无效，请检查 JSON 和受保护的请求字段。")
            {
                Navigation.SelectedItem = ServiceNavigation;
                AdvancedSettings.IsExpanded = true;
            }
            SetStatus(result.Message, !result.Success);
        }
        catch (Exception)
        {
            // Do not surface exception text, which may contain credentials or request data.
            SetStatus(saving ? "保存失败，请检查设置后重试。" : "连接测试失败，请检查设置后重试。", true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        if (_disposed) return;
        _busy = busy;
        ProfilesBox.IsEnabled = !busy;
        AddProfileButton.IsEnabled = !busy;
        DeleteProfileButton.IsEnabled = !busy;
        SourceLanguageBox.IsEnabled = !busy;
        MachineSourceLanguageBox.IsEnabled = !busy;
        SecondaryKeyBox.IsEnabled = !busy;
        TargetLanguageBox.IsEnabled = !busy;
        StyleBox.IsEnabled = !busy;
        SelectionHotkeyBox.IsEnabled = !busy;
        WholeHotkeyBox.IsEnabled = !busy;
        NameBox.IsEnabled = !busy;
        ProtocolBox.IsEnabled = !busy;
        BaseUrlBox.IsEnabled = !busy;
        ModelBox.IsEnabled = !busy;
        QwenModelBox.IsEnabled = !busy;
        QwenRegionBox.IsEnabled = !busy;
        ApiKeyBox.IsEnabled = !busy;
        TimeoutBox.IsEnabled = !busy;
        AdvancedSettings.IsEnabled = !busy;
        SaveButton.IsEnabled = !busy;
        TestButton.IsEnabled = !busy;
        BusyIndicator.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Profiles_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingProfiles || _busy) return;
        var id = (ProfilesBox.SelectedItem as ComboBoxItem)?.Tag as string;
        if (id is null || id == _selectedProfileId) return;
        var previousId = _selectedProfileId;
        SetBusy(true);
        try
        {
            if (!await ConfirmDiscardAsync() || SelectProfileRequested is null)
            {
                if (SelectProfileRequested is null) SetStatus("服务切换尚未连接。", true);
                return;
            }
            var result = await SelectProfileRequested(id);
            if (result.Success) _selectedProfileId = id;
            SetStatus(result.Message, !result.Success);
        }
        catch (Exception) { SetStatus("无法切换服务，请重试。", true); }
        finally
        {
            _updatingProfiles = true;
            try { SelectProfileItem(_selectedProfileId ?? previousId); }
            finally { _updatingProfiles = false; SetBusy(false); }
        }
    }

    private async void AddProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            if (!await ConfirmDiscardAsync()) return;
            if (AddProfileRequested is null) { SetStatus("新增服务尚未连接。", true); return; }
            var result = await AddProfileRequested();
            SetStatus(result.Message, !result.Success);
        }
        catch (Exception) { SetStatus("无法新增服务，请重试。", true); }
        finally { SetBusy(false); }
    }

    private async void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _selectedProfileId is null) return;
        SetBusy(true);
        try
        {
            if (!await ConfirmDiscardAsync()) return;
            if (DeleteProfileRequested is null) { SetStatus("删除服务尚未连接。", true); return; }
            if (!await ConfirmAsync("删除服务？", "此操作将删除当前服务配置及其保存的密钥。", "删除", "取消")) return;
            var result = await DeleteProfileRequested(_selectedProfileId);
            SetStatus(result.Message, !result.Success);
        }
        catch (Exception) { SetStatus("无法删除服务，请重试。", true); }
        finally { SetBusy(false); }
    }

    private Task<bool> ConfirmAsync(string title, string message, string acceptText, string cancelText)
    {
        var owner = Window.GetWindow(this);
        if (owner is null || _disposed || owner.Dispatcher.HasShutdownStarted) return Task.FromResult(false);
        var content = BuildConfirmationContent(Localize(message), Localize(acceptText), Localize(cancelText), out var accept, out var cancel);
        var dialog = new Window
        {
            Owner = owner,
            Title = Localize(title),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            ShowInTaskbar = false,
            FontFamily = FontFamily,
            FontSize = FontSize,
            MinWidth = 360,
            MaxWidth = 560,
            Content = content
        };
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _activeDialogs.Add(dialog);
        accept.Click += (_, _) => { completion.TrySetResult(true); dialog.Close(); };
        cancel.Click += (_, _) => { completion.TrySetResult(false); dialog.Close(); };
        dialog.Closed += (_, _) =>
        {
            _activeDialogs.Remove(dialog);
            if (!_disposed && !owner.Dispatcher.HasShutdownStarted) owner.IsEnabled = true;
            completion.TrySetResult(false);
        };
        owner.IsEnabled = false;
        dialog.Show();
        return completion.Task;
    }

    private static Border BuildConfirmationContent(string message, string acceptText, string cancelText, out Button accept, out Button cancel)
    {
        var panel = new StackPanel { Margin = new Thickness(24), MinWidth = 320, MaxWidth = 480 };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 24) });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        cancel = new Button { Content = cancelText, IsCancel = true, Margin = new Thickness(0, 0, 10, 0) };
        accept = new Button { Content = acceptText, IsDefault = true, Style = (Style)Application.Current.FindResource("PrimaryButton") };
        actions.Children.Add(cancel);
        actions.Children.Add(accept);
        panel.Children.Add(actions);
        var border = new Border { Child = panel };
        border.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        return border;
    }

    private async Task<bool> ConfirmDiscardAsync()
    {
        if (!HasUnsavedChanges()) return true;
        return await ConfirmAsync("放弃未保存的更改？", "切换或修改服务列表会放弃当前页面未保存的设置和密钥输入。", "放弃更改", "返回编辑");
    }

    private bool TryGetForm(out SettingsForm? form, out string error)
    {
        form = null;
        error = string.Empty;
        var name = NameBox.Text.Trim();
        var baseUrl = BaseUrlBox.Text.Trim();
        var model = SelectedModel.Trim();
        var target = SelectedTargetLanguage;
        if (SelectedProtocol == "AlibabaTranslate" && (target == "繁體中文" || SelectedSourceLanguage == "繁體中文"))
        {
            error = "阿里云机器翻译暂不支持所选的繁體中文；请选择其他语言或服务。";
            return false;
        }
        if (name.Length == 0 || target.Length == 0 || ProtocolBox.SelectedItem is not ComboBoxItem selected || selected.Tag is not string protocol ||
            (NeedsModel(protocol) && model.Length == 0))
        {
            error = "请填写服务名称、目标语言，选择服务类型；AI 服务还需填写模型。";
            return false;
        }
        if (baseUrl.Length != 0 && (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)))
        {
            error = "自定义服务地址必须使用 HTTPS；本机 localhost 可使用 HTTP，且不能包含凭据、查询参数或片段。";
            return false;
        }
        if (!int.TryParse(TimeoutBox.Text, out var timeout) || timeout < 1 || timeout > 600)
        {
            error = "请求超时须为 1 到 600 秒之间的整数。";
            return false;
        }
        if (!TryNormalizeHotkey(SelectionHotkeyBox.Text, out var selection) ||
            !TryNormalizeHotkey(WholeHotkeyBox.Text, out var whole))
        {
            error = "快捷键须包含 Ctrl、Alt 或 Shift 和一个字母、数字或 F1–F24 功能键；F12 及 Win 组合不可用。";
            return false;
        }
        if (selection == whole)
        {
            error = "两个翻译快捷键不能相同。";
            return false;
        }
        if ((!CanUseSavedCredential || !_hasSavedApiKey) && string.IsNullOrWhiteSpace(ApiKeyBox.Password))
        {
            error = "请输入服务凭据。";
            return false;
        }
        if (NeedsSecondary(protocol) && (!CanUseSavedCredential || !_hasSavedSecondaryCredential) && string.IsNullOrWhiteSpace(SecondaryKeyBox.Password))
        {
            error = "请输入应用密钥。";
            return false;
        }
        if (IsAdvancedProtocol(protocol) && !IsJsonObjectOrEmpty(CustomHeadersBox.Text))
        {
            error = "自定义请求头必须为空或有效的 JSON 对象。";
            return false;
        }
        if (IsAdvancedProtocol(protocol) && !IsJsonObjectOrEmpty(CustomBodyBox.Text))
        {
            error = "自定义请求体必须为空或有效的 JSON 对象。";
            return false;
        }
        form = new SettingsForm(_profileId, name, protocol, baseUrl, NeedsModel(protocol) ? model : "", ApiKeyBox.Password,
            CanUseSavedCredential && _hasSavedApiKey, timeout, Optional(SelectedSourceLanguage), target,
            Optional(StyleBox.Text), selection, whole,
            NeedsSecondary(protocol) ? SecondaryKeyBox.Password : "", CanUseSavedCredential && _hasSavedSecondaryCredential,
            IsAdvancedProtocol(protocol) && !string.IsNullOrWhiteSpace(CustomHeadersBox.Text) ? CustomHeadersBox.Text : "",
            IsAdvancedProtocol(protocol) && !string.IsNullOrWhiteSpace(CustomBodyBox.Text) ? CustomBodyBox.Text : "");
        return true;
    }

    private static bool IsJsonObjectOrEmpty(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        try
        {
            using var document = JsonDocument.Parse(value);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException) { return false; }
    }

    private static string? Optional(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // The controller also checks foreground-window identity before forwarding a registered shortcut.
    private TextBox? RecordingHotkeyBox => IsVisible && _ownerWindow?.IsActive == true &&
        ReferenceEquals(Navigation.SelectedItem, TranslationNavigation) && !_busy
        ? SelectionHotkeyBox.IsKeyboardFocusWithin ? SelectionHotkeyBox
            : WholeHotkeyBox.IsKeyboardFocusWithin ? WholeHotkeyBox : null
        : null;

    public bool IsRecordingShortcut => RecordingHotkeyBox is not null;

    public bool CaptureRegisteredShortcut(string shortcut)
    {
        var box = RecordingHotkeyBox;
        if (box is null) return false;
        if (TryNormalizeHotkey(shortcut, out var normalized)) SetRecordedHotkey(box, normalized);
        else SetStatus("快捷键须包含 Ctrl、Alt 或 Shift 和一个字母、数字或 F1–F24 功能键；F12 及 Win 组合不可用。", true);
        return true;
    }

    private void Hotkey_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || RecordingHotkeyBox != box) return;
        try
        {
            var result = ShortcutRecorder.ProcessKey(e.Key, Keyboard.Modifiers, e.SystemKey, e.IsRepeat);
            if (result.Status == ShortcutRecordingStatus.Ignored) { e.Handled = true; return; }
            if (result.Status == ShortcutRecordingStatus.Navigate) return;
            e.Handled = true;
            if (result.Status == ShortcutRecordingStatus.Cancelled)
            {
                CancelShortcutRecording();
                return;
            }
            var parts = new List<string>();
            if ((result.Modifiers & 2) != 0) parts.Add("Ctrl");
            if ((result.Modifiers & 1) != 0) parts.Add("Alt");
            if ((result.Modifiers & 4) != 0) parts.Add("Shift");
            var code = (int)result.VirtualKey;
            var keyName = code is >= 0x41 and <= 0x5A or >= 0x30 and <= 0x39
                ? ((char)code).ToString() : $"F{code - 0x6F}";
            parts.Add(keyName);
            SetRecordedHotkey(box, string.Join("+", parts));
        }
        catch (Exception)
        {
            e.Handled = true;
            CancelShortcutRecording();
            SetStatus("快捷键录制失败，请重新聚焦快捷键框。", true);
        }
    }

    private void SetRecordedHotkey(TextBox box, string normalized)
    {
        var other = box == SelectionHotkeyBox ? WholeHotkeyBox : SelectionHotkeyBox;
        if (TryNormalizeHotkey(other.Text, out var otherShortcut) && normalized == otherShortcut)
        {
            SetStatus("两个翻译快捷键不能相同。", true);
            return;
        }
        box.Text = normalized;
        SetStatus("快捷键已录制；保存设置后生效。");
    }

    private void Page_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false) CancelShortcutRecording();
        else NotifyShortcutRecordingState();
    }

    private void ShortcutFocusChanged(object sender, KeyboardFocusChangedEventArgs e) => NotifyShortcutRecordingState();

    private void NotifyShortcutRecordingState()
    {
        if (_disposed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!_disposed) ShortcutRecordingChanged?.Invoke(IsRecordingShortcut);
        }, DispatcherPriority.Input);
    }

    private static bool TryNormalizeHotkey(string text, out string normalized)
    {
        normalized = string.Empty;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length < 2) return false;
        var modifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (!new[] { "Ctrl", "Alt", "Shift", "Win" }.Contains(parts[i], StringComparer.OrdinalIgnoreCase) ||
                !modifiers.Add(parts[i])) return false;
        }
        var key = parts[^1].ToUpperInvariant();
        var validKey = key.Length == 1 && ((key[0] >= 'A' && key[0] <= 'Z') || (key[0] >= '0' && key[0] <= '9'));
        validKey |= key.Length >= 2 && key[0] == 'F' && int.TryParse(key[1..], out var number) && number is >= 1 and <= 24 && key == $"F{number}";
        if (!validKey || key == "F12" || modifiers.Contains("Win")) return false;
        normalized = string.Join("+", new[] { "Ctrl", "Alt", "Shift", "Win" }.Where(modifiers.Contains).Append(key));
        return true;
    }

    private void UpdateKeyHint()
    {
        ApiKeyHint.Text = Localize(CanUseSavedCredential && _hasSavedApiKey ? "已保存凭据；留空可继续使用，输入新值可替换。"
            : SelectedProtocol == "QwenMt" && _loadedProtocol == "QwenMt" && _hasSavedApiKey
                ? "服务地址已更改，请输入对应地域的 API Key。"
                : "凭据会在保存时交由应用安全存储。");
        SecondaryKeyHint.Text = Localize(CanUseSavedCredential && _hasSavedSecondaryCredential ? "已保存密钥；留空可继续使用，输入新值可替换。" : "密钥会在保存时交由应用安全存储。");
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        var text = ResultBox.Text;
        var action = ApplyResultRequested;
        if (_applyingResult || string.IsNullOrEmpty(text)) return;
        if (action is null)
        {
            SetStatus("暂不支持应用译文，请复制结果后手动粘贴。", true);
            return;
        }
        _applyingResult = true;
        ApplyButton.IsEnabled = false;
        try
        {
            var result = await action(text);
            if (_disposed) return;
            SetStatus(result.Message, !result.Success);
        }
        catch (Exception)
        {
            SetStatus("无法应用译文，请复制结果后手动粘贴。", true);
        }
        finally
        {
            if (!_disposed)
            {
                _applyingResult = false;
                ApplyButton.IsEnabled = !string.IsNullOrEmpty(ResultBox.Text);
            }
        }
    }

    public void Cleanup()
    {
        if (_disposed) return;
        _disposed = true;
        _historyGeneration++;
        var updateCancellation = _updateCancellation;
        _updateCancellation = null;
        try { updateCancellation?.Cancel(); } catch (AggregateException) { }
        ShortcutRecordingChanged?.Invoke(false);
        IsVisibleChanged -= Page_IsVisibleChanged;
        Loaded -= Page_Loaded;
        Unloaded -= Page_Unloaded;
        SelectionHotkeyBox.GotKeyboardFocus -= ShortcutFocusChanged;
        SelectionHotkeyBox.LostKeyboardFocus -= ShortcutFocusChanged;
        WholeHotkeyBox.GotKeyboardFocus -= ShortcutFocusChanged;
        WholeHotkeyBox.LostKeyboardFocus -= ShortcutFocusChanged;
        DetachOwnerWindow();
        foreach (var dialog in _activeDialogs.ToArray())
            try { dialog.Close(); } catch (InvalidOperationException) { }
        _activeDialogs.Clear();
        _themeResources.Dispose();
        ShortcutRecordingChanged = null;
        ApplicationSettingsChanged = null;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(ResultBox.Text)) return;
        try
        {
            Clipboard.SetText(ResultBox.Text);
            SetStatus("结果已复制到剪贴板。");
            ResultCopied?.Invoke(ResultBox.Text);
        }
        catch (Exception)
        {
            SetStatus("无法复制结果，请手动选择并复制。", true);
        }
    }
}
