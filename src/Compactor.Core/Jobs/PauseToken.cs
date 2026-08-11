namespace Compactor.Core.Jobs;

/// <summary>
/// Hands out <see cref="PauseToken"/>s and controls whether they are paused.
/// </summary>
/// <remarks>
/// The counterpart to <see cref="CancellationTokenSource"/>, and the replacement
/// for the Rust build's <c>ControlToken</c>, whose pause worked by parking and
/// unparking the worker thread. A <see cref="ManualResetEventSlim"/> that is
/// <em>set</em> when running costs nothing to check on the hot path.
/// </remarks>
public sealed class PauseTokenSource : IDisposable
{
    private readonly ManualResetEventSlim _running = new(initialState: true);

    /// <summary>A token observing this source.</summary>
    public PauseToken Token => new(_running);

    /// <summary>Whether work is currently held.</summary>
    public bool IsPaused => !_running.IsSet;

    /// <summary>Holds anything waiting on <see cref="Token"/>.</summary>
    public void Pause() => _running.Reset();

    /// <summary>Releases everything waiting on <see cref="Token"/>.</summary>
    public void Resume() => _running.Set();

    /// <summary>Pauses or resumes, and reports the new state.</summary>
    public bool Toggle()
    {
        if (IsPaused)
        {
            Resume();
            return false;
        }

        Pause();
        return true;
    }

    /// <inheritdoc />
    public void Dispose() => _running.Dispose();
}

/// <summary>
/// A pause signal a worker can poll cheaply. The default value is never paused,
/// so callers that do not care can leave the parameter off.
/// </summary>
public readonly struct PauseToken(ManualResetEventSlim? running)
{
    private readonly ManualResetEventSlim? _running = running;

    /// <summary>Whether this token is currently holding work.</summary>
    public bool IsPaused => _running is { IsSet: false };

    /// <summary>
    /// Blocks while paused. Returns true if it actually waited, which lets a caller
    /// re-check state that may have moved on while it was held.
    /// </summary>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> fired while paused.
    /// </exception>
    public bool WaitWhilePaused(CancellationToken cancellationToken = default)
    {
        if (_running is null || _running.IsSet)
        {
            return false;
        }

        _running.Wait(cancellationToken);
        return true;
    }
}
