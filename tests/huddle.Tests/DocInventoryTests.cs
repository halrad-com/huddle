using Huddle;

namespace HuddleTests;

// Task 3 of the document-lifecycle plan: one walk and three batched git calls per repo.
// Every test runs against a real git repo whose registered root is a SUBDIRECTORY (app/)
// of the git top, because that is the topology the production repos have (spec section 9).
public class DocInventoryTests
{
    private static readonly DateTime Jan1 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly IReadOnlyDictionary<string, ManifestTag> NoManifest =
        new Dictionary<string, ManifestTag>(StringComparer.OrdinalIgnoreCase);
    private static readonly IReadOnlySet<string> NoClaims = new HashSet<string>();

    private static List<DocFile> Scan(DocFixtureRepo f, IReadOnlySet<string>? claimed = null,
        IReadOnlyDictionary<string, ManifestTag>? manifest = null, GitRunner? git = null, List<string>? log = null)
        => DocInventory.Scan("demo", f.Root, manifest ?? NoManifest, claimed ?? NoClaims,
            line => log?.Add(line), git);

    private static DocFile Doc(List<DocFile> docs, string rel) =>
        Assert.Single(docs, d => d.RelPath == rel);

    [Fact]
    public void Inventory_reads_commit_times_when_the_registered_root_is_a_subdirectory()
    {
        using var f = new DocFixtureRepo();
        const string spec = "docs/superpowers/specs/2026-01-01-x-design.md";
        f.Write(spec);
        f.Write("docs/twice.md");
        f.Commit("spec", Jan1, spec, "docs/twice.md");
        f.Write("docs/twice.md", "# T2");
        f.Commit("again", Jan1.AddDays(31), "docs/twice.md");   // log is newest first: Feb 1 wins

        var docs = Scan(f);

        var d = Doc(docs, spec);
        Assert.Equal(Jan1, d.LastCommitUtc);
        Assert.Equal(DateTimeKind.Utc, d.LastCommitUtc!.Value.Kind);
        Assert.True(d.Tracked);
        Assert.False(d.Dirty);
        Assert.Null(d.Branch);
        Assert.Equal("demo", d.Repo);
        Assert.Equal(Path.GetFullPath(Path.Combine(f.Root, spec)), d.FullPath, ignoreCase: true);
        Assert.Equal(DocKind.Feature, d.Class.Kind);
        Assert.Equal("x", d.Class.Slug);
        Assert.Equal(Jan1.AddDays(31), Doc(docs, "docs/twice.md").LastCommitUtc);
    }

    [Fact]
    public void Inventory_matches_a_doc_whose_name_has_a_space_and_an_accent()
    {
        using var f = new DocFixtureRepo();
        const string naive = "docs/naïve notes.md";
        f.Write(naive);
        f.Commit("accent", Jan1, naive);
        f.Write(naive, "# changed");          // so the diff call must decode the name too
        f.Write("docs/café draft.md");          // and the ls-files call

        var docs = Scan(f);

        var d = Doc(docs, naive);
        Assert.Equal(Jan1, d.LastCommitUtc);
        Assert.True(d.Tracked);
        Assert.True(d.Dirty);
        Assert.Equal("changed", d.Title);

        var facts = DocInventory.ReadGitFacts(f.Root, (cwd, a) => GitHelper.RunRaw(cwd, a, DocInventory.GitTimeoutMs));
        Assert.Contains("docs/café draft.md", facts.Untracked);
        Assert.Contains(naive, facts.Modified);
        Assert.Contains(naive, facts.LastCommitUtc.Keys);
    }

    [Fact]
    public void Untracked_and_modified_docs_are_flagged()
    {
        using var f = new DocFixtureRepo();
        f.Write("docs/a.md");
        f.Write("docs/b.md");
        f.Write("docs/c.md");
        f.Commit("seed", Jan1, "docs/a.md", "docs/b.md", "docs/c.md");
        f.Write("docs/a.md", "# unstaged edit");
        f.Write("docs/b.md", "# staged edit");
        f.Stage("docs/b.md");
        f.Write("docs/added.md");
        f.Stage("docs/added.md");               // staged but never committed
        var newFile = f.Write("docs/new.md");   // untracked
        var mtime = new DateTime(2025, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(newFile, mtime);

        var docs = Scan(f);

        var a = Doc(docs, "docs/a.md");
        Assert.True(a.Tracked);
        Assert.True(a.Dirty);
        var b = Doc(docs, "docs/b.md");
        Assert.True(b.Tracked);
        Assert.True(b.Dirty);
        var c = Doc(docs, "docs/c.md");
        Assert.True(c.Tracked);
        Assert.False(c.Dirty);
        var added = Doc(docs, "docs/added.md");
        Assert.False(added.Tracked);
        Assert.True(added.Dirty);
        var n = Doc(docs, "docs/new.md");
        Assert.False(n.Tracked);
        Assert.False(n.Dirty);
        Assert.Equal(mtime, n.LastCommitUtc);   // untracked: mtime orders listings (spec section 5)
    }

    [Fact]
    public void A_branch_only_doc_carries_its_branch_and_a_merged_one_does_not()
    {
        using var f = new DocFixtureRepo();
        f.Write("docs/shared.md");
        f.Commit("seed", Jan1, "docs/shared.md");
        var wtApp = f.AddWorktree("feat");

        f.Write(Path.Combine(wtApp, "docs", "merged.md"));
        f.CommitIn(wtApp, "merged doc", Jan1.AddDays(4), "docs/merged.md");
        f.Git("merge -q --ff-only feat");       // main now has docs/merged.md
        f.Write(Path.Combine(wtApp, "docs", "branch-only.md"));
        f.CommitIn(wtApp, "branch doc", Jan1.AddDays(40), "docs/branch-only.md");

        var docs = Scan(f);

        var merged = Doc(docs, "docs/merged.md");   // once, main-canonical
        Assert.Null(merged.Branch);
        Assert.StartsWith(Path.GetFullPath(f.Root), merged.FullPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Jan1.AddDays(4), merged.LastCommitUtc);

        var branchOnly = Doc(docs, "docs/branch-only.md");
        Assert.Equal("feat", branchOnly.Branch);
        Assert.Equal(Path.GetFullPath(Path.Combine(wtApp, "docs", "branch-only.md")), branchOnly.FullPath, ignoreCase: true);
        Assert.True(branchOnly.Tracked);
        Assert.Equal(Jan1.AddDays(40), branchOnly.LastCommitUtc);

        Assert.Null(Doc(docs, "docs/shared.md").Branch);
    }

    [Fact]
    public void Root_markdown_is_scanned_but_not_root_subfolders_outside_docs()
    {
        using var f = new DocFixtureRepo();
        f.Write("README.md");
        f.Write("notes.md");
        f.Write("docs/a.md");
        f.Write("docs/sub/b.md");
        f.Write("notes/x.md");                  // a root subfolder outside docs
        f.Write("src/readme.md");
        f.Write(Path.Combine(f.Top, "OUTER.md"));   // above the registered root
        var log = new List<string>();

        var docs = Scan(f, log: log);

        Assert.Equal(new[] { "README.md", "docs/a.md", "docs/sub/b.md", "notes.md" },
            docs.Select(d => d.RelPath).OrderBy(r => r, StringComparer.Ordinal).ToArray());
        Assert.Equal(DocKind.Durable, Doc(docs, "README.md").Class.Kind);
        Assert.Contains("docs: inventory demo — 4 docs (1 durable, 0 feature, 0 session, 3 unsorted, 0 archived)", log);
    }

    [Fact]
    public void The_three_git_calls_are_the_only_git_calls()
    {
        using var f = new DocFixtureRepo();
        var rels = Enumerable.Range(1, 25).Select(i => $"docs/d{i:00}.md").ToArray();
        foreach (var r in rels) f.Write(r);
        f.Commit("twenty-five", Jan1, rels);
        var calls = new List<(string cwd, string args)>();
        GitRunner counting = (cwd, a) =>
        {
            calls.Add((cwd, a));
            return GitHelper.RunRaw(cwd, a, DocInventory.GitTimeoutMs);
        };

        var docs = Scan(f, git: counting);

        Assert.Equal(25, docs.Count);
        Assert.All(docs, d => { Assert.True(d.Tracked); Assert.Equal(Jan1, d.LastCommitUtc); });
        Assert.Equal(new[]
        {
            "-c core.quotepath=off log --relative --format=%ct --name-only -- docs \":(glob)*.md\"",
            "-c core.quotepath=off ls-files --others --exclude-standard -- docs \":(glob)*.md\"",
            "-c core.quotepath=off diff --name-only --relative HEAD -- docs \":(glob)*.md\"",
        }, calls.Select(c => c.args).ToArray());
        Assert.All(calls, c => Assert.Equal(Path.GetFullPath(f.Root), c.cwd, ignoreCase: true));
    }

    [Fact]
    public void Claimed_paths_are_flagged()
    {
        using var f = new DocFixtureRepo();
        f.Write("docs/a.md");
        f.Write("docs/b.md");
        // An ordinal (case-sensitive) set: Scan must still compare case-insensitively.
        var claimed = new HashSet<string>(StringComparer.Ordinal) { "DOCS/A.md" };

        var docs = Scan(f, claimed: claimed);

        Assert.True(Doc(docs, "docs/a.md").Claimed);
        Assert.False(Doc(docs, "docs/b.md").Claimed);
    }

    [Fact]
    public void Front_matter_and_the_manifest_classify_docs()
    {
        using var f = new DocFixtureRepo();
        f.Write("docs/fm.md", "---\nkind: durable\n---\n# Front");
        var tagged = f.Write("docs/tagged.md");
        f.Write("docs/plain.md");
        var manifest = new Dictionary<string, ManifestTag>(StringComparer.OrdinalIgnoreCase)
        {
            [Path.GetFullPath(tagged)] = new ManifestTag(DocKind.Feature, "foo"),
        };

        var docs = Scan(f, manifest: manifest);

        Assert.Equal(new DocClass(DocKind.Durable, null, null, DocClassSource.FrontMatter), Doc(docs, "docs/fm.md").Class);
        Assert.Equal(new DocClass(DocKind.Feature, "foo", null, DocClassSource.Manifest), Doc(docs, "docs/tagged.md").Class);
        Assert.Equal(DocKind.Unsorted, Doc(docs, "docs/plain.md").Class.Kind);
    }

    [Fact]
    public void A_doc_held_open_for_writing_still_has_its_front_matter_read()
    {
        using var f = new DocFixtureRepo();
        var full = f.Write("docs/busy.md", "---\nkind: durable\n---\n# Busy");
        var log = new List<string>();

        // Another session's writer: write access, sharing read only.
        using (new FileStream(full, FileMode.Open, FileAccess.Write, FileShare.Read))
        {
            var docs = Scan(f, log: log);
            Assert.Equal(new DocClass(DocKind.Durable, null, null, DocClassSource.FrontMatter), Doc(docs, "docs/busy.md").Class);
        }
        Assert.DoesNotContain(log, l => l.Contains("could not read", StringComparison.Ordinal));
    }
}
