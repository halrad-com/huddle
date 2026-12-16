namespace Huddle;

/// <summary>
/// A feature set (every doc sharing a slug) or one session doc (Key = its series key, so the
/// docs of a series are several sets sharing a Key). <see cref="LastCommitUtc"/> is the newest
/// of its docs. <see cref="SupersededBy"/> is set only on a session doc older than its series'
/// current doc (the newest main-worktree doc; branch-only docs never count), and names that
/// doc's RelPath. A candidate has a null
/// <see cref="NotCandidateBecause"/>.
/// </summary>
public sealed record DocSet(string Key, DocKind Kind, IReadOnlyList<DocFile> Docs, DateTime? LastCommitUtc,
                            string? SupersededBy, bool Candidate, string? NotCandidateBecause);

/// <summary>
/// One repo's docs sorted for the lifecycle. <see cref="Features"/> is newest set first;
/// <see cref="Sessions"/> is ordered by series key, the newest doc of each series first.
/// Durable, unsorted and archived docs are plain lists and never candidates.
/// <see cref="Total"/> counts every input doc.
/// </summary>
public sealed record RepoSort(string Repo, IReadOnlyList<DocFile> Durable, IReadOnlyList<DocSet> Features,
                              IReadOnlyList<DocSet> Sessions, IReadOnlyList<DocFile> Unsorted,
                              IReadOnlyList<DocFile> Archived, int Total);

/// <summary>
/// Pure grouper for the document lifecycle (spec 2026-12-05, sections 4 and 5). Sets are
/// atomic: one untracked, dirty, branch-only or claimed doc keeps its whole set out. A set
/// is then a candidate when it is superseded or its last commit is older than
/// <c>docArchiveDays</c>; 0 disables archive suggestions entirely.
/// </summary>
public static class DocSort
{
    // The per-doc reasons that keep a whole set out; DocArchiver refuses a set with the same words.
    public const string ReasonUntracked = "untracked";
    public const string ReasonDirty = "uncommitted changes";
    public const string ReasonBranchOnly = "branch-only";
    public const string ReasonClaimed = "claimed by a live session";

    /// <summary>
    /// The first per-doc reason that applies to any of <paramref name="docs"/>, in the spec's
    /// order (untracked, uncommitted, branch-only, claimed), or null when none does.
    /// </summary>
    public static string? DocReason(IEnumerable<DocFile> docs)
    {
        var list = docs as IReadOnlyCollection<DocFile> ?? docs.ToList();
        if (list.Any(d => !d.Tracked)) return ReasonUntracked;
        if (list.Any(d => d.Dirty)) return ReasonDirty;
        if (list.Any(d => d.Branch != null)) return ReasonBranchOnly;
        if (list.Any(d => d.Claimed)) return ReasonClaimed;
        return null;
    }

    public static RepoSort Build(string repo, IReadOnlyList<DocFile> files, DateTime nowUtc, int archiveDays)
    {
        List<DocFile> Of(DocKind kind) => files.Where(f => f.Class.Kind == kind).ToList();

        var features = Of(DocKind.Feature)
            .GroupBy(f => f.Class.Slug ?? "", StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var docs = g.ToList();
                var last = docs.Max(d => d.LastCommitUtc);
                return Judge(g.Key, DocKind.Feature, docs, last, null, nowUtc, archiveDays);
            })
            .OrderByDescending(s => s.LastCommitUtc).ThenBy(s => s.Key, StringComparer.Ordinal)
            .ToList();

        var sessions = new List<DocSet>();
        foreach (var series in Of(DocKind.Session)
                     .GroupBy(f => f.Class.Series ?? "", StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            // Newest first; RelPath order first so the result does not depend on input order.
            var docs = series.OrderBy(d => d.RelPath, StringComparer.Ordinal).ToList();
            docs.Sort((a, b) => Newer(b, a));
            // Branch-only docs are pre-merge: they never decide which main doc is current.
            var current = docs.FirstOrDefault(d => d.Branch == null);
            foreach (var doc in docs)
            {
                var supersededBy = current != null && !ReferenceEquals(doc, current) && Newer(current, doc) > 0
                    ? current.RelPath : null;
                sessions.Add(Judge(series.Key, DocKind.Session, [doc], doc.LastCommitUtc, supersededBy, nowUtc, archiveDays));
            }
        }

        return new RepoSort(repo, Of(DocKind.Durable), features, sessions,
            Of(DocKind.Unsorted), Of(DocKind.Archived), files.Count);
    }

    /// <summary>Candidate feature sets then candidate session docs, each oldest first.</summary>
    public static IReadOnlyList<DocSet> Candidates(RepoSort sort)
    {
        static IEnumerable<DocSet> Oldest(IEnumerable<DocSet> sets) => sets.Where(s => s.Candidate)
            .OrderBy(s => s.LastCommitUtc).ThenBy(s => s.Key, StringComparer.Ordinal)
            .ThenBy(s => s.Docs[0].RelPath, StringComparer.Ordinal);

        return Oldest(sort.Features).Concat(Oldest(sort.Sessions)).ToList();
    }

    // Compares two docs of one series: the date in the name when both have one, else (or on
    // an equal date) the last commit, then RelPath so ties resolve the same way every time.
    private static int Newer(DocFile a, DocFile b)
    {
        var (da, db) = (DocClassifier.SeriesDate(a.RelPath), DocClassifier.SeriesDate(b.RelPath));
        if (da != null && db != null && da != db) return da.Value.CompareTo(db.Value);
        var byCommit = Nullable.Compare(a.LastCommitUtc, b.LastCommitUtc);
        return byCommit != 0 ? byCommit : string.CompareOrdinal(a.RelPath, b.RelPath);
    }

    private static DocSet Judge(string key, DocKind kind, List<DocFile> docs, DateTime? last,
        string? supersededBy, DateTime nowUtc, int archiveDays)
    {
        var why = Reason(docs, last, supersededBy, nowUtc, archiveDays);
        return new DocSet(key, kind, docs, last, supersededBy, why == null, why);
    }

    // The first reason that applies, in the spec's order; null means a candidate.
    private static string? Reason(List<DocFile> docs, DateTime? last, string? supersededBy, DateTime nowUtc, int archiveDays)
    {
        if (DocReason(docs) is { } blocked) return blocked;
        if (archiveDays <= 0) return "archiving disabled (docArchiveDays = 0)";
        if (supersededBy != null) return null;
        if (last is { } t && (nowUtc - t).TotalDays > archiveDays) return null;
        var days = last is { } l ? ((int)Math.Floor((nowUtc - l).TotalDays)).ToString() : "?";
        return $"active (last commit {days}d)";
    }
}
