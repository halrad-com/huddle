using Huddle;
using Xunit;

namespace HuddleTests;

/// <summary>
/// Task 4 of the document-lifecycle plan (spec 2026-12-05, sections 4 and 5): one repo's docs
/// group into feature sets and session series, and a set is an archive candidate only as a
/// whole: every doc committed, clean, on the main worktree and unclaimed, and the set either
/// superseded or older than docArchiveDays. Pure: DocFile values are built here, no git, no disk.
/// </summary>
public class DocSortTests
{
    private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

    private static DocFile Doc(string rel, int daysAgo, bool tracked = true, bool dirty = false,
        string? branch = null, bool claimed = false, DocClass? cls = null)
        => new("demo", rel, "C:/demo/" + rel, rel, cls ?? DocClassifier.Classify(rel, null, null),
            Now.AddDays(-daysAgo), tracked, dirty, branch, claimed);

    private static DocClass Feature(string slug) => new(DocKind.Feature, slug, null, DocClassSource.FrontMatter);

    private static RepoSort Sort(int archiveDays, params DocFile[] files) =>
        DocSort.Build("demo", files, Now, archiveDays);

    [Fact]
    public void Docs_sharing_a_slug_form_one_set()
    {
        var sort = Sort(30,
            Doc("docs/superpowers/specs/2026-08-21-feature-ledger-design.md", 50),
            Doc("docs/superpowers/plans/2026-08-22-feature-ledger-phase1-plan.md", 40),
            Doc("docs/notes/ledger-extra.md", 60, cls: Feature("Feature-Ledger")),   // slug compared case-insensitively
            Doc("docs/superpowers/specs/2026-09-01-other-design.md", 45));

        Assert.Equal(2, sort.Features.Count);
        var ledger = Assert.Single(sort.Features, s => s.Key == "feature-ledger");
        Assert.Equal(3, ledger.Docs.Count);
        Assert.Equal(DocKind.Feature, ledger.Kind);
        Assert.Equal(Now.AddDays(-40), ledger.LastCommitUtc);   // the newest of its docs
        Assert.Null(ledger.SupersededBy);
        Assert.Equal(4, sort.Total);
        Assert.Equal(["feature-ledger", "other"], sort.Features.Select(s => s.Key));   // newest set first
    }

    [Fact]
    public void A_set_older_than_the_window_is_a_candidate()
    {
        var set = Assert.Single(Sort(30, Doc("docs/plans/old-plan.md", 45)).Features);

        Assert.True(set.Candidate);
        Assert.Null(set.NotCandidateBecause);
    }

    [Fact]
    public void A_set_touched_inside_the_window_is_not()
    {
        var set = Assert.Single(Sort(30,
            Doc("docs/plans/x-plan.md", 45),
            Doc("docs/specs/x-design.md", 3)).Features);

        Assert.False(set.Candidate);
        Assert.Equal("active (last commit 3d)", set.NotCandidateBecause);
    }

    [Fact]
    public void One_dirty_doc_keeps_the_whole_set_out()
    {
        var set = Assert.Single(Sort(30,
            Doc("docs/plans/x-plan.md", 90),
            Doc("docs/specs/x-design.md", 90, dirty: true)).Features);

        Assert.False(set.Candidate);
        Assert.Equal("uncommitted changes", set.NotCandidateBecause);
    }

    [Fact]
    public void Branch_only_and_claimed_docs_keep_their_set_out()
    {
        var sort = Sort(30,
            Doc("docs/plans/a-plan.md", 90), Doc("docs/specs/a-design.md", 90, branch: "feat/a"),
            Doc("docs/plans/b-plan.md", 90), Doc("docs/specs/b-design.md", 90, claimed: true),
            Doc("docs/plans/c-plan.md", 90), Doc("docs/specs/c-design.md", 90, tracked: false),
            // Several reasons at once: the first in the spec's order wins.
            Doc("docs/plans/d-plan.md", 90, claimed: true, dirty: true), Doc("docs/specs/d-design.md", 90, tracked: false));

        string? Why(string key) => Assert.Single(sort.Features, s => s.Key == key).NotCandidateBecause;
        Assert.Equal("branch-only", Why("a"));
        Assert.Equal("claimed by a live session", Why("b"));
        Assert.Equal("untracked", Why("c"));
        Assert.Equal("untracked", Why("d"));
        Assert.Empty(DocSort.Candidates(sort));
    }

    [Fact]
    public void The_newest_of_a_series_supersedes_the_rest()
    {
        // The name's date decides, not the commit: the 2026-08-24 resume was committed earlier.
        var sort = Sort(30,
            Doc("docs/resume-2026-07-04.md", 2),
            Doc("docs/resume-2026-08-24.md", 5),
            Doc("docs/resume-2026-06-01.md", 200),
            Doc("docs/handoff/resume-2026-01-01.md", 1, cls: new DocClass(DocKind.Session, null,
                DocClassifier.SeriesKey("docs/handoff/resume-2026-01-01.md"), DocClassSource.Manifest)));

        var series = sort.Sessions.Where(s => s.Key == "docs/resume").ToList();
        Assert.Equal(3, series.Count);
        Assert.Equal(4, sort.Sessions.Count);

        var current = Assert.Single(series, s => s.Docs[0].RelPath == "docs/resume-2026-08-24.md");
        Assert.Null(current.SupersededBy);
        Assert.False(current.Candidate);
        Assert.Equal("active (last commit 5d)", current.NotCandidateBecause);

        // A superseded doc is a candidate however recently it was committed.
        var july = Assert.Single(series, s => s.Docs[0].RelPath == "docs/resume-2026-07-04.md");
        Assert.Equal("docs/resume-2026-08-24.md", july.SupersededBy);
        Assert.True(july.Candidate);
        Assert.Equal(Now.AddDays(-2), july.LastCommitUtc);

        var june = Assert.Single(series, s => s.Docs[0].RelPath == "docs/resume-2026-06-01.md");
        Assert.Equal("docs/resume-2026-08-24.md", june.SupersededBy);

        // Another folder is another series.
        var other = Assert.Single(sort.Sessions, s => s.Key == "docs/handoff/resume");
        Assert.Null(other.SupersededBy);
    }

    [Fact]
    public void A_branch_only_doc_never_supersedes_a_main_doc()
    {
        // Unmerged work must not push the main worktree's resume into archive candidacy.
        var sort = Sort(30,
            Doc("docs/resume-2026-08-01.md", 5),
            Doc("docs/resume-2026-09-01.md", 1, branch: "feat/x"));

        var main = Assert.Single(sort.Sessions, s => s.Docs[0].RelPath == "docs/resume-2026-08-01.md");
        Assert.Null(main.SupersededBy);
        Assert.False(main.Candidate);
        var branch = Assert.Single(sort.Sessions, s => s.Docs[0].RelPath == "docs/resume-2026-09-01.md");
        Assert.Null(branch.SupersededBy);
        Assert.Equal("branch-only", branch.NotCandidateBecause);

        // A branch-only doc older than the main current one is still marked superseded.
        var older = Sort(30,
            Doc("docs/resume-2026-08-01.md", 5),
            Doc("docs/resume-2026-07-01.md", 1, branch: "feat/x"));
        var stale = Assert.Single(older.Sessions, s => s.Docs[0].RelPath == "docs/resume-2026-07-01.md");
        Assert.Equal("docs/resume-2026-08-01.md", stale.SupersededBy);
        Assert.Equal("branch-only", stale.NotCandidateBecause);
    }

    [Fact]
    public void A_series_without_dates_falls_back_to_the_last_commit()
    {
        var sort = Sort(30,
            Doc("docs/NEXT-STARTING-PROMPT.md", 10, cls: new DocClass(DocKind.Session, null, "docs/next", DocClassSource.Path)),
            Doc("docs/next-2.md", 1, cls: new DocClass(DocKind.Session, null, "docs/next", DocClassSource.Path)));

        var older = Assert.Single(sort.Sessions, s => s.Docs[0].RelPath == "docs/NEXT-STARTING-PROMPT.md");
        Assert.Equal("docs/next-2.md", older.SupersededBy);
    }

    [Fact]
    public void A_lone_session_doc_ages_out_like_a_feature()
    {
        var old = Assert.Single(Sort(30, Doc("docs/resume-2026-07-04.md", 45)).Sessions);
        Assert.Equal("docs/resume", old.Key);
        Assert.Null(old.SupersededBy);
        Assert.True(old.Candidate);

        var fresh = Assert.Single(Sort(30, Doc("docs/resume-2026-07-04.md", 10)).Sessions);
        Assert.False(fresh.Candidate);
        Assert.Equal("active (last commit 10d)", fresh.NotCandidateBecause);
    }

    [Fact]
    public void Durable_and_unsorted_are_never_candidates()
    {
        var sort = Sort(30,
            Doc("README.md", 400), Doc("docs/reference/api.md", 400),
            Doc("docs/gtm.md", 400),
            Doc("docs/archive/plans/old-plan.md", 400),
            Doc("docs/plans/live-plan.md", 400));

        Assert.Equal(2, sort.Durable.Count);
        Assert.Equal("docs/gtm.md", Assert.Single(sort.Unsorted).RelPath);
        Assert.Equal("docs/archive/plans/old-plan.md", Assert.Single(sort.Archived).RelPath);
        Assert.Empty(sort.Sessions);
        Assert.Equal(5, sort.Total);
        Assert.Equal("demo", sort.Repo);
        Assert.Equal("live", Assert.Single(DocSort.Candidates(sort)).Key);
    }

    [Fact]
    public void Changing_docArchiveDays_changes_the_candidates()
    {
        var files = new[] { Doc("docs/plans/x-plan.md", 45) };

        Assert.Single(DocSort.Candidates(DocSort.Build("demo", files, Now, 30)));

        var at60 = DocSort.Build("demo", files, Now, 60);
        Assert.Empty(DocSort.Candidates(at60));
        Assert.Equal("active (last commit 45d)", at60.Features[0].NotCandidateBecause);

        var at0 = DocSort.Build("demo", [.. files, Doc("docs/resume-2026-01-01.md", 400), Doc("docs/resume-2026-02-01.md", 400)], Now, 0);
        Assert.Empty(DocSort.Candidates(at0));
        Assert.All(at0.Features.Concat(at0.Sessions),
            s => Assert.Equal("archiving disabled (docArchiveDays = 0)", s.NotCandidateBecause));
    }

    [Fact]
    public void Candidates_list_features_then_sessions_oldest_first()
    {
        var sort = Sort(30,
            Doc("docs/plans/b-plan.md", 60), Doc("docs/plans/a-plan.md", 90), Doc("docs/plans/c-plan.md", 5),
            Doc("docs/resume-2026-01-01.md", 200), Doc("docs/resume-2026-02-01.md", 100));

        Assert.Equal(["a", "b", "docs/resume", "docs/resume"], DocSort.Candidates(sort).Select(s => s.Key));
        Assert.Equal(["docs/resume-2026-01-01.md", "docs/resume-2026-02-01.md"],
            DocSort.Candidates(sort).Where(s => s.Kind == DocKind.Session).Select(s => s.Docs[0].RelPath));
    }
}
