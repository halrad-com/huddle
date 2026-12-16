using Huddle;
using Xunit;

namespace HuddleTests;

// docs/archive/** is hidden from every docs listing except `docs archived` (spec 2026-12-05,
// sections 4 and 5), and janitor names the repos that have archive candidates.
[Collection(Huddle.Tests.ConsoleOutCollection.Name)]
public class DocsArchiveVisibilityTests
{
    private sealed class FakeSource(IReadOnlyList<DocumentEntry> docs) : IDocumentSource
    {
        public IReadOnlyList<DocumentEntry> GetDocuments(DocLevel maxLevel) => docs;
    }

    private static readonly DocumentEntry Archived = new("Lifecycle design (old)",
        @"C:\r\docs\archive\2026-11\specs\lifecycle-design.md", "(huddle)", "huddle",
        DateTime.Now.AddMinutes(-1), DocLevel.Output, "declared");

    private static readonly DocumentEntry Live = new("Lifecycle design",
        @"C:\r\docs\specs\lifecycle-design.md", "(huddle)", "huddle",
        DateTime.Now.AddMinutes(-2), DocLevel.Output, "declared");

    private static ConsoleUI Make()
    {
        var p = Path.Combine(Path.GetTempPath(), $"huddle-docs-archive-{Guid.NewGuid():N}.json");
        File.WriteAllText(p, """{"sessions":[]}""");
        var mgr = new SessionManager(HuddleConfig.Load(p), "claude.exe", Path.GetTempPath(), Path.GetTempPath(), null, _ => { });
        return new ConsoleUI(mgr) { ConfigPath = p, DocumentSource = new CompositeDocumentSource(new FakeSource([Archived, Live])) };
    }

    private static string Capture(ConsoleUI ui, string command)
    {
        var original = Console.Out;
        var sw = new StringWriter();
        Console.SetOut(sw);
        try { ui.HandleCommand(command); }
        finally { Console.SetOut(original); }
        return sw.ToString();
    }

    [Theory]
    [InlineData("docs/archive/2026-11/x.md")]
    [InlineData("./docs/archive/x.md")]
    [InlineData(@"DOCS\Archive\sessions\2026-11\resume-x.md")]
    [InlineData(@"C:\r\docs\archive\2026-11\x.md")]
    [InlineData("C:/r/Docs/ARCHIVE/x.md")]
    public void IsArchivedPath_matches_absolute_and_relative_forms(string path) =>
        Assert.True(DocClassifier.IsArchivedPath(path));

    [Theory]
    [InlineData("docs/archived-notes.md")]
    [InlineData("docs/specs/archive.md")]
    [InlineData("archive/docs/x.md")]
    [InlineData(@"C:\r\docs\specs\x.md")]
    [InlineData(@"C:\r\mydocs\archive\x.md")]
    public void IsArchivedPath_rejects_paths_outside_docs_archive(string path) =>
        Assert.False(DocClassifier.IsArchivedPath(path));

    [Fact]
    public void Archive_docs_are_absent_from_a_keyword_listing()
    {
        var output = Capture(Make(), "docs lifecycle");
        Assert.Contains("Lifecycle design", output);
        Assert.DoesNotContain("Lifecycle design (old)", output);
        Assert.Contains("1 document(s)", output);
    }

    [Fact]
    public void Archive_docs_are_absent_from_bare_docs()
    {
        var output = Capture(Make(), "docs");
        Assert.Contains("Lifecycle design", output);
        Assert.DoesNotContain("Lifecycle design (old)", output);
    }

    [Fact]
    public void Docs_archived_lists_only_archived_docs()
    {
        var output = Capture(Make(), "docs archived");
        Assert.Contains("Lifecycle design (old)", output);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(output, "Lifecycle design"));
        Assert.Contains("1 archived document(s)", output);
    }

    [Fact]
    public void Docs_archived_for_an_unregistered_repo_lists_nothing()
    {
        var output = Capture(Make(), "docs archived @nosuchrepo");
        Assert.DoesNotContain("Lifecycle design", output);
    }

    [Fact]
    public void Janitor_line_names_the_repo_and_the_command() =>
        Assert.Equal("docs: 143 archive candidates in myapp — docs sort @myapp candidates",
            DocSortView.JanitorLine("myapp", 143));

    [Fact]
    public void Docs_key_lists_the_archived_view() =>
        Assert.Contains(ConsoleUI.DocsKeyLines(), l => l.TrimStart().StartsWith("docs archived"));
}
