using System.Text;

namespace Huddle;

/// <summary>Runs git with a raw argument string from <paramref name="cwd"/>. Injected so tests can count calls.</summary>
public delegate (bool ok, string stdout, string stderr) GitRunner(string cwd, string args);

/// <summary>
/// The git facts for one worktree's docs, from three batched calls. Keys are relative to the
/// directory the calls ran in, with forward slashes, compared case-insensitively.
/// </summary>
public sealed record GitDocFacts(IReadOnlyDictionary<string, DateTime> LastCommitUtc,
                                 IReadOnlySet<string> Untracked, IReadOnlySet<string> Modified);

/// <summary>
/// One markdown doc of a registered repo. <see cref="LastCommitUtc"/> is the last commit
/// touching it, or its file mtime (UTC) when it has no commit. <see cref="Branch"/> is null
/// for a doc in the main worktree; non-null marks a branch-only doc in a linked worktree.
/// </summary>
public sealed record DocFile(string Repo, string RelPath, string FullPath, string Title, DocClass Class,
                             DateTime? LastCommitUtc, bool Tracked, bool Dirty, string? Branch, bool Claimed);

/// <summary>
/// Inventories one registered repo's docs (spec 2026-12-05, section 4 "Scope of the scan"):
/// the main worktree's <c>docs/**/*.md</c> plus root <c>*.md</c>, walked once, plus each
/// linked worktree's docs that the main worktree lacks. Every doc is classified by
/// <see cref="DocClassifier"/>; git facts come from three batched calls per worktree, never
/// one call per file. A linked worktree is asked only when it contributes a branch-only doc.
/// </summary>
public static class DocInventory
{
    public const int GitTimeoutMs = 30_000;

    private const int FrontMatterChars = 4096;

    private const string LogArgs = "-c core.quotepath=off log --relative --format=%ct --name-only -- docs \":(glob)*.md\"";
    private const string UntrackedArgs = "-c core.quotepath=off ls-files --others --exclude-standard -- docs \":(glob)*.md\"";
    private const string ModifiedArgs = "-c core.quotepath=off diff --name-only --relative HEAD -- docs \":(glob)*.md\"";

    /// <summary>
    /// The three git calls, run from <paramref name="root"/>. A failed call yields an empty
    /// part (a non-git dir, or a repo with no commits, just has no facts). Never throws.
    /// </summary>
    public static GitDocFacts ReadGitFacts(string root, GitRunner git, Action<string>? log = null)
    {
        var lastCommit = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        var (logOk, logOut, logErr) = Call(git, root, LogArgs);
        if (logOk)
        {
            // Newest first: a line of digits sets the current commit time, and the first time
            // a path appears records its last commit.
            DateTime? current = null;
            foreach (var line in Lines(logOut))
            {
                if (line.All(char.IsAsciiDigit))
                    current = long.TryParse(line, out var secs) ? DateTimeOffset.FromUnixTimeSeconds(secs).UtcDateTime : null;
                else if (current != null)
                    lastCommit.TryAdd(line, current.Value);
            }
        }
        else log?.Invoke($"docs: inventory git log failed in {root} — {FirstLine(logErr)}");

        var untracked = PathSet(git, root, UntrackedArgs, "ls-files", log);
        var modified = PathSet(git, root, ModifiedArgs, "diff", log);
        return new GitDocFacts(lastCommit, untracked, modified);
    }

    /// <summary>
    /// Walk and classify one registered repo's docs. <paramref name="manifest"/> is
    /// <c>ScratchpadDocumentSource.ReadManifestTags().Tags</c> (keyed by full path);
    /// <paramref name="claimedRel"/> holds root-relative paths claimed by live sessions.
    /// </summary>
    public static List<DocFile> Scan(string repo, string registeredRoot,
        IReadOnlyDictionary<string, ManifestTag> manifest, IReadOnlySet<string> claimedRel,
        Action<string> log, GitRunner? git = null)
    {
        git ??= (cwd, a) => GitHelper.RunRaw(cwd, a, GitTimeoutMs);
        var claimed = new HashSet<string>(claimedRel.Select(Slashes), StringComparer.OrdinalIgnoreCase);
        var seenRel = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<DocFile>();

        foreach (var wt in GitWorktrees.ForRepo(registeredRoot))   // main first
        {
            if (!Directory.Exists(wt.Root)) continue;

            // Main-canonical: a linked worktree contributes only paths no earlier worktree has.
            var files = new List<(string Full, string Rel)>();
            foreach (var file in Walk(wt.Root, log))
            {
                var rel = Slashes(Path.GetRelativePath(wt.Root, file));
                if (seenRel.Add(rel)) files.Add((Path.GetFullPath(file), rel));
            }
            if (files.Count == 0) continue;

            var branch = wt.IsMain ? null : wt.Branch ?? "(detached)";
            if (branch != null)
                log($"docs: inventory {repo} — {files.Count} branch-only doc(s) on {branch} in {wt.Root}");

            var facts = ReadGitFacts(wt.Root, git, log);
            foreach (var (full, rel) in files)
                results.Add(Build(repo, rel, full, branch, facts, manifest, claimed, log));
        }

        log($"docs: inventory {repo} — {results.Count} docs ({Count(results, DocKind.Durable)} durable, "
            + $"{Count(results, DocKind.Feature)} feature, {Count(results, DocKind.Session)} session, "
            + $"{Count(results, DocKind.Unsorted)} unsorted, {Count(results, DocKind.Archived)} archived)");
        return results;
    }

    // Root *.md (not recursive) plus docs/** — the durable root files and the docs tree.
    private static List<string> Walk(string root, Action<string> log)
    {
        var files = FilesystemDocSource.SafeEnumerateMarkdown(root, recurse: false, log);
        var docsDir = Path.Combine(root, "docs");
        if (Directory.Exists(docsDir))
            files.AddRange(FilesystemDocSource.SafeEnumerateMarkdown(docsDir, recurse: true, log));
        return files;
    }

    private static DocFile Build(string repo, string rel, string full, string? branch, GitDocFacts facts,
        IReadOnlyDictionary<string, ManifestTag> manifest, HashSet<string> claimed, Action<string> log)
    {
        var frontMatter = ProjectMap.ParseFrontmatter(Head(full, log));
        manifest.TryGetValue(full, out var tag);
        var cls = DocClassifier.Classify(rel, frontMatter, tag);

        var committed = facts.LastCommitUtc.TryGetValue(rel, out var commitUtc);
        var tracked = committed && !facts.Untracked.Contains(rel);
        DateTime? when = committed ? commitUtc : MtimeUtc(full, log);

        return new DocFile(repo, rel, full, FilesystemDocSource.TitleOf(full), cls,
            when, tracked, facts.Modified.Contains(rel), branch, claimed.Contains(rel));
    }

    // The first 4 096 characters: front matter sits at the top, and a large doc is not read whole.
    // Shared read/write/delete so another session writing the doc does not hide its front matter;
    // a read that still fails is logged, since the doc is then classified without its front matter.
    private static string Head(string file, Action<string> log)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var buffer = new char[FrontMatterChars];
            var n = reader.ReadBlock(buffer, 0, buffer.Length);
            return new string(buffer, 0, n);
        }
        catch (Exception ex)
        {
            log($"docs: inventory could not read {file} — front matter skipped ({ex.Message})");
            return "";
        }
    }

    private static DateTime? MtimeUtc(string file, Action<string> log)
    {
        try { return File.GetLastWriteTimeUtc(file); }
        catch (Exception ex)
        {
            log($"docs: inventory could not read {file} — mtime skipped ({ex.Message})");
            return null;
        }
    }

    private static HashSet<string> PathSet(GitRunner git, string root, string args, string what, Action<string>? log)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var (ok, stdout, stderr) = Call(git, root, args);
        if (!ok)
        {
            log?.Invoke($"docs: inventory git {what} failed in {root} — {FirstLine(stderr)}");
            return set;
        }
        foreach (var line in Lines(stdout)) set.Add(line);
        return set;
    }

    private static (bool ok, string stdout, string stderr) Call(GitRunner git, string root, string args)
    {
        try { return git(root, args); }
        catch (Exception ex) { return (false, "", ex.Message); }
    }

    private static IEnumerable<string> Lines(string text) =>
        text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0);

    private static string FirstLine(string text)
    {
        var first = Lines(text).FirstOrDefault();
        return string.IsNullOrEmpty(first) ? "(no stderr)" : first;
    }

    private static string Slashes(string path) => path.Replace('\\', '/');

    private static int Count(List<DocFile> docs, DocKind kind) => docs.Count(d => d.Class.Kind == kind);
}
