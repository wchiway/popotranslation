using System;
using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace popotranslation.Views;

/// <summary>Applies page theme dictionaries and observes OS appearance preferences.</summary>
internal sealed class ThemeResources : IDisposable
{
    // APIs checked against Microsoft Learn and the installed .NET 10 SDK, 2026-12-01:
    // https://learn.microsoft.com/dotnet/api/microsoft.win32.systemevents.userpreferencechanged
    // https://learn.microsoft.com/dotnet/api/microsoft.win32.registrykey.opensubkey
    // The Windows appearance preference is read-only and falls back to light if unavailable.
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private readonly Dispatcher _dispatcher;
    private readonly ResourceDictionary _light;
    private readonly ResourceDictionary _dark;
    private readonly ResourceDictionary _resources;
    private readonly Func<bool> _systemIsDark;
    private readonly Func<bool> _isHighContrast;
    private readonly bool _observeSystemEvents;
    private bool _disposed;
    private string _requestedTheme = "System";

    internal ThemeResources(
        Dispatcher dispatcher,
        ResourceDictionary resources,
        Func<bool>? systemIsDark = null,
        bool observeSystemEvents = true,
        Func<bool>? isHighContrast = null)
    {
        _dispatcher = dispatcher;
        _resources = resources;
        _light = Load("Light.xaml");
        _dark = Load("Dark.xaml");
        _systemIsDark = systemIsDark ?? ReadSystemIsDark;
        _isHighContrast = isHighContrast ?? (() => SystemParameters.HighContrast);
        _observeSystemEvents = observeSystemEvents;
        if (_observeSystemEvents)
        {
            SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }
        Apply();
    }

    internal void SetTheme(string theme)
    {
        _requestedTheme = theme is "Light" or "Dark" ? theme : "System";
        Apply();
    }

    // Used by isolated checks to simulate an OS appearance-change notification.
    internal void RefreshSystemTheme() => Apply();

    private static ResourceDictionary Load(string file) => new()
    {
        Source = new Uri($"/popotranslation;component/Views/Styles/{file}", UriKind.Relative)
    };

    private static bool ReadSystemIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey, writable: false);
            var value = key?.GetValue("AppsUseLightTheme", 1, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return value is int lightMode && lightMode == 0;
        }
        catch (Exception exception) when (exception is IOException or SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void OnSystemParametersChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not ("HighContrast" or "") || _disposed) return;
        DispatchApply();
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_disposed || e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle)) return;
        DispatchApply();
    }

    private void DispatchApply()
    {
        if (_dispatcher.CheckAccess()) Apply();
        else if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
            _dispatcher.BeginInvoke(Apply, DispatcherPriority.DataBind);
    }

    private void Apply()
    {
        if (_disposed) return;
        var dark = _requestedTheme == "Dark" || (_requestedTheme == "System" && _systemIsDark());
        var selected = _isHighContrast() ? Load("HighContrast.xaml") : dark ? _dark : _light;
        if (_resources.MergedDictionaries.Count == 0)
            _resources.MergedDictionaries.Add(selected);
        else
            _resources.MergedDictionaries[0] = selected;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_observeSystemEvents)
        {
            SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        }
    }
}
