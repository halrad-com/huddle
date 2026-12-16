using System.Diagnostics;
using Huddle;

namespace HuddleTests;

/// <summary>
/// <see cref="GitHelper.RunRaw(string, string)"/> and its timed overload (controller ruling R12):
/// stdout and stderr are read together, so a child that fills one pipe never deadlocks; only a
/// caller that names a timeout gets one, and on it the process tree is killed and the result
/// says so; a process that cannot start reports why. Git aliases in a throwaway repo stand in
/// for a slow or noisy hook.
/// </summary>
public class GitHelperRunTests
{
    [Fact]
    public void An_explicit_timeout_kills_the_process_tree_and_says_so()
    {
        using var f = new DocFixtureRepo();
        f.Git("config alias.slow \"!sleep 3; echo late > late.txt\"", f.Top);
        var clock = Stopwatch.StartNew();

        var (ok, stdout, stderr) = GitHelper.RunRaw(f.Root, "slow", 500);

        clock.Stop();
        Assert.False(ok);
        Assert.Equal("", stdout);
        Assert.Equal("timed out after 500 ms", stderr);
        Assert.True(clock.ElapsedMilliseconds < 2500, $"returned after {clock.ElapsedMilliseconds} ms");

        // Killed, not abandoned: the alias never got past its sleep.
        Thread.Sleep(4000);
        Assert.False(File.Exists(Path.Combine(f.Top, "late.txt")));
    }

    [Fact]
    public void A_call_without_a_timeout_waits_for_git_to_exit()
    {
        using var f = new DocFixtureRepo();
        f.Git("config alias.sleepy \"!sleep 6; echo awake\"", f.Top);

        var (ok, stdout, _) = GitHelper.RunRaw(f.Root, "sleepy");

        Assert.True(ok);
        Assert.Equal("awake", stdout.Trim());
    }

    [Fact]
    public async Task A_large_stderr_does_not_deadlock()
    {
        using var f = new DocFixtureRepo();
        f.Write("big.txt", new string('x', 300_000));
        f.Git("config alias.loud \"!cat app/big.txt >&2; echo ok\"", f.Top);

        var run = Task.Run(() => GitHelper.RunRaw(f.Root, "loud"));

        var first = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(20)));
        Assert.True(first == run, "GitHelper.RunRaw deadlocked on a full stderr pipe");
        var (ok, stdout, stderr) = await run;
        Assert.True(ok, stderr.Length > 200 ? stderr[..200] : stderr);
        Assert.Equal("ok", stdout.Trim());
        Assert.Equal(300_000, stderr.Length);
    }

    [Fact]
    public void A_process_that_cannot_start_returns_the_reason()
    {
        var missing = Path.Combine(Path.GetTempPath(), "huddle-no-such-dir-" + Guid.NewGuid().ToString("N"));

        var (ok, stdout, stderr) = GitHelper.RunRaw(missing, "status");
        var (timedOk, _, timedStderr) = GitHelper.RunRaw(missing, "status", 1000);

        Assert.False(ok);
        Assert.Equal("", stdout);
        Assert.NotEqual("", stderr.Trim());
        Assert.False(timedOk);
        Assert.NotEqual("", timedStderr.Trim());
    }
}
