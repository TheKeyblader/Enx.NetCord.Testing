using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Extensions.Time.Testing;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// The virtual clock of the Gateway tests. It also says when the tool armed a timer, so that a test advances the clock after the wait
/// it means to end exists, not after "enough" real time.
/// </summary>
internal sealed class ObservedTimeProvider(DateTimeOffset start) : FakeTimeProvider(start)
{
    private readonly object _lock = new();
    private readonly List<TimeSpan> _armed = new();
    private readonly List<ObservedTimer> _live = new();
    private TaskCompletionSource _signal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _activity;

    /// <summary>
    /// Changes each time the tool uses the clock: it reads it (every journal entry does), or a timer is created, changed, fired or
    /// disposed. As long as it changes, the tool works.
    /// </summary>
    public int Activity => Volatile.Read(ref _activity);

    /// <summary>How far the next timer to fire is, or <see langword="null"/> when none is armed. Reading it is no activity.</summary>
    public TimeSpan? UntilNextTimer
    {
        get
        {
            // Never under the lock: reading a FakeTimeProvider fires the timers that are due, so it may run the code of the tool.
            var now = base.GetUtcNow();
            lock (_lock)
            {
                return _live.Min(t => t.Due) - now;
            }
        }
    }

    /// <summary>Called on the thread that creates a timer, before <see cref="CreateTimer"/> returns to it.</summary>
    public Action<TimeSpan>? OnArm { get; set; }

    /// <summary>
    /// Called on the thread that reads the monotonic clock, before it gets its value: what the callback does happens between the code that ran
    /// before the read and the read itself.
    /// </summary>
    public Action? OnTimestamp { get; set; }

    public override DateTimeOffset GetUtcNow()
    {
        Interlocked.Increment(ref _activity);
        return base.GetUtcNow();
    }

    public override long GetTimestamp()
    {
        Interlocked.Increment(ref _activity);
        OnTimestamp?.Invoke();
        return base.GetTimestamp();
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        OnArm?.Invoke(dueTime);
        var held = VirtualWait.Holder.Value;
        var timer = new ObservedTimer(this);
        timer.Schedule(dueTime, period);
        timer.Inner = base.CreateTimer(
            fired =>
            {
                // Before the continuation of the wait is even scheduled: what it sends is on its way again, so the clock stops.
                held?.Unpark();
                timer.Fired();
                callback(fired);
            },
            state,
            dueTime,
            period
        );
        // Only once the timer exists: until then the reader counts as busy and the clock stays, so the callback's Unpark cannot come first.
        held?.Park();
        lock (_lock)
        {
            _armed.Add(dueTime);
            _signal.TrySetResult();
            _signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        return timer;
    }

    /// <summary>How many timers were created with this due time.</summary>
    public int Armed(TimeSpan dueTime)
    {
        lock (_lock)
        {
            return _armed.Count(d => d == dueTime);
        }
    }

    /// <summary>Waits until <paramref name="count"/> timers of this due time were created. Fails, with what was armed, instead of hanging.</summary>
    public async Task ArmedAsync(TimeSpan dueTime, int count = 1)
    {
        while (true)
        {
            Task signal;
            lock (_lock)
            {
                if (_armed.Count(d => d == dueTime) >= count)
                {
                    return;
                }

                signal = _signal.Task;
            }

            try
            {
                await signal.WaitAsync(TestWait.Guard, TestContext.Current.CancellationToken);
            }
            catch (TimeoutException)
            {
                throw new TimeoutException(
                    $"The tool did not arm {count} timer(s) of {dueTime} within {TestWait.Guard.TotalSeconds} s; armed: {Describe()}."
                );
            }
        }
    }

    private string Describe()
    {
        lock (_lock)
        {
            return _armed.Count == 0 ? "none" : string.Join(", ", _armed);
        }
    }

    private sealed class ObservedTimer(ObservedTimeProvider clock) : ITimer
    {
        private TimeSpan _period;

        public DateTimeOffset? Due { get; private set; }

        public ITimer? Inner { get; set; }

        public void Schedule(TimeSpan dueTime, TimeSpan period)
        {
            var now = clock.UtcNowUnobserved();
            lock (clock._lock)
            {
                _period = period;
                Set(now, dueTime);
            }
        }

        public void Fired()
        {
            var now = clock.UtcNowUnobserved();
            lock (clock._lock)
            {
                Set(now, _period > TimeSpan.Zero ? _period : Timeout.InfiniteTimeSpan);
            }
        }

        // Not atomic: a timer that fires between the two lines is armed again without a due time here. The tool never re-arms a timer.
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Schedule(dueTime, period);
            return Inner!.Change(dueTime, period);
        }

        public void Dispose()
        {
            Schedule(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            Inner?.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        private void Set(DateTimeOffset now, TimeSpan dueTime)
        {
            clock._live.Remove(this);
            Due = dueTime == Timeout.InfiniteTimeSpan ? null : now + dueTime;
            if (Due is not null)
            {
                clock._live.Add(this);
            }

            Interlocked.Increment(ref clock._activity);
        }
    }

    private DateTimeOffset UtcNowUnobserved() => base.GetUtcNow();
}

/// <summary>
/// The virtual clock of the tests that let a task run to its end without a scripted Gateway. It moves only to end a delay the tool waits
/// on, straight to its end: never while the tool works, however long that takes in real time, so that no virtual timeout overtakes real
/// work. A <see cref="CancellationTokenSource"/> with a delay is a timeout, which guards work in progress: it never moves the clock, and a
/// test that means it to expire advances the clock itself. Every other timer counts as a delay, a
/// <c>Task.WaitAsync(duration, clock)</c> too, although it may guard work in progress: the clock would end it at once.
/// </summary>
internal sealed class DelayClock : FakeTimeProvider
{
    // A real guard, far above what a loaded machine needs: past it the test fails instead of blocking the test host.
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

    private readonly object _lock = new();
    private readonly List<Delay> _delays = new();
    private TaskCompletionSource _armed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public DelayClock() { }

    public DelayClock(DateTimeOffset start)
        : base(start) { }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (state is CancellationTokenSource || dueTime == Timeout.InfiniteTimeSpan)
        {
            return base.CreateTimer(callback, state, dueTime, period);
        }

        lock (_lock)
        {
            var delay = new Delay(this, GetUtcNow() + dueTime);
            _delays.Add(delay);
            delay.Timer = base.CreateTimer(
                fired =>
                {
                    Forget(delay);
                    callback(fired);
                },
                state,
                dueTime,
                period
            );
            _armed.TrySetResult();
            _armed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return delay;
        }
    }

    /// <summary>Ends the delays the task waits on, one after the other, until it completes.</summary>
    public async Task<T> CompleteAsync<T>(Task<T> task)
    {
        var started = Stopwatch.GetTimestamp();
        while (!task.IsCompleted)
        {
            Task armed;
            DateTimeOffset? next;
            lock (_lock)
            {
                armed = _armed.Task;
                next = _delays.Count == 0 ? null : _delays.Min(d => d.Due);
            }

            var left = Guard - Stopwatch.GetElapsedTime(started);
            if (left <= TimeSpan.Zero)
            {
                throw Stuck(next);
            }

            if (next is { } due)
            {
                var now = GetUtcNow();
                Advance(due > now ? due - now : TimeSpan.Zero);
                continue;
            }

            // The task works: nothing to do but to wait for its end, or for its next delay.
            try
            {
                await Task.WhenAny(task, armed).WaitAsync(left, TestContext.Current.CancellationToken);
            }
            catch (TimeoutException)
            {
                throw Stuck(next);
            }
        }

        return await task;
    }

    private static TimeoutException Stuck(DateTimeOffset? next) =>
        new(
            $"The task did not complete within {Guard.TotalSeconds} s; "
                + (next is null ? "it waits on no delay (a timeout or a signal the test must give)." : $"next delay due at {next:O}.")
        );

    private void Forget(Delay delay)
    {
        lock (_lock)
        {
            _delays.Remove(delay);
        }
    }

    private sealed class Delay(DelayClock clock, DateTimeOffset due) : ITimer
    {
        public DateTimeOffset Due { get; } = due;

        public ITimer? Timer { get; set; }

        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException("A delay is never re-armed.");

        public void Dispose()
        {
            clock.Forget(this);
            Timer?.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
/// The inbound side of a scripted connection. It counts the messages the server pushed that the tool has not finished handling: a message
/// is handled when the reader asks for the next one, or stops reading.
/// </summary>
internal sealed class ScriptedInbox<T> : IHeldReader
{
    private readonly Channel<T> _channel = Channel.CreateUnbounded<T>();
    private int _pending;
    private bool _inHand; // touched by the single reader only
    private volatile bool _reading;
    private volatile bool _over;
    private volatile bool _parked;

    /// <summary>
    /// True when nothing the server said is still on its way into the tool, so the virtual clock may move: the connection is not read
    /// (yet, or any more), everything pushed was handled, or the reader itself waits on the virtual clock (<see cref="Park"/>).
    /// </summary>
    public bool Settled => !_reading || _over || _parked || Volatile.Read(ref _pending) == 0;

    public int Pending => Volatile.Read(ref _pending);

    public void Push(T item)
    {
        Interlocked.Increment(ref _pending);
        if (!_channel.Writer.TryWrite(item))
        {
            Interlocked.Decrement(ref _pending);
        }
    }

    public async Task<T> ReadAsync(CancellationToken cancellationToken)
    {
        if (_inHand)
        {
            _inHand = false;
            Interlocked.Decrement(ref _pending);
        }

        var item = await _channel.Reader.ReadAsync(cancellationToken);
        _inHand = true;
        return item;
    }

    /// <summary>The tool reads this connection from now on.</summary>
    public void Start() => _reading = true;

    /// <summary>The tool stopped reading: nothing more is on its way.</summary>
    public void End() => _over = true;

    /// <summary>
    /// The reader is held by a wait on the virtual clock (the spacing of an <c>IDENTIFY</c>): see <see cref="VirtualWait"/>, which says so
    /// for as long as the timer of the wait has not fired, and no longer.
    /// </summary>
    public void Park() => _parked = true;

    public void Unpark() => _parked = false;

    public void Complete(Exception error) => _channel.Writer.TryComplete(error);
}

/// <summary>A reader that a wait on the virtual clock can hold.</summary>
internal interface IHeldReader
{
    void Park();

    void Unpark();
}

/// <summary>
/// The reader whose send the current flow is making. A timer that flow arms on an <see cref="ObservedTimeProvider"/> holds the reader
/// until it fires, and releases it on the thread that fires it: a flag set after the send and cleared by the send left a gap, from the
/// end of the wait to the send on a late thread, in which the clock went on to the next timeout (MP-TEST-14).
/// </summary>
internal static class VirtualWait
{
    public static AsyncLocal<IHeldReader?> Holder { get; } = new();
}

/// <summary>
/// What a scripted server saw from the client, and what it does about it. A reaction runs on the thread of the send that reaches its
/// count, before that send completes: the answer of the server is on its way when the tool goes on, without a thread to schedule.
/// </summary>
internal sealed class ScriptedOutbox
{
    private readonly object _lock = new();
    private readonly List<string> _sent = new();
    private readonly List<(int Count, Action React)> _reactions = new();
    private TaskCompletionSource _signal = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>A copy of the messages sent so far.</summary>
    public IReadOnlyList<string> Sent
    {
        get
        {
            lock (_lock)
            {
                return [.. _sent];
            }
        }
    }

    public void Add(string text)
    {
        List<Action> due;
        lock (_lock)
        {
            _sent.Add(text);
            due = [.. _reactions.Where(r => r.Count <= _sent.Count).Select(r => r.React)];
            _reactions.RemoveAll(r => r.Count <= _sent.Count);
            _signal.TrySetResult();
            _signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        foreach (var react in due)
        {
            react();
        }
    }

    /// <summary>Runs <paramref name="react"/> when the client has sent <paramref name="count"/> messages (at once if it already has).</summary>
    public void When(int count, Action react)
    {
        lock (_lock)
        {
            if (_sent.Count < count)
            {
                _reactions.Add((count, react));
                return;
            }
        }

        react();
    }

    /// <summary>Waits for a message the tool sends from another thread (its heartbeat). Fails instead of hanging.</summary>
    public async Task WaitAsync(int count, CancellationToken cancellationToken)
    {
        while (true)
        {
            Task signal;
            lock (_lock)
            {
                if (_sent.Count >= count)
                {
                    return;
                }

                signal = _signal.Task;
            }

            try
            {
                await signal.WaitAsync(TestWait.Guard, cancellationToken);
            }
            catch (TimeoutException)
            {
                throw new TimeoutException(
                    $"The tool sent {Sent.Count} of the {count} expected messages within {TestWait.Guard.TotalSeconds} s."
                );
            }
        }
    }
}

/// <summary>Every scripted connection of a test: the virtual clock only moves when all of them are settled.</summary>
internal sealed class ScriptedWorld
{
    private readonly object _lock = new();
    private readonly List<(string Name, Func<bool> Settled, Func<int> Pending)> _connections = new();

    public void Add<T>(string name, ScriptedInbox<T> inbox)
    {
        lock (_lock)
        {
            _connections.Add((name, () => inbox.Settled, () => inbox.Pending));
        }
    }

    public bool Settled
    {
        get
        {
            lock (_lock)
            {
                return _connections.TrueForAll(c => c.Settled());
            }
        }
    }

    public string Describe()
    {
        lock (_lock)
        {
            var unsettled = _connections.Where(c => !c.Settled()).Select(c => $"{c.Name} ({c.Pending()} message(s) not handled)").ToList();
            return unsettled.Count == 0 ? "every scripted message was handled" : "not handled by the tool: " + string.Join(", ", unsettled);
        }
    }
}

/// <summary>
/// Lets virtual time run while a task that waits on an <see cref="ObservedTimeProvider"/> completes. Unlike <see cref="DelayClock"/>, it is
/// for a tool that reads on other threads, where timers that never end the run (heartbeats, timeouts of a wait for a frame) do not say when
/// the tool waits. It goes by small steps, with a real pause between two, while the tool uses the clock, and straight to the next timer
/// once the tool left the clock alone for <see cref="Quiet"/> of real time and <see cref="QuietTurns"/> turns: steps alone cost a tick of
/// the system timer each, about 15.6 ms on Windows, so that seven virtual minutes outlasted the guard (MP-TEST-12). Given the
/// <see cref="ScriptedWorld"/> of the test, it does not advance at all while a message of a scripted server is still to be handled,
/// however late the thread that reads it, so that no virtual timeout can overtake it (MP-TEST-04, MP-TEST-06).
/// </summary>
internal static class VirtualTimeTask
{
    /// <summary>A real guard: past it the test fails and says what is stuck, instead of blocking the test host (MP-TEST-03).</summary>
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(25);

    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(250);

    /// <summary>The real time without any use of the clock after which the tool is taken to wait.</summary>
    internal static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// The turns in a row that must see no use of the clock, besides <see cref="Quiet"/>: when the whole process was held, the time passed
    /// but the tool could not run. Each turn goes through the thread pool, as the continuations of the tool do.
    /// </summary>
    private const int QuietTurns = 5;

    public static async Task<T> CompleteRealAsync<T>(this ObservedTimeProvider time, Task<T> task, ScriptedWorld? world = null)
    {
        var started = Stopwatch.GetTimestamp();
        var quietSince = started;
        var quietTurns = 0;
        var activity = time.Activity;
        var advanced = TimeSpan.Zero;
        while (!task.IsCompleted)
        {
            // Read before the activity: a thread held between the two must not take that time for a silence of the tool.
            var now = Stopwatch.GetTimestamp();
            var settled = world?.Settled != false;
            var seen = time.Activity;
            if (!settled || seen != activity)
            {
                activity = seen;
                quietSince = Stopwatch.GetTimestamp();
                quietTurns = 0;
            }
            else
            {
                quietTurns++;
            }

            if (settled)
            {
                var step = Step;
                if (
                    quietTurns >= QuietTurns
                    && Stopwatch.GetElapsedTime(quietSince, now) >= Quiet
                    && time.UntilNextTimer is { } left
                    && left > step
                )
                {
                    step = left;
                }

                time.Advance(step);
                advanced += step;
            }

            if (Stopwatch.GetElapsedTime(started) > Guard)
            {
                throw new TimeoutException(
                    $"The task did not complete within {Guard.TotalSeconds} s ({advanced} of virtual time advanced); {world?.Describe() ?? "no scripted connection"}."
                );
            }

            await Task.Delay(1, CancellationToken.None);
        }

        return await task;
    }
}
