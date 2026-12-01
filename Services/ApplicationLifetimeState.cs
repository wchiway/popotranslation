using System;

namespace popotranslation.Services;

internal sealed class ApplicationLifetimeState
{
    private readonly object _gate = new();
    private readonly bool _silentLaunch;
    private bool _activationRequested;
    private bool _initialized;
    private bool _trayAvailable;
    private bool _exiting;

    internal ApplicationLifetimeState(bool silentLaunch)
    {
        _silentLaunch = silentLaunch;
    }

    internal bool IsInitialized
    {
        get { lock (_gate) return _initialized; }
    }

    internal bool IsExiting
    {
        get { lock (_gate) return _exiting; }
    }

    internal bool TrayAvailable
    {
        get { lock (_gate) return _initialized && _trayAvailable; }
    }

    internal bool ShouldActivateExistingInstance => !_silentLaunch;

    internal bool RequestActivation()
    {
        lock (_gate)
        {
            if (_exiting) return false;
            _activationRequested = true;
            return _initialized;
        }
    }

    internal bool CompleteInitialization(bool trayAvailable)
    {
        lock (_gate)
        {
            if (_exiting || _initialized) return false;
            _initialized = true;
            _trayAvailable = trayAvailable;
            return !_silentLaunch || _activationRequested || !trayAvailable;
        }
    }

    internal bool TryBeginExit()
    {
        lock (_gate)
        {
            if (_exiting) return false;
            _exiting = true;
            return true;
        }
    }
}
