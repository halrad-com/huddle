using Huddle;
using Xunit;

namespace HuddleTests;

/// <summary>
/// The document lifecycle (spec 2026-12-05, section 4) labels every markdown doc durable,
/// feature, session or unsorted, and keeps docs/archive out of everything. Front matter
/// beats a manifest tag, which beats the path rules; the archive folder beats them all.
/// Feature docs group by a slug derived from the path, and session docs that differ only
/// by the date in their names form one series.
/// </summary>
public class DocClassifierTests
{
    private static Dictionary<string, string> Fm(params (string Key, string Value)[] pairs)
    {
        var d = new Dictionary<string, string>();
        foreach (var (k, v) in pairs) d[k] = v;
        return d;
    }

    [Theory]
    [InlineData("README.md", DocKind.Durable)] [InlineData("START-HERE.md", DocKind.Durable)]
    [InlineData("docs/reference/x.md", DocKind.Durable)] [InlineData("a/runbooks/b.md", DocKind.Durable)]
    [InlineData("docs/projects/huddle/project.md", DocKind.Durable)] [InlineData("docs/projects/huddle/BACKLOG.md", DocKind.Durable)]
    [InlineData("docs/public-release-playbook.md", DocKind.Durable)] [InlineData("docs/ledger/ledger.md", DocKind.Durable)]
    [InlineData("docs/superpowers/specs/a.md", DocKind.Feature)] [InlineData("docs/superpowers/prompts/a.md", DocKind.Feature)]
    [InlineData("docs/reviews/a.md", DocKind.Feature)] [InlineData("docs/handoff/a.md", DocKind.Feature)]
    [InlineData("docs/handoff-mbxu.md", DocKind.Feature)]
    [InlineData("docs/resume-2026-08-24.md", DocKind.Session)] [InlineData("docs/NEXT-STARTING-PROMPT.md", DocKind.Session)]
    [InlineData("docs/gtm.md", DocKind.Unsorted)] [InlineData("Docs\\Reference\\X.MD", DocKind.Durable)]
    public void Path_rules_follow_the_spec_table(string rel, DocKind kind) => Assert.Equal(kind, DocClassifier.PathKind(rel));

    [Theory]
    [InlineData("DESIGN.md", DocKind.Durable)] [InlineData("CLAUDE.md", DocKind.Durable)] [InlineData("CHANGELOG.md", DocKind.Durable)]
    [InlineData("docs/README.md", DocKind.Unsorted)]                 // "root" README only
    [InlineData("./README.md", DocKind.Durable)]
    [InlineData("docs/runbooks/deploy.md", DocKind.Durable)] [InlineData("runbooks/deploy.md", DocKind.Durable)]
    [InlineData("docs/projects/huddle/ROADMAP.md", DocKind.Durable)] [InlineData("docs/projects/huddle/sprint.md", DocKind.Durable)]
    [InlineData("docs/projects/huddle/notes.md", DocKind.Unsorted)] [InlineData("docs/projects/huddle/sub/project.md", DocKind.Unsorted)]
    [InlineData("docs/superpowers/plans/a.md", DocKind.Feature)] [InlineData("docs/superpowers/audits/a.md", DocKind.Feature)]
    [InlineData("docs/superpowers/analysis/a.md", DocKind.Feature)] [InlineData("docs/superpowers/handoff/a.md", DocKind.Feature)]
    [InlineData("docs/superpowers/reviews/a.md", DocKind.Feature)] [InlineData("docs/plans/a.md", DocKind.Feature)]
    [InlineData("docs/specs/a.md", DocKind.Feature)] [InlineData("docs/superpowers/other/a.md", DocKind.Unsorted)]
    [InlineData("docs/resume.md", DocKind.Unsorted)]                 // resume-*.md needs the dash
    [InlineData("docs/archive/x.md", DocKind.Archived)] [InlineData("docs/archive/runbooks/x.md", DocKind.Archived)]
    [InlineData("docs/archive/handoff-x.md", DocKind.Archived)]
    public void More_path_rules_from_the_spec_table(string rel, DocKind kind) => Assert.Equal(kind, DocClassifier.PathKind(rel));

    // huddle's own generated file is durable, so `docs sort` never asks the operator to sort it.
    [Theory]
    [InlineData("docs/CURRENT.md", DocKind.Durable)] [InlineData("Docs\\current.MD", DocKind.Durable)]
    [InlineData("CURRENT.md", DocKind.Unsorted)] [InlineData("docs/x/CURRENT.md", DocKind.Unsorted)]
    public void The_generated_CURRENT_md_is_durable(string rel, DocKind kind)
    {
        Assert.Equal(kind, DocClassifier.PathKind(rel));
        Assert.Equal(kind, DocClassifier.Classify(rel, null, null).Kind);
    }

    [Theory]
    [InlineData("docs/superpowers/specs/2026-08-21-feature-ledger-design.md", "feature-ledger")]
    [InlineData("docs/superpowers/plans/2026-08-22-feature-ledger-phase1-plan.md", "feature-ledger")]
    [InlineData("docs/superpowers/specs/2026-04-07-production-review/x.md", "production")]
    [InlineData("docs/reviews/2026-07-04-fleet-reconciliation-handoff.md", "fleet-reconciliation")]
    public void Slugs_are_derived_as_the_spec_table_says(string rel, string slug) => Assert.Equal(slug, DocClassifier.FeatureSlug(rel));

    [Theory] [InlineData("docs/plans/2026-05-01.md", "2026-05-01")] [InlineData("docs/plans/2026-05-01-plan.md", "plan")]
    public void Slug_never_comes_out_empty(string rel, string slug) => Assert.Equal(slug, DocClassifier.FeatureSlug(rel));

    [Theory]
    [InlineData("docs/superpowers/specs/2026-04-07-production-review/x.md", "docs/superpowers/specs/2026-04-07-production-review")]
    [InlineData("docs/plans/big-thing/deeper/x.md", "docs/plans/big-thing")]
    [InlineData("docs/superpowers/specs/x.md", null)]
    [InlineData("docs/gtm.md", null)]
    public void FeatureFolder_is_the_subfolder_of_a_feature_root(string rel, string? folder)
        => Assert.Equal(folder, DocClassifier.FeatureFolder(rel));

    [Fact]
    public void Front_matter_beats_manifest_beats_path()
    {
        const string rel = "docs/runbooks/deploy.md";   // path says durable

        var fm = DocClassifier.Classify(rel, Fm(("kind", "session")), new ManifestTag(DocKind.Feature, "x"));
        Assert.Equal(DocKind.Session, fm.Kind);
        Assert.Equal(DocClassSource.FrontMatter, fm.Source);

        var manifest = DocClassifier.Classify(rel, Fm(("project", "huddle")), new ManifestTag(DocKind.Feature, "Deploy-Flow"));
        Assert.Equal(new DocClass(DocKind.Feature, "deploy-flow", null, DocClassSource.Manifest), manifest);

        var path = DocClassifier.Classify(rel, null, null);
        Assert.Equal(new DocClass(DocKind.Durable, null, null, DocClassSource.Path), path);
    }

    [Fact]
    public void Feature_front_matter_alone_implies_kind_feature()
    {
        var c = DocClassifier.Classify("docs/gtm.md", Fm(("Feature", " Go-To-Market ")), null);
        Assert.Equal(new DocClass(DocKind.Feature, "go-to-market", null, DocClassSource.FrontMatter), c);
    }

    [Fact]
    public void Kind_feature_without_a_slug_derives_it_from_the_path()
    {
        var c = DocClassifier.Classify("docs/2026-03-01-gtm-plan.md", Fm(("Kind", " Feature ")), null);
        Assert.Equal(new DocClass(DocKind.Feature, "gtm", null, DocClassSource.FrontMatter), c);

        var m = DocClassifier.Classify("docs/2026-03-01-gtm-plan.md", null, new ManifestTag(DocKind.Feature, null));
        Assert.Equal(new DocClass(DocKind.Feature, "gtm", null, DocClassSource.Manifest), m);
    }

    [Fact]
    public void An_unknown_kind_value_falls_through_to_the_next_source()
    {
        var toManifest = DocClassifier.Classify("docs/gtm.md", Fm(("kind", "nonsense")), new ManifestTag(DocKind.Durable, null));
        Assert.Equal(new DocClass(DocKind.Durable, null, null, DocClassSource.Manifest), toManifest);

        var toPath = DocClassifier.Classify("docs/resume-2026-08-24.md", Fm(("kind", "nonsense")), null);
        Assert.Equal(new DocClass(DocKind.Session, null, "docs/resume", DocClassSource.Path), toPath);

        var unsorted = DocClassifier.Classify("docs/gtm.md", Fm(("kind", "nonsense")), null);
        Assert.Equal(new DocClass(DocKind.Unsorted, null, null, DocClassSource.Path), unsorted);
    }

    [Fact]
    public void Archive_paths_are_archived_whatever_the_front_matter_says()
    {
        var c = DocClassifier.Classify("docs/archive/2026-01-01-old-design.md",
            Fm(("kind", "durable"), ("feature", "old")), new ManifestTag(DocKind.Session, null));
        Assert.Equal(DocKind.Archived, c.Kind);
        Assert.Null(c.Slug);
        Assert.Null(c.Series);
    }

    [Fact]
    public void Path_derived_feature_docs_carry_a_slug_and_session_docs_a_series()
    {
        var f = DocClassifier.Classify("docs/superpowers/specs/2026-08-21-feature-ledger-design.md", null, null);
        Assert.Equal(new DocClass(DocKind.Feature, "feature-ledger", null, DocClassSource.Path), f);

        var s = DocClassifier.Classify("docs/resume-2026-08-24.md", null, null);
        Assert.Equal(new DocClass(DocKind.Session, null, "docs/resume", DocClassSource.Path), s);
    }

    [Fact]
    public void Session_docs_differing_only_by_date_share_a_series()
    {
        Assert.Equal("docs/resume", DocClassifier.SeriesKey("docs/resume-2026-07-04.md"));
        Assert.Equal("docs/resume", DocClassifier.SeriesKey("docs/resume-2026-08-24.md"));
        Assert.Equal("docs/resume", DocClassifier.SeriesKey("docs/2026-08-24-resume.md"));
        Assert.Equal("docs/next-starting-prompt", DocClassifier.SeriesKey("docs/NEXT-STARTING-PROMPT.md"));
        Assert.NotEqual(DocClassifier.SeriesKey("docs/resume-2026-07-04.md"), DocClassifier.SeriesKey("other/resume-2026-07-04.md"));
    }

    [Fact]
    public void SeriesDate_reads_the_date_in_the_name()
    {
        Assert.Equal(new DateOnly(2026, 8, 24), DocClassifier.SeriesDate("docs/resume-2026-08-24.md"));
        Assert.Null(DocClassifier.SeriesDate("docs/NEXT-STARTING-PROMPT.md"));
        Assert.Null(DocClassifier.SeriesDate("docs/resume-2026-13-45.md"));
        Assert.Null(DocClassifier.SeriesDate("2026-08-24/resume.md"));   // the date must be in the file name
    }
}
