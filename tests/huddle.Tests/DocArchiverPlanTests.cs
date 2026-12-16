using Huddle;

namespace HuddleTests;

/// <summary>
/// Task 8 of the document-lifecycle plan (spec 2026-12-05, section 6): planning one set's
/// archive. Feature docs keep their path below docs/ under the slug, a feature subfolder moves
/// whole, session docs go under sessions/&lt;series&gt;, and a set that cannot move whole is
/// refused with no partial plan. Plan moves nothing; the fixture repo is a real git repo whose
/// registered root is a subdirectory (app/) of the git top.
/// </summary>
public class DocArchiverPlanTests
{
    private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Jan1 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private const string ReviewFolder = "docs/superpowers/analysis/2026-04-07-ledger-audit";

    private static DocFile Doc(string root, string rel, DocClass? cls = null, bool tracked = true,
        bool dirty = false, string? branch = null, bool claimed = false)
        => new("demo", rel, Path.GetFullPath(Path.Combine(root, rel)), rel, cls ?? DocClassifier.Classify(rel, null, null),
            Now.AddDays(-60), tracked, dirty, branch, claimed);

    private static DocClass Feature(string slug) => new(DocKind.Feature, slug, null, DocClassSource.FrontMatter);

    private static DocSet FeatureSet(string slug, params DocFile[] docs) =>
        Assert.Single(DocSort.Build("demo", docs, Now, 30).Features, s => s.Key == slug);

    // A git runner that reports a clean folder and records every call.
    private sealed class FakeGit
    {
        public List<(string Cwd, string Args)> Calls { get; } = new();
        public (bool ok, string stdout, string stderr) Result { get; set; } = (true, "", "");
        public GitRunner Runner => (cwd, args) => { Calls.Add((cwd, args)); return Result; };
    }

    [Fact]
    public void Feature_docs_keep_their_path_below_docs_under_the_slug()
    {
        using var f = new DocFixtureRepo();
        var git = new FakeGit();
        var set = FeatureSet("play-html-rework",
            Doc(f.Root, "docs/superpowers/specs/2026-05-02-play-html-rework.md"),
            Doc(f.Root, "docs/superpowers/plans/2026-05-03-play-html-rework-plan.md"),
            Doc(f.Root, "docs/reviews/2026-05-09-play-html-rework-review.md"),
            Doc(f.Root, "docs/superpowers/handoff/play-html-rework.md"),
            Doc(f.Root, "handoff-play-html-rework.md", Feature("play-html-rework")));   // outside docs/

        var plan = DocArchiver.Plan("demo", f.Root, set, git.Runner);

        Assert.Null(plan.Refusal);
        Assert.Equal("demo", plan.Repo);
        Assert.Equal(f.Root, plan.Root);
        Assert.Same(set, plan.Set);
        Assert.Equal(
        [
            new ArchiveMove("docs/reviews/2026-05-09-play-html-rework-review.md",
                "docs/archive/play-html-rework/reviews/2026-05-09-play-html-rework-review.md", false),
            new ArchiveMove("docs/superpowers/handoff/play-html-rework.md",
                "docs/archive/play-html-rework/superpowers/handoff/play-html-rework.md", false),
            new ArchiveMove("docs/superpowers/plans/2026-05-03-play-html-rework-plan.md",
                "docs/archive/play-html-rework/superpowers/plans/2026-05-03-play-html-rework-plan.md", false),
            new ArchiveMove("docs/superpowers/specs/2026-05-02-play-html-rework.md",
                "docs/archive/play-html-rework/superpowers/specs/2026-05-02-play-html-rework.md", false),
            new ArchiveMove("handoff-play-html-rework.md",
                "docs/archive/play-html-rework/handoff-play-html-rework.md", false),
        ], plan.Moves);
        Assert.Empty(git.Calls);   // no feature subfolder, so no folder status check
        Assert.Equal("docs/archive/play-html-rework/Notes/X.md", DocArchiver.TargetFor(set, "DOCS/Notes/X.md"));
        Assert.Equal("docs/archive/play-html-rework/notes/x.md", DocArchiver.TargetFor(set, @"docs\notes\x.md"));
    }

    [Fact]
    public void A_feature_subfolder_moves_whole_with_its_csv()
    {
        using var f = new DocFixtureRepo();
        f.Write(ReviewFolder + "/summary.md");
        f.Write(ReviewFolder + "/sub/detail.md");
        f.Write(ReviewFolder + "/data.csv", "a,b");
        f.Write("docs/superpowers/specs/2026-04-08-ledger-audit-design.md");
        f.Write("docs/superpowers/specs/loose.csv", "c,d");   // loose non-markdown: stays put
        var git = new FakeGit();
        var set = FeatureSet("ledger-audit",
            Doc(f.Root, ReviewFolder + "/summary.md"),
            Doc(f.Root, ReviewFolder + "/sub/detail.md"),
            Doc(f.Root, "docs/superpowers/specs/2026-04-08-ledger-audit-design.md"));

        var plan = DocArchiver.Plan("demo", f.Root, set, git.Runner);

        Assert.Null(plan.Refusal);
        Assert.Equal(
        [
            new ArchiveMove(ReviewFolder, "docs/archive/ledger-audit/superpowers/analysis/2026-04-07-ledger-audit", true),
            new ArchiveMove("docs/superpowers/specs/2026-04-08-ledger-audit-design.md",
                "docs/archive/ledger-audit/superpowers/specs/2026-04-08-ledger-audit-design.md", false),
        ], plan.Moves);
        var call = Assert.Single(git.Calls);   // one folder, one status check, however many docs it holds
        Assert.Equal(f.Root, call.Cwd);
        Assert.Equal($"--literal-pathspecs -c core.quotepath=off status --porcelain --untracked-files=all -- \"{ReviewFolder}\"", call.Args);
    }

    [Fact]
    public void Session_docs_go_under_sessions_by_series()
    {
        using var f = new DocFixtureRepo();
        var sort = DocSort.Build("demo",
        [
            Doc(f.Root, "docs/notes/resume-2026-07-04.md"),
            Doc(f.Root, "docs/notes/Resume-2026-08-24.md"),
            Doc(f.Root, "docs/resume-2026-01-01.md"),
            Doc(f.Root, "resume-2026-02-02.md"),
        ], Now, 30);

        var targets = sort.Sessions
            .Select(s => DocArchiver.Plan("demo", f.Root, s, new FakeGit().Runner))
            .Select(p => { Assert.Null(p.Refusal); return Assert.Single(p.Moves); })
            .OrderBy(m => m.FromRel, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
        [
            new ArchiveMove("docs/notes/Resume-2026-08-24.md", "docs/archive/sessions/notes-resume/Resume-2026-08-24.md", false),
            new ArchiveMove("docs/notes/resume-2026-07-04.md", "docs/archive/sessions/notes-resume/resume-2026-07-04.md", false),
            new ArchiveMove("docs/resume-2026-01-01.md", "docs/archive/sessions/resume/resume-2026-01-01.md", false),
            new ArchiveMove("resume-2026-02-02.md", "docs/archive/sessions/resume/resume-2026-02-02.md", false),
        ], targets);
    }

    [Fact]
    public void A_durable_set_is_refused()
    {
        using var f = new DocFixtureRepo();
        f.Write("docs/elsewhere.md", "mentions README.md and gtm.md");
        foreach (var kind in new[] { DocKind.Durable, DocKind.Unsorted, DocKind.Archived })
        {
            var git = new FakeGit();
            var rel = kind == DocKind.Archived ? "docs/archive/x/a.md" : kind == DocKind.Durable ? "README.md" : "docs/gtm.md";
            var set = new DocSet(rel, kind, [Doc(f.Root, rel)], Now.AddDays(-60), null, false, "never");

            var plan = DocArchiver.Plan("demo", f.Root, set, git.Runner);

            Assert.Equal("durable and unsorted docs are never archived", plan.Refusal);
            Assert.Empty(plan.Moves);
            Assert.Empty(plan.InboundLinks);
            Assert.Empty(git.Calls);
        }
    }

    [Fact]
    public void A_claimed_doc_refuses_the_whole_set()
    {
        using var f = new DocFixtureRepo();
        f.Write("docs/reference/x.md", "see docs/plans/x-plan.md");
        var git = new FakeGit();
        var set = FeatureSet("x",
            Doc(f.Root, "docs/plans/x-plan.md"),
            Doc(f.Root, ReviewFolder.Replace("ledger-audit", "x") + "/a.md"),
            Doc(f.Root, "docs/specs/x-design.md", claimed: true));

        var plan = DocArchiver.Plan("demo", f.Root, set, git.Runner);

        Assert.Equal("claimed by a live session", plan.Refusal);
        Assert.Equal(DocSort.ReasonClaimed, plan.Refusal);
        Assert.Empty(plan.Moves);
        Assert.Empty(plan.InboundLinks);
        Assert.Empty(git.Calls);   // per-doc reasons are checked before any folder status

        // The other per-doc reasons, with DocSort's order deciding when several apply.
        string? Refusal(params DocFile[] docs) => DocArchiver.Plan("demo", f.Root, FeatureSet("x", docs), git.Runner).Refusal;
        Assert.Equal("untracked", Refusal(Doc(f.Root, "docs/plans/x-plan.md", claimed: true),
                                          Doc(f.Root, "docs/specs/x-design.md", tracked: false)));
        Assert.Equal("uncommitted changes", Refusal(Doc(f.Root, "docs/plans/x-plan.md", dirty: true, branch: "b")));
        Assert.Equal("branch-only", Refusal(Doc(f.Root, "docs/plans/x-plan.md", branch: "b", claimed: true)));
        Assert.Equal("untracked", DocSort.ReasonUntracked);
        Assert.Equal("uncommitted changes", DocSort.ReasonDirty);
        Assert.Equal("branch-only", DocSort.ReasonBranchOnly);
    }

    [Fact]
    public void An_existing_target_refuses_the_set()
    {
        using var f = new DocFixtureRepo();
        f.Write("docs/archive/x/plans/x-plan.md", "an older archive");
        var git = new FakeGit();
        var set = FeatureSet("x", Doc(f.Root, "docs/plans/x-plan.md"), Doc(f.Root, "docs/specs/x-design.md"));

        var plan = DocArchiver.Plan("demo", f.Root, set, git.Runner);

        Assert.Equal("target exists: docs/archive/x/plans/x-plan.md", plan.Refusal);
        Assert.Empty(plan.Moves);
        Assert.Empty(plan.InboundLinks);

        // A directory target counts too.
        Directory.CreateDirectory(Path.Combine(f.Root, "docs/archive/ledger-audit/superpowers/analysis/2026-04-07-ledger-audit"));
        var folderSet = FeatureSet("ledger-audit", Doc(f.Root, ReviewFolder + "/summary.md"));
        Assert.Equal("target exists: docs/archive/ledger-audit/superpowers/analysis/2026-04-07-ledger-audit",
            DocArchiver.Plan("demo", f.Root, folderSet, git.Runner).Refusal);
    }

    [Fact]
    public void A_dirty_csv_in_a_feature_folder_refuses_the_set()
    {
        using var f = new DocFixtureRepo();
        f.Write(ReviewFolder + "/summary.md");
        f.Write(ReviewFolder + "/data.csv", "a,b");
        f.Commit("review", Jan1, ReviewFolder + "/summary.md", ReviewFolder + "/data.csv");
        var set = FeatureSet("ledger-audit", Doc(f.Root, ReviewFolder + "/summary.md"));

        // Clean and committed: real git, run from the registered root below the git top.
        Assert.Null(DocArchiver.Plan("demo", f.Root, set).Refusal);

        f.Write(ReviewFolder + "/data.csv", "a,b,c");
        var plan = DocArchiver.Plan("demo", f.Root, set);
        Assert.Equal("uncommitted changes in " + ReviewFolder, plan.Refusal);
        Assert.Empty(plan.Moves);
        Assert.Empty(plan.InboundLinks);

        // An untracked file in the folder would be left behind by git mv: refused too.
        f.Git("checkout -- .");
        f.Write(ReviewFolder + "/new.py", "print(1)");
        Assert.Equal("uncommitted changes in " + ReviewFolder, DocArchiver.Plan("demo", f.Root, set).Refusal);

        // A failed status is a refusal, never an assumed-clean folder.
        var broken = new FakeGit { Result = (false, "", "fatal: not a git repository\nmore") };
        Assert.Equal($"git status failed for {ReviewFolder}: fatal: not a git repository",
            DocArchiver.Plan("demo", f.Root, set, broken.Runner).Refusal);
    }

    [Fact]
    public void A_bracketed_feature_folder_is_checked_literally()
    {
        using var f = new DocFixtureRepo();
        const string bracketed = "docs/superpowers/analysis/2026-04-07-x [v2]";
        // Read as a glob, "[v2]" matches "v" or "2". A glob is matched against a whole path, so the
        // entry whose own name matches is what a bracketed folder's status check would pick up.
        const string lookAlikeFolder = "docs/superpowers/analysis/2026-04-07-x 2";
        const string lookAlikeFile = "docs/superpowers/analysis/2026-04-07-x v";
        f.Write(bracketed + "/summary.md");
        f.Write(lookAlikeFolder + "/data.csv", "a,b");
        f.Commit("folders", Jan1, bracketed + "/summary.md", lookAlikeFolder + "/data.csv");
        f.Write(lookAlikeFolder + "/data.csv", "a,b,c");   // the look-alike folder is dirty...
        f.Write(lookAlikeFolder + "/new.py", "print(1)");  // ...and holds an untracked file
        f.Write(lookAlikeFile, "untracked look-alike");    // an untracked entry named like the folder
        var set = FeatureSet("x", Doc(f.Root, bracketed + "/summary.md", Feature("x")));

        var plan = DocArchiver.Plan("demo", f.Root, set);   // real git

        Assert.Null(plan.Refusal);
        Assert.Equal([new ArchiveMove(bracketed, "docs/archive/x/superpowers/analysis/2026-04-07-x [v2]", true)], plan.Moves);
    }

    [Fact]
    public void Inbound_links_report_path_and_line_and_exclude_the_set_itself()
    {
        using var f = new DocFixtureRepo();
        const string folder = "docs/superpowers/analysis/2026-01-01-x";
        f.Write("docs/plans/x-plan.md", "# Plan\nsee x-design.md");                 // the set itself
        f.Write("docs/specs/x-design.md", "# Design\nsee docs/plans/x-plan.md");     // the set itself
        f.Write(folder + "/summary.md", "# S\nx-plan.md");                           // under a moved folder
        f.Write(folder + "/deep/more.md", "x-design.md");                            // under a moved folder
        f.Write("docs/reference/play.md",
            "# Play\nnothing here\nsee ../plans/x-plan.md\n[d](docs/specs/x-design.md) and x-plan.md\nfolder 2026-01-01-x/summary.md\n");
        f.Write("README.md", "# Readme\nLink: DOCS/PLANS/X-PLAN.MD\n");               // case-insensitive
        f.Write("docs/archive/old/y.md", "x-plan.md");                               // archived: excluded
        f.Write("docs/CURRENT.md", "`docs/plans/x-plan.md`");                        // generated: excluded
        f.Write("docs/other.txt", "x-plan.md");                                      // not markdown
        var set = FeatureSet("x",
            Doc(f.Root, "docs/plans/x-plan.md"),
            Doc(f.Root, "docs/specs/x-design.md"),
            Doc(f.Root, folder + "/summary.md"),
            Doc(f.Root, folder + "/deep/more.md"));
        var log = new List<string>();

        var plan = DocArchiver.Plan("demo", f.Root, set, new FakeGit().Runner, log.Add);

        Assert.Null(plan.Refusal);
        Assert.Equal(3, plan.Moves.Count);
        Assert.Equal(["README.md:2", "docs/reference/play.md:3", "docs/reference/play.md:4", "docs/reference/play.md:5"],
            plan.InboundLinks);
        Assert.Equal(plan.InboundLinks, DocArchiver.InboundLinks(f.Root, plan.Moves));
        Assert.Contains(log, l => l.Contains("archive plan", StringComparison.Ordinal) && l.Contains("'x'", StringComparison.Ordinal));
    }

    [Fact]
    public void Two_moves_onto_one_target_refuse_the_set()
    {
        using var f = new DocFixtureRepo();
        f.Write("docs/archive/x/handoff-x.md", "already there");   // collision is checked before exists
        var git = new FakeGit();
        var set = FeatureSet("x",
            Doc(f.Root, "handoff-x.md", Feature("x")),
            Doc(f.Root, "docs/handoff-x.md", Feature("x")));

        var plan = DocArchiver.Plan("demo", f.Root, set, git.Runner);

        Assert.Equal("target collision: docs/archive/x/handoff-x.md", plan.Refusal);
        Assert.Empty(plan.Moves);
        Assert.Empty(plan.InboundLinks);
    }

    [Fact]
    public void A_feature_folder_holding_another_sets_doc_refuses_the_set()
    {
        using var f = new DocFixtureRepo();
        f.Write(ReviewFolder + "/summary.md");
        f.Write(ReviewFolder + "/sub/z-other.md", "---\nfeature: other\n---\n");
        f.Write(ReviewFolder + "/b-other.md", "---\nfeature: other\n---\n");
        var git = new FakeGit { Result = (true, " M data.csv", "") };   // dirty too: the foreign doc wins
        var set = FeatureSet("ledger-audit", Doc(f.Root, ReviewFolder + "/summary.md"));

        var plan = DocArchiver.Plan("demo", f.Root, set, git.Runner);

        Assert.Equal($"folder {ReviewFolder} holds a doc outside this set: {ReviewFolder}/b-other.md", plan.Refusal);
        Assert.Empty(plan.Moves);
        Assert.Empty(plan.InboundLinks);
        Assert.Empty(git.Calls);   // checked before the folder status

        // With every doc in the folder in the set, it plans (and the status check runs).
        var whole = FeatureSet("ledger-audit",
            Doc(f.Root, ReviewFolder + "/summary.md"),
            Doc(f.Root, ReviewFolder + "/sub/z-other.md", Feature("ledger-audit")),
            Doc(f.Root, ReviewFolder + "/B-OTHER.md", Feature("ledger-audit")));   // RelPath compared case-insensitively
        Assert.Null(DocArchiver.Plan("demo", f.Root, whole, new FakeGit().Runner).Refusal);
    }

    [Fact]
    public void An_unsafe_slug_refuses_the_set()
    {
        using var f = new DocFixtureRepo();
        f.Write(ReviewFolder + "/summary.md");
        f.Write(ReviewFolder + "/foreign.md");   // would refuse later: the unsafe target is checked first
        var git = new FakeGit();

        string? Refusal(string key, string rel) =>
            DocArchiver.Plan("demo", f.Root,
                new DocSet(key, DocKind.Feature, [Doc(f.Root, rel, Feature(key))], Now.AddDays(-60), null, true, null),
                git.Runner).Refusal;

        Assert.Equal("unsafe archive target: docs/archive/../../src/plans/x-plan.md", Refusal("../../src", "docs/plans/x-plan.md"));
        Assert.Equal("unsafe archive target: docs/archive/a..b/plans/x-plan.md", Refusal("a..b", "docs/plans/x-plan.md"));
        Assert.Equal("unsafe archive target: docs/archive/a/b/plans/x-plan.md", Refusal("a/b", "docs/plans/x-plan.md"));
        Assert.Equal(@"unsafe archive target: docs/archive/a\b/plans/x-plan.md", Refusal(@"a\b", "docs/plans/x-plan.md"));
        Assert.Equal("unsafe archive target: docs/archive/c:/plans/x-plan.md", Refusal("c:", "docs/plans/x-plan.md"));
        Assert.Equal("unsafe archive target: docs/archive//plans/x-plan.md", Refusal("", "docs/plans/x-plan.md"));
        Assert.Equal("unsafe archive target: docs/archive/../evil/superpowers/analysis/2026-04-07-ledger-audit",
            Refusal("../evil", ReviewFolder + "/summary.md"));
        Assert.Empty(git.Calls);
        Assert.Null(Refusal("fine-slug", "docs/plans/x-plan.md"));
    }

    // A slug comes from agent-written front matter: it must make one plain, visible folder that
    // Windows can create and that cannot be mistaken for the session archive.
    [Theory]
    [InlineData(".hidden")]
    [InlineData(".")]
    [InlineData("sessions")]
    [InlineData("Sessions")]
    [InlineData("a*b")]
    [InlineData("a?b")]
    [InlineData("a<b")]
    [InlineData("a>b")]
    [InlineData("a|b")]
    [InlineData("a\"b")]
    [InlineData("a\tb")]
    [InlineData("trailing.")]
    [InlineData("trailing ")]
    public void A_slug_that_makes_an_unsafe_folder_refuses_the_set(string slug)
    {
        using var f = new DocFixtureRepo();
        var git = new FakeGit();
        var set = new DocSet(slug, DocKind.Feature, [Doc(f.Root, "docs/plans/x-plan.md", Feature(slug))],
            Now.AddDays(-60), null, true, null);

        var plan = DocArchiver.Plan("demo", f.Root, set, git.Runner);

        Assert.Equal($"unsafe archive target: docs/archive/{slug}/plans/x-plan.md", plan.Refusal);
        Assert.Empty(plan.Moves);
        Assert.Empty(git.Calls);
    }

    [Theory]
    [InlineData("session-notes")] [InlineData("v1.2")] [InlineData("a b")] [InlineData("sessions2")]
    public void An_ordinary_slug_still_plans(string slug)
    {
        using var f = new DocFixtureRepo();
        var set = new DocSet(slug, DocKind.Feature, [Doc(f.Root, "docs/plans/x-plan.md", Feature(slug))],
            Now.AddDays(-60), null, true, null);

        Assert.Null(DocArchiver.Plan("demo", f.Root, set, new FakeGit().Runner).Refusal);
    }

    [Fact]
    public void Inbound_links_skip_dot_folders()
    {
        using var f = new DocFixtureRepo();
        f.Write("docs/plans/x-plan.md");
        f.Write(".superpowers/worktrees/wt/app/docs/reference/play.md", "see x-plan.md");   // another worktree's copy
        f.Write(".claude/notes.md", "x-plan.md");
        f.Write("docs/.drafts/a.md", "x-plan.md");
        f.Write("docs/reference/play.md", "# Play\nsee x-plan.md");
        var set = FeatureSet("x", Doc(f.Root, "docs/plans/x-plan.md"));

        var plan = DocArchiver.Plan("demo", f.Root, set, new FakeGit().Runner);

        Assert.Null(plan.Refusal);
        Assert.Equal(["docs/reference/play.md:2"], plan.InboundLinks);
    }

    [Fact]
    public void The_link_scan_never_enters_dot_folders_or_node_modules()
    {
        using var f = new DocFixtureRepo();
        f.Write("docs/plans/x-plan.md");
        f.Write("docs/reference/play.md", "# Play\nsee x-plan.md");
        f.Write(".superpowers/worktrees/wt/app/docs/reference/play.md", "see x-plan.md");
        f.Write(".claude/notes.md", "x-plan.md");
        f.Write("docs/.drafts/a.md", "x-plan.md");
        f.Write("node_modules/pkg/readme.md", "x-plan.md");
        f.Write("web/Node_Modules/pkg/deep/readme.md", "x-plan.md");
        var set = FeatureSet("x", Doc(f.Root, "docs/plans/x-plan.md"));
        var log = new List<string>();

        var plan = DocArchiver.Plan("demo", f.Root, set, new FakeGit().Runner, log.Add);

        Assert.Equal(["docs/reference/play.md:2"], plan.InboundLinks);
        // Only the two docs outside the pruned folders were ever enumerated: the walk did not
        // descend into the five pruned folders at all.
        var scan = Assert.Single(log, l => l.StartsWith("docs: archive link scan ", StringComparison.Ordinal));
        Assert.Contains(" 2 markdown file(s) ", scan);
        Assert.Contains(" 5 folder(s) pruned", scan);
    }

    [Fact]
    public void A_batch_scans_once_and_matches_each_plan_on_its_own()
    {
        using var f = new DocFixtureRepo();
        const string folder = "docs/superpowers/analysis/2026-01-01-z";
        f.Write("docs/plans/x-plan.md", "# X\nsee docs/plans/y-plan.md");                 // links y; x's own file for x
        f.Write("docs/plans/y-plan.md", "# Y\nsee x-plan.md and 2026-01-01-z/summary.md"); // links x and z
        f.Write("docs/specs/y-design.md", "# Y design\ny-plan.md");                        // y's own file
        f.Write(folder + "/summary.md", "# Z\nsee docs/plans/x-plan.md");                   // under z's moving folder
        f.Write("docs/plans/w-plan.md", "# W\n");                                           // claimed: refused
        f.Write("docs/reference/play.md", "# Play\nx-plan.md\ny-design.md\nnothing\n2026-01-01-z\n");
        f.Write("README.md", "# Readme\nW-PLAN.MD and Y-PLAN.MD\n");
        var sets = new[]
        {
            FeatureSet("x", Doc(f.Root, "docs/plans/x-plan.md")),
            FeatureSet("w", Doc(f.Root, "docs/plans/w-plan.md", claimed: true)),
            FeatureSet("y", Doc(f.Root, "docs/plans/y-plan.md"), Doc(f.Root, "docs/specs/y-design.md")),
            FeatureSet("z", Doc(f.Root, folder + "/summary.md")),
        };
        var log = new List<string>();

        var batch = DocArchiver.PlanBatch("demo", f.Root, sets, new FakeGit().Runner, log.Add);
        var single = sets.Select(s => DocArchiver.Plan("demo", f.Root, s, new FakeGit().Runner)).ToList();

        Assert.Equal(sets.Length, batch.Count);
        for (var i = 0; i < sets.Length; i++)
        {
            Assert.Same(sets[i], batch[i].Set);
            Assert.Equal(single[i].Refusal, batch[i].Refusal);
            Assert.Equal(single[i].Moves, batch[i].Moves);
            Assert.Equal(single[i].InboundLinks, batch[i].InboundLinks);
        }
        Assert.Equal(DocSort.ReasonClaimed, batch[1].Refusal);
        Assert.Equal(["docs/plans/y-plan.md:2", "docs/reference/play.md:2", folder + "/summary.md:2"], batch[0].InboundLinks);
        Assert.Equal(["README.md:2", "docs/plans/x-plan.md:2", "docs/reference/play.md:3"], batch[2].InboundLinks);
        Assert.Equal(["docs/plans/y-plan.md:2", "docs/reference/play.md:5"], batch[3].InboundLinks);
        // One walk for the whole batch, and every planned set logged with its own link count.
        Assert.Single(log, l => l.StartsWith("docs: archive link scan ", StringComparison.Ordinal));
        Assert.Contains(log, l => l.Contains("archive plan demo feature 'y'", StringComparison.Ordinal) && l.Contains("3 inbound link(s)", StringComparison.Ordinal));

        var moveSets = single.Select(p => p.Moves).ToList();
        Assert.Equal(single.Select(p => p.InboundLinks), DocArchiver.InboundLinksBatch(f.Root, moveSets));
    }
}
