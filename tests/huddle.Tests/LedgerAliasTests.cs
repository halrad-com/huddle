using System.Text.Json;
using Huddle;
using Xunit;

namespace HuddleTests;

/// <summary>
/// I019: a repo alias is a way to NAME a repo, never a second repo. Every command-line route
/// used to record the caller's spelling, so `--claim --repo shell` filed the claim under
/// "shell" and `--ledger mbxs`, the read-before-you-work step, reported nothing held. The
/// catalog had the same hole with a worse result: it is the lock, it is keyed by repo name, and
/// two agents could each check out one file under the repo's two spellings.
/// </summary>
public class LedgerAliasTests : IDisposable
{
    private readonly string _root, _claimsDir, _catalogDir, _app;
    private readonly List<string> _out = new();

    public LedgerAliasTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "huddle-alias-" + Guid.NewGuid().ToString("N"));
        _claimsDir = Path.Combine(_root, "ipc", "workledger", "claims");
        _catalogDir = Path.Combine(_root, "ipc", "workledger", "catalog");
        _app = Path.Combine(_root, "src", "app");
        Directory.CreateDirectory(_claimsDir);
        Directory.CreateDirectory(_app);
        Directory.CreateDirectory(Path.Combine(_root, "src", "other"));
        File.WriteAllText(Path.Combine(_app, "x.cs"), "class X {}");
        File.WriteAllText(Path.Combine(_root, "huddle.json"), JsonSerializer.Serialize(new
        {
            sessions = new object[]
            {
                new { name = "app", root = _app, aliases = new[] { "nick" } },
                new { name = "other", root = Path.Combine(_root, "src", "other") },
            }
        }));
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private string Text => string.Join("\n", _out);

    private Func<string, string?> Env(string instance, string repo) => key => key switch
    {
        "HUDDLE_CLAIMS" => _claimsDir,
        "HUDDLE_INSTANCE" => instance,
        "HUDDLE_REPO" => repo,
        _ => null
    };

    private int Checkout(string who, string repo) => CatalogCommands.RunCheckout(
        new[] { "--as", who, "--repo", repo, "x.cs" }, Env(who, "other"), _out.Add, _app, _root);

    private WorkLedgerClaim OnlyClaim() => Assert.Single(new WorkLedgerClaims(_claimsDir, _ => { }).ReadAll());

    [Theory]
    [InlineData("nick")]
    [InlineData("NICK")]
    [InlineData("App")]
    public void A_claim_is_recorded_under_the_registered_name_however_it_was_spelled(string spelling)
    {
        Assert.Equal(0, LedgerCommands.RunClaim(new[] { "--repo", spelling, "x.cs" }, Env("other:dev", "other"), _out.Add));
        Assert.Equal("app", OnlyClaim().Repo);
        Assert.Contains("in app as other:dev", Text);
    }

    [Fact]
    public void A_session_whose_own_repo_is_spelled_as_an_alias_records_the_registered_name()
    {
        LedgerCommands.RunClaim(new[] { "x.cs" }, Env("app:dev", "nick"), _out.Add);
        Assert.Equal("app", OnlyClaim().Repo);
    }

    [Theory]
    [InlineData("app")]
    [InlineData("nick")]
    public void The_ledger_shows_a_held_file_under_either_spelling(string asked)
    {
        // Written by an older huddle, so the alias is what is on disk.
        new WorkLedgerClaims(_claimsDir, _ => { }).Write(new WorkLedgerClaim(
            "other:dev", "nick", "A-0", DateTime.UtcNow, "", new[] { "x.cs" }, Root: _app));

        Assert.Equal(0, LedgerCommands.RunLedger(new[] { asked }, Env("app:dev", "app"), _out.Add));
        Assert.Contains("app/x.cs - held by other:dev", Text);
    }

    [Fact]
    public void The_ledger_refuses_a_repo_that_is_not_registered()
    {
        LedgerCommands.RunClaim(new[] { "x.cs" }, Env("app:dev", "app"), _out.Add);
        _out.Clear();

        Assert.NotEqual(0, LedgerCommands.RunLedger(new[] { "zzznotarepo" }, Env("app:dev", "app"), _out.Add));
        Assert.Contains("'zzznotarepo' is not a registered repo", Text);
        Assert.DoesNotContain("No claims", Text);
    }

    [Fact]
    public void A_registered_repo_with_nothing_held_still_gets_its_all_clear()
    {
        LedgerCommands.RunClaim(new[] { "x.cs" }, Env("app:dev", "app"), _out.Add);
        _out.Clear();

        Assert.Equal(0, LedgerCommands.RunLedger(new[] { "other" }, Env("app:dev", "app"), _out.Add));
        Assert.Contains("No claims in 'other'", Text);
    }

    [Fact]
    public void Claims_under_an_unregistered_name_are_still_shown()
    {
        new WorkLedgerClaims(_claimsDir, _ => { }).Write(new WorkLedgerClaim(
            "old:dev", "retired", "A-0", DateTime.UtcNow, "", new[] { "y.cs" }));

        Assert.Equal(0, LedgerCommands.RunLedger(new[] { "retired" }, Env("app:dev", "app"), _out.Add));
        Assert.Contains("retired/y.cs - held by old:dev", Text);
    }

    [Fact]
    public void Two_agents_cannot_check_out_one_file_under_two_spellings()
    {
        Assert.Equal(0, Checkout("agent:one", "nick"));
        Assert.NotEqual(0, Checkout("agent:two", "app"));
        Assert.Equal("agent:one", new FileCatalog(_catalogDir).Status("app", "x.cs")!.Borrower);
    }

    [Fact]
    public void The_edit_gate_sees_a_checkout_made_through_an_alias()
    {
        Checkout("agent:one", "nick");
        LedgerCommands.RunClaim(new[] { "x.cs" }, Env("app:dev", "app"), _out.Add);

        var hook = JsonSerializer.Serialize(new { tool_input = new { file_path = Path.Combine(_app, "x.cs") } });
        var err = new List<string>();
        Assert.NotEqual(0, LedgerCommands.RunClaimCheck(hook, Env("app:dev", "app"), err.Add));
        Assert.Contains("CHECKED OUT to agent:one", string.Join("\n", err));
    }

    [Fact]
    public void Releasing_through_an_alias_returns_the_claim_and_the_book()
    {
        LedgerCommands.RunClaim(new[] { "x.cs" }, Env("app:dev", "app"), _out.Add);
        Checkout("app:dev", "app");

        LedgerCommands.RunRelease(new[] { "--repo", "nick", "x.cs" }, Env("app:dev", "app"), _out.Add);

        Assert.Empty(new WorkLedgerClaims(_claimsDir, _ => { }).ReadAll());
        Assert.Null(new FileCatalog(_catalogDir).Status("app", "x.cs"));
    }
}
