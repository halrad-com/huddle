using System.Text;
using Huddle;

namespace HuddleTests;

/// <summary>
/// Task 9 of the document-lifecycle plan (spec 2026-12-05, section 6): executing an archive
/// plan. Each move is a <c>git mv</c>, INDEX.md gains a row, CURRENT.md is rewritten, and one
/// commit limited by pathspec takes exactly those paths, so another session's staged work never
/// rides along. Any failure puts every file back. The fixture repo is a real git repo whose
/// registered root is a subdirectory (app/) of the git top.
/// </summary>
public class DocArchiverExecuteTests
{
    private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Jan1 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 6);

    private const string ReviewFolder = "docs/superpowers/analysis/2026-04-07-x";
    private const string L = "--literal-pathspecs ";
    private const string Header = "| date | slug | kind | files | decisions in | archived by |\n|---|---|---|---|---|---|\n";

    private static DocFile Doc(string root, string rel, DocClass? cls = null)
        => new("demo", rel, Path.GetFullPath(Path.Combine(root, rel)), rel, cls ?? DocClassifier.Classify(rel, null, null),
            Now.AddDays(-60), true, false, null, false);

    private static DocSet FeatureSet(string slug, params DocFile[] docs) =>
        Assert.Single(DocSort.Build("demo", docs, Now, 30).Features, s => s.Key == slug);

    // Feature 'x': two loose docs and a feature subfolder holding a doc and a csv, all committed.
    private static ArchivePlan PlanX(DocFixtureRepo f, GitRunner? git = null)
    {
        f.Write("docs/plans/x-plan.md", "# X plan\n");
        f.Write("docs/specs/x-design.md", "# X design\n");
        f.Write(ReviewFolder + "/summary.md", "# X review\n");
        f.Write(ReviewFolder + "/data.csv", "a,b\n");
        f.Commit("original x", Jan1, "docs/plans/x-plan.md", "docs/specs/x-design.md",
            ReviewFolder + "/summary.md", ReviewFolder + "/data.csv");
        var set = FeatureSet("x",
            Doc(f.Root, "docs/plans/x-plan.md"),
            Doc(f.Root, "docs/specs/x-design.md"),
            Doc(f.Root, ReviewFolder + "/summary.md"));
        var plan = DocArchiver.Plan("demo", f.Root, set, git);
        Assert.Null(plan.Refusal);
        Assert.Equal(3, plan.Moves.Count);
        return plan;
    }

    private static string Status(DocFixtureRepo f) => f.Git("-c core.quotepath=off status --porcelain --untracked-files=all");

    private static string Head(DocFixtureRepo f) => f.Git("rev-parse HEAD").Trim();

    private static byte[]? Bytes(DocFixtureRepo f, string rel)
    {
        var full = Path.Combine(f.Root, rel);
        return File.Exists(full) ? File.ReadAllBytes(full) : null;
    }

    private static void InstallFailingPreCommit(DocFixtureRepo f) =>
        File.WriteAllText(Path.Combine(f.Top, ".git", "hooks", "pre-commit"),
            "#!/bin/sh\necho \"hook says no\" >&2\nexit 1\n", new UTF8Encoding(false));

    // Records every git call and passes it to real git, unless Override answers first.
    private sealed class RecordingGit
    {
        public List<(string Cwd, string Args)> Calls { get; } = new();
        public Func<string, (bool ok, string stdout, string stderr)?> Override { get; set; } = _ => null;
        public GitRunner Runner => (cwd, args) =>
        {
            Calls.Add((cwd, args));
            return Override(args) ?? GitHelper.RunRaw(cwd, args, DocInventory.GitTimeoutMs);
        };
    }

    [Fact]
    public void Archive_commit_contains_only_the_set_and_the_two_generated_files()
    {
        using var f = new DocFixtureRepo();
        var plan = PlanX(f);
        f.Write("other.md", "another session's staged work");
        f.Stage("other.md");
        var log = new List<string>();

        var result = DocArchiver.Execute(plan, "docs/reference/play.md", "# Current\n", Today, log.Add);

        Assert.True(result.Committed, result.Error);
        Assert.Null(result.Error);
        Assert.Equal(Head(f), result.Sha);
        Assert.Equal(plan.Moves, result.Moved);

        var names = f.Git("-c core.quotepath=off show --name-only --no-renames --format= HEAD")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Order(StringComparer.Ordinal).ToList();
        Assert.Equal(new[]
        {
            "app/docs/CURRENT.md",
            "app/docs/archive/INDEX.md",
            "app/docs/archive/x/plans/x-plan.md",
            "app/docs/archive/x/specs/x-design.md",
            "app/docs/archive/x/superpowers/analysis/2026-04-07-x/data.csv",
            "app/docs/archive/x/superpowers/analysis/2026-04-07-x/summary.md",
            "app/docs/plans/x-plan.md",
            "app/docs/specs/x-design.md",
            "app/docs/superpowers/analysis/2026-04-07-x/data.csv",
            "app/docs/superpowers/analysis/2026-04-07-x/summary.md",
        }.Order(StringComparer.Ordinal), names);

        // The other session's file is still staged, not committed.
        Assert.Equal("app/other.md", f.Git("diff --cached --name-only").Trim());
        Assert.Equal("A  app/other.md", Status(f).Trim());   // porcelain paths are relative to the git top
        Assert.Equal("docs(archive): x\n", f.Git("log -1 --format=%B").TrimEnd('\n') + "\n");
        Assert.Contains(log, l => l.Contains("moved docs/plans/x-plan.md", StringComparison.Ordinal));
        Assert.Contains(log, l => l.Contains(result.Sha!, StringComparison.Ordinal));
    }

    [Fact]
    public void History_follows_the_moved_doc()
    {
        using var f = new DocFixtureRepo();
        var plan = PlanX(f);

        var result = DocArchiver.Execute(plan, "", "# Current\n", Today, _ => { });

        Assert.True(result.Committed, result.Error);
        Assert.False(File.Exists(Path.Combine(f.Root, "docs/plans/x-plan.md")));
        var subjects = f.Git("log --follow --format=%s -- docs/archive/x/plans/x-plan.md");
        Assert.Equal("docs(archive): x\noriginal x\n", subjects);
    }

    [Fact]
    public void Index_row_is_appended_and_the_header_written_once()
    {
        using var f = new DocFixtureRepo();
        var first = DocArchiver.Execute(PlanX(f), "docs/reference/play.md", "# Current 1\n", Today, _ => { });
        Assert.True(first.Committed, first.Error);

        f.Write("docs/plans/y-plan.md", "# Y\n");
        f.Commit("original y", Jan1, "docs/plans/y-plan.md");
        var y = DocArchiver.Plan("demo", f.Root, FeatureSet("y", Doc(f.Root, "docs/plans/y-plan.md")));
        var second = DocArchiver.Execute(y, "   ", "# Current 2\n", Today.AddDays(1), _ => { });
        Assert.True(second.Committed, second.Error);

        var expected = Header
            + "| 2026-12-06 | x | feature | 3 | docs/reference/play.md | huddle (operator-confirmed) |\n"
            + "| 2026-12-07 | y | feature | 1 | not recorded | huddle (operator-confirmed) |\n";
        Assert.Equal(Encoding.UTF8.GetBytes(expected), Bytes(f, DocArchiver.IndexRel));
        Assert.Equal(expected, f.Git("show HEAD:app/docs/archive/INDEX.md"));
        Assert.Equal("", Status(f));
    }

    [Fact]
    public void Index_row_escapes_pipes_and_names_the_kind()
    {
        var feature = new DocSet("a|b", DocKind.Feature, [], null, null, true, null);
        var session = new DocSet("docs/notes/resume", DocKind.Session, [], null, null, true, null);

        Assert.Equal(@"| 2026-03-04 | a\|b | feature | 2 | docs/x.md \| docs/y.md | huddle (operator-confirmed) |",
            DocArchiver.IndexRow(new DateOnly(2026, 3, 4), feature, 2, "docs/x.md | docs/y.md", DocArchiver.ArchivedBy));
        Assert.Equal("| 2026-03-04 | docs/notes/resume | session | 1 | not recorded | huddle (operator-confirmed) |",
            DocArchiver.IndexRow(new DateOnly(2026, 3, 4), session, 1, " \t", "huddle (operator-confirmed)"));
        Assert.Equal("docs/archive/INDEX.md", DocArchiver.IndexRel);
    }

    [Fact]
    public void Current_md_is_part_of_the_archive_commit()
    {
        using var f = new DocFixtureRepo();
        var plan = PlanX(f);
        const string current = "# Current docs\n\nGenerated by huddle — naïve.\n";

        var result = DocArchiver.Execute(plan, "", current, Today, _ => { });

        Assert.True(result.Committed, result.Error);
        Assert.Equal(new UTF8Encoding(false).GetBytes(current), Bytes(f, "docs/CURRENT.md"));   // no BOM, \n endings
        Assert.Equal(current, f.Git("show HEAD:app/docs/CURRENT.md"));
        Assert.Equal("", Status(f));
    }

    [Fact]
    public void A_failed_commit_puts_every_file_back()
    {
        using var f = new DocFixtureRepo();
        f.Write("docs/archive/INDEX.md", Header + "| 2026-01-01 | old | feature | 1 | not recorded | huddle (operator-confirmed) |\n");
        f.Write("docs/CURRENT.md", "# Old current\r\nwith CRLF\r\n");
        f.Commit("generated", Jan1, "docs/archive/INDEX.md", "docs/CURRENT.md");
        var plan = PlanX(f);
        f.Write("other.md", "staged elsewhere");
        f.Stage("other.md");
        InstallFailingPreCommit(f);
        var index = Bytes(f, DocArchiver.IndexRel);
        var current = Bytes(f, "docs/CURRENT.md");
        var status = Status(f);
        var head = Head(f);
        var log = new List<string>();

        var result = DocArchiver.Execute(plan, "docs/reference/play.md", "# New current\n", Today, log.Add);

        Assert.False(result.Committed);
        Assert.Null(result.Sha);
        Assert.Contains("hook says no", result.Error);
        Assert.DoesNotContain("could not", result.Error);
        Assert.Empty(result.Moved);
        foreach (var move in plan.Moves)
        {
            Assert.True(File.Exists(Path.Combine(f.Root, move.FromRel)) || Directory.Exists(Path.Combine(f.Root, move.FromRel)), move.FromRel);
            Assert.False(File.Exists(Path.Combine(f.Root, move.ToRel)) || Directory.Exists(Path.Combine(f.Root, move.ToRel)), move.ToRel);
        }
        Assert.True(File.Exists(Path.Combine(f.Root, ReviewFolder, "data.csv")));
        Assert.Equal(index, Bytes(f, DocArchiver.IndexRel));
        Assert.Equal(current, Bytes(f, "docs/CURRENT.md"));
        Assert.Equal(status, Status(f));
        Assert.Equal(head, Head(f));
        Assert.Contains(log, l => l.Contains("rollback", StringComparison.OrdinalIgnoreCase));
        Assert.False(result.RollbackIncomplete);
    }

    [Fact]
    public void A_failed_commit_removes_the_generated_files_it_created()
    {
        using var f = new DocFixtureRepo();
        var plan = PlanX(f);
        InstallFailingPreCommit(f);
        var status = Status(f);

        var result = DocArchiver.Execute(plan, "", "# New current\n", Today, _ => { });

        Assert.False(result.Committed);
        Assert.Contains("hook says no", result.Error);
        Assert.Null(Bytes(f, DocArchiver.IndexRel));
        Assert.Null(Bytes(f, "docs/CURRENT.md"));
        Assert.False(Directory.Exists(Path.Combine(f.Root, "docs/archive")));   // the empty folders it made are gone too
        Assert.Equal(status, Status(f));
    }

    [Fact]
    public void A_failed_move_reverses_only_the_moves_already_done()
    {
        using var f = new DocFixtureRepo();
        var git = new RecordingGit();
        var plan = PlanX(f, git.Runner);
        var status = Status(f);
        var mvCount = 0;
        git.Override = args => args.StartsWith(L + "mv ", StringComparison.Ordinal) && ++mvCount == 2
            ? (false, "", "fatal: bad source, simulated")
            : null;

        var result = DocArchiver.Execute(plan, "", "# New current\n", Today, _ => { }, git.Runner);

        Assert.False(result.Committed);
        Assert.Contains("fatal: bad source, simulated", result.Error);
        Assert.Empty(result.Moved);
        Assert.Equal(status, Status(f));
        Assert.Null(Bytes(f, DocArchiver.IndexRel));
        Assert.Null(Bytes(f, "docs/CURRENT.md"));
        var mvs = git.Calls.Where(c => c.Args.StartsWith(L + "mv ", StringComparison.Ordinal)).Select(c => c.Args).ToList();
        Assert.Equal(3, mvs.Count);   // first move, failed second move, reversal of the first
        Assert.Equal($"{L}mv -- \"{plan.Moves[0].ToRel}\" \"{plan.Moves[0].FromRel}\"", mvs[2]);
        Assert.DoesNotContain(git.Calls, c => c.Args.StartsWith(L + "commit", StringComparison.Ordinal)
                                           || c.Args.StartsWith(L + "add", StringComparison.Ordinal));
    }

    [Fact]
    public void A_rollback_that_cannot_restore_names_the_path()
    {
        using var f = new DocFixtureRepo();
        var git = new RecordingGit();
        var plan = PlanX(f, git.Runner);
        var stuck = plan.Moves.Single(m => m.FromRel == "docs/plans/x-plan.md");
        git.Override = args =>
            args.StartsWith(L + "commit", StringComparison.Ordinal) ? (false, "", "error: commit boom")
            : args == $"{L}mv -- \"{stuck.ToRel}\" \"{stuck.FromRel}\"" ? (false, "", "fatal: cannot move back")
            : null;
        var log = new List<string>();

        var result = DocArchiver.Execute(plan, "", "# New current\n", Today, log.Add, git.Runner);

        Assert.False(result.Committed);
        Assert.Contains("error: commit boom", result.Error);
        Assert.Contains(stuck.FromRel, result.Error);
        Assert.Equal([stuck], result.Moved);
        // The other moves still went back, and the generated files were still removed.
        Assert.True(File.Exists(Path.Combine(f.Root, "docs/specs/x-design.md")));
        Assert.True(File.Exists(Path.Combine(f.Root, ReviewFolder, "data.csv")));
        Assert.True(File.Exists(Path.Combine(f.Root, stuck.ToRel)));
        Assert.Null(Bytes(f, "docs/CURRENT.md"));
        Assert.Contains(log, l => l.Contains("fatal: cannot move back", StringComparison.Ordinal));
        Assert.True(result.RollbackIncomplete);
    }

    [Fact]
    public void A_rollback_retries_a_held_index_lock()
    {
        using var f = new DocFixtureRepo();
        var git = new RecordingGit();
        var plan = PlanX(f, git.Runner);
        var status = Status(f);
        var back = plan.Moves[0];
        var reverse = $"{L}mv -- \"{back.ToRel}\" \"{back.FromRel}\"";
        const string locked = "fatal: Unable to create 'C:/repo/.git/index.lock': File exists.";
        var attempts = 0;
        git.Override = args =>
            args.StartsWith(L + "commit", StringComparison.Ordinal) ? (false, "", "error: commit boom")
            : args == reverse && ++attempts < 3 ? (false, "", locked)
            : null;

        var result = DocArchiver.Execute(plan, "", "# New current\n", Today, _ => { }, git.Runner);

        Assert.False(result.Committed);
        Assert.Contains("(rolled back)", result.Error);
        Assert.False(result.RollbackIncomplete);
        Assert.Empty(result.Moved);
        Assert.Equal(3, git.Calls.Count(c => c.Args == reverse));
        Assert.Equal(status, Status(f));

        // A lock that stays held is tried three times, then reported.
        var g2 = new RecordingGit();
        using var f2 = new DocFixtureRepo();
        var plan2 = PlanX(f2, g2.Runner);
        var back2 = plan2.Moves[0];
        var reverse2 = $"{L}mv -- \"{back2.ToRel}\" \"{back2.FromRel}\"";
        g2.Override = args =>
            args.StartsWith(L + "commit", StringComparison.Ordinal) ? (false, "", "error: commit boom")
            : args == reverse2 ? (false, "", locked)
            : null;

        var stuck = DocArchiver.Execute(plan2, "", "# New current\n", Today, _ => { }, g2.Runner);

        Assert.True(stuck.RollbackIncomplete);
        Assert.Equal([back2], stuck.Moved);
        Assert.Equal(3, g2.Calls.Count(c => c.Args == reverse2));
    }

    [Fact]
    public void A_commit_reported_failed_after_HEAD_advanced_is_not_rolled_back()
    {
        using var f = new DocFixtureRepo();
        var git = new RecordingGit();
        var plan = PlanX(f, git.Runner);
        var head = Head(f);
        // The commit really happens, then the runner reports a failure (a timeout that fired
        // after git had already written the commit, say).
        git.Override = args => args.StartsWith(L + "commit", StringComparison.Ordinal)
            ? (false, "", GitHelper.RunRaw(f.Root, args, DocInventory.GitTimeoutMs).ok ? "timed out after 300000 ms" : "the real commit failed")
            : null;
        var log = new List<string>();

        var result = DocArchiver.Execute(plan, "", "# Current\n", Today, log.Add, git.Runner);

        Assert.True(result.Committed, result.Error);
        Assert.Null(result.Error);
        Assert.Equal(Head(f), result.Sha);
        Assert.NotEqual(head, result.Sha);
        Assert.Equal(head, f.Git("rev-parse HEAD~1").Trim());
        Assert.Equal(plan.Moves, result.Moved);
        Assert.Equal("", Status(f));   // nothing was moved back
        Assert.All(plan.Moves, m => Assert.True(File.Exists(Path.Combine(f.Root, m.ToRel)) || Directory.Exists(Path.Combine(f.Root, m.ToRel)), m.ToRel));
        Assert.DoesNotContain(log, l => l.Contains("rollback", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(log, l => l.Contains("WARNING", StringComparison.Ordinal) && l.Contains("timed out after 300000 ms", StringComparison.Ordinal));
        Assert.Equal(300_000, DocArchiver.CommitTimeoutMs);
    }

    [Fact]
    public void A_failed_commit_is_rolled_back_when_HEAD_moved_to_another_sessions_commit()
    {
        using var f = new DocFixtureRepo();
        var git = new RecordingGit();
        var plan = PlanX(f, git.Runner);
        var status = Status(f);
        string? theirs = null;
        // Our commit fails; in the same instant another session moves HEAD with a ref-only write.
        git.Override = args =>
        {
            if (!args.StartsWith(L + "commit", StringComparison.Ordinal)) return null;
            theirs = f.Git("commit-tree HEAD^{tree} -p HEAD -m \"another session\"").Trim();
            f.Git($"update-ref HEAD {theirs}");
            return (false, "", "error: commit boom");
        };

        var result = DocArchiver.Execute(plan, "", "# Current\n", Today, _ => { }, git.Runner);

        Assert.False(result.Committed);
        Assert.Contains("(rolled back)", result.Error);
        Assert.Equal(theirs, Head(f));            // their commit is left alone
        Assert.Equal(status, Status(f));          // our moves are reversed
    }

    [Fact]
    public void A_failed_commit_is_rolled_back_when_HEAD_could_not_be_read_before_it()
    {
        using var f = new DocFixtureRepo();
        var git = new RecordingGit();
        var plan = PlanX(f, git.Runner);
        var (head, status) = (Head(f), Status(f));
        var reads = 0;
        git.Override = args =>
            args == "rev-parse HEAD" && ++reads == 1 ? (false, "", "fatal: transient")
            : args.StartsWith(L + "commit", StringComparison.Ordinal) ? (false, "", "error: commit boom")
            : null;

        var result = DocArchiver.Execute(plan, "", "# Current\n", Today, _ => { }, git.Runner);

        Assert.False(result.Committed);
        Assert.Contains("(rolled back)", result.Error);
        Assert.Equal(head, Head(f));
        Assert.Equal(status, Status(f));
    }

    [Fact]
    public void An_incomplete_rollback_on_a_held_lock_names_a_possibly_stale_index_lock()
    {
        using var f = new DocFixtureRepo();
        var git = new RecordingGit();
        var plan = PlanX(f, git.Runner);
        var back = plan.Moves[0];
        var reverse = $"{L}mv -- \"{back.ToRel}\" \"{back.FromRel}\"";
        const string locked = "fatal: Unable to create 'C:/repo/.git/index.lock': File exists.";
        git.Override = args =>
            args.StartsWith(L + "commit", StringComparison.Ordinal) ? (false, "", "timed out after 300000 ms")
            : args == reverse ? (false, "", locked)
            : null;

        var result = DocArchiver.Execute(plan, "", "# Current\n", Today, _ => { }, git.Runner);

        Assert.True(result.RollbackIncomplete);
        Assert.Contains("stale index.lock", result.Error);
        Assert.Contains("no git command is running", result.Error);
    }

    [Fact]
    public void A_failed_commit_that_left_HEAD_alone_is_still_rolled_back()
    {
        using var f = new DocFixtureRepo();
        var git = new RecordingGit();
        var plan = PlanX(f, git.Runner);
        var (head, status) = (Head(f), Status(f));
        git.Override = args => args.StartsWith(L + "commit", StringComparison.Ordinal) ? (false, "", "timed out after 300000 ms") : null;

        var result = DocArchiver.Execute(plan, "", "# Current\n", Today, _ => { }, git.Runner);

        Assert.False(result.Committed);
        Assert.Contains("timed out after 300000 ms", result.Error);
        Assert.Contains("(rolled back)", result.Error);
        Assert.Equal(head, Head(f));
        Assert.Equal(status, Status(f));
    }

    [Fact]
    public void A_bracketed_doc_name_does_not_pull_a_staged_look_alike_into_the_commit()
    {
        using var f = new DocFixtureRepo();
        const string bracketed = "docs/plans/x [v2].md";
        const string lookAlike = "docs/plans/x v.md";   // read as a glob, "[v2]" matches "v"
        var feature = new DocClass(DocKind.Feature, "x", null, DocClassSource.FrontMatter);
        f.Write("docs/plans/x-plan.md", "# X plan\n");
        f.Write(bracketed, "# X v2\n");
        f.Write(lookAlike, "# Look-alike\n");
        f.Commit("original x", Jan1, "docs/plans/x-plan.md", bracketed, lookAlike);
        f.Write(lookAlike, "# Look-alike, another session's staged edit\n");
        f.Stage(lookAlike);
        var plan = DocArchiver.Plan("demo", f.Root,
            FeatureSet("x", Doc(f.Root, "docs/plans/x-plan.md", feature), Doc(f.Root, bracketed, feature)));
        Assert.Null(plan.Refusal);

        var result = DocArchiver.Execute(plan, "", "# Current\n", Today, _ => { });

        Assert.True(result.Committed, result.Error);
        var names = f.Git("-c core.quotepath=off show --name-only --no-renames --format= HEAD")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Contains("app/docs/plans/x [v2].md", names);
        Assert.Contains("app/docs/archive/x/plans/x [v2].md", names);
        Assert.DoesNotContain("app/" + lookAlike, names);
        Assert.Equal("app/" + lookAlike, f.Git("-c core.quotepath=off diff --cached --name-only").Trim());   // still staged
        Assert.Equal("", f.Git("diff --name-only").Trim());
    }

    [Fact]
    public void A_staged_change_to_a_generated_file_refuses_before_any_move()
    {
        using var f = new DocFixtureRepo();
        const string oldRow = "| 2026-01-01 | old | feature | 1 | not recorded | huddle (operator-confirmed) |\n";
        f.Write(DocArchiver.IndexRel, Header + oldRow);
        f.Commit("generated", Jan1, DocArchiver.IndexRel);
        var git = new RecordingGit();
        var plan = PlanX(f, git.Runner);
        f.Write(DocArchiver.IndexRel, Header + oldRow + "| another session's row |\n");
        f.Stage(DocArchiver.IndexRel);
        var status = Status(f);
        var index = Bytes(f, DocArchiver.IndexRel);
        git.Calls.Clear();

        var result = DocArchiver.Execute(plan, "", "# Current\n", Today, _ => { }, git.Runner);

        Assert.False(result.Committed);
        Assert.Equal("staged changes to docs/archive/INDEX.md — commit or unstage them first", result.Error);
        Assert.Empty(result.Moved);
        Assert.Equal(L + "diff --cached --name-only --relative -- \"docs/archive/INDEX.md\" \"docs/CURRENT.md\"",
            Assert.Single(git.Calls).Args);   // the check, and no git mv
        Assert.Equal(status, Status(f));
        Assert.Equal(index, Bytes(f, DocArchiver.IndexRel));
        Assert.Null(Bytes(f, "docs/CURRENT.md"));

        // A failed check refuses too: a staged change is never assumed absent.
        f.Git("reset -q -- docs/archive/INDEX.md");
        git.Calls.Clear();
        git.Override = args => args.Contains(" diff --cached ", StringComparison.Ordinal) ? (false, "", "fatal: index locked\nmore") : null;
        var broken = DocArchiver.Execute(plan, "", "# Current\n", Today, _ => { }, git.Runner);
        Assert.False(broken.Committed);
        Assert.Equal("git diff --cached failed for docs/archive/INDEX.md and docs/CURRENT.md: fatal: index locked", broken.Error);
        Assert.Single(git.Calls);
        Assert.True(File.Exists(Path.Combine(f.Root, "docs/plans/x-plan.md")));
    }

    // A live session's change between Plan and Execute (the operator at the prompt, or an
    // earlier set of a batch) refuses before any move: git commit -- <path> would take it along.
    [Theory]
    [InlineData("dirty doc")]
    [InlineData("untracked file in a moving folder")]
    [InlineData("unstaged INDEX.md edit")]
    [InlineData("unstaged CURRENT.md edit")]
    public void A_change_made_after_planning_refuses_before_any_move(string change)
    {
        using var f = new DocFixtureRepo();
        f.Write(DocArchiver.IndexRel, Header);
        f.Write("docs/CURRENT.md", "# Current\n");
        f.Commit("generated", Jan1, DocArchiver.IndexRel, "docs/CURRENT.md");
        var git = new RecordingGit();
        var plan = PlanX(f, git.Runner);
        var expected = change switch
        {
            "dirty doc" => "docs/specs/x-design.md",
            "untracked file in a moving folder" => ReviewFolder + "/late.py",
            "unstaged INDEX.md edit" => DocArchiver.IndexRel,
            _ => "docs/CURRENT.md",
        };
        f.Write(expected, "written by a live session after the plan\n");
        var (status, head, index) = (Status(f), Head(f), Bytes(f, DocArchiver.IndexRel));
        git.Calls.Clear();
        var log = new List<string>();

        var result = DocArchiver.Execute(plan, "", "# New current\n", Today, log.Add, git.Runner);

        Assert.False(result.Committed);
        Assert.Equal($"changed since planning: app/{expected} — Nothing moved.", result.Error);
        Assert.Empty(result.Moved);
        Assert.DoesNotContain(git.Calls, c => c.Args.StartsWith(L + "mv ", StringComparison.Ordinal));
        Assert.Equal(status, Status(f));
        Assert.Equal(head, Head(f));
        Assert.Equal(index, Bytes(f, DocArchiver.IndexRel));
        Assert.All(plan.Moves, m => Assert.True(File.Exists(Path.Combine(f.Root, m.FromRel)) || Directory.Exists(Path.Combine(f.Root, m.FromRel)), m.FromRel));
        Assert.Contains(log, l => l.Contains("changed since planning", StringComparison.Ordinal));
    }

    [Fact]
    public void A_failed_change_check_refuses_before_any_move()
    {
        using var f = new DocFixtureRepo();
        var git = new RecordingGit();
        var plan = PlanX(f, git.Runner);
        var status = Status(f);
        git.Override = args => args.Contains(" status --porcelain ", StringComparison.Ordinal) ? (false, "", "fatal: index file corrupt\nmore") : null;
        git.Calls.Clear();

        var result = DocArchiver.Execute(plan, "", "# Current\n", Today, _ => { }, git.Runner);

        Assert.False(result.Committed);
        Assert.Equal("git status failed before archiving: fatal: index file corrupt — Nothing moved.", result.Error);
        Assert.DoesNotContain(git.Calls, c => c.Args.StartsWith(L + "mv ", StringComparison.Ordinal));
        Assert.Equal(status, Status(f));
        var check = Assert.Single(git.Calls, c => c.Args.Contains(" status --porcelain ", StringComparison.Ordinal));
        Assert.Equal($"{L}-c core.quotepath=off status --porcelain --untracked-files=all -- \"docs/plans/x-plan.md\" "
            + $"\"docs/specs/x-design.md\" \"{ReviewFolder}\" \"docs/archive/INDEX.md\" \"docs/CURRENT.md\"", check.Args);
    }

    [Fact]
    public void A_refused_plan_runs_no_git()
    {
        using var f = new DocFixtureRepo();
        var git = new RecordingGit();
        var set = new DocSet("README.md", DocKind.Durable, [Doc(f.Root, "README.md")], null, null, false, "never");
        var plan = DocArchiver.Plan("demo", f.Root, set, git.Runner);

        var result = DocArchiver.Execute(plan, "", "# Current\n", Today, _ => { }, git.Runner);

        Assert.False(result.Committed);
        Assert.Equal(DocArchiver.NeverArchived, result.Error);
        Assert.Empty(result.Moved);
        Assert.Empty(git.Calls);
        Assert.Null(Bytes(f, "docs/CURRENT.md"));
    }

    [Fact]
    public void Nothing_is_pushed()
    {
        using var f = new DocFixtureRepo();
        var git = new RecordingGit();
        var plan = PlanX(f, git.Runner);
        git.Calls.Clear();

        var result = DocArchiver.Execute(plan, "", "# Current\n", Today, _ => { }, git.Runner);

        Assert.True(result.Committed, result.Error);
        Assert.Equal("", f.Git("remote").Trim());
        Assert.NotEmpty(git.Calls);
        Assert.All(git.Calls, c =>
        {
            Assert.Equal(f.Root, c.Cwd);
            Assert.DoesNotContain("push", c.Args.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("--no-verify", c.Args, StringComparison.Ordinal);
            Assert.DoesNotContain("Co-Authored-By", c.Args, StringComparison.OrdinalIgnoreCase);
            // Every call that names a path reads it literally, never as a glob.
            if (c.Args.Contains(" -- ", StringComparison.Ordinal)) Assert.StartsWith(L, c.Args);
        });
        var commit = Assert.Single(git.Calls, c => c.Args.StartsWith(L + "commit", StringComparison.Ordinal));
        Assert.Equal(L + "commit -m \"docs(archive): x\" -- \"docs/plans/x-plan.md\" \"docs/specs/x-design.md\" "
            + $"\"{ReviewFolder}\" \"docs/archive/x/plans/x-plan.md\" \"docs/archive/x/specs/x-design.md\" "
            + "\"docs/archive/x/superpowers/analysis/2026-04-07-x\" \"docs/archive/INDEX.md\" \"docs/CURRENT.md\"", commit.Args);
    }
}
