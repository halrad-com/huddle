namespace Huddle;

/// <summary>
/// The text of the read-only <c>docs sort</c> listing (spec 2026-12-05, section 5). Pure:
/// it renders a <see cref="RepoSort"/> and never reads disk or git, so the layout is tested
/// directly. ConsoleUI prints these lines, adds the numbering and hyperlinks, and logs.
/// </summary>
public static class DocSortView
{
    /// <summary>The sub-tokens of <c>docs sort @repo &lt;group&gt;</c>, in display order.</summary>
    public static readonly IReadOnlyList<string> GroupNames = ["durable", "features", "session", "unsorted", "candidates"];

    private const int RowsPerGroup = 3;
    private const int LabelWidth = 11;   // "UNSORTED   " — every row's first column
    private const int KeyWidth = 24;

    /// <summary>
    /// "&lt;repo&gt; — &lt;total&gt; docs: &lt;d&gt; durable · &lt;f&gt; features (&lt;n&gt; docs) · &lt;s&gt; session · &lt;u&gt; unsorted · &lt;c&gt; candidates".
    /// </summary>
    public static string SummaryLine(RepoSort s) =>
        $"{s.Repo} — {s.Total} docs: {s.Durable.Count} durable · {s.Features.Count} features "
        + $"({s.Features.Sum(f => f.Docs.Count)} docs) · {s.Sessions.Count} session · "
        + $"{s.Unsorted.Count} unsorted · {DocSort.Candidates(s).Count} candidates";

    /// <summary>
    /// janitor's warn-only line for a repo with archive candidates:
    /// "docs: &lt;c&gt; archive candidates in &lt;repo&gt; — docs sort @&lt;repo&gt; candidates".
    /// </summary>
    public static string JanitorLine(string repo, int count) =>
        $"docs: {count} archive candidates in {repo} — docs sort @{repo} candidates";

    /// <summary>
    /// The spec section 5 block for one repo: the summary line, at most three rows per group
    /// with a "… N more" hint, one row per manifest conflict, and the footer saying how many
    /// archive candidates there are and that nothing has been moved. <paramref name="nowUtc"/>
    /// fixes the ages ("last commit 2d") for tests; it defaults to the current time. When
    /// <paramref name="currentOutOfDate"/> is set (see <see cref="CurrentDoc.IsOutOfDate"/>),
    /// "CURRENT.md out of date — docs current @&lt;repo&gt;" is the line before the footer.
    /// </summary>
    public static IReadOnlyList<string> RepoBlock(RepoSort s, IReadOnlyList<ManifestConflict> conflicts,
        int archiveDays, DateTime? nowUtc = null, bool currentOutOfDate = false)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        var lines = new List<string> { SummaryLine(s) };

        if (s.Durable.Count > 0)
            lines.Add(Row("DURABLE", $"{s.Durable.Count,-4} (see docs/CURRENT.md)") + $"   -> docs sort @{s.Repo} durable");

        Capped(lines, s.Features, set => SetRow(set, now), s.Repo, "features");
        Capped(lines, s.Sessions, set => SetRow(set, now), s.Repo, "session");

        if (s.Unsorted.Count > 0)
            lines.Add(Row("UNSORTED", $"{s.Unsorted.Count}") + $"   -> docs sort @{s.Repo} unsorted");

        foreach (var c in conflicts)
            lines.Add(ConflictRow(s, c));

        if (currentOutOfDate)
            lines.Add($"CURRENT.md out of date — docs current @{s.Repo}");

        var candidates = DocSort.Candidates(s).Count;
        lines.Add(archiveDays > 0
            ? $"{candidates} archive candidates (no commits in {archiveDays}d, or superseded). Nothing has been moved."
            : $"{candidates} archive candidates (docArchiveDays = 0, so none are suggested). Nothing has been moved.");
        return lines;
    }

    /// <summary>
    /// One set's row. A feature set: "FEATURE    &lt;slug&gt;  &lt;n&gt; docs  last commit &lt;age&gt;".
    /// A session doc: "SESSION    &lt;name&gt;  superseded by &lt;name&gt;" or "last commit &lt;age&gt;".
    /// Either ends in "archive?" when the set is an archive candidate.
    /// </summary>
    public static string SetRow(DocSet set, DateTime nowUtc)
    {
        string text;
        if (set.Kind == DocKind.Session)
        {
            var what = set.SupersededBy != null
                ? $"superseded by {ShortName(set.SupersededBy)}"
                : $"last commit {Age(set.LastCommitUtc, nowUtc)}";
            text = Row("SESSION", $"{ShortName(set.Docs[0].RelPath),-KeyWidth} {what}");
        }
        else
        {
            text = Row(set.Kind.ToString().ToUpperInvariant(),
                $"{set.Key,-KeyWidth} {set.Docs.Count} {(set.Docs.Count == 1 ? "doc " : "docs")}  last commit {Age(set.LastCommitUtc, nowUtc)}");
        }
        return set.Candidate ? text + "   archive?" : text;
    }

    /// <summary>
    /// The text after a numbered doc's title in an expanded group: its repo-relative path,
    /// its age, and why it holds its set back (untracked, uncommitted, branch-only, claimed).
    /// </summary>
    public static string DocDetail(DocFile d, DateTime nowUtc)
    {
        var flags = new List<string>();
        if (!d.Tracked) flags.Add("untracked");
        if (d.Dirty) flags.Add("uncommitted changes");
        if (d.Branch != null) flags.Add($"branch-only on {d.Branch}");
        if (d.Claimed) flags.Add("claimed");
        var detail = $"{d.RelPath}  {Age(d.LastCommitUtc, nowUtc)}";
        return flags.Count > 0 ? $"{detail}  ({string.Join(", ", flags)})" : detail;
    }

    /// <summary>
    /// The canonical group name for a <c>docs sort</c> sub-token, or null when it is not one.
    /// Singular and plural forms are both accepted.
    /// </summary>
    public static string? ParseGroup(string token) => token.ToLowerInvariant() switch
    {
        "durable" => "durable",
        "feature" or "features" => "features",
        "session" or "sessions" => "session",
        "unsorted" => "unsorted",
        "candidate" or "candidates" => "candidates",
        _ => null,
    };

    /// <summary>
    /// The sets one group expands to, each with the header printed above its docs (null to
    /// continue under the previous header). Feature and session sets come from the sort;
    /// candidates are <see cref="DocSort.Candidates"/>. Durable and unsorted docs belong to no
    /// set, so each is wrapped in a one-doc set that is never a candidate, under one header.
    /// </summary>
    public static IReadOnlyList<(string? Header, DocSet Set)> Expand(RepoSort s, string group, DateTime nowUtc)
    {
        IEnumerable<DocSet> sets = group switch
        {
            "features" => s.Features,
            "session" => s.Sessions,
            "candidates" => DocSort.Candidates(s),
            _ => [],
        };
        if (group is "durable" or "unsorted")
        {
            var (docs, kind) = group == "durable" ? (s.Durable, DocKind.Durable) : (s.Unsorted, DocKind.Unsorted);
            var why = $"{group} docs are never archive candidates";
            return docs.Select((d, i) => (i == 0 ? Row(kind.ToString().ToUpperInvariant(), $"{docs.Count}") : null,
                    new DocSet(d.RelPath, kind, [d], d.LastCommitUtc, null, false, why)))
                .ToList();
        }
        return sets.Select(set => ((string?)SetRow(set, nowUtc), set)).ToList();
    }

    /// <summary>The question asked once per archive (once per batch) before the confirmation.</summary>
    public const string DecisionsQuestion = "Its decisions were copied into which durable doc? (path, or Enter for \"not recorded\")";

    /// <summary>The confirmation; only "y" or "yes" moves anything.</summary>
    public const string ConfirmQuestion = "Move and commit? [y/N]";

    private const int LinksShown = 10;
    private const int BatchShown = 20;

    /// <summary>
    /// The spec section 6 prompt for one set: "Archive &lt;kind&gt; '&lt;name&gt;' in &lt;repo&gt; — N docs:",
    /// each move with its real target (a folder move ends in "/" and says "(whole folder)"),
    /// the inbound links that will break (the first ten, or "none"), "last commit &lt;age&gt; — not
    /// yet a candidate" when the set is not a candidate, then <see cref="DecisionsQuestion"/>.
    /// A refused plan is one line naming the refusal and asks nothing.
    /// </summary>
    public static IReadOnlyList<string> ArchivePrompt(ArchivePlan plan, DateTime? nowUtc = null)
    {
        var set = plan.Set;
        if (plan.Refusal != null)
            return [$"Cannot archive {SetName(set)} in {plan.Repo}: {plan.Refusal}"];

        var lines = new List<string> { $"Archive {SetName(set)} in {plan.Repo} — {DocCount(set.Docs.Count)}:" };
        foreach (var m in plan.Moves)
            lines.Add(m.IsDirectory ? $"  {m.FromRel}/ -> {m.ToRel}/  (whole folder)" : $"  {m.FromRel} -> {m.ToRel}");

        var links = plan.InboundLinks;
        var shown = links.Count == 0 ? "none" : string.Join(", ", links.Take(LinksShown))
            + (links.Count > LinksShown ? $" (+{links.Count - LinksShown} more)" : "");
        lines.Add($"Inbound links that will break (not rewritten): {shown}");

        if (!set.Candidate)
            lines.Add($"last commit {Age(set.LastCommitUtc, nowUtc ?? DateTime.UtcNow)} — not yet a candidate");
        lines.Add(DecisionsQuestion);
        return lines;
    }

    /// <summary>
    /// The one prompt for <c>docs archive candidates @repo</c>: the count of sets that will be
    /// archived (one commit each) and the first twenty with their target folders, then the
    /// refused sets (also the first twenty), which are skipped without asking, then the total
    /// of inbound links and <see cref="DecisionsQuestion"/>. When every plan is refused it
    /// lists the refusals and asks nothing.
    /// </summary>
    public static IReadOnlyList<string> BatchPrompt(IReadOnlyList<ArchivePlan> plans)
    {
        var ok = plans.Where(p => p.Refusal == null).ToList();
        var refused = plans.Where(p => p.Refusal != null).ToList();
        var repo = plans.Count > 0 ? plans[0].Repo : "";
        var lines = new List<string>();

        if (ok.Count > 0)
        {
            lines.Add($"Archive {ok.Count} candidate {(ok.Count == 1 ? "set" : "sets")} in {repo} — "
                + $"{DocCount(ok.Sum(p => p.Set.Docs.Count))}, one commit per set:");
            foreach (var p in ok.Take(BatchShown))
                lines.Add($"  {SetName(p.Set)}  {DocCount(p.Set.Docs.Count)}  -> {ArchiveFolder(p)}");
            if (ok.Count > BatchShown) lines.Add($"  … {ok.Count - BatchShown} more");
        }

        if (refused.Count > 0)
        {
            lines.Add($"Refused, skipped without asking ({refused.Count}):");
            foreach (var p in refused.Take(BatchShown))
                lines.Add($"  {SetName(p.Set)}: {p.Refusal}");
            if (refused.Count > BatchShown) lines.Add($"  … {refused.Count - BatchShown} more");
        }

        if (ok.Count > 0)
        {
            var links = ok.Sum(p => p.InboundLinks.Count);
            lines.Add($"Inbound links that will break (not rewritten): {(links == 0 ? "none" : links.ToString())}");
            lines.Add(DecisionsQuestion);
        }
        return lines;
    }

    /// <summary>
    /// What names a set in archive output: a feature's slug, a session doc's path (the docs of
    /// a series share one key), or a durable or unsorted doc's path.
    /// </summary>
    public static string SetLabel(DocSet set) =>
        set.Kind == DocKind.Session && set.Docs.Count > 0 ? set.Docs[0].RelPath : set.Key;

    // "feature 'x'" / "session 'docs/handoff/2026-08-14.md'".
    private static string SetName(DocSet set) => $"{set.Kind.ToString().ToLowerInvariant()} '{SetLabel(set)}'";

    private static string DocCount(int n) => n == 1 ? "1 doc" : $"{n} docs";

    // The folder directly under docs/archive/ (feature) or docs/archive/sessions/ (session)
    // that receives the set, read off its first move's target.
    private static string ArchiveFolder(ArchivePlan p)
    {
        if (p.Moves.Count == 0) return "?";
        var segments = p.Moves[0].ToRel.Split('/');
        var take = Math.Min(segments.Length, p.Set.Kind == DocKind.Session ? 4 : 3);
        return string.Join('/', segments.Take(take)) + "/";
    }

    /// <summary>
    /// A rough age: "&lt;1d" under a day, days under 60, months under two years, else years.
    /// "?" when the time is unknown.
    /// </summary>
    public static string Age(DateTime? whenUtc, DateTime nowUtc)
    {
        if (whenUtc is not { } when) return "?";
        var days = (int)Math.Floor((nowUtc - when).TotalDays);
        if (days < 1) return "<1d";
        if (days < 60) return $"{days}d";
        if (days < 730) return $"{days / 30}mo";
        return $"{days / 365}y";
    }

    private static string Row(string label, string text) => label.PadRight(LabelWidth) + text;

    private static void Capped(List<string> lines, IReadOnlyList<DocSet> sets, Func<DocSet, string> row,
        string repo, string group)
    {
        foreach (var set in sets.Take(RowsPerGroup))
            lines.Add(row(set));
        if (sets.Count > RowsPerGroup)
            lines.Add($"  … {sets.Count - RowsPerGroup} more (docs sort @{repo} {group})");
    }

    // "CONFLICT   docs/x.md tagged #feature=x in repo_architect, #durable in repo_reviewer; newest wins".
    // The path is repo-relative when the doc is in this sort, else the file name.
    private static string ConflictRow(RepoSort s, ManifestConflict c)
    {
        var rel = AllDocs(s).FirstOrDefault(d => SamePath(d.FullPath, c.FullPath))?.RelPath
                  ?? Path.GetFileName(c.FullPath);
        var tags = c.Entries.Select(e => $"{Tag(e.Tag)} in {SessionOf(e.Scratchpad)}");
        return Row("CONFLICT", $"{rel} tagged {string.Join(", ", tags)}; newest wins");
    }

    private static IEnumerable<DocFile> AllDocs(RepoSort s) =>
        s.Durable.Concat(s.Features.SelectMany(f => f.Docs)).Concat(s.Sessions.SelectMany(x => x.Docs))
            .Concat(s.Unsorted).Concat(s.Archived);

    private static bool SamePath(string a, string b) =>
        string.Equals(a.Replace('\\', '/'), b.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private static string Tag(ManifestTag tag) =>
        tag.Kind == DocKind.Feature ? $"#feature={tag.Slug}" : "#" + tag.Kind.ToString().ToLowerInvariant();

    // A scratchpad lives at logs/<session safe-name>/scratchpad.md; the folder names the session.
    private static string SessionOf(string scratchpad) =>
        Path.GetFileName(Path.GetDirectoryName(scratchpad)) is { Length: > 0 } name ? name : scratchpad;

    // A session doc's display name: its path without a leading "docs/" and without ".md".
    private static string ShortName(string rel)
    {
        var name = rel.StartsWith("docs/", StringComparison.OrdinalIgnoreCase) ? rel[5..] : rel;
        return name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? name[..^3] : name;
    }
}
