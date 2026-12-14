namespace ShiftManager.Services.Annotations;

/// <summary>
/// LEG-04: at most <see cref="MaxSendsPerHour"/> "Notify relevant people" sends per user in any sliding hour.
/// One instance per process (a singleton): the app runs one in-process worker, and the limit is a brake on a person
/// (or a script) flooding colleagues, not an accounting record — a restart forgets the window.
/// "Now" comes from the injected <see cref="TimeProvider"/>.
/// </summary>
public sealed class AnnotationNotifyRateLimiter
{
    /// <summary>The sends one user may make per hour (the brief's value).</summary>
    public const int MaxSendsPerHour = 20;

    internal static readonly TimeSpan Window = TimeSpan.FromHours(1);

    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly Dictionary<int, Queue<DateTimeOffset>> _sends = new();

    internal int TrackedSenders { get { lock (_gate) return _sends.Count; } }

    public AnnotationNotifyRateLimiter(TimeProvider time)
    {
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <summary>Counts one send of <paramref name="userId"/> when the user is under the limit; false (nothing counted)
    /// when the last hour already holds <see cref="MaxSendsPerHour"/> sends.</summary>
    public bool TryAcquire(int userId)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (!_sends.TryGetValue(userId, out var sends))
                _sends[userId] = sends = new Queue<DateTimeOffset>();
            while (sends.Count > 0 && now - sends.Peek() >= Window)
                sends.Dequeue();
            if (sends.Count >= MaxSendsPerHour)
                return false;
            sends.Enqueue(now);
            return true;
        }
    }
}
