using Huddle;
using Xunit;

namespace HuddleTests;

/// <summary>
/// The stall detector used to accuse: an unchanged queue after a wake was reported as "its
/// mail hook is not running". On 2026-12-06 it said that about otherapp:architect, which HAD
/// the hook and whose queue drained minutes later — it was mid-turn. A busy agent and a dead
/// hook leave an identical queue, so the queue cannot settle it; the hook's own heartbeat can.
/// The rule this encodes: warn without naming a culprit you cannot prove.
/// </summary>
public class HookHeartbeatTests
{
    private static readonly DateTime Started = new(2026, 12, 6, 5, 15, 0, DateTimeKind.Utc);
    private static readonly DateTime Now = Started.AddHours(9);

    [Fact]
    public void No_heartbeat_at_all_since_a_session_started_proves_there_is_no_hook()
    {
        Assert.True(HookHeartbeat.ProvenAbsent(heartbeatUtc: null, Started, Now));
    }

    [Fact]
    public void A_heartbeat_older_than_the_session_belongs_to_a_previous_one()
    {
        // The file lives in the session's ipc dir and outlives the process, so a stale beat
        // from last week is not evidence of a hook in THIS session.
        Assert.True(HookHeartbeat.ProvenAbsent(Started.AddDays(-3), Started, Now));
    }

    [Fact]
    public void A_hook_that_has_fired_since_the_session_started_is_not_accused()
    {
        // otherapp:architect: hook fired an hour ago, queue still full because the agent is
        // mid-turn. Nothing is proven absent here.
        Assert.False(HookHeartbeat.ProvenAbsent(Now.AddHours(-1), Started, Now));
    }

    [Fact]
    public void A_session_still_inside_its_first_turn_is_not_accused()
    {
        // A wired session writes its first beat when its opening turn ENDS. Before that
        // grace passes, silence proves nothing.
        var young = Now.AddMinutes(-1);
        Assert.False(HookHeartbeat.ProvenAbsent(null, young, Now));
    }

    [Fact]
    public void An_unknown_start_time_is_never_an_accusation()
    {
        Assert.False(HookHeartbeat.ProvenAbsent(null, startedUtc: null, Now));
    }

    [Fact]
    public void A_missing_heartbeat_file_reads_as_no_beat_not_as_an_error()
    {
        Assert.Null(HookHeartbeat.Of(Path.Combine(Path.GetTempPath(), "huddle-no-such-" + Guid.NewGuid().ToString("N"))));
    }

    [Fact]
    public void A_written_heartbeat_reads_back()
    {
        var p = Path.Combine(Path.GetTempPath(), "huddle-beat-" + Guid.NewGuid().ToString("N")[..8]);
        File.WriteAllText(p, DateTime.UtcNow.ToString("o"));
        try
        {
            var beat = HookHeartbeat.Of(p);
            Assert.NotNull(beat);
            Assert.True(DateTime.UtcNow - beat!.Value < TimeSpan.FromMinutes(1));
        }
        finally { File.Delete(p); }
    }
}
