#nullable enable

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.UI.Dispatching;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;

namespace YMusic.WinUI.ViewModels;

public abstract partial class BaseViewModel : ObservableObject, IDisposable
{
    private DispatcherQueue? _dispatcherQueue;
    private bool _disposed;

    public ILocalizationService? Loc => App.Services != null ? App.Loc : null;

    protected BaseViewModel()
    {
        try
        {
            WeakReferenceMessenger.Default.Register<BaseViewModel, LanguageChangedMessage>(this, static (recipient, message) =>
            {
                recipient.RunOnUi(() =>
                {
                    recipient.OnPropertyChanged(nameof(Loc));
                    recipient.OnLanguageChanged();
                });
            });
        }
        catch { }
    }

    protected virtual void OnLanguageChanged()
    {
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            try
            {
                CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default.UnregisterAll(this);
            }
            catch { }
        }
    }

    protected DispatcherQueue GetDispatcherQueue()
    {
        return _dispatcherQueue ??= (App.MainDispatcherQueue
            ?? DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("UI DispatcherQueue is not initialized. Ensure App.MainDispatcherQueue is set."));
    }

    public void RunOnUi(Action action)
    {
        var dq = App.MainDispatcherQueue ?? GetDispatcherQueue();
        if (dq.HasThreadAccess)
        {
            action();
        }
        else
        {
            dq.TryEnqueue(() => action());
        }
    }

    public Task RunOnUiAsync(Action action)
    {
        var dq = App.MainDispatcherQueue ?? GetDispatcherQueue();
        if (dq.HasThreadAccess)
        {
            action();
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dq.TryEnqueue(() =>
        {
            try
            {
                action();
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }))
        {
            tcs.TrySetResult();
        }
        return tcs.Task;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    private bool _isBusy;

    public bool IsNotBusy => !IsBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public void ClearError()
    {
        RunOnUi(() => ErrorMessage = null);
    }

    public void SetBusy(bool busy)
    {
        RunOnUi(() => IsBusy = busy);
    }

    public void SetError(string? message)
    {
        RunOnUi(() => ErrorMessage = message);
    }
}
