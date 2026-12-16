using Huddle;
using Xunit;

namespace HuddleTests;

// Document lifecycle, task 2: the scratchpad `## Documents` line carries a kind tag
// (#durable, #feature=<slug>, #session) beside the level tag. ReadManifestTags maps each
// declared doc to its tag, keyed by full path, and reports docs that several scratchpads
// tag differently (newest scratchpad wins).
public sealed class ManifestTagTests : IDisposable
{
    private readonly string _dir;
    private readonly string _dataDir;

    public ManifestTagTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "huddle-mt-" + Guid.NewGuid().ToString("N"));
        _dataDir = Path.Combine(_dir, "logs");
        Directory.CreateDirectory(_dataDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string WriteScratchpad(string safeName, params string[] documentLines)
    {
        var sessionDir = Path.Combine(_dataDir, safeName);
        Directory.CreateDirectory(sessionDir);
        var path = Path.Combine(sessionDir, "scratchpad.md");
        File.WriteAllText(path, "## Documents\n" + string.Join("\n", documentLines) + "\n");
        return path;
    }

    private ScratchpadDocumentSource Source(Dictionary<string, SessionDefinition>? repos = null) =>
        new(_dataDir, repos ?? new Dictionary<string, SessionDefinition>(), _ => { });

    [Fact]
    public void Durable_feature_and_session_tags_parse()
    {
        Assert.Equal(new ManifestTag(DocKind.Durable, null), ScratchpadDocumentSource.ParseKindTag(" #durable"));
        Assert.Equal(new ManifestTag(DocKind.Feature, "play-html"), ScratchpadDocumentSource.ParseKindTag(" #feature=play-html"));
        Assert.Equal(new ManifestTag(DocKind.Session, null), ScratchpadDocumentSource.ParseKindTag(" #session"));
        // The slug is stored lowercased.
        Assert.Equal(new ManifestTag(DocKind.Feature, "play-html"), ScratchpadDocumentSource.ParseKindTag(" — a note #feature=Play-HTML"));
    }

    [Fact]
    public void A_line_with_no_kind_tag_has_none()
    {
        Assert.Null(ScratchpadDocumentSource.ParseKindTag(""));
        Assert.Null(ScratchpadDocumentSource.ParseKindTag(" — just a note #output"));
        Assert.Null(ScratchpadDocumentSource.ParseKindTag(" #plans"));
        Assert.Null(ScratchpadDocumentSource.ParseKindTag(" #durables #sessions #feature"));

        WriteScratchpad("huddle_architect", "- [A](C:/x/a.md) — note #output");
        var (tags, conflicts) = Source().ReadManifestTags();
        Assert.Empty(tags);
        Assert.Empty(conflicts);
    }

    [Fact]
    public void Kind_tags_do_not_leak_into_the_note()
    {
        WriteScratchpad("huddle_architect",
            "- [A](C:/x/a.md) — first note #feature=x",
            "- [B](C:/x/b.md) — second note #durable",
            "- [C](C:/x/c.md) — third note #session #output");

        var docs = Source().GetDocuments(DocLevel.Plans).ToDictionary(d => d.Title);

        Assert.Equal("first note", docs["A"].Note);
        Assert.Equal("second note", docs["B"].Note);
        Assert.Equal("third note", docs["C"].Note);
    }

    [Fact]
    public void Level_and_kind_tags_coexist()
    {
        WriteScratchpad("huddle_architect", "- [A](C:/x/a.md) #plans #feature=x");

        var src = Source();
        var doc = Assert.Single(src.GetDocuments(DocLevel.Plans));
        Assert.Equal(DocLevel.Plans, doc.Level);
        Assert.Null(doc.Note);

        var (tags, _) = src.ReadManifestTags();
        Assert.Equal(new ManifestTag(DocKind.Feature, "x"), tags[Path.GetFullPath("C:/x/a.md")]);
    }

    [Fact]
    public void The_newest_scratchpad_wins_a_conflict_and_the_conflict_is_reported()
    {
        var older = WriteScratchpad("huddle_architect", "- [A](C:/x/a.md) — #feature=x");
        var newer = WriteScratchpad("huddle_reviewer", "- [A](C:/x/a.md) — #durable");
        // Agrees with the newer one: same tag, still listed among the conflict's entries.
        var oldest = WriteScratchpad("huddle_researcher", "- [A](C:/x/a.md) — #durable");
        File.SetLastWriteTimeUtc(older, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(newer, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(oldest, new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc));

        var (tags, conflicts) = Source().ReadManifestTags();

        var key = Path.GetFullPath("C:/x/a.md");
        Assert.Equal(new ManifestTag(DocKind.Durable, null), tags[key]);

        var conflict = Assert.Single(conflicts);
        Assert.Equal(key, conflict.FullPath, ignoreCase: true);
        Assert.Equal(3, conflict.Entries.Count);
        // Newest first.
        Assert.Equal(newer, conflict.Entries[0].Scratchpad);
        Assert.Equal(new ManifestTag(DocKind.Feature, "x"), conflict.Entries[1].Tag);
        Assert.Equal(oldest, conflict.Entries[2].Scratchpad);
        Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), conflict.Entries[0].ScratchpadWrittenUtc);
    }

    [Fact]
    public void Scratchpads_that_agree_are_not_a_conflict()
    {
        WriteScratchpad("huddle_architect", "- [A](C:/x/a.md) #feature=x");
        WriteScratchpad("huddle_reviewer", "- [A](c:/X/A.md) #feature=X");

        var (tags, conflicts) = Source().ReadManifestTags();

        Assert.Single(tags);
        Assert.Empty(conflicts);
    }

    [Fact]
    public void A_manifest_tag_matches_its_file_however_the_path_was_written()
    {
        var repoRoot = Path.Combine(_dir, "repo");
        var file = Path.Combine(repoRoot, "docs", "specs", "x.md");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "# x");
        var repos = new Dictionary<string, SessionDefinition>
        {
            ["huddle"] = new SessionDefinition { Name = "huddle", Root = repoRoot },
        };

        WriteScratchpad("huddle_architect", $"- [X]({file.Replace('\\', '/')}) #feature=x");
        WriteScratchpad("huddle_reviewer", "- [X](docs/specs/x.md) #feature=x");
        WriteScratchpad("huddle_researcher", @"- [X](docs\specs\x.md) #feature=x");
        var researcherDir = Path.Combine(_dataDir, "huddle_backenddev");
        var relToScratchpad = Path.GetRelativePath(researcherDir, file).Replace('\\', '/');
        Assert.StartsWith("../", relToScratchpad);
        WriteScratchpad("huddle_backenddev", $"- [X]({relToScratchpad}) #feature=x");

        var (tags, conflicts) = Source(repos).ReadManifestTags();

        var key = Assert.Single(tags).Key;
        Assert.Equal(Path.GetFullPath(file), key, ignoreCase: true);
        Assert.Equal(new ManifestTag(DocKind.Feature, "x"), tags[file.ToUpperInvariant()]);
        Assert.Empty(conflicts);
    }
}
