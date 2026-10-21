using Huddle;
using Xunit;

namespace HuddleTests;

// The `projects` listing. Its columns used to be fixed pads in one interpolated string, so a
// long slug or status pushed the rest of its row out of line.
public class ProjectListingTests
{
    private static ProjectInfo P(string slug, string status, string? title = null,
        string home = "hubrepo", string? sprint = null, int repos = 1,
        bool mapOnly = false, string? warning = null, bool map = true) =>
        new(slug, title ?? slug, "", status,
            Enumerable.Repeat(home, repos).ToList(), home, "",
            sprint, null, [], map ? "note" : null, [], mapOnly, warning);

    private static List<ListingLine> Lines(params ProjectInfo[] ps) =>
        ProjectListing.Lines(ps.Select(p => new ProjectRow(p, 0, 0)).ToList());

    // The shapes that broke the old listing: a slug longer than the 14-wide pad, a status
    // carrying a parenthetical, an empty status, a two-word legacy status, a map-only row.
    private static List<ListingLine> Sample() => Lines(
        P("alpha", "active", "Alpha", home: "core", sprint: "2608-1"),
        P("store-next", "executing (T01–T03 authorized 2026-10-15; publication gated)",
            "Store next — one store", home: "tool", sprint: "2610-1", repos: 2),
        P("averylongslug15", "released", home: "refs"),
        P("untitled", "", home: "refs"),
        P("oldremote", "Legacy beta", mapOnly: true));

    [Fact]
    public void Every_row_starts_each_column_at_the_same_place()
    {
        var rows = Sample().Where(l => l.Kind is ListingLineKind.Row or ListingLineKind.Header).Select(l => l.Text).ToList();
        var header = rows[0];
        var statusAt = header.IndexOf("status", StringComparison.Ordinal);
        var repoAt = header.IndexOf("repo", StringComparison.Ordinal);

        foreach (var row in rows.Skip(1))
        {
            Assert.True(row.Length > repoAt, row);
            Assert.Equal(' ', row[statusAt - 1]);            // the slug column ends before status starts
            Assert.NotEqual(' ', row[statusAt]);             // and every status starts right there
            Assert.Equal(' ', row[repoAt - 1]);
            Assert.NotEqual(' ', row[repoAt]);
        }
    }

    [Fact]
    public void A_long_status_keeps_its_head_in_the_column_and_its_detail_below()
    {
        var lines = Sample();
        var row = lines.Single(l => l.Kind == ListingLineKind.Row && l.Text.StartsWith("store-next"));
        Assert.DoesNotContain("publication gated", row.Text);
        Assert.Contains("executing", row.Text);

        var detail = lines[lines.IndexOf(row) + 1];
        Assert.Equal(ListingLineKind.Detail, detail.Kind);
        Assert.EndsWith("T01–T03 authorized 2026-10-15; publication gated", detail.Text);

        var header = lines[0].Text;
        Assert.Equal(header.IndexOf("title", StringComparison.Ordinal), detail.Text.Length - detail.Text.TrimStart().Length);
    }

    [Theory]
    [InlineData("executing (T01 authorized)", "executing", "T01 authorized")]
    [InlineData("Legacy beta", "Legacy beta", null)]
    [InlineData("", "—", null)]
    [InlineData("released", "released", null)]
    public void A_status_splits_into_head_and_detail(string status, string head, string? detail)
        => Assert.Equal((head, detail), ProjectListing.SplitStatus(status));

    [Fact]
    public void A_title_that_only_repeats_the_slug_is_left_out()
    {
        var row = Lines(P("gadget", "released", home: "refs")).Single(l => l.Kind == ListingLineKind.Row);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(row.Text, "gadget"));
    }

    [Fact]
    public void Tiers_are_separated_by_a_blank_line()
    {
        var kinds = Sample().Select(l => l.Kind).ToList();
        Assert.Equal(3, kinds.Count(k => k == ListingLineKind.Break));   // active | released | other | legacy
    }

    [Fact]
    public void A_warning_sits_under_the_title()
    {
        var lines = Lines(P("alpha", "active", "Alpha", warning: "project.md has no title"));
        var w = lines.Single(l => l.Kind == ListingLineKind.Warning);
        Assert.Equal(lines[0].Text.IndexOf("title", StringComparison.Ordinal), w.Text.Length - w.Text.TrimStart().Length);
        Assert.Contains("! project.md has no title", w.Text);
    }

    [Fact]
    public void An_executing_sprint_sorts_with_active_work()
        => Assert.Equal(ProjectMap.StatusRank("active"), ProjectMap.StatusRank("executing (T01 authorized)"));
}
