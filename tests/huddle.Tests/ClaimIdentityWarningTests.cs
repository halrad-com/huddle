using System.Text.Json;
using Huddle;
using Xunit;

namespace HuddleTests;

/// <summary>
/// 2026-12-05: an unadopted, recovered transcript was refused a claim (no HUDDLE_INSTANCE), so it
/// set HUDDLE_INSTANCE=workspace:researcher by hand — the identity its old system prompt named —
/// and claimed as the tracked researcher that was running in another window. huddle had the
/// evidence on disk: state.json records workspace:researcher as live under a DIFFERENT session id
/// than the claimant's HUDDLE_GUID.
///
/// A new detector, so it WARNS and the claim still lands (memory: warn, never block). It states
/// the observable fact — two session ids, one identity — and names nobody as the culprit.
/// </summary>
public class ClaimIdentityWarningTests : IDisposable
{
    private const string Tracked = "aaaaaaaa-0000-0000-0000-000000000001";
    private const string Ghost = "bbbbbbbb-0000-0000-0000-000000000002";

    private readonly string _configDir;
    private readonly string _claimsDir;
    private readonly List<string> _out = new();
    private string _instance = "workspace:researcher";
    private string? _guid = Ghost;

    public ClaimIdentityWarningTests()
    {
        _configDir = Path.Combine(Path.GetTempPath(), "huddle-claimid-" + Guid.NewGuid().ToString("N"));
        _claimsDir = Path.Combine(_configDir, "ipc", "workledger", "claims");
        Directory.CreateDirectory(_claimsDir);
        Directory.CreateDirectory(Path.Combine(_configDir, "logs"));
    }

    public void Dispose() { try { Directory.Delete(_configDir, true); } catch { } }

    private string? Env(string key) => key switch
    {
        "HUDDLE_CLAIMS" => _claimsDir,
        "HUDDLE_INSTANCE" => _instance,
        "HUDDLE_REPO" => "workspace",
        "HUDDLE_GUID" => _guid,
        _ => null
    };

    private string Text => string.Join("\n", _out);

    private void WriteState(string instanceId, string? sessionId, string status = "live") =>
        File.WriteAllText(Path.Combine(_configDir, "logs", "state.json"), JsonSerializer.Serialize(new[]
        {
            new SessionStateEntry { InstanceId = instanceId, RepoName = "workspace", SessionId = sessionId, Status = status }
        }));

    private int Claim() => LedgerCommands.RunClaim(new[] { "docs/plan.md" }, Env, _out.Add);

    [Fact]
    public void A_claim_under_an_identity_live_as_another_session_warns_and_still_lands()
    {
        WriteState("workspace:researcher", Tracked);

        Assert.Equal(0, Claim());

        Assert.Contains("WARNING", Text);
        Assert.Contains(Tracked, Text);
        Assert.Contains(Ghost, Text);
        Assert.Single(new WorkLedgerClaims(_claimsDir, _ => { }).ReadAll());
    }

    [Fact]
    public void The_tracked_session_itself_gets_no_warning()
    {
        WriteState("workspace:researcher", Tracked);
        _guid = Tracked;

        Claim();

        Assert.DoesNotContain("WARNING", Text);
    }

    [Fact]
    public void No_guid_means_no_evidence_and_no_warning()
    {
        // The documented hand-typed form for pre-ledger sessions carries no HUDDLE_GUID.
        WriteState("workspace:researcher", Tracked);
        _guid = null;

        Claim();

        Assert.DoesNotContain("WARNING", Text);
    }

    [Fact]
    public void An_identity_huddle_does_not_record_as_live_gets_no_warning()
    {
        WriteState("workspace:researcher", Tracked, status: "recoverable");

        Claim();

        Assert.DoesNotContain("WARNING", Text);
    }

    [Fact]
    public void A_missing_state_file_costs_nothing()
    {
        Assert.Equal(0, Claim());
        Assert.DoesNotContain("WARNING", Text);
    }

    [Fact]
    public void The_off_switch_silences_it()
    {
        WriteState("workspace:researcher", Tracked);
        File.WriteAllText(Path.Combine(_configDir, "huddle.json"),
            """{ "sessions": [], "settings": { "claimIdentityWarning": false } }""");

        Assert.Equal(0, Claim());
        Assert.DoesNotContain("WARNING", Text);
    }

    [Fact]
    public void The_missing_identity_refusal_tells_a_resumed_transcript_not_to_borrow_one()
    {
        _instance = "";

        Claim();

        Assert.Contains("HUDDLE_INSTANCE is not set", Text);
        Assert.Contains("recover", Text);
    }
}
