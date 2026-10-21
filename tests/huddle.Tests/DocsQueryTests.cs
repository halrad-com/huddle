using Huddle;
using Xunit;

namespace HuddleTests;

// How a `docs` keyword finds a document. It used to be one contiguous phrase, so adding a
// word to narrow a search usually emptied it instead.
public class DocsQueryTests
{
    private static DocumentEntry Doc(string title, string path = @"C:\r\docs\x.md",
        string? note = null, string repo = "huddle", string session = "huddle:architect") =>
        new(title, path, session, repo, null, DocLevel.Output, note);

    [Fact]
    public void Words_match_in_any_order_and_across_fields()
    {
        var d = Doc("Console host setting", path: @"C:\r\docs\specs\2026-09-05-design.md");
        Assert.Single(DocsQuery.Rank([d], "design console host"));
    }

    [Fact]
    public void Every_word_must_be_somewhere()
        => Assert.Empty(DocsQuery.Rank([Doc("Console host setting")], "console mailbox"));

    [Fact]
    public void A_quoted_phrase_still_matches_as_a_phrase()
    {
        var together = Doc("console host setting");
        var apart = Doc("host of the console");
        Assert.Equal([together], DocsQuery.Rank([apart, together], "\"console host\""));
    }

    // The doc you are looking for is the one whose TITLE says so, not the one whose
    // session name happens to contain the word.
    [Fact]
    public void Title_hits_outrank_path_hits_outrank_the_rest()
    {
        var inNote = Doc("Weekly report", note: "mentions the circulation desk");
        var inPath = Doc("Weekly report", path: @"C:\r\docs\circulation\notes.md");
        var inTitle = Doc("Circulation design");
        Assert.Equal([inTitle, inPath, inNote], DocsQuery.Rank([inNote, inPath, inTitle], "circulation"));
    }

    [Fact]
    public void Ties_keep_the_source_order_which_is_newest_first()
    {
        var newer = Doc("Review A");
        var older = Doc("Review B");
        Assert.Equal([newer, older], DocsQuery.Rank([newer, older], "review"));
    }

    [Fact]
    public void An_empty_keyword_keeps_everything_in_order()
    {
        var a = Doc("a");
        var b = Doc("b");
        Assert.Equal([a, b], DocsQuery.Rank([a, b], "  "));
    }

    [Fact]
    public void A_windows_path_fragment_matches_the_stored_path()
        => Assert.Single(DocsQuery.Rank([Doc("x", path: @"C:\r\docs\superpowers\specs\a.md")], @"superpowers\specs"));

    [Fact]
    public void An_unclosed_quote_is_read_as_plain_words()
        => Assert.Equal(["console", "host"], DocsQuery.Terms("\"console host"));

    [Fact]
    public void Matching_ignores_case()
        => Assert.Single(DocsQuery.Rank([Doc("Circulation Design")], "CIRCULATION design"));
}
