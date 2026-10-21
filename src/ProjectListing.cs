namespace Huddle;

/// <summary>One project as the <c>projects</c> verb lists it.</summary>
public sealed record ProjectRow(ProjectInfo Project, int Live, int Held);

public enum ListingLineKind { Header, Row, Detail, Warning, Break }

public sealed record ListingLine(ListingLineKind Kind, string Text);

/// <summary>
/// The <c>projects</c> listing as an aligned table.
///
/// <para>It used to be one interpolated string per row with fixed pads (<c>{Slug,-14}</c>,
/// <c>{Status,-8}</c>), so a 15-character slug or a status like <c>executing (T01–T03
/// authorized …; publication gated)</c> pushed everything after it out of line, and no two
/// rows agreed on where a column started. Now every column is as wide as its widest cell;
/// the title, the one free-length field, goes last where it cannot push anything; and a
/// status's parenthetical goes on its own line under the title instead of inside the column.</para>
/// </summary>
public static class ProjectListing
{
    private const string Gap = "  ";

    /// <summary>"executing (T01–T03 authorized)" → ("executing", "T01–T03 authorized").
    /// A status with no trailing parenthetical is returned whole; an empty one becomes "—".</summary>
    public static (string Head, string? Detail) SplitStatus(string? status)
    {
        var s = (status ?? "").Trim();
        if (s.Length == 0) return ("—", null);
        var open = s.IndexOf(" (", StringComparison.Ordinal);
        if (open > 0 && s.EndsWith(')'))
            return (s[..open].Trim(), s[(open + 2)..^1].Trim());
        return (s, null);
    }

    public static List<ListingLine> Lines(IReadOnlyList<ProjectRow> rows)
    {
        var cells = rows.Select(r => (row: r, cols: Cells(r))).ToList();
        string[] header = ["project", "status", "repo", "sprint", "", "title"];

        // Every column but the last is padded to its widest cell, header included.
        var widths = new int[header.Length - 1];
        for (int c = 0; c < widths.Length; c++)
            widths[c] = cells.Select(x => x.cols[c].Length).Append(header[c].Length).Max();

        string Join(string[] cols)
        {
            var parts = new List<string>();
            for (int c = 0; c < cols.Length; c++)
            {
                if (c < widths.Length && widths[c] == 0) continue;   // a column nobody fills
                parts.Add(c < widths.Length ? cols[c].PadRight(widths[c]) : cols[c]);
            }
            return string.Join(Gap, parts).TrimEnd();
        }

        // Continuation lines start under the TITLE, so they read as that row's subtitle. Under
        // the status column (the first try) a lone detail line looked like a stray row.
        var titleAt = widths.Where(w => w > 0).Sum(w => w + Gap.Length);
        var under = new string(' ', titleAt);

        var lines = new List<ListingLine> { new(ListingLineKind.Header, Join(header)) };
        int? tier = null;
        foreach (var (row, cols) in cells)
        {
            var rank = ProjectMap.StatusRank(row.Project.Status);
            if (tier != null && rank != tier) lines.Add(new(ListingLineKind.Break, ""));
            tier = rank;

            lines.Add(new(ListingLineKind.Row, Join(cols)));
            var (_, detail) = SplitStatus(row.Project.Status);
            if (detail != null) lines.Add(new(ListingLineKind.Detail, under + detail));
            if (row.Project.Warning != null) lines.Add(new(ListingLineKind.Warning, under + "! " + row.Project.Warning));
        }
        return lines;
    }

    private static string[] Cells(ProjectRow r)
    {
        var p = r.Project;
        var flags = new List<string>();
        if (p.MapOnly) flags.Add("no project.md");
        else
        {
            if (r.Live > 0) flags.Add($"{r.Live} live");
            if (r.Held > 0) flags.Add($"{r.Held} claim(s)");
            var moreRepos = p.Repos.Count - 1;
            if (moreRepos > 0) flags.Add($"+{moreRepos} repo(s)");
            if (p.MapNotes != null || p.MapLinks.Count > 0) flags.Add("map");
        }

        var sprint = p.MapOnly || p.SprintId == null ? ""
            : p.SprintId + (p.SprintVersion != null ? $" ({p.SprintVersion})" : "");
        // A title that only repeats the slug says nothing a second time.
        var title = string.Equals(p.Title, p.Slug, StringComparison.OrdinalIgnoreCase) ? "" : p.Title;

        return [p.Slug, SplitStatus(p.Status).Head, p.MapOnly ? "-" : p.HomeRepo, sprint, string.Join(" ", flags), title];
    }
}
