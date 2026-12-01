using System;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using popotranslation.Services;
using PopoTranslation.Windows.Diagnostics;

namespace popotranslation;

public sealed partial class MainWindow : Window
{
    private readonly ApplicationController _controller;
    private readonly WpfUiDispatcher _uiDispatcher;
    private readonly Action _exit;
    private Task? _initialization;
    private bool _exiting;

    public MainWindow(Action exit)
    {
        InitializeComponent();
        _exit = exit;
        Width = Math.Max(MinWidth, Math.Min(1180, SystemParameters.WorkArea.Width - 96));
        Height = Math.Max(MinHeight, Math.Min(900, SystemParameters.WorkArea.Height - 96));
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "PopoTranslation.ico");
        try
        {
            if (File.Exists(iconPath)) Icon = BitmapFrame.Create(new Uri(iconPath));
        }
        catch (Exception) { /* Keep the embedded icon if the runtime icon is unavailable. */ }
        _uiDispatcher = new WpfUiDispatcher(Dispatcher);
        _controller = new ApplicationController(Settings, _uiDispatcher, ShowSettings, exit, iconPath);
        Settings.ExitForUpdate = exit;
        Closing += OnClosing;
        Closed += OnClosed;
    }

    internal bool CanHide => _controller.CanHide;

    // Called once after EnsureHandle; hidden startup does not depend on Loaded.
    internal Task InitializeAsync() => _initialization ??= _controller.InitializeAsync();

    public void ShowSettings()
    {
        if (_exiting || Dispatcher.HasShutdownStarted) return;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void OnClosing(object? sender, CancelEventArgs args)
    {
        if (_exiting) return;
        if (_controller.CanHide)
        {
            args.Cancel = true;
            Hide();
            return;
        }
        // OnExplicitShutdown must not leave a process without a window or tray.
        _exit();
    }

    private void OnClosed(object? sender, EventArgs args)
    {
        if (!_exiting) _exit();
    }

    internal void PrepareForExit()
    {
        if (_exiting) return;
        _exiting = true;
        _uiDispatcher.Stop();
        Settings.ExitForUpdate = null;
        try { _controller.Dispose(); }
        finally { Settings.Cleanup(); }
    }
}
