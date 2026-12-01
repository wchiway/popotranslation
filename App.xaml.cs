using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using popotranslation.Services;
using PopoTranslation.Windows.Diagnostics;

namespace popotranslation;

public partial class App : Application
{
    private const string InstanceMutexName = @"Local\PopoTranslation.SingleInstance";
    private const string ActivateEventName = @"Local\PopoTranslation.Activate";
    private readonly ApplicationLifetimeState _lifetime = new(
        StartupRegistration.IsSilentLaunch(Environment.GetCommandLineArgs()));
    private Mutex? _instanceMutex;
    private EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _activateWait;
    private MainWindow? _window;
    private bool _ownsMutex;
    private bool _instanceResourcesReleased;

    public App()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            // Create the event before acquiring the mutex. A second launch can signal
            // activation even while the owner is still constructing its UI/services.
            _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
            _instanceMutex = new Mutex(initiallyOwned: true, InstanceMutexName, out var createdNew);
            _ownsMutex = createdNew;
            if (!createdNew)
            {
                if (_lifetime.ShouldActivateExistingInstance) _activateEvent.Set();
                RequestExit();
                return;
            }
            _activateWait = ThreadPool.RegisterWaitForSingleObject(
                _activateEvent, (_, _) => OnActivationRequested(), null,
                Timeout.Infinite, executeOnlyOnce: false);
            var window = new MainWindow(RequestExit);
            _window = window;
            MainWindow = window;
            _ = new WindowInteropHelper(window).EnsureHandle();
            await window.InitializeAsync();
            if (_lifetime.CompleteInitialization(window.CanHide)) window.ShowSettings();
        }
        catch (Exception error)
        {
            DiagnosticLog.WriteCrash($"event=initialize-failed type={error.GetType().Name} hresult={error.HResult:X8}");
            if (!_lifetime.IsExiting)
            {
                var message = _window?.Settings.Localize("无法启动托盘或快捷键服务，请检查桌面环境后重启。")
                    ?? "无法启动托盘或快捷键服务，请检查桌面环境后重启。";
                MessageBox.Show(message, "PopoTranslation", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            RequestExit();
        }
    }

    private void OnActivationRequested()
    {
        if (!_lifetime.RequestActivation() || Dispatcher.HasShutdownStarted) return;
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_lifetime.IsExiting) _window?.ShowSettings();
            }));
        }
        catch (InvalidOperationException) when (_lifetime.IsExiting || Dispatcher.HasShutdownStarted) { }
    }

    internal void RequestExit()
    {
        if (!_lifetime.TryBeginExit()) return;
        _activateWait?.Unregister(null);
        _activateWait = null;
        try { _window?.PrepareForExit(); }
        catch (Exception error)
        {
            DiagnosticLog.WriteCrash($"event=shutdown-cleanup-failed type={error.GetType().Name}");
        }
        finally
        {
            ReleaseInstanceResources();
            Shutdown();
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // Never turn a Windows logoff/shutdown into close-to-tray.
        RequestExit();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _lifetime.TryBeginExit();
        try { _window?.PrepareForExit(); }
        finally
        {
            ReleaseInstanceResources();
            DispatcherUnhandledException -= OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
            TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
            base.OnExit(e);
        }
    }

    private void ReleaseInstanceResources()
    {
        if (_instanceResourcesReleased) return;
        _instanceResourcesReleased = true;
        _activateWait?.Unregister(null);
        _activateWait = null;
        _activateEvent?.Dispose();
        _activateEvent = null;
        if (_ownsMutex)
        {
            _instanceMutex?.ReleaseMutex();
            _ownsMutex = false;
        }
        _instanceMutex?.Dispose();
        _instanceMutex = null;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e) =>
        DiagnosticLog.WriteCrash($"event=unhandled-exception source=wpf type={e.Exception.GetType().Name} hresult={e.Exception.HResult:X8}");

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e) =>
        DiagnosticLog.WriteCrash($"event=unhandled-exception source=appdomain type={e.ExceptionObject?.GetType().Name ?? "unknown"} terminating={e.IsTerminating}");

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        DiagnosticLog.WriteCrash($"event=unobserved-task-exception type={e.Exception.InnerException?.GetType().Name ?? e.Exception.GetType().Name}");
        e.SetObserved();
    }
}
