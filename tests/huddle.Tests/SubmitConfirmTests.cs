using Huddle;
namespace Huddle.Tests;

/// <summary>
/// The phantom mail of 2026-12-12. Huddle typed a wake line, pressed Enter, and pressed
/// Enter again 300 ms later "as a no-op if the first one submitted". It was not always a
/// no-op: Claude Code could take the second press as the same line again and queue it, so the
/// agent finished answering a mail and was handed it a second time. Transcripts since
/// 2026-12-06: 14 of 215 huddle-typed turns came back, every one queued within a second.
///
/// <para>The second press exists because a line sometimes sat unsubmitted (2026-07-04), so it
/// stays — but only when nothing shows that the first press worked. The proof is the
/// recipient's own mail hook, which runs on submit and touches hook.alive.</para>
/// </summary>
public class SubmitConfirmTests
{
    private static readonly DateTime Before = new(2026, 12, 12, 8, 0, 0, DateTimeKind.Utc);

    /// <summary>Runs the submit against a hook that fires <paramref name="hookAfterMs"/> after
    /// the first Enter (null = never), on a fake clock. Returns presses and time waited.</summary>
    private static (bool Ok, int Presses, int WaitedMs) Run(int? hookAfterMs, DateTime? before, bool enterWorks = true)
    {
        int presses = 0, clock = 0;
        var ok = PromptInjector.Submit(
            pressEnter: () => { presses++; return enterWorks; },
            heartbeat: () => presses > 0 && hookAfterMs is { } ms && clock >= ms ? Before.AddMilliseconds(ms + 1) : before,
            sleep: ms => clock += ms);
        return (ok, presses, clock);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(400)]     // the usual gap between submit and hook, from the transcripts
    [InlineData(1800)]    // the slowest one seen there
    public void Enter_is_pressed_once_when_the_hook_shows_the_line_was_submitted(int hookAfterMs)
    {
        var (ok, presses, _) = Run(hookAfterMs, Before);
        Assert.True(ok);
        Assert.Equal(1, presses);
    }

    [Fact]
    public void A_sessions_first_ever_hook_counts_as_proof()
    {
        // No hook.alive yet, then one appears: a submit, not an unknown.
        Assert.Equal(1, Run(400, before: null).Presses);
    }

    [Fact]
    public void Enter_is_pressed_again_when_nothing_shows_the_line_was_submitted()
    {
        // The 2026-07-04 failure: the first Enter became a newline and the line just sat there.
        var (ok, presses, waited) = Run(hookAfterMs: null, Before);
        Assert.True(ok);
        Assert.Equal(2, presses);
        Assert.Equal(PromptInjector.SubmitConfirmMs, waited);
    }

    [Fact]
    public void A_session_with_no_hook_still_gets_the_second_enter()
    {
        Assert.Equal(2, Run(hookAfterMs: null, before: null).Presses);
    }

    [Fact]
    public void A_failed_first_enter_is_reported_and_not_retried_here()
    {
        var (ok, presses, _) = Run(hookAfterMs: null, Before, enterWorks: false);
        Assert.False(ok);
        Assert.Equal(1, presses);
    }

    [Fact]
    public void The_helper_is_not_killed_while_it_is_still_waiting_for_the_hook()
    {
        // Killing it mid-wait would report a delivered line as failed, and it would be typed again.
        Assert.True(PromptInjector.HelperTimeoutMs >= PromptInjector.SubmitConfirmMs + 5000);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_helper_command_line_survives_huddles_own_option_guard(bool force)
    {
        const string path = @"C:\Some Folder\ipc\repo_architect\hook.alive";
        var args = CliArgs.Normalize(PromptInjector.HelperArgs(1234, "[huddle mail from a:b] x", path, force).ToArray());

        Assert.Null(CliArgs.UnknownOption(args));
        Assert.Equal("--inject", args[0]);
        Assert.Equal(force, args.Contains("--force"));
        Assert.Equal(path, PromptInjector.HeartbeatArg(args));
    }

    [Fact]
    public void No_heartbeat_path_means_no_heartbeat_argument()
    {
        Assert.Null(PromptInjector.HeartbeatArg(PromptInjector.HelperArgs(1234, "x", null, false).ToArray()));
    }

    [Fact]
    public void A_mail_still_being_typed_is_not_announced_a_second_time()
    {
        // Waiting for the hook makes a delivery last seconds, and the inbox rescan runs every
        // four. A rescan that met a half-delivered mail would queue the same line again.
        var dir = Path.Combine(Path.GetTempPath(), "huddle-inflight-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using var ipc = new IpcManager(dir, _ => { });
            var (inbox, _) = ipc.EnsureMailbox("r_p");
            File.WriteAllText(Path.Combine(inbox, "1.json"),
                """{"from":"a:b","to":"r:p","type":"info","subject":"s","body":"b"}""");

            int calls = 0;
            ipc.MessageReceived += (_, _, _) =>
            {
                if (Interlocked.Increment(ref calls) == 1) ipc.Watch("r_p", "r:p"); // rescan, mid-delivery
                return true;
            };
            ipc.Watch("r_p", "r:p");

            Assert.Equal(1, calls);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
