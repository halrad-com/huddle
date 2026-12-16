using Huddle;
using Xunit;

namespace HuddleTests;

// Document lifecycle, task 11: a doc a session declared in its scratchpad `## Documents`
// list follows the doc into docs/archive/ once it is archived. The entry's Path becomes the
// archived path (so the bare `docs` list hides it and `docs archived` shows it) and its Note
// says where it went. The scratchpad itself is never written.
public sealed class ArchivedDeclaredDocTests : IDisposable
{
    private readonly string _dir;
    private readonly string _dataDir;
    private readonly string _repoRoot;

    public ArchivedDeclaredDocTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "huddle-adt-" + Guid.NewGuid().ToString("N"));
        _dataDir = Path.Combine(_dir, "logs");
        _repoRoot = Path.Combine(_dir, "repo");
        Directory.CreateDirectory(_dataDir);
        Directory.CreateDirectory(_repoRoot);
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
        File.WriteAllText(path, "## Checkpoint\nwork\n\n## Documents\n" + string.Join("\n", documentLines) + "\n");
        return path;
    }

    private string WriteRepoFile(string relPath, DateTime? writtenUtc = null)
    {
        var full = Path.Combine(_repoRoot, relPath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "# doc");
        if (writtenUtc != null) File.SetLastWriteTimeUtc(full, writtenUtc.Value);
        return full;
    }

    private ScratchpadDocumentSource Source(List<string>? log = null) =>
        new(_dataDir,
            new Dictionary<string, SessionDefinition>
            {
                ["huddle"] = new SessionDefinition { Name = "huddle", Root = _repoRoot },
            },
            line => log?.Add(line));

    [Fact]
    public void A_declared_doc_that_was_archived_points_at_its_new_home()
    {
        var archived = WriteRepoFile("docs/archive/play-html/specs/x.md");
        WriteScratchpad("huddle_architect",
            "- [X spec](docs/specs/x.md) — the design #output #feature=play-html",
            "- [Y spec](docs/specs/y.md) #output");
        WriteRepoFile("docs/archive/play-html/specs/y.md");

        var docs = Source().GetDocuments(DocLevel.Output);

        var x = Assert.Single(docs, d => d.Title == "X spec");
        Assert.Equal(Path.GetFullPath(archived), Path.GetFullPath(x.Path), ignoreCase: true);
        Assert.Equal("(archived → docs/archive/play-html/specs/x.md) the design", x.Note);
        Assert.True(DocClassifier.IsArchivedPath(x.Path));
        Assert.NotNull(x.Timestamp);

        // An entry with no note of its own gets just the archived note.
        var y = Assert.Single(docs, d => d.Title == "Y spec");
        Assert.Equal("(archived → docs/archive/play-html/specs/y.md)", y.Note);
    }

    [Fact]
    public void A_declared_doc_in_a_moved_subfolder_is_found()
    {
        var archived = WriteRepoFile("docs/archive/play-html/play-html/notes/deep.md");
        var declared = Path.Combine(_repoRoot, "docs", "play-html", "notes", "deep.md");

        var found = ScratchpadDocumentSource.ArchivedLocation(_repoRoot, declared);

        Assert.Equal(Path.GetFullPath(archived), found, ignoreCase: true);
    }

    [Fact]
    public void A_declared_root_level_doc_is_found_under_its_slug()
    {
        var archived = WriteRepoFile("docs/archive/play-html/PLAN-play.md");
        var declared = Path.Combine(_repoRoot, "PLAN-play.md");

        Assert.Equal(Path.GetFullPath(archived),
            ScratchpadDocumentSource.ArchivedLocation(_repoRoot, declared), ignoreCase: true);
    }

    [Fact]
    public void A_declared_session_doc_is_found_under_sessions()
    {
        var archived = WriteRepoFile("docs/archive/sessions/handoff/2026-11-01-handoff.md");
        WriteScratchpad("huddle_architect", "- [Handoff](docs/handoff/2026-11-01-handoff.md) #output #session");

        var docs = Source().GetDocuments(DocLevel.Output);

        var entry = Assert.Single(docs);
        Assert.Equal(Path.GetFullPath(archived), Path.GetFullPath(entry.Path), ignoreCase: true);
        Assert.Equal("(archived → docs/archive/sessions/handoff/2026-11-01-handoff.md)", entry.Note);
        Assert.True(DocClassifier.IsArchivedPath(entry.Path));
    }

    [Fact]
    public void Several_candidates_pick_the_newest_and_say_so()
    {
        WriteRepoFile("docs/archive/old-slug/specs/x.md", new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc));
        var newest = WriteRepoFile("docs/archive/new-slug/specs/x.md", new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        var log = new List<string>();
        WriteScratchpad("huddle_architect", "- [X](docs/specs/x.md) #output");

        var entry = Assert.Single(Source(log).GetDocuments(DocLevel.Output));

        Assert.Equal(Path.GetFullPath(newest), Path.GetFullPath(entry.Path), ignoreCase: true);
        Assert.Contains(log, l => l.Contains("2 archived candidates", StringComparison.Ordinal));
    }

    [Fact]
    public void A_declared_doc_that_simply_vanished_is_left_alone()
    {
        WriteScratchpad("huddle_architect", "- [Gone](docs/specs/gone.md) — was here #output");

        var entry = Assert.Single(Source().GetDocuments(DocLevel.Output));

        Assert.Equal(Path.GetFullPath(Path.Combine(_repoRoot, "docs", "specs", "gone.md")),
            Path.GetFullPath(entry.Path), ignoreCase: true);
        Assert.Equal("was here", entry.Note);
        Assert.False(DocClassifier.IsArchivedPath(entry.Path));
        Assert.Null(entry.Timestamp);
    }

    [Fact]
    public void A_declared_doc_that_still_exists_is_not_redirected()
    {
        var live = WriteRepoFile("docs/specs/x.md");
        WriteRepoFile("docs/archive/play-html/specs/x.md");

        Assert.Null(ScratchpadDocumentSource.ArchivedLocation(_repoRoot, live));
    }

    [Fact]
    public void A_declared_doc_outside_the_repo_is_not_looked_up()
    {
        WriteRepoFile("docs/archive/play-html/specs/x.md");
        var outside = Path.Combine(_dir, "elsewhere", "docs", "specs", "x.md");

        Assert.Null(ScratchpadDocumentSource.ArchivedLocation(_repoRoot, outside));
    }

    [Fact]
    public void The_scratchpad_is_never_written()
    {
        WriteRepoFile("docs/archive/play-html/specs/x.md");
        var scratchpad = WriteScratchpad("huddle_architect", "- [X](docs/specs/x.md) — note #output");
        var written = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(scratchpad, written);
        var before = File.ReadAllBytes(scratchpad);

        var source = Source();
        source.GetDocuments(DocLevel.Output);
        source.GetDocuments(DocLevel.Plans);

        Assert.Equal(before, File.ReadAllBytes(scratchpad));
        Assert.Equal(written, File.GetLastWriteTimeUtc(scratchpad));
    }
}
