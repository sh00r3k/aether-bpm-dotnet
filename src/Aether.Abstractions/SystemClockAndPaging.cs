namespace Aether.Abstractions;

public interface ISystemClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class UtcSystemClock : ISystemClock
{
    public static readonly UtcSystemClock Instance = new();

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

public sealed class ControllableSystemClock : ISystemClock
{
    private long _utcTicks;

    public ControllableSystemClock(DateTimeOffset? initialUtc = null)
    {
        var start = (initialUtc ?? new DateTimeOffset(2026, 3, 15, 9, 0, 0, TimeSpan.Zero)).ToUniversalTime();
        _utcTicks = start.UtcTicks;
    }

    public DateTimeOffset UtcNow => new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);

    public DateTimeOffset Advance(TimeSpan delta)
    {
        if (delta < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(delta), "Clock cannot move backwards via Advance.");
        }

        var updated = Interlocked.Add(ref _utcTicks, delta.Ticks);
        return new DateTimeOffset(updated, TimeSpan.Zero);
    }

    public void SetUtcNow(DateTimeOffset value)
    {
        Interlocked.Exchange(ref _utcTicks, value.ToUniversalTime().UtcTicks);
    }
}

public sealed record PageRequest(int Offset = 0, int Limit = 50)
{
    public int NormalizedOffset => Math.Max(0, Offset);
    public int NormalizedLimit => Math.Clamp(Limit, 1, 500);
}

public sealed record PageSlice<T>(
    IReadOnlyList<T> Items,
    int TotalCount,
    int Offset,
    int Limit)
{
    public bool HasMore => Offset + Items.Count < TotalCount;

    public static PageSlice<T> FromOrdered(IReadOnlyList<T> source, PageRequest? page = null)
    {
        var req = page ?? new PageRequest();
        var offset = req.NormalizedOffset;
        var limit = req.NormalizedLimit;
        if (offset >= source.Count)
        {
            return new PageSlice<T>(Array.Empty<T>(), source.Count, offset, limit);
        }

        var slice = source.Skip(offset).Take(limit).ToArray();
        return new PageSlice<T>(slice, source.Count, offset, limit);
    }
}
