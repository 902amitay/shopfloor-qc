using System.Threading.RateLimiting;

namespace ShopFloorQc.Api;

/// <summary>
/// Sliding-window rate limiter for one client partition, driven by a <see cref="TimeProvider"/> instead of timers.
/// <para>
/// The window is split into equal segments. A permit taken in segment <c>k</c> returns when segment <c>k</c> leaves the
/// window, i.e. at the start of segment <c>k + segments</c>. Counts are advanced lazily on each call, so there is no
/// background replenishment and the behaviour is deterministic under a fake clock.
/// </para>
/// <para>
/// Unlike <see cref="SlidingWindowRateLimiter"/> (which reports no retry time), a rejected lease carries
/// <see cref="MetadataName.RetryAfter"/>: the exact time until enough permits leave the window. No queueing.
/// </para>
/// </summary>
public sealed class ClientSlidingWindowLimiter : RateLimiter
{
    private readonly int permitLimit;
    private readonly int segments;
    private readonly long segmentTicks;
    private readonly TimeProvider time;
    private readonly long origin;
    private readonly int[] counts;
    private readonly object gate = new();
    private long currentSegment;
    private long lastUsedSegment = -1;
    private long successful;
    private long failed;
    private bool disposed;

    /// <summary>Create a limiter of <paramref name="permitLimit"/> permits per <paramref name="window"/>.</summary>
    public ClientSlidingWindowLimiter(int permitLimit, TimeSpan window, int segments, TimeProvider time)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(permitLimit, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(segments, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(time);
        this.permitLimit = permitLimit;
        this.segments = segments;
        segmentTicks = Math.Max(1, window.Ticks / segments);
        this.time = time;
        origin = time.GetUtcNow().UtcTicks;
        counts = new int[segments];
    }

    /// <summary>Time since all permits became available again; null while any permit is in use.</summary>
    public override TimeSpan? IdleDuration
    {
        get
        {
            lock (gate)
            {
                var now = Advance();
                if (InUse() > 0)
                {
                    return null;
                }

                var idleSince = lastUsedSegment < 0 ? origin : SegmentStart(lastUsedSegment + segments);
                return TimeSpan.FromTicks(Math.Max(0, now - idleSince));
            }
        }
    }

    /// <inheritdoc />
    public override RateLimiterStatistics? GetStatistics()
    {
        lock (gate)
        {
            Advance();
            return new RateLimiterStatistics
            {
                CurrentAvailablePermits = permitLimit - InUse(),
                CurrentQueuedCount = 0,
                TotalSuccessfulLeases = successful,
                TotalFailedLeases = failed,
            };
        }
    }

    /// <inheritdoc />
    protected override RateLimitLease AttemptAcquireCore(int permitCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(permitCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(permitCount, permitLimit);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var now = Advance();
            var available = permitLimit - InUse();
            if (permitCount == 0 ? available > 0 : available >= permitCount)
            {
                if (permitCount > 0)
                {
                    counts[(int)(currentSegment % segments)] += permitCount;
                    lastUsedSegment = currentSegment;
                }

                successful++;
                return Lease.Acquired;
            }

            failed++;
            return Lease.Rejected(RetryAfter(now, Math.Max(1, permitCount) - available));
        }
    }

    /// <inheritdoc />
    protected override ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(AttemptAcquireCore(permitCount)); // QueueLimit 0: never wait
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        lock (gate)
        {
            disposed = true;
        }

        base.Dispose(disposing);
    }

    private long SegmentStart(long segment) => origin + (segment * segmentTicks);

    // Move to the segment that contains "now", clearing segments that have left the window. Returns now (ticks).
    private long Advance()
    {
        var now = time.GetUtcNow().UtcTicks;
        var segment = Math.Max(currentSegment, (now - origin) / segmentTicks);
        var steps = Math.Min(segment - currentSegment, segments);
        for (long i = 1; i <= steps; i++)
        {
            counts[(int)((currentSegment + i) % segments)] = 0;
        }

        currentSegment = segment;
        return now;
    }

    private int InUse() => counts.Sum();

    // Time until at least "needed" permits have left the window, oldest segment first.
    private TimeSpan RetryAfter(long now, int needed)
    {
        var freed = 0;
        for (var k = currentSegment - segments + 1; k <= currentSegment; k++)
        {
            if (k < 0)
            {
                continue;
            }

            freed += counts[(int)(k % segments)];
            if (freed >= needed)
            {
                return TimeSpan.FromTicks(Math.Max(0, SegmentStart(k + segments) - now));
            }
        }

        return TimeSpan.FromTicks(segments * segmentTicks); // unreachable while needed <= permitLimit
    }

    private sealed class Lease : RateLimitLease
    {
        private readonly TimeSpan? retryAfter;

        private Lease(bool acquired, TimeSpan? retryAfter)
        {
            IsAcquired = acquired;
            this.retryAfter = retryAfter;
        }

        public static Lease Acquired { get; } = new(true, null);

        public override bool IsAcquired { get; }

        public override IEnumerable<string> MetadataNames => retryAfter is null ? [] : [MetadataName.RetryAfter.Name];

        public static Lease Rejected(TimeSpan retryAfter) => new(false, retryAfter);

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            if (retryAfter is not null && metadataName == MetadataName.RetryAfter.Name)
            {
                metadata = retryAfter.Value;
                return true;
            }

            metadata = null;
            return false;
        }
    }
}
