using Huddle;
using Xunit;

namespace HuddleTests;

// The command-line surface. The refusal cases are the reason this file exists: a token
// that looks like an option and is not one used to fall through to a normal startup,
// which REGISTERS.
public class CliArgsTests
{
    // The bug, pinned. One hyphen instead of two used to boot the orchestrator and write
    // the Start-menu entry — the exact opposite of what was typed.
    [Fact]
    public void A_single_hyphen_unregister_is_refused_and_never_falls_through()
    {
        var msg = CliArgs.UnknownOption(["-unregister"]);
        Assert.NotNull(msg);
        Assert.Contains("-unregister", msg);
        Assert.Contains("/unregister", msg);
    }

    [Theory]
    [InlineData("-register", "/register")]
    [InlineData("-peek", "/peek")]
    [InlineData("--unregsiter", "/unregister")]
    [InlineData("/registr", "/register")]
    public void A_near_miss_names_the_flag_that_was_meant(string typo, string suggestion)
    {
        var msg = CliArgs.UnknownOption([typo]);
        Assert.NotNull(msg);
        Assert.Contains(suggestion, msg);
    }

    [Theory]
    [InlineData("/register", "--register")]
    [InlineData("/UNREGISTER", "--unregister")]
    [InlineData("/peek", "--peek")]
    [InlineData("/?", "--help")]
    [InlineData("/c", "-c")]
    public void Windows_spelling_maps_onto_the_canonical_flag(string windows, string canonical)
        => Assert.Equal(canonical, CliArgs.Canonical(windows));

    [Theory]
    [InlineData("--register")]
    [InlineData("--unregister")]
    [InlineData("--peek")]
    [InlineData("--config")]
    [InlineData("-c")]
    [InlineData("--help")]
    public void Every_real_flag_is_accepted(string flag)
        => Assert.Null(CliArgs.UnknownOption([flag]));

    [Fact]
    public void A_bare_verb_is_not_an_option_and_is_left_alone()
    {
        Assert.False(CliArgs.LooksLikeOption("status"));
        Assert.Null(CliArgs.UnknownOption(["status"]));
    }

    [Fact]
    public void No_arguments_is_not_an_error()
        => Assert.Null(CliArgs.UnknownOption([]));

    // A config VALUE starting with '/' must never be rewritten into an option.
    [Fact]
    public void A_config_path_survives_normalisation()
    {
        var norm = CliArgs.Normalize(["--config", "/srv/huddle.json", "--peek"]);
        Assert.Equal(["--config", "/srv/huddle.json", "--peek"], norm);
    }

    [Fact]
    public void A_windows_config_flag_still_protects_its_value()
    {
        var norm = CliArgs.Normalize(["/config", @"C:\x\huddle.json"]);
        Assert.Equal(["--config", @"C:\x\huddle.json"], norm);
    }

    // A path is not an option, however it is spelled.
    [Theory]
    [InlineData(@"C:\x\huddle.json")]
    [InlineData("/srv/huddle.json")]
    [InlineData("/x.json")]
    public void A_path_is_never_mistaken_for_an_option(string path)
        => Assert.False(CliArgs.LooksLikeOption(path));

    [Fact]
    public void Usage_documents_the_windows_spelling()
    {
        var usage = CliArgs.Usage();
        Assert.Contains("/unregister", usage);
        Assert.Contains("/?", usage);
    }

    [Fact]
    public void Windows_renders_a_canonical_flag_for_operator_messages()
        => Assert.Equal("/unregister", CliArgs.Windows("--unregister"));

    // The circulation desk is how agents huddle never spawned share the tree. The guard
    // refused all four as typos from the merge that brought them together until 2026-10-20.
    [Theory]
    [InlineData("--checkout")]
    [InlineData("--checkin")]
    [InlineData("--catalog")]
    [InlineData("--status")]
    [InlineData("/catalog")]
    public void The_circulation_verbs_are_accepted(string flag)
        => Assert.Null(CliArgs.UnknownOption([flag]));

    // Structural, because the bug was structural: two lists of one fact, and a merge that
    // reconciled their text but not their contents. A behavioural test of the flags that
    // exist today cannot see the flag added tomorrow; reading the dispatch can.
    [Fact]
    public void Every_flag_Program_dispatches_is_known_to_the_guard()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Program.cs"));
        var dispatched = System.Text.RegularExpressions.Regex
            .Matches(src, "args\\[0\\] == \"(--[a-z-]+)\"")
            .Select(m => m.Groups[1].Value)
            .Distinct()
            .ToList();

        Assert.NotEmpty(dispatched);
        var missing = dispatched.Where(f => !CliArgs.Known.Contains(f)).ToList();
        Assert.True(missing.Count == 0, "dispatched but refused by CliArgs.Known: " + string.Join(", ", missing));
    }

    [Fact]
    public void Every_known_flag_is_acted_on_somewhere()
    {
        var src = string.Concat(
            new[] { "Program.cs", "SettingsCli.cs", "ConfigPathResolver.cs", Path.Combine("Peek", "PeekLauncher.cs") }
                .Select(f => File.ReadAllText(Path.Combine(RepoRoot(), "src", f))));
        // --help is read by CliArgs.HelpRequested itself (covered above), so it is the one
        // flag whose reader lives beside the table.
        var orphans = CliArgs.Known
            .Where(f => f != "--help" && !src.Contains("\"" + f + "\""))
            .ToList();
        Assert.True(orphans.Count == 0, "accepted by the guard but read by nothing: " + string.Join(", ", orphans));
    }

    // The guard used to accept this case-insensitively while dispatch compared ordinally:
    // it passed the refusal, matched no arm, booted the orchestrator and REGISTERED.
    [Theory]
    [InlineData("--UNREGISTER", "--unregister")]
    [InlineData("--Register", "--register")]
    [InlineData("--Catalog", "--catalog")]
    public void The_dashed_spelling_folds_case_onto_the_flag_dispatch_reads(string typed, string canonical)
        => Assert.Equal([canonical], CliArgs.Normalize([typed]));

    [Fact]
    public void An_unknown_dashed_token_keeps_its_case_so_the_refusal_quotes_it()
        => Assert.Equal("--Bogus", CliArgs.Canonical("--Bogus"));

    [Theory]
    [InlineData("--help")]
    [InlineData("--config x.json --help")]
    [InlineData("-c x.json /?")]
    public void Help_is_found_wherever_it_is_typed(string line)
        => Assert.True(CliArgs.HelpRequested(CliArgs.Normalize(Split(line))));

    // A config file really named "/?" is a path, not a request for help.
    [Fact]
    public void A_config_value_spelling_help_is_not_a_help_request()
        => Assert.False(CliArgs.HelpRequested(["--config", "--help"]));

    // ---- The fall-through fence: what reaches the orchestrator must be a config path. ----

    [Theory]
    [InlineData("")]
    [InlineData(@"--config C:\x\huddle.json")]
    [InlineData("-c /srv/huddle.json")]
    public void Only_a_config_path_may_reach_the_orchestrator(string line)
        => Assert.Null(CliArgs.Unhandled(Split(line)));

    private static string[] Split(string line) =>
        line.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    // Each of these was "known", passed the guard, matched no arm, and booted + registered.
    [Theory]
    [InlineData(new[] { "--inject", "1234" }, "/inject")]
    [InlineData(new[] { "--cred-log" }, "/cred-log")]
    [InlineData(new[] { "--projects-html" }, "/projects-html")]
    [InlineData(new[] { "--force" }, "/force")]
    public void A_known_flag_that_no_arm_took_is_refused_by_name(string[] args, string named)
    {
        var msg = CliArgs.Unhandled(args);
        Assert.NotNull(msg);
        Assert.Contains(named, msg);
    }

    [Fact]
    public void A_config_flag_with_no_path_is_refused()
        => Assert.Contains("needs a path", CliArgs.Unhandled(["--config"]));

    [Fact]
    public void A_stray_word_is_refused_rather_than_ignored()
        => Assert.Contains("unexpected argument 'status'", CliArgs.Unhandled(["status"]));

    [Fact]
    public void An_unknown_option_after_the_config_is_refused_with_a_suggestion()
    {
        var msg = CliArgs.Unhandled(["--config", "x.json", "-unregister"]);
        Assert.NotNull(msg);
        Assert.Contains("/unregister", msg);
    }

    [Fact]
    public void Usage_lists_the_circulation_desk()
    {
        var usage = CliArgs.Usage();
        Assert.Contains("/checkout", usage);
        Assert.Contains("/checkin", usage);
        Assert.Contains("/catalog", usage);
    }

    private static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, ".git")))
                return d.FullName;
        throw new InvalidOperationException("repo root not found");
    }
}
