using Huddle;
using Xunit;
using Xunit.Abstractions;

namespace HuddleTests;

/// <summary>
/// Task 5 of the document-lifecycle plan (spec 2026-12-05, section 5): the read-only
/// `docs sort` text. Pure: DocFile values are built here and sorted with DocSort, so no git
/// and no disk.
/// </summary>
public class DocSortViewTests(ITestOutputHelper output)
{
    private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

    private static DocFile Doc(string rel, int daysAgo, DocClass? cls = null)
        => new("demo", rel, "C:/demo/" + rel, rel, cls ?? DocClassifier.Classify(rel, null, null),
            Now.AddDays(-daysAgo), Tracked: true, Dirty: false, Branch: null, Claimed: false);

    private static RepoSort Sort(params DocFile[] files) => DocSort.Build("demo", files, Now, 30);

    // 2 durable, 2 feature sets (3 docs; "old" is a candidate), a session series of two
    // (the older is superseded, so a candidate), and 1 unsorted: 8 docs, 2 candidates.
    private static RepoSort Mixed() => Sort(
        Doc("README.md", 5),
        Doc("DESIGN.md", 6),
        Doc("docs/superpowers/specs/2026-08-21-old-design.md", 50),
        Doc("docs/superpowers/plans/2026-08-22-old-plan.md", 45),
        Doc("docs/superpowers/specs/2026-11-30-new-design.md", 2),
        Doc("docs/resume-2026-07-04.md", 100),
        Doc("docs/resume-2026-08-24.md", 3),
        Doc("docs/gtm.md", 9));

    [Fact]
    public void SummaryLine_counts_every_group()
    {
        Assert.Equal("demo — 8 docs: 2 durable · 2 features (3 docs) · 2 session · 1 unsorted · 2 candidates",
            DocSortView.SummaryLine(Mixed()));
    }

    [Fact]
    public void RepoBlock_caps_each_group_at_three_rows_with_a_more_hint()
    {
        var sort = Sort(
            Doc("docs/plans/a-plan.md", 1), Doc("docs/plans/b-plan.md", 2), Doc("docs/plans/c-plan.md", 3),
            Doc("docs/plans/d-plan.md", 40), Doc("docs/plans/e-plan.md", 50),
            Doc("docs/resume-2026-01-01.md", 300), Doc("docs/resume-2026-02-01.md", 200),
            Doc("docs/resume-2026-03-01.md", 100), Doc("docs/resume-2026-04-01.md", 10));

        var block = DocSortView.RepoBlock(sort, [], 30, Now);

        Assert.Equal(3, block.Count(l => l.StartsWith("FEATURE ")));
        Assert.Contains("  … 2 more (docs sort @demo features)", block);
        Assert.Equal(3, block.Count(l => l.StartsWith("SESSION ")));
        Assert.Contains("  … 1 more (docs sort @demo session)", block);
        // Newest set first, so the three shown are a, b and c.
        Assert.Contains(block, l => l.StartsWith("FEATURE ") && l.Contains(" a ") && l.Contains("last commit 1d"));
        Assert.DoesNotContain(block, l => l.Contains(" e "));
    }

    [Fact]
    public void RepoBlock_footer_says_nothing_has_been_moved()
    {
        var block = DocSortView.RepoBlock(Mixed(), [], 30, Now);
        foreach (var line in block) output.WriteLine(line);   // the rendered block, for review

        Assert.Equal(DocSortView.SummaryLine(Mixed()), block[0]);
        Assert.Equal("2 archive candidates (no commits in 30d, or superseded). Nothing has been moved.", block[^1]);
        Assert.Contains(block, l => l.StartsWith("FEATURE ") && l.Contains(" old ") && l.EndsWith("archive?"));
        Assert.Contains(block, l => l.StartsWith("SESSION ") && l.Contains("superseded by resume-2026-08-24") && l.EndsWith("archive?"));
        Assert.Contains(block, l => l.StartsWith("DURABLE ") && l.Contains("2") && l.Contains("docs sort @demo durable"));
        Assert.Contains(block, l => l.StartsWith("UNSORTED ") && l.Contains("1") && l.Contains("docs sort @demo unsorted"));
    }

    [Fact]
    public void RepoBlock_lists_manifest_conflicts()
    {
        var full = "C:/demo/docs/gtm.md";
        var conflict = new ManifestConflict(full,
        [
            new ManifestEntry(full, new ManifestTag(DocKind.Feature, "x"), @"C:\huddle\logs\demo_architect\scratchpad.md", Now),
            new ManifestEntry(full, new ManifestTag(DocKind.Durable, null), @"C:\huddle\logs\demo_reviewer\scratchpad.md", Now.AddDays(-1)),
        ]);

        var block = DocSortView.RepoBlock(Mixed(), [conflict], 30, Now);

        var line = Assert.Single(block, l => l.StartsWith("CONFLICT "));
        Assert.Contains("docs/gtm.md", line);
        Assert.Contains("#feature=x in demo_architect", line);
        Assert.Contains("#durable in demo_reviewer", line);
        Assert.Contains("newest wins", line);
    }

    [Fact]
    public void Bare_docs_help_mentions_sort()
    {
        Assert.Contains(ConsoleUI.DocsKeyLines(), l => l.TrimStart().StartsWith("docs sort"));
        var docs = Assert.Single(Verbs.Catalog, v => v.Name == "docs");
        Assert.StartsWith("docs [plans|churn|sort|archived|archive|current] [@repo] [kw] [-Nw]", docs.Usage);
    }

    [Fact]
    public void Claimed_doc_paths_keep_live_claims_of_this_repo_only()
    {
        var mine = Guid.NewGuid();
        var live = new List<WorkLedgerClaims.LiveInstance> { new("demo:architect", mine, Now.AddHours(-1)) };
        var root = @"C:\demo";
        WorkLedgerClaim Claim(string repo, Guid owner, string claimRoot, params string[] files) =>
            new("demo:architect", repo, "B-1", Now, "", files, owner.ToString(), "", claimRoot);
        var claims = new[]
        {
            Claim("dm", mine, "", @"docs\plans\a.md"),                  // alias resolves; backslashes normalized
            Claim("demo", Guid.NewGuid(), "", "docs/orphan.md"),       // owner not live: ignored
            Claim("other", mine, "", "docs/c.md"),                     // another repo: ignored
            Claim("demo", mine, @"C:\demo\sub", "docs/d.md"),          // a checkout under the root: as written and rebased
        };

        var set = ConsoleUI.ClaimedDocPaths("demo", root, claims, live, r => r == "dm" ? "demo" : r);

        Assert.Equal(["docs/d.md", "docs/plans/a.md", "sub/docs/d.md"], set.Order(StringComparer.Ordinal));
        Assert.Contains("DOCS/PLANS/A.MD", set);   // case-insensitive
    }

    [Fact]
    public void A_live_claim_with_no_repo_counts_against_every_repo()
    {
        var mine = Guid.NewGuid();
        var live = new List<WorkLedgerClaims.LiveInstance> { new("demo:architect", mine, Now.AddHours(-1)) };
        WorkLedgerClaim Claim(string repo, Guid owner, params string[] files) =>
            new("demo:architect", repo, "B-1", Now, "", files, owner.ToString(), "", "");
        var claims = new[]
        {
            Claim("", mine, "docs/plans/x.md"),                // no repo, live: every repo
            Claim("  ", Guid.NewGuid(), "docs/orphan.md"),     // no repo, owner not live: ignored
        };

        foreach (var repo in new[] { "demo", "other" })
            Assert.Equal(["docs/plans/x.md"], ConsoleUI.ClaimedDocPaths(repo, @"C:\" + repo, claims, live, r => r));
    }
}
