using Huddle;
using Xunit;

namespace HuddleTests;

// Clicking huddle.exe must give a window with huddle's icon. Under Windows Terminal it
// cannot, so huddle relaunches itself under conhost. The fences matter more than the
// happy path: a relaunch that loops, or that fires under a script, is worse than no icon.
public class ConsoleHostRelaunchTests
{
    [Theory]
    [InlineData("WindowsTerminal")]
    [InlineData("windowsterminal")]
    [InlineData("OpenConsole")]
    public void A_host_that_owns_our_window_gets_us_out_of_it(string host)
        => Assert.True(ConsoleHostRelaunch.ShouldRelaunch(
            host, ConsoleHost.Conhost, alreadyRelaunched: false, inputRedirected: false));

    [Theory]
    [InlineData("conhost")]
    [InlineData("CONHOST")]
    public void Already_under_conhost_is_left_alone(string host)
        => Assert.False(ConsoleHostRelaunch.ShouldRelaunch(
            host, ConsoleHost.Conhost, alreadyRelaunched: false, inputRedirected: false));

    // The fence that makes a loop impossible: the child carries the variable, so even if
    // it comes up under a host we would also reject, it stays put.
    [Fact]
    public void A_relaunched_process_never_relaunches_again()
        => Assert.False(ConsoleHostRelaunch.ShouldRelaunch(
            "WindowsTerminal", ConsoleHost.Conhost, alreadyRelaunched: true, inputRedirected: false));

    // Scripts, CI and test harnesses must never be handed a window they did not ask for.
    [Fact]
    public void Redirected_input_is_never_relaunched()
        => Assert.False(ConsoleHostRelaunch.ShouldRelaunch(
            "WindowsTerminal", ConsoleHost.Conhost, alreadyRelaunched: false, inputRedirected: true));

    [Fact]
    public void The_terminal_setting_turns_the_whole_thing_off()
        => Assert.False(ConsoleHostRelaunch.ShouldRelaunch(
            "WindowsTerminal", ConsoleHost.Terminal, alreadyRelaunched: false, inputRedirected: false));

    // Unknown host: stay put rather than guess. A relaunch we cannot justify is a window
    // the operator did not ask for.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void An_unknown_host_is_left_alone(string? host)
        => Assert.False(ConsoleHostRelaunch.ShouldRelaunch(
            host, ConsoleHost.Conhost, alreadyRelaunched: false, inputRedirected: false));

    // The child's conhost window closes the moment it returns, and the parent tab already
    // exited 0 — so a startup failure in the child was a flash and nothing else.
    [Fact]
    public void A_relaunched_child_that_fails_holds_its_window_open()
        => Assert.True(ConsoleHostRelaunch.ShouldHoldWindow(1, relaunchedChild: true, inputRedirected: false));

    [Theory]
    [InlineData(0, true, false)]    // a clean exit closes as before
    [InlineData(1, false, false)]   // not a relaunch: the operator's own console stays anyway
    [InlineData(1, true, true)]     // a script must never hang on a keypress
    public void Nothing_else_ever_waits_for_a_key(int code, bool child, bool redirected)
        => Assert.False(ConsoleHostRelaunch.ShouldHoldWindow(code, child, redirected));

    [Fact]
    public void The_guard_variable_name_is_the_one_the_child_is_given()
        => Assert.Equal("HUDDLE_CONSOLE_HOST_RELAUNCHED", ConsoleHostRelaunch.GuardVariable);
}
