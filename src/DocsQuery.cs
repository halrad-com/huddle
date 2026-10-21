using System.Text.RegularExpressions;

namespace Huddle;

/// <summary>
/// How a <c>docs</c> keyword finds a document, and in what order the matches come back.
///
/// <para>The keyword used to be matched as ONE contiguous phrase, so
/// <c>docs console host design</c> found nothing unless those words sat side by side, in that
/// order, in one field — typing more words made a search worse. Now each word must appear
/// somewhere in the entry, in any order and any field, and a "quoted phrase" still matches as
/// a phrase when that is what is wanted.</para>
///
/// <para>Ranked so the doc being looked for is row 1 rather than somewhere on page three: a
/// word in the title outweighs one in the path, which outweighs one only in the note, repo or
/// session name. Ties keep the source's order, which is newest first.</para>
/// </summary>
public static class DocsQuery
{
    private const int TitleWeight = 3;
    private const int PathWeight = 2;
    private const int OtherWeight = 1;

    private static readonly Regex TermPattern = new("\"([^\"]+)\"|(\\S+)", RegexOptions.Compiled);

    /// <summary>The words of a keyword, with "quoted phrases" kept whole. Backslashes
    /// become forward slashes so a Windows path fragment matches the stored form.</summary>
    public static IReadOnlyList<string> Terms(string keyword) =>
        TermPattern.Matches(keyword)
            .Select(m => (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)
                .Trim().Trim('"').Replace('\\', '/'))
            .Where(t => t.Length > 0)
            .ToList();

    /// <summary>How well one entry matches, or null when any term is missing from it.</summary>
    public static int? Score(DocumentEntry e, IReadOnlyList<string> terms)
    {
        var path = e.Path?.Replace('\\', '/');
        var total = 0;
        foreach (var t in terms)
        {
            if (Has(e.Title, t)) total += TitleWeight;
            else if (Has(path, t)) total += PathWeight;
            else if (Has(e.Note, t) || Has(e.Repo, t) || Has(e.SourceSession, t)) total += OtherWeight;
            else return null;
        }
        return total;
    }

    /// <summary>The entries matching every term, best first. An empty keyword keeps
    /// everything, in the source's order.</summary>
    public static List<DocumentEntry> Rank(IEnumerable<DocumentEntry> docs, string keyword)
    {
        var terms = Terms(keyword);
        if (terms.Count == 0) return docs.ToList();
        return docs
            .Select(d => (doc: d, score: Score(d, terms)))
            .Where(x => x.score.HasValue)
            .OrderByDescending(x => x.score!.Value)   // stable: ties stay newest first
            .Select(x => x.doc)
            .ToList();
    }

    private static bool Has(string? field, string term) =>
        field?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false;
}
