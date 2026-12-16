using Huddle;
using Xunit;

namespace HuddleTests;

/// <summary>
/// 2026-12-05: myapp:architect crashed at 05:14 and was resumed at 05:15. Start wires a
/// per-session `--settings` file (the mail hook on Stop/UserPromptSubmit, the claim guard on
/// PreToolUse) and sets HUDDLE_PENDING; Resume did neither. Nothing in the resumed window
/// could drain ipc/myapp_architect/pending.txt, so the retry tick typed the same
/// "[huddle mail from otherapp:architect] re 933 ..." banner into it every time it went idle,
/// and the agent spent a turn answering each one.
/// </summary>
public class ResumeMailHookTests : IDisposable
{
    private readonly string _dir;

    public ResumeMailHookTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "huddle-resume-hook-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private SessionManager NewManager(bool withIpc)
    {
        var m = new SessionManager(new HuddleConfig(), "claude", Path.Combine(_dir, "logs"), Path.Combine(_dir, "personas"), null, _ => { });
        if (withIpc) m.Ipc = new IpcManager(Path.Combine(_dir, "ipc"), _ => { });
        m.Register(new SessionDefinition { Name = "app", Root = _dir });
        return m;
    }

    private static SessionStateEntry Dead(string instanceId) => new()
    {
        InstanceId = instanceId,
        RepoName = "app",
        Persona = "architect",
        Pid = 999999,
        StartedAt = DateTime.Now.AddHours(-1),
        SessionId = Guid.NewGuid().ToString(),
        Status = "recoverable",
        DiedAt = DateTime.Now,
    };

    [Fact]
    public void A_resumed_session_gets_the_mail_hook_and_knows_which_queue_to_drain()
    {
        var m = NewManager(withIpc: true);
        var instance = m.PrepareRecover(Dead("app:architect"), out _)!;

        var args = m.ResumeArguments(instance);

        Assert.Contains($"--resume {instance.SessionId}", args);
        Assert.Contains("--settings \"", args);
        Assert.Contains($"HUDDLE_PENDING={m.Ipc!.PendingPath(instance.SafePathName)}", args);

        var settingsFile = Path.Combine(_dir, "logs", instance.SafePathName, $"{instance.SafePathName}-hooks.json");
        Assert.Contains(settingsFile, args);
        var json = File.ReadAllText(settingsFile);
        Assert.Contains("\"Stop\"", json);
        Assert.Contains("\"UserPromptSubmit\"", json);
        Assert.Contains("\"PreToolUse\"", json);   // the claim guard rides in the same file
    }

    [Fact]
    public void Resume_and_start_share_one_hook_file_per_identity()
    {
        var m = NewManager(withIpc: true);
        var instance = m.PrepareRecover(Dead("app:architect-2"), out _)!;

        var first = m.ResumeArguments(instance);
        var second = m.ResumeArguments(instance);

        Assert.Equal(first, second);
    }

    [Fact]
    public void Without_ipc_a_resume_still_launches_just_without_hooks()
    {
        var m = NewManager(withIpc: false);
        var instance = m.PrepareRecover(Dead("app:architect"), out _)!;

        var args = m.ResumeArguments(instance);

        Assert.Contains($"--resume {instance.SessionId}", args);
        Assert.DoesNotContain("--settings", args);
        Assert.DoesNotContain("HUDDLE_PENDING", args);
    }
}
