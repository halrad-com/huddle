using System.Diagnostics;
using System.Text.Json;
using Huddle;
using Xunit;

namespace HuddleTests;

/// <summary>
/// 2026-12-05: `recover all` relaunched 20 transcripts where 2 sessions had died — up to five
/// copies of one identity, none adopted. Three defects, pinned here:
/// <list type="number">
/// <item>The roster deduped by session id only, so every fresh start of an identity left its
/// older entries behind and the roster never drained (10 entries in October, 20 by December).</item>
/// <item>`recover all` relaunched everything: no one-per-identity limit, no live-identity skip.</item>
/// <item>A recovered session was not adopted, so it ran untracked under a `huddle-resume: guid`
/// title, invisible to `status`, while its transcript still told it which identity it was.</item>
/// </list>
/// See docs/2026-12-05-recover-all-ghost-sessions.md.
/// </summary>
public class RecoverIdentityTests : IDisposable
{
    private readonly string _dir;
    private readonly string _stateFile;

    public RecoverIdentityTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "huddle-recover-id-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _stateFile = Path.Combine(_dir, "state.json");
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private SessionManager NewManager()
    {
        var m = new SessionManager(new HuddleConfig(), "claude", _dir, Path.Combine(_dir, "personas"), null, _ => { });
        m.Register(new SessionDefinition { Name = "app", Root = _dir });
        return m;
    }

    private static SessionStateEntry Dead(string instanceId, DateTime startedAt) => new()
    {
        InstanceId = instanceId,
        RepoName = instanceId.Split(':')[0],
        Persona = instanceId.Contains(':') ? instanceId.Split(':')[1].Split('-')[0] : null,
        Pid = 999999,
        StartedAt = startedAt,
        SessionId = Guid.NewGuid().ToString(),
        Status = "recoverable",
        DiedAt = DateTime.Now,
    };

    private static readonly DateTime Oct = new(2026, 10, 14, 9, 0, 0);
    private static readonly DateTime Nov = new(2026, 11, 10, 21, 0, 0);
    private static readonly DateTime Dec = new(2026, 12, 5, 0, 56, 0);

    // ── 1. the roster drains by identity ─────────────────────────────────────────────

    [Fact]
    public void PruneRoster_keeps_only_the_newest_entry_per_identity()
    {
        var oct = Dead("app:architect", Oct);
        var dec = Dead("app:architect", Dec);
        var nov = Dead("app:architect", Nov);
        var roster = new List<SessionStateEntry> { oct, dec, nov };

        var removed = SessionState.PruneRoster(roster, []);

        Assert.Equal(new[] { dec }, roster);
        Assert.Equal(2, removed.Count);
        Assert.Contains(oct, removed);
        Assert.Contains(nov, removed);
    }

    [Fact]
    public void PruneRoster_drops_every_entry_for_an_identity_that_is_live()
    {
        var roster = new List<SessionStateEntry> { Dead("app:architect", Nov), Dead("app:reviewer", Nov) };

        var removed = SessionState.PruneRoster(roster, [("app:architect", Guid.NewGuid().ToString())]);

        Assert.Equal("app:architect", Assert.Single(removed).InstanceId);
        Assert.Equal("app:reviewer", Assert.Single(roster).InstanceId);
    }

    [Fact]
    public void PruneRoster_drops_an_entry_whose_conversation_is_live_under_any_identity()
    {
        var entry = Dead("app:architect", Nov);
        var roster = new List<SessionStateEntry> { entry };

        SessionState.PruneRoster(roster, [("app:architect-2", entry.SessionId)]);

        Assert.Empty(roster);
    }

    [Fact]
    public void PruneRoster_treats_a_suffixed_id_as_its_own_identity()
    {
        var roster = new List<SessionStateEntry>
        {
            Dead("app:architect", Nov), Dead("app:architect-2", Nov), Dead("app", Nov)
        };

        var removed = SessionState.PruneRoster(roster, []);

        Assert.Empty(removed);
        Assert.Equal(3, roster.Count);
    }

    [Fact]
    public void Save_archives_superseded_entries_and_shrinks_the_in_memory_roster()
    {
        var older = Dead("app:architect", Oct);
        var newer = Dead("app:architect", Dec);
        var roster = new List<SessionStateEntry> { older, newer };

        SessionState.Save(_stateFile, new Dictionary<string, SessionInstance>(), roster);

        // In memory: `recover all` reads this list, so the prune has to land here, not only on disk.
        Assert.Equal(new[] { newer }, roster);

        var onDisk = JsonSerializer.Deserialize<List<SessionStateEntry>>(File.ReadAllText(_stateFile))!;
        Assert.Equal(newer.SessionId, Assert.Single(onDisk).SessionId);

        // Archived, never deleted: the superseded transcript is still findable.
        var archive = File.ReadAllLines(Path.Combine(_dir, "state-archive.jsonl"));
        var record = JsonDocument.Parse(Assert.Single(archive)).RootElement;
        Assert.Equal("superseded", record.GetProperty("outcome").GetString());
        Assert.Equal(older.SessionId, record.GetProperty("entry").GetProperty("sessionId").GetString());
    }

    [Fact]
    public void A_restart_over_a_bloated_state_file_collapses_it_to_one_entry_per_identity()
    {
        // The startup sequence in Program.cs: Recover loads the file, then Save persists it.
        File.WriteAllText(_stateFile, JsonSerializer.Serialize(new[]
        {
            Dead("app:architect", Oct), Dead("app:architect", Nov), Dead("app:architect", Dec),
            Dead("app:reviewer", Nov),
        }));
        var m = NewManager();

        SessionState.Recover(_stateFile, m, null, _ => { });
        SessionState.Save(_stateFile, m.Instances, m.Recoverable);

        Assert.Equal(2, m.Recoverable.Count);
        Assert.Equal(Dec, m.Recoverable.Single(r => r.InstanceId == "app:architect").StartedAt);
    }

    // ── 1b. a session that crashes mid-run reaches the roster ──────────────────────────
    // 2026-12-05 05:14: researcher 2e938383 and architect b7c78705 closed with 0xC000013A.
    // Neither was on the roster (it only held sessions found dead at startup), so
    // `recover all` relaunched 20 stale sessions from earlier runs and not these two.

    [Fact]
    public void HoldCrashed_puts_a_mid_run_crash_on_the_roster()
    {
        var m = NewManager();
        var entry = Dead("app:architect", Dec);
        entry.DeclaredPurpose = "TASK A";
        var instance = m.PrepareRecover(entry, out _)!; // a registered, dead instance
        instance.StartedAt = Dec;

        m.HoldCrashed(instance);

        var held = Assert.Single(m.Recoverable);
        Assert.Equal("app:architect", held.InstanceId);
        Assert.Equal("app", held.RepoName);
        Assert.Equal("architect", held.Persona);
        Assert.Equal(entry.SessionId, held.SessionId);
        Assert.Equal("recoverable", held.Status);
        Assert.Equal("TASK A", held.DeclaredPurpose);
        Assert.Equal(Dec, held.StartedAt);
        Assert.NotNull(held.DiedAt);
    }

    [Fact]
    public void HoldCrashed_twice_for_one_conversation_holds_it_once()
    {
        var m = NewManager();
        var instance = m.PrepareRecover(Dead("app:architect", Dec), out _)!;

        m.HoldCrashed(instance);
        m.HoldCrashed(instance);

        Assert.Single(m.Recoverable);
    }

    [Fact]
    public void HoldCrashed_without_a_session_id_holds_nothing()
    {
        var m = NewManager();
        var instance = m.PrepareRecover(Dead("app:architect", Dec), out _)!;
        instance.SessionId = null;

        m.HoldCrashed(instance);

        Assert.Empty(m.Recoverable);
    }

    [Fact]
    public void A_mid_run_crash_supersedes_older_entries_of_its_identity()
    {
        var m = NewManager();
        var stale = Dead("app:architect", Oct);
        m.Recoverable.Add(stale);
        var instance = m.PrepareRecover(Dead("app:architect", Dec), out _)!;
        instance.StartedAt = Dec;

        m.HoldCrashed(instance);
        SessionState.Save(_stateFile, m.Instances, m.Recoverable);

        Assert.Equal(instance.SessionId.ToString(), Assert.Single(m.Recoverable).SessionId);
    }

    // ── 2. `recover all` brings back one session per identity ─────────────────────────

    [Fact]
    public void NewestPerIdentity_keeps_list_order_and_picks_the_newest_of_each_identity()
    {
        var revNov = Dead("app:reviewer", Nov);
        var archOct = Dead("app:architect", Oct);
        var archDec = Dead("app:architect", Dec);

        var picked = SessionState.NewestPerIdentity([revNov, archOct, archDec]);

        Assert.Equal(new[] { revNov, archDec }, picked);
    }

    // ── 3. recover adopts under the recorded identity ─────────────────────────────────

    [Fact]
    public void PrepareRecover_registers_the_entry_under_its_exact_suffixed_id()
    {
        var m = NewManager();
        var entry = Dead("app:architect-2", Nov);
        entry.DeclaredPurpose = "TASK A";

        var instance = m.PrepareRecover(entry, out var reason);

        Assert.NotNull(instance);
        Assert.Null(reason);
        Assert.Same(instance, m.Instances["app:architect-2"]);
        Assert.Equal(Guid.Parse(entry.SessionId!), instance!.SessionId);
        Assert.Equal("architect", instance.ActivePersona);
        Assert.Equal("TASK A", instance.DeclaredPurpose);
        Assert.False(instance.IsAlive);
    }

    [Fact]
    public void PrepareRecover_refuses_an_identity_that_is_already_live()
    {
        var m = NewManager();
        Assert.True(m.Recover("app:architect", "app", "architect", Process.GetCurrentProcess(), DateTime.Now, Guid.NewGuid()));

        var instance = m.PrepareRecover(Dead("app:architect", Nov), out var reason);

        Assert.Null(instance);
        Assert.Contains("already live", reason);
    }

    [Fact]
    public void PrepareRecover_refuses_an_identity_live_on_disk_but_untracked()
    {
        var m = NewManager();
        m.StateFile = _stateFile;
        var self = Process.GetCurrentProcess();
        File.WriteAllText(_stateFile, JsonSerializer.Serialize(new[]
        {
            new SessionStateEntry
            {
                InstanceId = "app:architect", RepoName = "app", Persona = "architect",
                Pid = self.Id, StartedAt = self.StartTime, ProcStartedAt = self.StartTime,
                ProcName = self.ProcessName, Status = "live",
            }
        }));

        var instance = m.PrepareRecover(Dead("app:architect", Nov), out var reason);

        Assert.Null(instance);
        Assert.Contains("already live", reason);
        Assert.False(m.Instances.ContainsKey("app:architect"));
    }

    [Fact]
    public void PrepareRecover_refuses_an_unregistered_repo()
    {
        var m = NewManager();

        var instance = m.PrepareRecover(Dead("nope:architect", Nov), out var reason);

        Assert.Null(instance);
        Assert.Contains("not registered", reason);
    }

    [Fact]
    public void PrepareRecover_refuses_an_entry_with_no_session_id()
    {
        var m = NewManager();
        var entry = Dead("app:architect", Nov);
        entry.SessionId = null;

        Assert.Null(m.PrepareRecover(entry, out var reason));
        Assert.Contains("no session id", reason);
    }
}
