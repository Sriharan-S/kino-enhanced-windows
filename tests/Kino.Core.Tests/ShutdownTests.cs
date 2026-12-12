using Kino.Core;

namespace Kino.Core.Tests;

public class ShutdownTests
{
    [Fact]
    public void Steps_run_in_order()
    {
        var ran = new List<string>();
        var seq = new ShutdownSequence()
            .Add("timers", () => ran.Add("timers"))
            .Add("pop-ups", () => ran.Add("pop-ups"))
            .Add("player", () => ran.Add("player"))
            .Add("video host", () => ran.Add("video host"));
        Assert.Empty(seq.Run());
        Assert.Equal(["timers", "pop-ups", "player", "video host"], ran);
    }

    [Fact]
    public void A_failing_step_does_not_stop_the_rest()
    {
        var ran = new List<string>();
        var reported = new List<string>();
        var seq = new ShutdownSequence()
            .Add("a", () => ran.Add("a"))
            .Add("b", () => throw new InvalidOperationException("boom"))
            .Add("c", () => ran.Add("c"));
        var failed = seq.Run((name, e) => reported.Add($"{name}: {e.Message}"));
        Assert.Equal(["a", "c"], ran);
        Assert.Equal(["b"], failed);
        Assert.Equal(["b: boom"], reported);
    }

    [Fact]
    public void A_throwing_reporter_does_not_stop_the_rest()
    {
        var ran = new List<string>();
        var seq = new ShutdownSequence()
            .Add("a", () => throw new InvalidOperationException())
            .Add("b", () => ran.Add("b"));
        seq.Run((_, _) => throw new InvalidOperationException("reporter"));
        Assert.Equal(["b"], ran);
    }

    [Fact]
    public void It_runs_once_whatever_the_number_of_close_events()
    {
        int count = 0;
        var seq = new ShutdownSequence().Add("count", () => count++);
        Assert.False(seq.HasRun);
        seq.Run();
        seq.Run();
        Assert.True(seq.HasRun);
        Assert.Equal(1, count);
    }

    [Fact]
    public void A_step_that_closes_again_does_not_run_it_twice()
    {
        int count = 0;
        ShutdownSequence? seq = null;
        seq = new ShutdownSequence().Add("re-enter", () =>
        {
            count++;
            seq!.Run(); // e.g. Closed raised while Closing still runs
        });
        seq.Run();
        Assert.Equal(1, count);
    }

    [Fact]
    public void Bounded_work_that_finishes_in_time_is_waited_for()
    {
        bool done = false;
        Assert.True(Bounded.Run(async () => { await Task.Delay(10); done = true; }, TimeSpan.FromSeconds(5)));
        Assert.True(done);
    }

    [Fact]
    public void Bounded_work_that_hangs_is_left_behind()
    {
        var never = new TaskCompletionSource();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(Bounded.Run(() => never.Task, TimeSpan.FromMilliseconds(100)));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void Bounded_work_that_fails_counts_as_finished_and_does_not_throw()
    {
        Assert.True(Bounded.Run(() => Task.FromException(new IOException("offline")), TimeSpan.FromSeconds(1)));
        Assert.True(Bounded.Wait(Task.FromCanceled(new CancellationToken(true)), TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void Bounded_wait_with_no_time_left_does_not_wait()
    {
        var never = new TaskCompletionSource();
        Assert.False(Bounded.Wait(never.Task, TimeSpan.FromSeconds(-1)));
        Assert.True(Bounded.Wait(Task.CompletedTask, TimeSpan.FromSeconds(-1)));
    }

    [Fact]
    public void Work_that_needs_the_calling_thread_still_finishes()
    {
        // The work runs on the thread pool, never on the waiting thread: a continuation that would need the caller's
        // context cannot deadlock it.
        var caller = Environment.CurrentManagedThreadId;
        int ranOn = caller;
        Assert.True(Bounded.Run(async () => { await Task.Yield(); ranOn = Environment.CurrentManagedThreadId; }, TimeSpan.FromSeconds(5)));
        Assert.NotEqual(caller, ranOn);
    }

    [Fact]
    public void The_watchdog_exits_then_terminates_in_that_order()
    {
        var events = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var hard = new ManualResetEventSlim();
        var dog = new ExitWatchdog(TimeSpan.FromMilliseconds(50), () => events.Enqueue("exit"),
                                   TimeSpan.FromMilliseconds(50), () => { events.Enqueue("terminate"); hard.Set(); });
        dog.Start();
        Assert.True(hard.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(["exit", "terminate"], events.ToArray());
    }

    [Fact]
    public void The_hard_exit_is_armed_even_when_the_soft_exit_hangs()
    {
        using var hard = new ManualResetEventSlim();
        using var hang = new ManualResetEventSlim();
        var dog = new ExitWatchdog(TimeSpan.FromMilliseconds(20), () => hang.Wait(TimeSpan.FromSeconds(10)),
                                   TimeSpan.FromMilliseconds(50), hard.Set);
        dog.Start();
        Assert.True(hard.Wait(TimeSpan.FromSeconds(5)));
        hang.Set();
    }

    [Fact]
    public void A_cancelled_watchdog_does_nothing_and_starts_once()
    {
        int calls = 0;
        var dog = new ExitWatchdog(TimeSpan.FromMilliseconds(100), () => Interlocked.Increment(ref calls),
                                   TimeSpan.FromMilliseconds(10), () => Interlocked.Increment(ref calls));
        dog.Start();
        dog.Start();
        dog.Dispose();
        Thread.Sleep(300);
        Assert.Equal(0, calls);
    }
}
