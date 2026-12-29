using WorkerKit.Abstractions.Options;

namespace WorkerKit.Hosting.Workers;

internal sealed class QueueIdleTracker
{
    private DateTimeOffset? _idleSince;
    private DateTimeOffset? _lastIdleFiredAt;
    private bool _firedInCurrentPeriod;

    public void Reset()
    {
        _idleSince = null;
        _lastIdleFiredAt = null;
        _firedInCurrentPeriod = false;
    }

    public void RecordActivity()
    {
        Reset();
    }

    public bool TryCheckIdle(DateTimeOffset now, QueueWorkerOptions options, out TimeSpan idleFor)
    {
        idleFor = TimeSpan.Zero;
        if (options.IdleTimeout is not { } timeout || timeout <= TimeSpan.Zero)
        {
            return false;
        }

        if (_idleSince is null)
        {
            _idleSince = now;
            return false;
        }

        idleFor = now - _idleSince.Value;
        if (idleFor < TimeSpan.Zero)
        {
            idleFor = TimeSpan.Zero;
        }

        if (options.IdleMode == QueueIdleMode.OncePerIdlePeriod)
        {
            if (_firedInCurrentPeriod || idleFor < timeout)
            {
                return false;
            }

            _firedInCurrentPeriod = true;
            _lastIdleFiredAt = now;
            return true;
        }

        var anchor = _lastIdleFiredAt ?? _idleSince.Value;
        if (now - anchor < timeout)
        {
            return false;
        }

        _lastIdleFiredAt = now;
        return true;
    }

    public TimeSpan CapDelay(TimeSpan proposedDelay, DateTimeOffset now, QueueWorkerOptions options)
    {
        if (options.IdleTimeout is not { } timeout || timeout <= TimeSpan.Zero)
        {
            return proposedDelay;
        }

        if (options.IdleMode == QueueIdleMode.OncePerIdlePeriod && _firedInCurrentPeriod)
        {
            return proposedDelay;
        }

        var anchor = _lastIdleFiredAt ?? _idleSince ?? now;
        var remaining = (anchor + timeout) - now;
        if (remaining <= TimeSpan.Zero)
        {
            return TimeSpan.FromMilliseconds(1);
        }

        return remaining < proposedDelay ? remaining : proposedDelay;
    }
}
