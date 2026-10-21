using Huddle;
using Xunit;

namespace HuddleTests;

// The `docs` and `open` console verbs, driven through ConsoleUI.HandleCommand with a fake
// document source and an opener that records instead of launching anything.
[Collection(Huddle.Tests.ConsoleOutCollection.Name)]
public class DocsVerbTests
{
    private sealed class FakeSource(IReadOnlyList<DocumentEntry> docs) : IDocumentSource
    {
        public IReadOnlyList<DocumentEntry> GetDocuments(DocLevel maxLevel) => docs;
    }

    private sealed class RecordingOpener : IDocumentOpener
    {
        public List<string> Opened { get; } = new();
        public bool Open(string path, Action<string> log) { Opened.Add(path); return true; }
    }

    // Declared docs, so bare-list curation keeps every one. Newest first, as the real
    // sources return them.
    private static List<DocumentEntry> Docs(int n) =>
        Enumerable.Range(1, n)
            .Select(i => new DocumentEntry($"Report {i:00}", $@"C:\r\docs\report-{i:00}.md",
                "huddle:architect", "huddle", DateTime.Now.AddMinutes(-i), DocLevel.Output, "declared"))
            .ToList();

    private static (ConsoleUI ui, RecordingOpener opener) Make(List<DocumentEntry> docs)
    {
        var p = Path.Combine(Path.GetTempPath(), $"huddle-docs-{Guid.NewGuid():N}.json");
        File.WriteAllText(p, """{"sessions":[]}""");
        var mgr = new SessionManager(HuddleConfig.Load(p), "claude.exe", Path.GetTempPath(), Path.GetTempPath(), null, _ => { });
        var opener = new RecordingOpener();
        var ui = new ConsoleUI(mgr) { ConfigPath = p, DocumentSource = new FakeSource(docs), DocumentOpener = opener };
        return (ui, opener);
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

    // The first pain point: every further page took a typed `docs more`.
    [Fact]
    public void Enter_pages_through_a_docs_listing()
    {
        var (ui, _) = Make(Docs(25));
        var first = Capture(ui, "docs");
        Assert.Contains("Report 10", first);
        Assert.DoesNotContain("Report 11", first);
        Assert.Contains("Enter for the next 10", first);

        var second = Capture(ui, "");
        Assert.Contains("Report 11", second);
        Assert.Contains("Report 20", second);
        Assert.DoesNotContain("Report 10", second);         // the next page, not the same one

        var third = Capture(ui, "");
        Assert.Contains("Report 25", third);

        Assert.DoesNotContain("Report", Capture(ui, ""));   // end of list: Enter is quiet again
    }

    [Fact]
    public void Another_command_ends_the_paging()
    {
        var (ui, _) = Make(Docs(25));
        Capture(ui, "docs");
        Capture(ui, "status");
        Assert.DoesNotContain("Report 11", Capture(ui, ""));
    }

    // List, open one, keep browsing.
    [Fact]
    public void Opening_a_listed_doc_keeps_the_paging()
    {
        var (ui, opener) = Make(Docs(25));
        Capture(ui, "docs");
        Capture(ui, "open 3");
        Assert.Equal([@"C:\r\docs\report-03.md"], opener.Opened);
        Assert.Contains("Report 11", Capture(ui, ""));
    }

    [Fact]
    public void Docs_more_still_works()
    {
        var (ui, _) = Make(Docs(25));
        Capture(ui, "docs");
        Assert.Contains("Report 11", Capture(ui, "docs more"));
    }

    [Fact]
    public void Enter_with_no_listing_does_nothing()
    {
        var (ui, _) = Make(Docs(25));
        Assert.DoesNotContain("Report", Capture(ui, ""));
    }

    [Fact]
    public void Words_in_any_order_find_the_doc()
    {
        var docs = Docs(5);
        docs.Add(new DocumentEntry("Console host setting design", @"C:\r\docs\specs\console-host.md",
            "huddle:architect", "huddle", DateTime.Now.AddDays(-30), DocLevel.Output, "declared"));
        var (ui, _) = Make(docs);
        var output = Capture(ui, "docs design console");
        Assert.Contains("Console host setting design", output);
        Assert.Contains("1 document(s)", output);
    }

    // Search and open in one step when the words pick out one doc.
    [Fact]
    public void Open_with_words_opens_the_single_match()
    {
        var (ui, opener) = Make(Docs(25));
        Capture(ui, "open report 07");
        Assert.Equal([@"C:\r\docs\report-07.md"], opener.Opened);
    }

    [Fact]
    public void Open_with_words_lists_several_matches_and_opens_nothing()
    {
        var (ui, opener) = Make(Docs(25));
        var output = Capture(ui, "open report");
        Assert.Empty(opener.Opened);
        Assert.Contains("25 documents match 'report'", output);

        Capture(ui, "open 2");                       // the listing it printed is the one numbered
        Assert.Equal([@"C:\r\docs\report-02.md"], opener.Opened);
    }

    [Fact]
    public void Open_with_words_that_match_nothing_says_so()
    {
        var (ui, opener) = Make(Docs(5));
        var output = Capture(ui, "open mailbox");
        Assert.Empty(opener.Opened);
        Assert.Contains("No documents matching 'mailbox'", output);
    }
}
