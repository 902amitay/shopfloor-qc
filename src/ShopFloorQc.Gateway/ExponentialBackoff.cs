namespace ShopFloorQc.Gateway;

/// <summary>Doubling backoff from <c>initial</c> up to <c>max</c>; <see cref="Reset"/> after a success.</summary>
public sealed class ExponentialBackoff
{
    private readonly TimeSpan _initial;
    private readonly TimeSpan _max;

    /// <summary>Create a backoff. <paramref name="max"/> is raised to <paramref name="initial"/> if smaller.</summary>
    public ExponentialBackoff(TimeSpan initial, TimeSpan max)
    {
        if (initial <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(initial), initial, "Initial backoff must be positive.");
        }

        _initial = initial;
        _max = max < initial ? initial : max;
        Current = initial;
    }

    /// <summary>Delay to wait after the next failure.</summary>
    public TimeSpan Current { get; private set; }

    /// <summary>Return the delay for this failure and double it (capped) for the next one.</summary>
    public TimeSpan NextDelay()
    {
        var delay = Current;
        Current = Current.Ticks >= _max.Ticks / 2 ? _max : TimeSpan.FromTicks(Current.Ticks * 2);
        return delay;
    }

    /// <summary>Back to the initial delay.</summary>
    public void Reset() => Current = _initial;
}
