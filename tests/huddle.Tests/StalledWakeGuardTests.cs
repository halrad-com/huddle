using Huddle;
using Xunit;

namespace HuddleTests;

/// <summary>
/// The retry tick re-types the newest queued mail line into an idle session until its hook
/// drains pending.txt. When the hook is missing (a resumed session, 2026-12-05) nothing ever
/// drains it, and the same banner went in every ~20 seconds for hours. A wake that left the
/// queue exactly as it was is evidence the hook is not draining: stop re-driving that queue
/// and say so once. Any change to the queue (new mail) re-arms it, and so does time, so a
/// keystroke injection that silently failed is still retried, just not in a tight loop.
/// </summary>
public class StalledWakeGuardTests
{
    private static readonly DateTime T0 = new(2026, 12, 5, 19, 0, 0, DateTimeKind.Utc);
    private static readonly PendingStamp Queue = new(866, T0);

    [Fact]
    public void The_first_wake_for_a_queue_goes_ahead()
    {
        var g = new StalledWakeGuard();
        Assert.True(g.ShouldRedrive("app_architect", Queue, T0));
    }

    [Fact]
    public void A_queue_left_unchanged_by_a_wake_is_not_woken_again()
    {
        var g = new StalledWakeGuard();
        g.Woke("app_architect", Queue, T0);

        Assert.False(g.ShouldRedrive("app_architect", Queue, T0.AddSeconds(30)));
        Assert.False(g.ShouldRedrive("app_architect", Queue, T0.AddMinutes(10)));
    }

    [Fact]
    public void New_mail_rearms_the_wake()
    {
        var g = new StalledWakeGuard();
        g.Woke("app_architect", Queue, T0);

        Assert.True(g.ShouldRedrive("app_architect", new PendingStamp(1200, T0.AddMinutes(1)), T0.AddMinutes(1)));
    }

    [Fact]
    public void Time_rearms_the_wake_so_a_failed_injection_is_still_retried()
    {
        var g = new StalledWakeGuard();
        g.Woke("app_architect", Queue, T0);

        Assert.True(g.ShouldRedrive("app_architect", Queue, T0 + StalledWakeGuard.Rearm));
    }

    [Fact]
    public void A_stall_is_reported_once_per_wake()
    {
        var g = new StalledWakeGuard();
        g.Woke("app_architect", Queue, T0);

        Assert.True(g.FirstStall("app_architect"));
        Assert.False(g.FirstStall("app_architect"));

        g.Woke("app_architect", new PendingStamp(1200, T0.AddMinutes(1)), T0.AddMinutes(1));
        Assert.True(g.FirstStall("app_architect"));
    }

    [Fact]
    public void Sessions_are_tracked_separately()
    {
        var g = new StalledWakeGuard();
        g.Woke("app_architect", Queue, T0);

        Assert.True(g.ShouldRedrive("td_architect", Queue, T0.AddSeconds(30)));
    }

    [Fact]
    public void A_proven_dead_hook_is_not_retyped_when_the_rearm_timer_passes()
    {
        // 2026-12-06: myapp:architect was launched without the hook, so nothing could
        // ever drain its queue — and the 15-minute rearm typed the same notice into a console
        // doing real work, three times in half an hour. Once absence is PROVEN, time alone
        // must not re-drive it.
        var g = new StalledWakeGuard();
        g.Woke("app_architect", Queue, T0);

        Assert.False(g.ShouldRedrive("app_architect", Queue, T0 + StalledWakeGuard.Rearm, rearmOnTime: false));
        Assert.False(g.ShouldRedrive("app_architect", Queue, T0.AddHours(6), rearmOnTime: false));
    }

    [Fact]
    public void New_mail_still_reaches_a_session_whose_hook_is_dead()
    {
        // The wake line is the ONLY delivery such a session gets, so a fresh arrival must
        // still be typed; it is the repeat of an old one that was the distraction.
        var g = new StalledWakeGuard();
        g.Woke("app_architect", Queue, T0);

        Assert.True(g.ShouldRedrive("app_architect", new PendingStamp(1200, T0.AddMinutes(1)),
                                    T0.AddMinutes(1), rearmOnTime: false));
    }
}
