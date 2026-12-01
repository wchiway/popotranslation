using System;

namespace popotranslation.Services;

// Enqueue preserves the asynchronous ordering of native callbacks and UI notifications.
internal interface IUiDispatcher
{
    bool HasThreadAccess { get; }
    bool TryEnqueue(Action callback);
}
