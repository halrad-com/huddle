using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Huddle;

/// <summary>
/// Document-log levels. The name IS the filter token and the badge — no opaque codes.
///   Output — human deliverables (specs, designs, reports, READMEs); declared by agents.
///            This is what plain `docs` shows by default.
///   Plans  — planning docs; declared by agents.
///   Churn  — git working-tree changes (source included); derived on demand, the noisy tier.
/// Order matters: a filter shows its level and everything below it.
/// </summary>
public enum DocLevel
{
    Output = 0,
    Plans = 1,
    Churn = 2
}

/// <summary>
/// One entry in the document log. Path is resolved and directly openable.
/// Timestamp is the newest-first sort key (null sorts last).
/// </summary>
public record DocumentEntry(
    string Title,
    string Path,
    string SourceSession,
    string Repo,
    DateTime? Timestamp,
    DocLevel Level,
    string? Note);

/// <summary>
/// Seam between the `docs` verb and the data. Scratchpad/git-backed today;
/// a virtual-storage implementation can replace it without touching the verb.
/// maxLevel bounds what is returned: asking for Output returns only Output;
/// asking for Churn returns Output+Plans+Churn.
/// </summary>
public interface IDocumentSource
{
    IReadOnlyList<DocumentEntry> GetDocuments(DocLevel maxLevel);
}

/// <summary>
/// Seam between the `open` verb and the act of opening. OS-shell today;
/// swappable for a virtual-storage opener later. Returns false on failure
/// (already logged via the supplied logger).
/// </summary>
public interface IDocumentOpener
{
    bool Open(string path, Action<string> log);
}

/// <summary>OS file-handler opener — same pattern as ConsoleUI.HandleShell.</summary>
public sealed class ShellDocumentOpener : IDocumentOpener
{
    public bool Open(string path, Action<string> log)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            log($"open: failed — {ex.Message}");
            return false;
        }
    }
}

/// <summary>One scratchpad's kind tag for one declared doc. Scratchpad is the scratchpad file's path.</summary>
public sealed record ManifestEntry(string FullPath, ManifestTag Tag, string Scratchpad, DateTime ScratchpadWrittenUtc);

/// <summary>One doc that several scratchpads tag differently. Entries are newest scratchpad first.</summary>
public sealed record ManifestConflict(string FullPath, IReadOnlyList<ManifestEntry> Entries);

/// <summary>
/// Parses the `## Documents` section of every logs/&lt;session&gt;/scratchpad.md and
/// returns Output / Plans entries. Reads scratchpad files DIRECTLY
/// (not via git), so gitignored artifacts still appear as long as the agent declared
/// them. This is the file-backed implementation, so filesystem access here is expected;
/// the seam is what keeps the VERB filesystem-free.
///
/// Line grammar inside the section:  - [Title](path) — optional note #output|#plans
///   * [Title](path) required; path is repo-relative or absolute.
///   * trailing "— note" optional (em dash or hyphen).
///   * #output / #plans level tag optional; if absent, level is inferred from the path
///     (under a /plans/ directory -> Plans, else Output). Legacy #docs/#p0/#p1 still recognized.
///   * #durable / #feature=&lt;slug&gt; / #session kind tag optional (document lifecycle,
///     spec 2026-12-05 section 4); read by ReadManifestTags, ignored by GetDocuments.
/// </summary>
public sealed class ScratchpadDocumentSource : IDocumentSource
{
    private readonly string _dataDir;
    private readonly IReadOnlyDictionary<string, SessionDefinition> _repos;
    private readonly Action<string> _log;

    // [Title](path)
    private static readonly Regex LinkRx = new(@"\[(?<title>.+?)\]\((?<path>.+?)\)", RegexOptions.Compiled);
    // Level tag: #output / #plans / #churn (the level names) or legacy #docs / #p0 / #p1 / #p2.
    private static readonly Regex TagRx =
        new(@"#(?<tok>output|docs|plans|churn|p[0-2])\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    // Kind tag: #durable / #session / #feature=<slug>.
    private static readonly Regex KindTagRx =
        new(@"#(durable|session|feature=(?<slug>[A-Za-z0-9._-]+))\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // One readable scratchpad: where it lives, who wrote it, and its lines.
    private sealed record Scratchpad(string Path, string RepoName, string SessionDisplay, string? RepoRoot, string[] Lines);

    public ScratchpadDocumentSource(string dataDir, IReadOnlyDictionary<string, SessionDefinition> repos, Action<string> log)
    {
        _dataDir = dataDir;
        _repos = repos;
        _log = log;
    }

    public IReadOnlyList<DocumentEntry> GetDocuments(DocLevel maxLevel)
    {
        var results = new List<DocumentEntry>();
        var parsed = 0;
        var archivedCount = 0;
        foreach (var sp in ReadScratchpads())
        {
            foreach (var (title, rawPath, declaredNote, level, _) in ParseDocumentsSection(sp.Lines))
            {
                if (level > maxLevel) continue;          // e.g. maxLevel==Output drops Plans
                if (level == DocLevel.Churn) continue;    // scratchpad source never yields Churn

                var resolved = Resolve(sp, rawPath);
                var note = declaredNote;
                // A declared doc that was archived follows its file: the entry points at the
                // archived copy, so the bare list hides it and `docs archived` shows it. The
                // scratchpad keeps its old path; huddle never edits a session's scratchpad.
                var archived = sp.RepoRoot == null ? null : ArchivedLocation(sp.RepoRoot, resolved, _log);
                if (archived != null)
                {
                    var rel = Path.GetRelativePath(sp.RepoRoot!, archived).Replace('\\', '/');
                    note = note == null ? $"(archived → {rel})" : $"(archived → {rel}) {note}";
                    resolved = archived;
                    archivedCount++;
                }
                // A declared doc that no longer exists has no date: it sorts last, the way a
                // missing repo doc does. Falling back to the scratchpad's mtime made every dead
                // entry look freshly written each time its session checkpointed.
                DateTime? ts;
                try { ts = File.Exists(resolved) ? File.GetLastWriteTime(resolved) : null; }
                catch { ts = null; }

                results.Add(new DocumentEntry(title, resolved, sp.SessionDisplay, sp.RepoName, ts, level, note));
            }
            parsed++;
        }

        _log($"docs: parsed {parsed} scratchpad(s), {results.Count} declared entr(y/ies) at <= {maxLevel}, {archivedCount} found in docs/archive/");
        return results;
    }

    /// <summary>
    /// Where a declared doc went when it was archived, or null. Null when the declared file
    /// still exists, when it is not under <paramref name="repoRoot"/>, or when no archived copy
    /// is on disk. A doc under docs/ is looked for at <c>docs/archive/*/&lt;path below docs/&gt;</c>
    /// (the path may hold folders, which covers a feature subfolder moved whole); a root-level
    /// doc at <c>docs/archive/*/&lt;path&gt;</c>; any doc at <c>docs/archive/sessions/*/&lt;filename&gt;</c>.
    /// The feature lookup skips the sessions folder. Several candidates: the newest by
    /// LastWriteTimeUtc wins, and the tie is logged. Found on disk, not through INDEX.md.
    /// </summary>
    public static string? ArchivedLocation(string repoRoot, string declaredFullPath, Action<string>? log = null)
    {
        string root, full;
        try
        {
            root = Path.GetFullPath(repoRoot);
            full = Path.GetFullPath(declaredFullPath);
        }
        catch (Exception ex)
        {
            log?.Invoke($"docs: archived lookup skipped for {declaredFullPath} ({ex.Message})");
            return null;
        }
        if (File.Exists(full)) return null;

        var rel = Path.GetRelativePath(root, full).Replace('\\', '/');
        if (rel == "." || rel == ".." || rel.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(rel))
            return null;                                       // not under this repo
        if (rel.StartsWith("docs/archive/", StringComparison.OrdinalIgnoreCase))
            return null;                                       // already an archive path

        var belowDocs = rel.StartsWith("docs/", StringComparison.OrdinalIgnoreCase) ? rel[5..] : rel;
        var fileName = Path.GetFileName(rel);
        var archiveDir = Path.Combine(root, "docs", "archive");
        if (!Directory.Exists(archiveDir)) return null;

        var candidates = new List<string>();
        foreach (var folder in SubDirectories(archiveDir, log))
        {
            if (Path.GetFileName(folder).Equals("sessions", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var series in SubDirectories(folder, log))
                {
                    var session = Path.Combine(series, fileName);
                    if (File.Exists(session)) candidates.Add(Path.GetFullPath(session));
                }
                continue;
            }
            var feature = Path.Combine(folder, belowDocs);
            if (File.Exists(feature)) candidates.Add(Path.GetFullPath(feature));
        }

        if (candidates.Count == 0) return null;
        var chosen = candidates.OrderByDescending(File.GetLastWriteTimeUtc).First();
        if (candidates.Count > 1)
            log?.Invoke($"docs: {candidates.Count} archived candidates for {rel}: {string.Join(", ", candidates)}; newest wins ({chosen})");
        return chosen;
    }

    // The folders directly under dir. A failure is logged and yields none.
    private static IEnumerable<string> SubDirectories(string dir, Action<string>? log)
    {
        try { return Directory.EnumerateDirectories(dir).ToList(); }
        catch (Exception ex)
        {
            log?.Invoke($"docs: could not list {dir} for archived lookup ({ex.Message})");
            return [];
        }
    }

    /// <summary>
    /// The kind tag (#durable, #feature=slug, #session) each declared doc carries, keyed by
    /// Path.GetFullPath of the resolved path (case-insensitive), so every way of writing a
    /// path lands on one key. Within one scratchpad the last declaration wins (a later
    /// checkpoint restates the doc). When several scratchpads tag one doc differently, the
    /// newest scratchpad by LastWriteTimeUtc wins in Tags, and every scratchpad's entry is
    /// reported in Conflicts, newest first.
    /// </summary>
    public (IReadOnlyDictionary<string, ManifestTag> Tags, IReadOnlyList<ManifestConflict> Conflicts) ReadManifestTags()
    {
        var byPath = new Dictionary<string, List<ManifestEntry>>(StringComparer.OrdinalIgnoreCase);
        var parsed = 0;
        foreach (var sp in ReadScratchpads())
        {
            DateTime written;
            try { written = File.GetLastWriteTimeUtc(sp.Path); }
            catch { continue; }

            var mine = new Dictionary<string, ManifestTag>(StringComparer.OrdinalIgnoreCase);
            foreach (var (_, rawPath, _, _, kind) in ParseDocumentsSection(sp.Lines))
            {
                if (kind == null) continue;
                string full;
                try { full = Path.GetFullPath(Resolve(sp, rawPath)); }
                catch { continue; }
                mine[full] = kind;
            }

            foreach (var (full, tag) in mine)
            {
                if (!byPath.TryGetValue(full, out var entries)) byPath[full] = entries = [];
                entries.Add(new ManifestEntry(full, tag, sp.Path, written));
            }
            parsed++;
        }

        var tags = new Dictionary<string, ManifestTag>(StringComparer.OrdinalIgnoreCase);
        var conflicts = new List<ManifestConflict>();
        foreach (var (full, entries) in byPath)
        {
            var ordered = entries
                .OrderByDescending(e => e.ScratchpadWrittenUtc)
                .ThenBy(e => e.Scratchpad, StringComparer.OrdinalIgnoreCase)
                .ToList();
            tags[full] = ordered[0].Tag;
            if (ordered.Select(e => e.Tag).Distinct().Count() > 1)
            {
                conflicts.Add(new ManifestConflict(full, ordered));
                _log($"docs: manifest conflict for {full}: {string.Join(", ", ordered.Select(e => $"{Describe(e.Tag)} in {e.Scratchpad}"))}; newest wins ({Describe(ordered[0].Tag)})");
            }
        }

        _log($"docs: manifest tags from {parsed} scratchpad(s): {tags.Count} tagged doc(s), {conflicts.Count} conflict(s)");
        return (tags, conflicts);
    }

    /// <summary>
    /// The kind tag in the text after a `## Documents` link, or null when there is none.
    /// A #feature slug is stored lowercased. The first kind tag on the line wins.
    /// </summary>
    public static ManifestTag? ParseKindTag(string remainder)
    {
        var m = KindTagRx.Match(remainder);
        if (!m.Success) return null;
        var slug = m.Groups["slug"];
        if (slug.Success) return new ManifestTag(DocKind.Feature, slug.Value.ToLowerInvariant());
        return m.Groups[1].Value.Equals("durable", StringComparison.OrdinalIgnoreCase)
            ? new ManifestTag(DocKind.Durable, null)
            : new ManifestTag(DocKind.Session, null);
    }

    private static string Describe(ManifestTag tag) =>
        tag.Kind == DocKind.Feature ? $"#feature={tag.Slug}" : "#" + tag.Kind.ToString().ToLowerInvariant();

    // Every readable logs/<session>/scratchpad.md, with the repo its session belongs to.
    // An unreadable scratchpad is skipped.
    private IEnumerable<Scratchpad> ReadScratchpads()
    {
        if (!Directory.Exists(_dataDir)) yield break;

        foreach (var scratchpad in Directory.GetFiles(_dataDir, "scratchpad.md", SearchOption.AllDirectories))
        {
            string[] lines;
            try { lines = File.ReadAllLines(scratchpad); }
            catch { continue; }

            // Session safe-name is the immediate parent directory name (e.g. "huddle_architect-2").
            var safeName = new DirectoryInfo(Path.GetDirectoryName(scratchpad)!).Name;
            var (repoName, sessionDisplay) = SplitSafeName(safeName);
            var repoRoot = _repos.TryGetValue(repoName, out var def) ? def.Root : null;
            yield return new Scratchpad(scratchpad, repoName, sessionDisplay, repoRoot, lines);
        }
    }

    private static string Resolve(Scratchpad sp, string rawPath) =>
        ResolvePath(rawPath, sp.RepoRoot, Path.GetDirectoryName(sp.Path));

    /// <summary>Yields (title, path, note, level, kind) for each bullet in the `## Documents` section.</summary>
    private static IEnumerable<(string title, string path, string? note, DocLevel level, ManifestTag? kind)> ParseDocumentsSection(string[] lines)
    {
        var inSection = false;
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("## Documents", StringComparison.OrdinalIgnoreCase))
            {
                inSection = true;
                continue;
            }
            if (!inSection) continue;
            // A heading ends the CURRENT section but not the scan — a scratchpad
            // accumulates one `## Documents` section per checkpoint, and every one of
            // them must be read (the old `yield break` stopped at the first, so any doc
            // declared in a later section was silently invisible). The next
            // `## Documents` re-enters via the check above.
            if (trimmed.StartsWith("##")) { inSection = false; continue; }
            if (!trimmed.StartsWith("- ")) continue;

            var link = LinkRx.Match(trimmed);
            if (!link.Success) continue;                         // malformed bullet -> skip

            var title = link.Groups["title"].Value.Trim();
            var path = link.Groups["path"].Value.Trim();
            var remainder = trimmed[(link.Index + link.Length)..];

            // Level: explicit tag wins, else infer from path.
            DocLevel level;
            var tag = TagRx.Match(remainder);
            if (tag.Success)
                level = TokenToLevel(tag.Groups["tok"].Value);
            else
                level = InferLevel(path);

            // Note: remainder with level and kind tags stripped, leading em dash / hyphen / space removed.
            var note = KindTagRx.Replace(TagRx.Replace(remainder, ""), "").Trim().TrimStart('—', '-', ' ').Trim();
            yield return (title, path, string.IsNullOrWhiteSpace(note) ? null : note, level, ParseKindTag(remainder));
        }
    }

    private static DocLevel InferLevel(string path)
    {
        var p = path.Replace('\\', '/');
        return p.Contains("/plans/", StringComparison.OrdinalIgnoreCase) ? DocLevel.Plans : DocLevel.Output;
    }

    // Map a level tag token (#output/#plans/#churn or legacy #docs/#p0/#p1/#p2) to its level.
    private static DocLevel TokenToLevel(string tok) => tok.ToLowerInvariant() switch
    {
        "plans" or "p1" => DocLevel.Plans,
        "churn" or "p2" => DocLevel.Churn,
        _ => DocLevel.Output,   // "output" / "docs" / "p0" / anything else
    };

    // Resolve a declared doc path to an absolute path. Absolute paths pass through. A relative
    // path is resolved against the SCRATCHPAD'S directory first — a markdown link is
    // conventionally relative to the file that contains it, and agents write links that way —
    // then against the repo root (huddle's documented convention); whichever actually resolves
    // to a file on disk wins. If neither exists, fall back to the repo-root resolution so the
    // entry still shows a best-effort path (previous behavior).
    private static string ResolvePath(string rawPath, string? repoRoot, string? scratchpadDir)
    {
        if (Path.IsPathRooted(rawPath)) return rawPath;

        var scratchResolved = TryCombine(scratchpadDir, rawPath);
        var repoResolved = TryCombine(repoRoot, rawPath);

        if (scratchResolved != null && File.Exists(scratchResolved)) return scratchResolved;
        if (repoResolved != null && File.Exists(repoResolved)) return repoResolved;
        return repoResolved ?? scratchResolved ?? rawPath;
    }

    private static string? TryCombine(string? baseDir, string rawPath)
    {
        if (string.IsNullOrEmpty(baseDir)) return null;
        try { return Path.GetFullPath(Path.Combine(baseDir, rawPath)); }
        catch { return null; }
    }

    /// <summary>
    /// safe-name is InstanceId.Replace(':','_') i.e. "repo_persona". Repo names in
    /// huddle config contain no underscores, so split on the first underscore: left is
    /// the repo, the rejoined remainder (with ':' restored) is the display id.
    /// </summary>
    public static (string repo, string display) SplitSafeName(string safeName)
    {
        var i = safeName.IndexOf('_');
        if (i <= 0) return (safeName, safeName);
        var repo = safeName[..i];
        var persona = safeName[(i + 1)..];
        return (repo, $"{repo}:{persona}");
    }
}

/// <summary>
/// Churn: files dirty in each registered repo's working tree (source code included).
/// Queried only when maxLevel >= Churn, so the default `docs` path never shells git. Uses
/// the existing GitHelper (git CLI) — no new dependency. Gitignored files are not reported
/// by git, which is correct for this tier. Binaries and build output are filtered out so
/// the list stays human-readable.
/// </summary>
public sealed class GitChurnSource : IDocumentSource
{
    private readonly IReadOnlyDictionary<string, SessionDefinition> _repos;
    private readonly Action<string> _log;

    // Build-output / dependency directories — never interesting as "changed documents".
    private static readonly string[] NoiseDirs = { "bin/", "obj/", "publish/", "node_modules/", ".vs/", ".git/" };

    // Binary / non-text extensions — noise in a changed-files view.
    private static readonly HashSet<string> BinaryExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".pdb", ".bin", ".obj", ".o", ".lib", ".so", ".dylib", ".a",
        ".class", ".jar", ".nupkg", ".snupkg", ".zip", ".7z", ".gz", ".tar", ".rar",
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".webp", ".icns",
        ".pdf", ".mp3", ".mp4", ".mov", ".wav", ".woff", ".woff2", ".ttf", ".otf", ".eot",
        ".wasm", ".msix", ".appx", ".cer", ".pfx", ".snk", ".dat", ".cache",
    };

    public GitChurnSource(IReadOnlyDictionary<string, SessionDefinition> repos, Action<string> log)
    {
        _repos = repos;
        _log = log;
    }

    public IReadOnlyList<DocumentEntry> GetDocuments(DocLevel maxLevel)
    {
        var results = new List<DocumentEntry>();
        if (maxLevel < DocLevel.Churn) return results;

        var skipped = 0;
        foreach (var (repoName, def) in _repos)
        {
            var dirty = GitHelper.StatusDirty(def.Root);   // repo-relative, forward slashes
            foreach (var rel in dirty)
            {
                if (IsNoise(rel)) { skipped++; continue; }

                var full = Path.GetFullPath(Path.Combine(def.Root, rel));
                DateTime? ts;
                try { ts = File.Exists(full) ? File.GetLastWriteTime(full) : (DateTime?)null; }
                catch { ts = null; }

                results.Add(new DocumentEntry(
                    Title: Path.GetFileName(rel),
                    Path: full,
                    SourceSession: "(working tree)",
                    Repo: repoName,
                    Timestamp: ts,
                    Level: DocLevel.Churn,
                    Note: rel));
            }
        }

        _log($"docs: churn contributed {results.Count} file(s) across {_repos.Count} repo(s) ({skipped} binary/build skipped)");
        return results;
    }

    // Build output, dependency dirs, and binary file types are noise in a changed-docs view.
    private static bool IsNoise(string rel)
    {
        var p = rel.Replace('\\', '/');
        foreach (var dir in NoiseDirs)
            if (p.StartsWith(dir, StringComparison.OrdinalIgnoreCase) ||
                p.Contains("/" + dir, StringComparison.OrdinalIgnoreCase))
                return true;
        return BinaryExts.Contains(Path.GetExtension(p));
    }
}

/// <summary>
/// Auto-discovery (B015): surfaces human docs even when no one declared them.
///
/// Discovery is broad; the bare-list curation lives in the VERB (HandleDocs):
///   * The huddle "home" repo gets a FULL scan — top-level `*.md` (README, DESIGN, …)
///     plus `docs/**/*.md`. Huddle's specs/plans ARE the orchestration record.
///   * Every OTHER registered repo's full `docs/**` tree is discovered too, so any
///     folder is filterable (`docs &lt;folder&gt;`, `docs -1w`). To keep the quiet default,
///     the verb shows cross-repo auto docs in the BARE listing only under the
///     `reference/` tier; any filter (folder or time window) searches the full set.
///
/// Yields Output / Plans (anything under a /plans/ directory). On-demand, like every
/// source; it only reads when the verb runs. Declared entries win on dedupe (this source
/// is listed AFTER ScratchpadDocumentSource in the composite), so a doc that is both
/// declared and on disk shows once, with the agent's richer title/level.
/// </summary>
public sealed class FilesystemDocSource : IDocumentSource
{
    private readonly string _huddleRoot;
    private readonly IReadOnlyDictionary<string, SessionDefinition> _repos;
    private readonly Action<string> _log;

    // First markdown H1 (# Title) — used as the display title when present.
    private static readonly Regex H1Rx = new(@"^#\s+(?<t>.+?)\s*$", RegexOptions.Compiled);

    public FilesystemDocSource(string huddleRoot, IReadOnlyDictionary<string, SessionDefinition> repos, Action<string> log)
    {
        _huddleRoot = huddleRoot;
        _repos = repos;
        _log = log;
    }

    public IReadOnlyList<DocumentEntry> GetDocuments(DocLevel maxLevel)
    {
        var results = new List<DocumentEntry>();

        // Home repo (huddle): top-level *.md + docs/**, across its worktrees.
        if (!string.IsNullOrEmpty(_huddleRoot) && Directory.Exists(_huddleRoot))
            DiscoverRepo("huddle", _huddleRoot, includeTopLevel: true, maxLevel, results);

        // Every other registered repo: full docs/** so any folder is filterable
        // (docs <folder>, docs -1w). The VERB keeps the BARE listing quiet — it shows
        // cross-repo auto docs only under the reference tier unless a filter is set.
        var huddleFull = NormDir(_huddleRoot);
        foreach (var (repoName, def) in _repos)
        {
            if (string.IsNullOrEmpty(def.Root) || NormDir(def.Root) == huddleFull) continue;  // home repo done above
            DiscoverRepo(repoName, def.Root, includeTopLevel: false, maxLevel, results);
        }

        _log($"docs: auto-discovered {results.Count} repo doc(s) at <= {maxLevel}");
        return results;
    }

    // Discover one registered repo's docs across ALL its git worktrees, main-canonical.
    // A doc authored on a feature branch lives only in a linked worktree until it merges;
    // walking worktrees surfaces it pre-merge. The same repo-relative doc from a linked
    // worktree is suppressed once the main worktree has it (post-merge) — dedupe is by
    // repo-relative path, main worktree first (GitWorktrees.ForRepo orders it so), so
    // trunk wins and the doc never double-lists during the overlap window. A linked
    // worktree's own docs are tagged with the branch they live on.
    private void DiscoverRepo(string repoName, string registeredRoot, bool includeTopLevel,
        DocLevel maxLevel, List<DocumentEntry> results)
    {
        var seenRel = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var wt in GitWorktrees.ForRepo(registeredRoot))   // main first
        {
            if (!Directory.Exists(wt.Root)) continue;
            // Resilient walk: a concurrently written file or a created/removed/reparse-point
            // subdir skips only that item, never the whole repo (see SafeEnumerateMarkdown).
            var files = new List<string>();
            if (includeTopLevel)
                files.AddRange(SafeEnumerateMarkdown(wt.Root, recurse: false, _log));
            var docsDir = Path.Combine(wt.Root, "docs");
            if (Directory.Exists(docsDir))
                files.AddRange(SafeEnumerateMarkdown(docsDir, recurse: true, _log));

            foreach (var file in files)
            {
                var rel = RelUnder(wt.Root, file);
                if (!seenRel.Add(rel)) continue;   // main-canonical: an earlier worktree already has it
                AddFile(file, repoName, wt.IsMain ? null : wt.Branch, maxLevel, results);
            }
        }
    }

    // Repo-relative path (forward slashes) — the doc's identity for main-canonical dedupe.
    private static string RelUnder(string baseDir, string file)
    {
        try { return Path.GetRelativePath(baseDir, file).Replace('\\', '/'); }
        catch { return file; }
    }

    // Resilient recursive *.md enumeration. Directory.GetFiles(..., AllDirectories) walks the
    // whole tree in one call and THROWS if a subdirectory is removed/renamed mid-walk (common
    // while another session is actively writing docs) or points at a broken reparse target —
    // and the call sites dropped an ENTIRE repo's docs for that run, so a doc on disk could
    // vanish from one `docs` invocation and reappear on the next. Walk manually, per-directory,
    // so a transient failure skips only the offending directory; reparse points (junctions /
    // symlinks) are skipped to avoid cycles. Shared with DocInventory, which walks the same set.
    // A subdirectory for which skipDir (given its full path) returns true is never entered.
    public static List<string> SafeEnumerateMarkdown(string root, bool recurse, Action<string> log, Func<string, bool>? skipDir = null)
    {
        var results = new List<string>();
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            var files = RetryDir(() => Directory.GetFiles(dir, "*.md", SearchOption.TopDirectoryOnly), dir, log);
            if (files != null) results.AddRange(files);
            if (!recurse) continue;

            var subs = RetryDir(() => Directory.GetDirectories(dir), dir, log);
            if (subs == null) continue;
            foreach (var sub in subs)
            {
                try { if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue; }
                catch { continue; }   // vanished mid-walk — skip
                if (skipDir != null && skipDir(sub)) continue;
                stack.Push(sub);
            }
        }
        return results;
    }

    // Run a directory query, briefly retrying a transient failure, then giving up on THIS
    // directory only (returns null) instead of letting the exception abort the whole scan.
    // A give-up is LOGGED (not silent) so a skipped directory is visible in huddle.log.
    private static string[]? RetryDir(Func<string[]> query, string dir, Action<string> log)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try { return query(); }
            catch (Exception ex) { last = ex; if (attempt < 2) System.Threading.Thread.Sleep(15); }
        }
        log($"docs: skipped unreadable directory after retries — {dir} ({last?.Message})");
        return null;
    }

    // branch != null tags the entry as living on a linked (feature-branch) worktree, so
    // the listing shows "(repo@branch)" and the operator can tell pre- from post-merge.
    // Note stays "auto" either way — curation (IsCuratedOut) keys on that, unchanged.
    private void AddFile(string file, string repoName, string? branch, DocLevel maxLevel, List<DocumentEntry> results)
    {
        var level = InferLevel(file);
        if (level > maxLevel) return;

        DateTime? ts;
        try { ts = File.GetLastWriteTime(file); } catch { ts = null; }

        results.Add(new DocumentEntry(
            Title: TitleOf(file),
            Path: Path.GetFullPath(file),
            SourceSession: branch == null ? $"({repoName})" : $"({repoName}@{branch})",
            Repo: repoName,
            Timestamp: ts,
            Level: level,
            Note: "auto"));
    }

    // Full path, trailing-slash- and case-normalized — for comparing repo roots.
    private static string NormDir(string? dir)
    {
        if (string.IsNullOrEmpty(dir)) return "";
        try { return Path.GetFullPath(dir).TrimEnd('\\', '/').ToLowerInvariant(); }
        catch { return dir.ToLowerInvariant(); }
    }

    private static DocLevel InferLevel(string path)
    {
        var p = path.Replace('\\', '/');
        return p.Contains("/plans/", StringComparison.OrdinalIgnoreCase) ? DocLevel.Plans : DocLevel.Output;
    }

    // First H1 within 20 lines, else the file name. Shared with DocInventory.
    public static string TitleOf(string file)
    {
        try
        {
            foreach (var line in File.ReadLines(file).Take(20))
            {
                var m = H1Rx.Match(line.TrimStart());
                if (m.Success) return m.Groups["t"].Value.Trim();
            }
        }
        catch { /* fall through to filename */ }
        return Path.GetFileNameWithoutExtension(file);
    }
}

/// <summary>
/// Merges child sources, de-duplicates by resolved path (first source wins — so declared
/// entries beat auto-discovered ones), filters to entries at &lt;= maxLevel, and sorts
/// newest-first (entries with no timestamp sort last). The verb talks only to this.
/// </summary>
public sealed class CompositeDocumentSource : IDocumentSource
{
    private readonly IReadOnlyList<IDocumentSource> _sources;

    public CompositeDocumentSource(params IDocumentSource[] sources) => _sources = sources;

    public IReadOnlyList<DocumentEntry> GetDocuments(DocLevel maxLevel)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var merged = new List<DocumentEntry>();
        foreach (var source in _sources)
        {
            foreach (var e in source.GetDocuments(maxLevel))
            {
                if (e.Level > maxLevel) continue;
                if (!seen.Add(NormalizePath(e.Path))) continue;   // first source wins
                merged.Add(e);
            }
        }
        return merged
            .OrderByDescending(e => e.Timestamp ?? DateTime.MinValue)
            .ToList();
    }

    private static string NormalizePath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return path; }
    }
}
