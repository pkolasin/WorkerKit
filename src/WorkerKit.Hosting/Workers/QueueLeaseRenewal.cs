using WorkerKit.Abstractions.Queues;
using WorkerKit.Abstractions.Workers;
using WorkerKit.Hosting.Health;

namespace WorkerKit.Hosting.Workers;

internal static class QueueLeaseRenewal
{
    public const string LeaseLostOutcome = "lease_lost";

    public static void EnsureSupported<T>(IWorkQueue<T> queue, string workerName)
    {
        if (!queue.SupportsLeaseRenewal)
        {
            throw new InvalidOperationException(
                $"Automatic lease renewal is enabled for worker '{workerName}', but queue '{queue.GetType().Name}' " +
                "does not support lease renewal (SupportsLeaseRenewal is false).");
        }
    }

    public static TimeSpan RenewalInterval(TimeSpan leaseDuration)
    {
        var ticks = leaseDuration.Ticks / 3;
        return ticks > 0 ? TimeSpan.FromTicks(ticks) : TimeSpan.FromTicks(1);
    }

    public static TimeSpan RetryDelay(
        TimeSpan renewalInterval,
        TimeSpan remainingLease,
        TimeSpan timeUntilCap,
        int consecutiveErrors)
    {
        var baseDelay = renewalInterval < TimeSpan.FromSeconds(1)
            ? TimeSpan.FromTicks(Math.Max(1, renewalInterval.Ticks / 2))
            : TimeSpan.FromSeconds(1);

        var shift = Math.Min(Math.Max(0, consecutiveErrors - 1), 10);
        var factor = 1L << shift;
        TimeSpan backoff;
        try
        {
            backoff = TimeSpan.FromTicks(checked(baseDelay.Ticks * factor));
        }
        catch (OverflowException)
        {
            backoff = renewalInterval;
        }

        if (backoff > renewalInterval)
        {
            backoff = renewalInterval;
        }

        if (backoff > remainingLease)
        {
            backoff = remainingLease;
        }

        if (backoff > timeUntilCap)
        {
            backoff = timeUntilCap;
        }

        return backoff > TimeSpan.Zero ? backoff : TimeSpan.Zero;
    }

    public static void TouchHeartbeat(IWorkerHeartbeat heartbeat, string workerName)
    {
        if (heartbeat is IWorkerHeartbeatLiveness liveness)
        {
            liveness.Touch(workerName);
        }
    }
}
