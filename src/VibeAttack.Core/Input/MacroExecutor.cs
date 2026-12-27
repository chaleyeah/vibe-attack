using System.Threading.Channels;
using VibeAttack.Core.Config;

namespace VibeAttack.Core.Input;

public sealed class MacroExecutor : IDisposable
{
    private readonly record struct MacroRequest(
        IReadOnlyList<KeyCode> Keys,
        KeyCode? OpenerKey,
        OpenerMode OpenerMode,
        int OpenerDelayMs,
        int DwellMs,
        int GapMs,
        TaskCompletionSource? Completion,
        CancellationToken CancellationToken);

    private readonly IKeyInjector _injector;
    private readonly Channel<MacroRequest> _queue;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Task _worker;
    private readonly object _idleLock = new();
    private int _pendingCount;
    private TaskCompletionSource _idleTcs = NewCompletedTcs();
    private bool _disposed;

    public MacroExecutor(IKeyInjector injector)
    {
        _injector = injector ?? throw new ArgumentNullException(nameof(injector));
        _queue = Channel.CreateUnbounded<MacroRequest>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

        _worker = Task.Factory.StartNew(
            WorkerLoopAsync,
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).Unwrap();
    }

    public void Enqueue(
        IReadOnlyList<KeyCode> keys,
        KeyCode? openerKey,
        OpenerMode openerMode,
        int openerDelayMs,
        int dwellMs,
        int gapMs)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(keys);

        IncrementPending();
        var request = new MacroRequest(
            keys.ToArray(),
            openerKey,
            openerMode,
            Math.Max(0, openerDelayMs),
            Math.Max(1, dwellMs),
            Math.Max(0, gapMs),
            Completion: null,
            CancellationToken.None);

        if (!_queue.Writer.TryWrite(request))
        {
            DecrementPending();
            throw new InvalidOperationException("Macro executor queue is closed.");
        }
    }

    public Task ExecuteNowAsync(
        IReadOnlyList<KeyCode> keys,
        KeyCode? openerKey,
        OpenerMode openerMode,
        int openerDelayMs,
        int dwellMs,
        int gapMs,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(keys);

        if (ct.IsCancellationRequested)
        {
            return Task.FromCanceled(ct);
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IncrementPending();
        var request = new MacroRequest(
            keys.ToArray(),
            openerKey,
            openerMode,
            Math.Max(0, openerDelayMs),
            Math.Max(1, dwellMs),
            Math.Max(0, gapMs),
            tcs,
            ct);

        if (!_queue.Writer.TryWrite(request))
        {
            DecrementPending();
            tcs.TrySetCanceled();
        }

        return tcs.Task;
    }

    public Task WaitForIdleAsync(CancellationToken ct = default)
    {
        Task idleTask;
        lock (_idleLock)
        {
            idleTask = _idleTcs.Task;
        }

        return ct.CanBeCanceled ? idleTask.WaitAsync(ct) : idleTask;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _queue.Writer.TryComplete();
        _disposeCts.Cancel();

        try
        {
            _worker.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Ignore shutdown errors.
        }

        _disposeCts.Dispose();
    }

    private async Task WorkerLoopAsync()
    {
        var reader = _queue.Reader;
        try
        {
            while (await reader.WaitToReadAsync(_disposeCts.Token).ConfigureAwait(false))
            {
                while (reader.TryRead(out var req))
                {
                    await ProcessRequestAsync(req).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        finally
        {
            while (reader.TryRead(out var remaining))
            {
                remaining.Completion?.TrySetCanceled();
                DecrementPending();
            }
        }
    }

    private async Task ProcessRequestAsync(MacroRequest req)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token, req.CancellationToken);
        var ct = linked.Token;

        try
        {
            await ExecuteSequenceAsync(req, ct).ConfigureAwait(false);
            req.Completion?.TrySetResult();
        }
        catch (OperationCanceledException)
        {
            req.Completion?.TrySetCanceled(req.CancellationToken);
        }
        catch (Exception ex)
        {
            req.Completion?.TrySetException(ex);
        }
        finally
        {
            DecrementPending();
        }
    }

    private async Task ExecuteSequenceAsync(MacroRequest req, CancellationToken ct)
    {
        var useOpener = req.OpenerKey.HasValue && req.OpenerMode != OpenerMode.None;
        var openerHeld = false;

        try
        {
            if (useOpener)
            {
                var opener = req.OpenerKey!.Value;
                if (req.OpenerMode == OpenerMode.Tap)
                {
                    _injector.KeyDown(opener);
                    try
                    {
                        await Task.Delay(req.DwellMs, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        _injector.KeyUp(opener);
                    }

                    if (req.OpenerDelayMs > 0)
                    {
                        await Task.Delay(req.OpenerDelayMs, ct).ConfigureAwait(false);
                    }
                }
                else if (req.OpenerMode == OpenerMode.Hold)
                {
                    _injector.KeyDown(opener);
                    openerHeld = true;
                    if (req.OpenerDelayMs > 0)
                    {
                        await Task.Delay(req.OpenerDelayMs, ct).ConfigureAwait(false);
                    }
                }
            }

            for (var i = 0; i < req.Keys.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var key = req.Keys[i];
                _injector.KeyDown(key);
                try
                {
                    await Task.Delay(req.DwellMs, ct).ConfigureAwait(false);
                }
                finally
                {
                    _injector.KeyUp(key);
                }

                if (i < req.Keys.Count - 1 && req.GapMs > 0)
                {
                    await Task.Delay(req.GapMs, ct).ConfigureAwait(false);
                }
            }

            if (openerHeld && req.GapMs > 0)
            {
                await Task.Delay(req.GapMs, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            if (openerHeld && req.OpenerKey.HasValue)
            {
                _injector.KeyUp(req.OpenerKey.Value);
            }
        }
    }

    private void IncrementPending()
    {
        lock (_idleLock)
        {
            if (_pendingCount == 0)
            {
                _idleTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            _pendingCount++;
        }
    }

    private void DecrementPending()
    {
        TaskCompletionSource? toComplete = null;
        lock (_idleLock)
        {
            if (_pendingCount > 0)
            {
                _pendingCount--;
                if (_pendingCount == 0)
                {
                    toComplete = _idleTcs;
                }
            }
        }

        toComplete?.TrySetResult();
    }

    private static TaskCompletionSource NewCompletedTcs()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tcs.SetResult();
        return tcs;
    }
}
