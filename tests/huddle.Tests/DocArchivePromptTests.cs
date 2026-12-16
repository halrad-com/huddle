using System.Text;
using Huddle;
using Xunit;
using Xunit.Abstractions;

namespace HuddleTests;

/// <summary>
/// Task 10 of the document-lifecycle plan (spec 2026-12-05, section 6): the text of the
/// <c>docs archive</c> prompts. Pure: plans are built here, so no git and no disk.
/// </summary>
public class DocArchivePromptTests
{
    private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

    private static DocFile Doc(string rel, int daysAgo)
        => new("demo", rel, "C:/demo/" + rel, rel, DocClassifier.Classify(rel, null, null),
            Now.AddDays(-daysAgo), Tracked: true, Dirty: false, Branch: null, Claimed: false);

    private static DocSet Feature(string slug, int daysAgo, params string[] rels) =>
        Assert.Single(DocSort.Build("demo", rels.Select(r => Doc(r, daysAgo)).ToList(), Now, 30).Features,
            s => s.Key == slug);

    private static ArchivePlan PlanOf(DocSet set, IReadOnlyList<string>? links = null, string? refusal = null)
    {
        IReadOnlyList<ArchiveMove> moves = refusal != null ? [] :
            set.Docs.Select(d => new ArchiveMove(d.RelPath, DocArchiver.TargetFor(set, d.RelPath), false)).ToList();
        return new ArchivePlan("demo", "C:/demo", set, moves, refusal != null ? [] : links ?? [], refusal);
    }

    [Fact]
    public void ArchivePrompt_lists_each_move_with_its_target()
    {
        var set = Feature("x", 60, "docs/plans/x-plan.md", "docs/specs/x-design.md");
        var folder = new ArchiveMove("docs/superpowers/analysis/2026-04-07-x",
            "docs/archive/x/superpowers/analysis/2026-04-07-x", true);
        var plan = PlanOf(set) with { Moves = [.. PlanOf(set).Moves, folder] };

        var lines = DocSortView.ArchivePrompt(plan, Now);

        Assert.Equal("Archive feature 'x' in demo — 2 docs:", lines[0]);
        Assert.Contains("  docs/plans/x-plan.md -> docs/archive/x/plans/x-plan.md", lines);
        Assert.Contains("  docs/specs/x-design.md -> docs/archive/x/specs/x-design.md", lines);
        Assert.Contains("  docs/superpowers/analysis/2026-04-07-x/ -> docs/archive/x/superpowers/analysis/2026-04-07-x/  (whole folder)", lines);
        Assert.Equal(DocSortView.DecisionsQuestion, lines[^1]);
        Assert.Equal("Its decisions were copied into which durable doc? (path, or Enter for \"not recorded\")",
            DocSortView.DecisionsQuestion);
    }

    [Fact]
    public void ArchivePrompt_shows_inbound_links_or_none()
    {
        var set = Feature("x", 60, "docs/plans/x-plan.md");

        var none = DocSortView.ArchivePrompt(PlanOf(set), Now);
        Assert.Contains("Inbound links that will break (not rewritten): none", none);

        var some = DocSortView.ArchivePrompt(PlanOf(set, ["README.md:3", "docs/reference/play.md:14"]), Now);
        Assert.Contains("Inbound links that will break (not rewritten): README.md:3, docs/reference/play.md:14", some);

        var many = DocSortView.ArchivePrompt(PlanOf(set, Enumerable.Range(1, 12).Select(i => $"a.md:{i}").ToList()), Now);
        var line = Assert.Single(many, l => l.StartsWith("Inbound links that will break (not rewritten): ", StringComparison.Ordinal));
        Assert.Contains("a.md:10", line);
        Assert.DoesNotContain("a.md:11", line);
        Assert.EndsWith("(+2 more)", line);
    }

    [Fact]
    public void ArchivePrompt_flags_a_set_that_is_not_yet_a_candidate()
    {
        var active = DocSortView.ArchivePrompt(PlanOf(Feature("x", 3, "docs/plans/x-plan.md")), Now);
        Assert.Contains("last commit 3d — not yet a candidate", active);

        var stale = DocSortView.ArchivePrompt(PlanOf(Feature("x", 60, "docs/plans/x-plan.md")), Now);
        Assert.DoesNotContain(stale, l => l.Contains("not yet a candidate", StringComparison.Ordinal));
    }

    [Fact]
    public void BatchPrompt_shows_the_count_and_only_the_first_twenty()
    {
        var plans = Enumerable.Range(1, 25)
            .Select(i => PlanOf(Feature($"f{i:00}", 60, $"docs/plans/f{i:00}-plan.md")))
            .ToList();

        var lines = DocSortView.BatchPrompt(plans);

        Assert.Equal("Archive 25 candidate sets in demo — 25 docs, one commit per set:", lines[0]);
        Assert.Equal(20, lines.Count(l => l.StartsWith("  feature '", StringComparison.Ordinal)));
        Assert.Contains("  feature 'f01'  1 doc  -> docs/archive/f01/", lines);
        Assert.Contains(lines, l => l.Contains("'f20'", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("'f21'", StringComparison.Ordinal));
        Assert.Contains("  … 5 more", lines);
        Assert.Equal(DocSortView.DecisionsQuestion, lines[^1]);
    }

    [Fact]
    public void BatchPrompt_lists_refused_sets_as_skipped_and_asks_nothing_when_all_are_refused()
    {
        var ok = PlanOf(Feature("a", 60, "docs/plans/a-plan.md"));
        var refused = PlanOf(Feature("b", 60, "docs/plans/b-plan.md"), refusal: "uncommitted changes");

        var mixed = DocSortView.BatchPrompt([ok, refused]);
        Assert.Equal("Archive 1 candidate set in demo — 1 doc, one commit per set:", mixed[0]);
        Assert.Contains("Refused, skipped without asking (1):", mixed);
        Assert.Contains("  feature 'b': uncommitted changes", mixed);
        Assert.Equal(DocSortView.DecisionsQuestion, mixed[^1]);

        var allRefused = DocSortView.BatchPrompt([refused]);
        Assert.Contains("  feature 'b': uncommitted changes", allRefused);
        Assert.DoesNotContain(DocSortView.DecisionsQuestion, allRefused);
        Assert.DoesNotContain(allRefused, l => l.Contains("[y/N]", StringComparison.Ordinal));
    }

    [Fact]
    public void A_refused_plan_prompts_for_nothing()
    {
        var plan = PlanOf(Feature("x", 60, "docs/plans/x-plan.md"), refusal: "claimed by a live session");

        var lines = DocSortView.ArchivePrompt(plan, Now);

        Assert.Contains(lines, l => l.Contains("claimed by a live session", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("[y/N]", StringComparison.Ordinal));
        Assert.DoesNotContain(DocSortView.DecisionsQuestion, lines);
        Assert.Equal("Move and commit? [y/N]", DocSortView.ConfirmQuestion);
    }

    [Fact]
    public void Docs_key_lists_archive_and_current()
    {
        Assert.Contains(ConsoleUI.DocsKeyLines(), l => l.TrimStart().StartsWith("docs archive ", StringComparison.Ordinal));
        Assert.Contains(ConsoleUI.DocsKeyLines(), l => l.TrimStart().StartsWith("docs current ", StringComparison.Ordinal));
    }
}

/// <summary>
/// <see cref="DocArchiver.WriteCurrent"/>: <c>docs current @repo</c> writes docs/CURRENT.md and
/// commits it alone, limited by pathspec, and puts the old file back when anything fails.
/// </summary>
public class DocArchiverWriteCurrentTests
{
    private static readonly DateTime Jan1 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private const string Refusal = "staged changes to docs/CURRENT.md — commit or unstage them first";

    private static string Head(DocFixtureRepo f) => f.Git("rev-parse HEAD").Trim();

    private static string Status(DocFixtureRepo f) => f.Git("-c core.quotepath=off status --porcelain --untracked-files=all");

    private static string CurrentPath(DocFixtureRepo f) => Path.Combine(f.Root, "docs", "CURRENT.md");

    private static DocFixtureRepo WithOneCommit()
    {
        var f = new DocFixtureRepo();
        f.Write("docs/plans/x-plan.md", "# X\n");
        f.Commit("initial", Jan1, "docs/plans/x-plan.md");
        return f;
    }

    private static void InstallFailingPreCommit(DocFixtureRepo f) =>
        File.WriteAllText(Path.Combine(f.Top, ".git", "hooks", "pre-commit"),
            "#!/bin/sh\necho \"hook says no\" >&2\nexit 1\n", new UTF8Encoding(false));

    [Fact]
    public void WriteCurrent_commits_only_CURRENT_md()
    {
        using var f = WithOneCommit();
        f.Write("other.md", "another session's staged work");
        f.Stage("other.md");
        var log = new List<string>();

        var result = DocArchiver.WriteCurrent(f.Root, "# Current\r\n", log.Add);

        Assert.True(result.Committed, result.Error);
        Assert.Equal(Head(f), result.Sha);
        Assert.Equal("app/docs/CURRENT.md", f.Git("show --name-only --format= HEAD").Trim());
        Assert.Equal("docs(current): regenerate", f.Git("log -1 --format=%s").Trim());
        Assert.Equal("# Current\n", File.ReadAllText(CurrentPath(f)));
        Assert.Equal("app/other.md", f.Git("diff --cached --name-only").Trim());
        Assert.Contains(log, l => l.Contains(result.Sha!, StringComparison.Ordinal));
    }

    [Fact]
    public void WriteCurrent_refuses_a_staged_CURRENT_md()
    {
        using var f = WithOneCommit();
        f.Write("docs/CURRENT.md", "someone else's edit\n");
        f.Stage("docs/CURRENT.md");
        var head = Head(f);

        var result = DocArchiver.WriteCurrent(f.Root, "# Current\n", _ => { });

        Assert.False(result.Committed);
        Assert.Equal(Refusal, result.Error);
        Assert.Equal(head, Head(f));
        Assert.Equal("someone else's edit\n", File.ReadAllText(CurrentPath(f)));
        Assert.Equal("app/docs/CURRENT.md", f.Git("diff --cached --name-only").Trim());
    }

    [Fact]
    public void WriteCurrent_restores_the_previous_bytes_when_the_commit_fails()
    {
        using var f = WithOneCommit();
        f.Write("docs/CURRENT.md", "old\n");
        f.Commit("old current", Jan1, "docs/CURRENT.md");
        InstallFailingPreCommit(f);
        var head = Head(f);

        var result = DocArchiver.WriteCurrent(f.Root, "# Current\n", _ => { });

        Assert.False(result.Committed);
        Assert.Contains("hook says no", result.Error);
        Assert.Contains("(rolled back)", result.Error);
        Assert.Equal(head, Head(f));
        Assert.Equal("old\n", File.ReadAllText(CurrentPath(f)));
        Assert.Equal("", Status(f));
    }

    [Fact]
    public void WriteCurrent_removes_the_file_it_created_when_the_commit_fails()
    {
        using var f = WithOneCommit();
        InstallFailingPreCommit(f);
        var head = Head(f);

        var result = DocArchiver.WriteCurrent(f.Root, "# Current\n", _ => { });

        Assert.False(result.Committed);
        Assert.Equal(head, Head(f));
        Assert.False(File.Exists(CurrentPath(f)));
        Assert.Equal("", Status(f));
    }

    [Fact]
    public void WriteCurrent_keeps_a_commit_that_happened_even_when_the_runner_reports_failure()
    {
        using var f = WithOneCommit();
        var head = Head(f);
        GitRunner git = (cwd, args) =>
        {
            var real = GitHelper.RunRaw(cwd, args, DocInventory.GitTimeoutMs);
            return args.StartsWith("--literal-pathspecs commit", StringComparison.Ordinal) && real.ok
                ? (false, "", "timed out after 300000 ms")
                : real;
        };
        var log = new List<string>();

        var result = DocArchiver.WriteCurrent(f.Root, "# Current\n", log.Add, git);

        Assert.True(result.Committed, result.Error);
        Assert.Equal(Head(f), result.Sha);
        Assert.Equal(head, f.Git("rev-parse HEAD~1").Trim());
        Assert.Equal("# Current\n", File.ReadAllText(CurrentPath(f)));
        Assert.Equal("", Status(f));
        Assert.DoesNotContain(log, l => l.Contains("rollback", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(log, l => l.Contains("WARNING", StringComparison.Ordinal));
    }

    [Fact]
    public void WriteCurrent_names_paths_literally_in_every_git_call()
    {
        using var f = WithOneCommit();
        var calls = new List<string>();
        GitRunner git = (cwd, args) =>
        {
            calls.Add(args);
            return GitHelper.RunRaw(cwd, args, DocInventory.GitTimeoutMs);
        };

        var result = DocArchiver.WriteCurrent(f.Root, "# Current\n", _ => { }, git);

        Assert.True(result.Committed, result.Error);
        var pathCalls = calls.Where(a => a.Contains("CURRENT.md", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, pathCalls.Count);   // diff --cached, add, commit
        Assert.All(pathCalls, a => Assert.StartsWith("--literal-pathspecs ", a));
    }
}

/// <summary>
/// End to end through <see cref="ConsoleUI.HandleCommand"/>: a <see cref="DocFixtureRepo"/>
/// registered as repo "tmp", <c>docs sort @tmp candidates</c>, then <c>docs archive 1</c>
/// answered at the prompts through <see cref="Console.SetIn"/>. Nothing moves without "y".
/// </summary>
[Collection(Huddle.Tests.ConsoleOutCollection.Name)]
public class DocsArchiveVerbTests(ITestOutputHelper output)
{
    private static readonly DateTime Old = DateTime.UtcNow.AddDays(-200);

    private static ConsoleUI Make(params (string Name, DocFixtureRepo Repo)[] repos)
    {
        var dataDir = Path.Combine(Path.GetTempPath(), $"huddle-docs-archive-data-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataDir);
        var p = Path.Combine(dataDir, "huddle.json");
        File.WriteAllText(p, """{"sessions":[]}""");
        var mgr = new SessionManager(HuddleConfig.Load(p), "claude.exe", dataDir, Path.GetTempPath(), null, _ => { });
        foreach (var (name, repo) in repos)
            mgr.Register(new SessionDefinition { Name = name, Root = repo.Root });
        return new ConsoleUI(mgr) { ConfigPath = p };
    }

    private static DocFixtureRepo FeatureX()
    {
        var f = new DocFixtureRepo();
        f.Write("docs/plans/x-plan.md", "# X plan\n");
        f.Write("docs/specs/x-design.md", "# X design\n");
        f.Commit("x docs", Old, "docs/plans/x-plan.md", "docs/specs/x-design.md");
        return f;
    }

    private string Run(ConsoleUI ui, string command, string input = "")
    {
        var (originalOut, originalIn) = (Console.Out, Console.In);
        var sw = new StringWriter();
        Console.SetOut(sw);
        Console.SetIn(new StringReader(input));
        try { ui.HandleCommand(command); }
        finally { Console.SetOut(originalOut); Console.SetIn(originalIn); }
        var text = sw.ToString();
        output.WriteLine($"> {command}" + (input.Length > 0 ? $"   [input: {input.Replace("\n", "\\n")}]" : ""));
        output.WriteLine(text);
        return text;
    }

    private static string Status(DocFixtureRepo f) => f.Git("-c core.quotepath=off status --porcelain --untracked-files=all");

    private static string Head(DocFixtureRepo f) => f.Git("rev-parse HEAD").Trim();

    [Fact]
    public void Docs_archive_n_moves_nothing_on_no_and_commits_once_on_yes()
    {
        using var f = FeatureX();
        var ui = Make(("tmp", f));

        var listing = Run(ui, "docs sort @tmp candidates");
        Assert.Contains("x-plan.md", listing);

        var (status, head) = (Status(f), Head(f));
        var declined = Run(ui, "docs archive 1", "\nn\n");
        Assert.Contains("Archive feature 'x' in tmp — 2 docs:", declined);
        Assert.Contains(DocSortView.ConfirmQuestion, declined);
        Assert.Contains("Nothing moved.", declined);
        Assert.Equal(status, Status(f));
        Assert.Equal(head, Head(f));

        var accepted = Run(ui, "docs archive 1", "docs/x.md\ny\n");
        Assert.Contains("archived x → ", accepted);
        Assert.Equal(head, f.Git("rev-parse HEAD~1").Trim());
        Assert.Equal("docs(archive): x", f.Git("log -1 --format=%s").Trim());
        Assert.Equal("", Status(f));
        Assert.True(File.Exists(Path.Combine(f.Root, "docs", "archive", "x", "plans", "x-plan.md")));
        Assert.Contains("| x | feature | 2 | docs/x.md |", File.ReadAllText(Path.Combine(f.Root, "docs", "archive", "INDEX.md")));
        Assert.DoesNotContain("x-plan.md", File.ReadAllText(Path.Combine(f.Root, "docs", "CURRENT.md")));
    }

    [Fact]
    public void End_of_input_at_the_prompt_moves_nothing()
    {
        using var f = FeatureX();
        var ui = Make(("tmp", f));
        var head = Head(f);

        var text = Run(ui, "docs archive x @tmp");

        Assert.Contains("Nothing moved.", text);
        Assert.Equal(head, Head(f));
        Assert.Equal("", Status(f));
    }

    [Fact]
    public void Docs_archive_n_without_a_sort_listing_says_how_to_get_one()
    {
        using var f = FeatureX();
        var text = Run(Make(("tmp", f)), "docs archive 1", "y\n");
        Assert.Contains("run 'docs sort @<repo> <group>' first", text);
    }

    [Fact]
    public void Docs_archive_n_with_a_different_repo_moves_nothing()
    {
        using var a = FeatureX();
        using var b = FeatureX();
        var ui = Make(("alpha", a), ("beta", b));
        var (headA, headB) = (Head(a), Head(b));
        Run(ui, "docs sort @alpha candidates");

        var text = Run(ui, "docs archive 1 @beta", "\ny\n");

        Assert.Contains("item 1 is in alpha, not beta — Nothing moved.", text);
        Assert.DoesNotContain(DocSortView.ConfirmQuestion, text);
        Assert.DoesNotContain("Archive feature", text);
        Assert.Equal(headA, Head(a));
        Assert.Equal(headB, Head(b));

        // The repo the item is in, in any case, goes on to the prompt.
        var same = Run(ui, "docs archive 1 @ALPHA");
        Assert.Contains("Archive feature 'x' in alpha", same);
        Assert.Equal(headA, Head(a));
    }

    [Fact]
    public void Docs_archive_slug_in_two_repos_asks_for_a_repo()
    {
        using var a = FeatureX();
        using var b = FeatureX();
        var text = Run(Make(("alpha", a), ("beta", b)), "docs archive x", "y\n");
        Assert.Contains("x exists in alpha, beta — add @repo", text);
        Assert.DoesNotContain(DocSortView.ConfirmQuestion, text);
    }

    [Fact]
    public void Docs_archive_unknown_slug_points_at_the_features_listing()
    {
        using var f = FeatureX();
        var text = Run(Make(("tmp", f)), "docs archive nosuch @tmp");
        Assert.Contains("no feature or session set named 'nosuch'", text);
        Assert.Contains("docs sort @tmp features", text);
    }

    [Fact]
    public void Docs_archive_candidates_commits_one_set_per_commit()
    {
        using var f = FeatureX();
        f.Write("docs/plans/y-plan.md", "# Y plan\n");
        f.Commit("y docs", Old, "docs/plans/y-plan.md");
        var ui = Make(("tmp", f));
        var head = Head(f);

        var text = Run(ui, "docs archive candidates @tmp", "\ny\n");

        Assert.Contains("planning 2 sets in tmp…", text);
        Assert.True(text.IndexOf("planning 2 sets", StringComparison.Ordinal) < text.IndexOf("archive plan tmp", StringComparison.Ordinal));
        Assert.Single(text.Split('\n'), l => l.Contains("docs: archive link scan ", StringComparison.Ordinal));
        Assert.Contains("Archive 2 candidate sets in tmp", text);
        Assert.Contains("archived x → ", text);
        Assert.Contains("archived y → ", text);
        Assert.Equal(head, f.Git("rev-parse HEAD~2").Trim());
        Assert.Equal("", Status(f));
        var current = File.ReadAllText(Path.Combine(f.Root, "docs", "CURRENT.md"));
        Assert.DoesNotContain("x-plan.md", current);
        Assert.DoesNotContain("y-plan.md", current);
    }

    // Features x, y and z, each one committed doc, archived in that order (same age, by slug).
    private static DocFixtureRepo FeaturesXYZ()
    {
        var f = FeatureX();
        foreach (var slug in new[] { "y", "z" })
        {
            f.Write($"docs/plans/{slug}-plan.md", $"# {slug} plan\n");
            f.Commit($"{slug} docs", Old, $"docs/plans/{slug}-plan.md");
        }
        return f;
    }

    // A pre-commit hook that rejects only the commit holding y-plan.md; with recreate, it also
    // puts a file back at y's old path, so the rollback's git mv back cannot complete.
    private static void RejectY(DocFixtureRepo f, bool recreate) =>
        File.WriteAllText(Path.Combine(f.Top, ".git", "hooks", "pre-commit"),
            "#!/bin/sh\n"
            + "if git diff --cached --name-only | grep -q 'y-plan'; then\n"
            + (recreate ? "  echo recreated > app/docs/plans/y-plan.md\n" : "")
            + "  echo \"hook rejects y\" >&2\n"
            + "  exit 1\n"
            + "fi\n"
            + "exit 0\n",
            new UTF8Encoding(false));

    private static string[] CommitNames(DocFixtureRepo f, string rev) =>
        f.Git($"-c core.quotepath=off show --name-only --no-renames --format= {rev}")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void Docs_archive_candidates_skips_a_failed_set_and_keeps_each_commit_to_its_own_set()
    {
        using var f = FeaturesXYZ();
        RejectY(f, recreate: false);
        var ui = Make(("tmp", f));
        var head = Head(f);

        var text = Run(ui, "docs archive candidates @tmp", "\ny\n");

        Assert.Contains("archived x → ", text);
        Assert.Contains("skipped y: ", text);
        Assert.Contains("hook rejects y", text);
        Assert.Contains("archived z → ", text);
        Assert.Contains("docs archive candidates @tmp: 2 archived, 1 skipped, 0 refused.", text);
        Assert.Equal(head, f.Git("rev-parse HEAD~2").Trim());
        Assert.Equal("", Status(f));
        Assert.True(File.Exists(Path.Combine(f.Root, "docs", "plans", "y-plan.md")));
        Assert.Equal(
        [
            "app/docs/CURRENT.md", "app/docs/archive/INDEX.md",
            "app/docs/archive/x/plans/x-plan.md", "app/docs/archive/x/specs/x-design.md",
            "app/docs/plans/x-plan.md", "app/docs/specs/x-design.md",
        ], CommitNames(f, "HEAD~1"));
        // Every set here is a candidate, so CURRENT.md lists none of them and z's copy of it
        // matches x's: only INDEX.md and z's own paths change.
        Assert.Equal(
        [
            "app/docs/archive/INDEX.md",
            "app/docs/archive/z/plans/z-plan.md", "app/docs/plans/z-plan.md",
        ], CommitNames(f, "HEAD"));
        Assert.Equal("docs(archive): z", f.Git("log -1 --format=%s").Trim());
    }

    [Fact]
    public void Docs_archive_candidates_stops_when_a_rollback_is_incomplete()
    {
        using var f = FeaturesXYZ();
        RejectY(f, recreate: true);
        var ui = Make(("tmp", f));
        var head = Head(f);

        var text = Run(ui, "docs archive candidates @tmp", "\ny\n");

        Assert.Contains("archived x → ", text);
        Assert.Contains("stopped: rollback incomplete — ", text);
        Assert.Contains("rollback could not restore: docs/plans/y-plan.md", text);
        Assert.DoesNotContain("archived z", text);
        Assert.DoesNotContain("skipped z", text);
        Assert.DoesNotContain("archive plan tmp feature 'z' committed", text);
        Assert.Equal(head, f.Git("rev-parse HEAD~1").Trim());   // x's commit only
        Assert.True(File.Exists(Path.Combine(f.Root, "docs", "plans", "z-plan.md")));
    }

    [Fact]
    public void Docs_archive_candidates_needs_a_repo()
    {
        using var f = FeatureX();
        var text = Run(Make(("tmp", f)), "docs archive candidates", "y\n");
        Assert.Contains("docs archive candidates needs a repo", text);
    }

    [Fact]
    public void Docs_current_commits_once_then_reports_up_to_date()
    {
        using var f = FeatureX();
        f.Write("README.md", "# Readme\n");
        f.Commit("readme", Old, "README.md");
        var ui = Make(("tmp", f));
        var head = Head(f);

        var first = Run(ui, "docs current @tmp");
        Assert.Equal(head, f.Git("rev-parse HEAD~1").Trim());
        Assert.Equal("docs(current): regenerate", f.Git("log -1 --format=%s").Trim());
        Assert.Contains("`README.md`", File.ReadAllText(Path.Combine(f.Root, "docs", "CURRENT.md")));
        Assert.Contains("committed docs/CURRENT.md", first);

        var second = Run(ui, "docs current @tmp");
        Assert.Contains("CURRENT.md is up to date.", second);
        Assert.Equal(head, f.Git("rev-parse HEAD~1").Trim());
    }
}
