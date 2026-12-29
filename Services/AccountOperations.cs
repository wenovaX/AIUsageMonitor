using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

internal sealed record AccountResult(IRefreshableAccount? Account = null, string? ErrorKey = null);

// One reservation per window, including native dialogs and file pickers. Shutdown
// invalidates unanswered prompts immediately but waits for started writes/rollback.
internal sealed class AccountOperations(RefreshSession session, AccountDirectory directory)
{
    private Request? _current;
    internal bool Busy => _current != null;
    internal Request? TryBegin() =>
        Busy || !session.Loaded || session.Stopping ? null : _current = new(this);

    internal void Cancel() => _current?.Cancel();
    internal Task StopAsync()
    {
        var pending = _current;
        pending?.Cancel();
        return pending?.Finished ?? Task.CompletedTask;
    }

    private IObservedProvider Source(AiProvider id) => directory.Source(id);
    private bool Ready => session.Loaded && !session.Stopping;
    private Task ExclusiveAsync(RefreshKey key, Func<Task> action) => session.RunExclusiveAsync(key, action);
    private bool Matches(AiProvider provider, IRefreshableAccount account) =>
        ReferenceEquals(directory.Find(provider, account.id), account);

    internal sealed class Request(AccountOperations owner) : IDisposable
    {
        private CancellationTokenSource? _cancel;
        private TaskCompletionSource? _finished;
        internal Task Finished => _finished?.Task ?? Task.CompletedTask;
        internal bool Ready => owner._current == this && owner.Ready && _finished == null;
        internal CancellationToken Token => _cancel?.Token ?? throw new InvalidOperationException();
        internal void Cancel() => _cancel?.Cancel();

        internal async Task<AccountResult?> RunAsync(Func<Task<AccountResult>> work, string failureKey)
        {
            if (!Ready) return null;
            _cancel = new();
            _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
            try { return await work(); }
            catch (OperationCanceledException) when (Token.IsCancellationRequested || !owner.Ready) { return null; }
#if MAC_PERSONAL || WINDOWS_PROJECTS
            catch (TerminalBusyException) { return new(ErrorKey: TerminalBusyException.MessageKey); }
#endif
            catch (Exception ex)
            {
                Log.Error($"Account operation failed ({ex.GetType().Name})");
                return new(ErrorKey: failureKey);
            }
            finally
            {
                _cancel.Dispose();
                _cancel = null;
                _finished.TrySetResult();
                Release();
            }
        }

        internal Task<AccountResult?> AddObservedAsync(AiProvider provider) => RunAsync(async () =>
        {
            ObservedAccount? added = null;
            await ExclusiveAsync(new(provider, null), null, async () =>
            {
                added = await owner.Source(provider).AddAsync(Token);
                Check(provider, added);
            });
            return new(added);
        }, "login.connection_failed");

        internal Task RemoveObservedAsync(ObservedAccount account) =>
            owner.Source(account.Descriptor.Id).RemoveAsync(account, Token);

        internal void Check(AiProvider provider, IRefreshableAccount? expected)
        {
            Token.ThrowIfCancellationRequested();
            if (!owner.Ready || (expected != null && (expected.HasCredentialConflict || !owner.Matches(provider, expected))))
                throw new InvalidOperationException("Account changed during operation.");
        }

        internal Task ExclusiveAsync(RefreshKey key, IRefreshableAccount? expected, Func<Task> action)
        {
            Check(key.Provider, expected);
            return owner.ExclusiveAsync(key, () =>
            {
                Check(key.Provider, expected);
                return action();
            });
        }

        private void Release()
        {
            if (owner._current == this) owner._current = null;
        }

        public void Dispose()
        {
            if (_cancel != null) Cancel();
            else Release();
        }
    }
}
