using System.Buffers;
using System.Globalization;
using System.Text;

namespace Huddle;

/// <summary>
/// One planned <c>git mv</c>, repo-relative with forward slashes. <see cref="IsDirectory"/>
/// marks a whole feature subfolder, non-markdown files included.
/// </summary>
public sealed record ArchiveMove(string FromRel, string ToRel, bool IsDirectory);

/// <summary>
/// The archive plan for one set. A refused plan has a non-null <see cref="Refusal"/> and no
/// moves or links: a set moves whole or not at all. <see cref="InboundLinks"/> are
/// "path:line" entries for lines elsewhere in the repo that name a moved path or filename;
/// they are reported, never rewritten.
/// </summary>
public sealed record ArchivePlan(string Repo, string Root, DocSet Set, IReadOnlyList<ArchiveMove> Moves,
                                 IReadOnlyList<string> InboundLinks, string? Refusal);

/// <summary>
/// The outcome of <see cref="DocArchiver.Execute"/>. <see cref="Moved"/> lists the moves in
/// effect when it returned: every move after a commit, none after a clean rollback, and any move
/// the rollback could not reverse otherwise. <see cref="RollbackIncomplete"/> is true when a
/// failed run's rollback left any path unrestored, so the worktree is not as it was: a batch
/// must stop there.
/// </summary>
public sealed record ArchiveResult(bool Committed, string? Sha, string? Error, IReadOnlyList<ArchiveMove> Moved,
                                   bool RollbackIncomplete = false);

/// <summary>
/// Plans the archive of one doc set (spec 2026-12-05, section 6). It moves nothing: it says
/// where each file goes under docs/archive/, whether the set must be refused, and which other
/// docs name it. Feature docs keep their path below docs/ under the slug; a doc in a feature
/// subfolder moves the whole subfolder; session docs go to docs/archive/sessions/&lt;series&gt;/.
/// </summary>
public static class DocArchiver
{
    public const string NeverArchived = "durable and unsorted docs are never archived";

    /// <summary>The append-only archive record, one row per archived set (spec section 6).</summary>
    public const string IndexRel = "docs/archive/INDEX.md";

    /// <summary>The "archived by" cell huddle writes: the operator confirmed the move at the prompt.</summary>
    public const string ArchivedBy = "huddle (operator-confirmed)";

    public const string NotRecorded = "not recorded";

    /// <summary>
    /// The wait for an archive or CURRENT.md commit. The commit runs the repo's own hooks,
    /// which may spawn a process per file, so it is far longer than a read's 30 s.
    /// </summary>
    public const int CommitTimeoutMs = 300_000;

    // Every git call that names a path runs with this prefix. Git reads a pathspec as a glob,
    // and Windows allows [ and ] in names: "x [v2].md" would also match a staged "x v.md" and
    // pull another session's work into the archive commit.
    private const string Literal = "--literal-pathspecs ";

    private const string IndexHeader ="| date | slug | kind | files | decisions in | archived by |\n|---|---|---|---|---|---|\n";

    private const string ArchiveDir = "docs/archive/";
    private const string CurrentDoc = "docs/CURRENT.md";

    /// <summary>
    /// Where <paramref name="relPath"/> (a doc or a feature subfolder of <paramref name="set"/>)
    /// lands. Feature: <c>docs/archive/&lt;slug&gt;/&lt;path below docs/&gt;</c> (a path outside docs/
    /// is kept whole). Session: <c>docs/archive/sessions/&lt;series&gt;/&lt;filename&gt;</c>, where the
    /// series is the series key without its leading docs/ and with / turned into -.
    /// </summary>
    public static string TargetFor(DocSet set, string relPath)
    {
        var rel = Slashes(relPath);
        return set.Kind switch
        {
            DocKind.Feature => $"{ArchiveDir}{SetFolder(set, rel)}/{BelowDocs(rel)}",
            DocKind.Session => $"{ArchiveDir}sessions/{SetFolder(set, rel)}/{FileName(rel)}",
            _ => throw new ArgumentException($"a {set.Kind} set is never archived", nameof(set)),
        };
    }

    /// <summary>
    /// Plan the archive of <paramref name="set"/> in the repo registered at <paramref name="root"/>.
    /// Refusals, first that applies: a kind other than feature or session; a doc that is
    /// untracked, uncommitted, branch-only or claimed (DocSort's words); an unsafe target (a
    /// slug or series folder that is empty, holds .. or any character invalid in a file name,
    /// starts with a dot, ends with a dot or space, or is "sessions" for a feature, or a target
    /// that resolves outside docs/archive/); a feature subfolder holding a doc of another set; a feature
    /// subfolder with any change or untracked file (<c>git status --porcelain</c>, a failed call
    /// refusing too); two moves sharing a target; a target that already exists on disk.
    /// <paramref name="log"/> receives the outcome and any doc the link scan could not read.
    /// </summary>
    public static ArchivePlan Plan(string repo, string root, DocSet set, GitRunner? git = null, Action<string>? log = null)
    {
        var plan = PlanMoves(repo, root, set, git, log);
        return plan.Refusal != null ? plan : Planned(plan, InboundLinks(root, plan.Moves, log), log);
    }

    /// <summary>
    /// <see cref="Plan"/> for every set of one repo, in order, with one link scan for the whole
    /// batch (<see cref="InboundLinksBatch"/>) instead of one walk of the repo per set. Each
    /// result equals what <see cref="Plan"/> returns for that set alone.
    /// </summary>
    public static IReadOnlyList<ArchivePlan> PlanBatch(string repo, string root, IReadOnlyList<DocSet> sets,
                                                       GitRunner? git = null, Action<string>? log = null)
    {
        var plans = sets.Select(s => PlanMoves(repo, root, s, git, log)).ToList();
        var open = Enumerable.Range(0, plans.Count).Where(i => plans[i].Refusal == null).ToList();
        var links = InboundLinksBatch(root, open.Select(i => plans[i].Moves).ToList(), log);
        for (var k = 0; k < open.Count; k++)
            plans[open[k]] = Planned(plans[open[k]], links[k], log);
        return plans;
    }

    // A planned set with its inbound links, logged.
    private static ArchivePlan Planned(ArchivePlan plan, IReadOnlyList<string> links, Action<string>? log)
    {
        log?.Invoke($"docs: archive plan {plan.Repo} {SetName(plan.Set)} — {plan.Set.Docs.Count} doc(s), {plan.Moves.Count} move(s) "
            + $"({plan.Moves.Count(m => m.IsDirectory)} folder(s)), {links.Count} inbound link(s)");
        return plan with { InboundLinks = links };
    }

    private static string SetName(DocSet set) => $"{set.Kind.ToString().ToLowerInvariant()} '{set.Key}'";

    // Plan's refusals and moves, without the link scan (InboundLinks is empty).
    private static ArchivePlan PlanMoves(string repo, string root, DocSet set, GitRunner? git, Action<string>? log)
    {
        git ??= DefaultGit;
        var name = SetName(set);

        ArchivePlan Refuse(string why)
        {
            log?.Invoke($"docs: archive plan {repo} {name} refused — {why}");
            return new ArchivePlan(repo, root, set, [], [], why);
        }

        if (set.Kind is not (DocKind.Feature or DocKind.Session)) return Refuse(NeverArchived);
        if (DocSort.DocReason(set.Docs) is { } blocked) return Refuse(blocked);

        var moves = Moves(set);
        var folders = moves.Where(m => m.IsDirectory).Select(m => m.FromRel).ToList();

        // A front matter slug is free text: it must name one folder directly under docs/archive/.
        var archiveFull = Path.GetFullPath(Path.Combine(root, ArchiveDir));
        foreach (var move in moves)
        {
            if (!SafeFolder(SetFolder(set, move.FromRel), set.Kind) || !Under(archiveFull, root, move.ToRel))
                return Refuse($"unsafe archive target: {move.ToRel}");
        }

        // A folder move takes every doc inside it, so each one must belong to this set.
        var setDocs = new HashSet<string>(set.Docs.Select(d => Slashes(d.RelPath)), StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders)
        {
            var foreign = FilesystemDocSource.SafeEnumerateMarkdown(Path.Combine(root, folder), recurse: true, log ?? (_ => { }))
                .Select(f => Slashes(Path.GetRelativePath(root, f)))
                .Where(rel => !setDocs.Contains(rel))
                .Order(StringComparer.Ordinal)
                .FirstOrDefault();
            if (foreign != null) return Refuse($"folder {folder} holds a doc outside this set: {foreign}");
        }

        // A doc's own flags do not cover the .csv/.py/.json beside it in a feature subfolder,
        // and git mv leaves an untracked file behind, so the whole folder must be clean.
        foreach (var folder in folders)
        {
            var (ok, stdout, stderr) = Call(git, root, $"{Literal}-c core.quotepath=off status --porcelain --untracked-files=all -- \"{folder}\"");
            if (!ok) return Refuse($"git status failed for {folder}: {FirstLine(stderr)}");
            if (Lines(stdout).Any()) return Refuse($"uncommitted changes in {folder}");
        }

        // Two moves onto one target would fail at the second git mv, after the first had moved.
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var move in moves)
            if (!targets.Add(move.ToRel)) return Refuse($"target collision: {move.ToRel}");

        foreach (var move in moves)
        {
            var full = Path.Combine(root, move.ToRel);
            if (File.Exists(full) || Directory.Exists(full)) return Refuse($"target exists: {move.ToRel}");
        }

        return new ArchivePlan(repo, root, set, moves, [], null);
    }

    /// <summary>
    /// Every line of every <c>*.md</c> under <paramref name="root"/> that contains a moved
    /// path or its filename (folder name for a folder move), compared case-insensitively, as
    /// "relPath:line" sorted ordinally, one entry per line. The moved files, everything under
    /// a moved folder, any path with a segment starting with a dot, node_modules, docs/archive/
    /// and docs/CURRENT.md are not searched.
    /// </summary>
    public static IReadOnlyList<string> InboundLinks(string root, IReadOnlyList<ArchiveMove> moves, Action<string>? log = null) =>
        InboundLinksBatch(root, [moves], log)[0];

    /// <summary>
    /// <see cref="InboundLinks"/> for several plans' moves at once, one result per entry of
    /// <paramref name="moveSets"/>, in order. The repo is walked and each markdown file read
    /// once for the whole batch; each plan's own moved files and folders are left out of its
    /// own result only. Dot folders (.git, .claude, .superpowers/worktrees) and node_modules
    /// are pruned during the walk, never entered. <paramref name="log"/> receives the count of
    /// files walked and folders pruned, and any doc that could not be read.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>> InboundLinksBatch(string root,
        IReadOnlyList<IReadOnlyList<ArchiveMove>> moveSets, Action<string>? log = null)
    {
        log ??= _ => { };
        // A moved path always contains its own last segment, so a line names the path only if
        // it names that segment: the file or folder name is the one needle each move needs.
        var scans = moveSets.Select(moves => (
            Files: new HashSet<string>(moves.Where(m => !m.IsDirectory).Select(m => Slashes(m.FromRel)), StringComparer.OrdinalIgnoreCase),
            Dirs: moves.Where(m => m.IsDirectory).Select(m => Slashes(m.FromRel).TrimEnd('/') + "/").ToList(),
            Needles: moves.Select(m => FileName(Slashes(m.FromRel).TrimEnd('/'))).Where(n => n.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            Hits: new List<string>())).ToList();

        var allNeedles = scans.SelectMany(s => s.Needles).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (allNeedles.Length == 0) return scans.Select(s => (IReadOnlyList<string>)s.Hits).ToList();
        var any = SearchValues.Create(allNeedles, StringComparison.OrdinalIgnoreCase);

        // A dot folder holds tooling or another worktree's copies of these very docs, and
        // node_modules holds packages' docs: neither has links a reader follows.
        var pruned = 0;
        var files = FilesystemDocSource.SafeEnumerateMarkdown(root, recurse: true, log, dir =>
        {
            var leaf = Path.GetFileName(dir);
            if (!leaf.StartsWith('.') && !leaf.Equals("node_modules", StringComparison.OrdinalIgnoreCase)) return false;
            pruned++;
            return true;
        });
        log($"docs: archive link scan {root} — {files.Count} markdown file(s) walked for {moveSets.Count} set(s), {pruned} folder(s) pruned");

        foreach (var file in files)
        {
            var rel = Slashes(Path.GetRelativePath(root, file));
            if (rel.Split('/').Any(s => s.StartsWith('.'))
                || rel.StartsWith(ArchiveDir, StringComparison.OrdinalIgnoreCase)
                || rel.Equals(CurrentDoc, StringComparison.OrdinalIgnoreCase))
                continue;
            var mine = scans.Where(s => !s.Files.Contains(rel)
                && !s.Dirs.Any(d => rel.StartsWith(d, StringComparison.OrdinalIgnoreCase))).ToList();
            if (mine.Count == 0) continue;

            try
            {
                // Shared read/write/delete: another session may be writing the doc right now.
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                var n = 0;
                while (reader.ReadLine() is { } line)
                {
                    n++;
                    if (line.AsSpan().IndexOfAny(any) < 0) continue;   // most lines name no moved path
                    foreach (var scan in mine)
                        if (scan.Needles.Any(needle => line.Contains(needle, StringComparison.OrdinalIgnoreCase)))
                            scan.Hits.Add($"{rel}:{n}");
                }
            }
            catch (Exception ex)
            {
                log($"docs: archive link scan could not read {file} — links from it not reported ({ex.Message})");
            }
        }

        foreach (var scan in scans) scan.Hits.Sort(StringComparer.Ordinal);
        return scans.Select(s => (IReadOnlyList<string>)s.Hits).ToList();
    }

    /// <summary>
    /// One INDEX.md row: <c>| yyyy-MM-dd | key | kind | files | decisions in | archived by |</c>,
    /// kind lowercase. A <c>|</c> in the key or <paramref name="decisionsIn"/> is escaped as
    /// <c>\|</c> and a line break becomes a space, so the row stays one table row; a blank
    /// <paramref name="decisionsIn"/> is "not recorded".
    /// </summary>
    public static string IndexRow(DateOnly date, DocSet set, int files, string decisionsIn, string archivedBy)
    {
        var decisions = string.IsNullOrWhiteSpace(decisionsIn) ? NotRecorded : Cell(decisionsIn);
        return $"| {date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} | {Cell(set.Key)} | "
             + $"{set.Kind.ToString().ToLowerInvariant()} | {files.ToString(CultureInfo.InvariantCulture)} | {decisions} | {archivedBy} |";
    }

    /// <summary>
    /// Carry out <paramref name="plan"/> (spec section 6): <c>git mv</c> each move, append its
    /// row to docs/archive/INDEX.md, write <paramref name="currentText"/> to docs/CURRENT.md, and
    /// make one commit limited by pathspec to the moved paths and those two files, so another
    /// session's staged work stays staged. Every git call runs from plan.Root, with literal
    /// pathspecs. A refused plan runs no git; a staged change to either generated file (or a
    /// failed check for one) refuses before any move, and so does any change since planning
    /// (modified, staged or untracked, per <c>git status --porcelain</c>) under a planned move's
    /// source or to either generated file, or a failed status call. A commit reported as failed
    /// while HEAD moved stands and is not rolled back. On any other failure every move is reversed (last first), both files get their
    /// exact bytes back and are unstaged, and a file this call created is removed; the Error
    /// names every path the rollback could not restore. Nothing is ever pushed.
    /// </summary>
    public static ArchiveResult Execute(ArchivePlan plan, string decisionsIn, string currentText,
                                        DateOnly today, Action<string> log, GitRunner? git = null)
    {
        var name = $"{plan.Repo} {plan.Set.Kind.ToString().ToLowerInvariant()} '{plan.Set.Key}'";
        if (plan.Refusal != null)
        {
            log($"docs: archive {name} not run — plan refused: {plan.Refusal}");
            return new ArchiveResult(false, null, plan.Refusal, []);
        }
        if (plan.Moves.Count == 0)
        {
            log($"docs: archive {name} not run — the plan has no moves");
            return new ArchiveResult(false, null, "nothing to move", []);
        }

        git ??= DefaultGit;
        var root = plan.Root;
        var created = new List<string>();   // folders this call made, outermost first

        // Another session's staged change to a generated file would ride along in the commit
        // or be unstaged by a rollback: refuse before any move. A failed check refuses too.
        var (diffOk, staged, diffErr) = Call(git, root,
            $"{Literal}diff --cached --name-only --relative -- {Quote(IndexRel)} {Quote(CurrentDoc)}");
        string? stagedRefusal = !diffOk
            ? $"git diff --cached failed for {IndexRel} and {CurrentDoc}: {FirstLine(diffErr)}"
            : Lines(staged).Any() ? $"staged changes to {string.Join(", ", Lines(staged))} — commit or unstage them first"
            : null;
        if (stagedRefusal != null)
        {
            log($"docs: archive {name} not run — {stagedRefusal}");
            return new ArchiveResult(false, null, stagedRefusal, []);
        }

        // The set was judged clean when it was planned, but a live session may have edited a
        // doc, or dropped a file into a moving folder, since then (the operator at the prompt,
        // or an earlier set of a batch). git commit -- <path> takes working-tree content, so the
        // edit would ride along under docs(archive), and git mv would leave a new file behind.
        // The generated files are checked too: another session's unstaged edit to them would
        // ride along the same way. Any change, or a failed check, refuses before any move.
        var checkPaths = plan.Moves.Select(m => m.FromRel).Append(IndexRel).Append(CurrentDoc);
        var (statusOk, changes, statusErr) = Call(git, root,
            $"{Literal}-c core.quotepath=off status --porcelain --untracked-files=all -- {string.Join(' ', checkPaths.Select(Quote))}");
        string? changedRefusal = !statusOk
            ? $"git status failed before archiving: {FirstLine(statusErr)} — Nothing moved."
            : Lines(changes).FirstOrDefault() is { } changed ? $"changed since planning: {PorcelainPath(changed)} — Nothing moved."
            : null;
        if (changedRefusal != null)
        {
            log($"docs: archive {name} not run — {changedRefusal}");
            return new ArchiveResult(false, null, changedRefusal, []);
        }

        // 1. The generated files as they are now (null: absent), to put back on failure.
        var before = new List<(string Rel, byte[]? Bytes)>();
        var unreadable = Try(() =>
        {
            foreach (var rel in new[] { IndexRel, CurrentDoc })
                before.Add((rel, File.Exists(Full(root, rel)) ? File.ReadAllBytes(Full(root, rel)) : null));
        });
        if (unreadable != null)
        {
            log($"docs: archive {name} not run — cannot read {IndexRel} or {CurrentDoc}: {unreadable}");
            return new ArchiveResult(false, null, $"cannot read {IndexRel} or {CurrentDoc}: {unreadable}", []);
        }

        // 2. One git mv per move. A failure reverses only the moves already done; the
        //    generated files are not touched yet.
        var done = new List<ArchiveMove>();
        foreach (var move in plan.Moves)
        {
            var failure = Try(() => MakeParent(root, move.ToRel, created));
            if (failure == null)
            {
                var (ok, _, stderr) = Call(git, root, $"{Literal}mv -- {Quote(move.FromRel)} {Quote(move.ToRel)}");
                if (!ok) failure = Stderr(stderr);
            }
            if (failure != null)
            {
                var error = $"git mv {move.FromRel} -> {move.ToRel} failed: {failure}";
                log($"docs: archive {name} — {error}");
                return RolledBack(name, error, Rollback(git, root, name, done, null, created, log), log);
            }
            done.Add(move);
            log($"docs: archive {name} — moved {move.FromRel} -> {move.ToRel}");
        }

        // 3-4. Append the INDEX row (header first when the file is new), rewrite CURRENT.md,
        //      both UTF-8 without BOM with \n endings, and stage them.
        var step = Try(() =>
        {
            var row = Encoding.UTF8.GetBytes(IndexRow(today, plan.Set, plan.Set.Docs.Count, decisionsIn, ArchivedBy) + "\n");
            var old = before[0].Bytes ?? [];
            byte[] lead = old.Length == 0 ? Encoding.UTF8.GetBytes(IndexHeader) : old[^1] == (byte)'\n' ? [] : [(byte)'\n'];
            MakeParent(root, IndexRel, created);
            File.WriteAllBytes(Full(root, IndexRel), [.. old, .. lead, .. row]);
            MakeParent(root, CurrentDoc, created);
            File.WriteAllBytes(Full(root, CurrentDoc), Encoding.UTF8.GetBytes(currentText.ReplaceLineEndings("\n")));
        });
        if (step != null) step = $"cannot write {IndexRel} or {CurrentDoc}: {step}";
        else
        {
            var (ok, _, stderr) = Call(git, root, $"{Literal}add -- {Quote(IndexRel)} {Quote(CurrentDoc)}");
            if (!ok) step = $"git add failed: {Stderr(stderr)}";
        }

        // 5. One commit, limited by pathspec: another session's staged work never rides along.
        //    A commit reported as failed (a timeout, say) may still have been written: when HEAD
        //    moved, the commit stands and nothing is rolled back.
        if (step == null)
        {
            var paths = done.Select(m => m.FromRel).Concat(done.Select(m => m.ToRel)).Append(IndexRel).Append(CurrentDoc);
            var message = $"docs(archive): {plan.Set.Key}".Replace('"', '\'').TrimEnd('\\');
            var headBefore = HeadSha(git, root);
            var (ok, _, stderr) = Call(git, root, $"{Literal}commit -m \"{message}\" -- {string.Join(' ', paths.Select(Quote))}");
            if (!ok)
            {
                step = $"git commit failed: {Stderr(stderr)}";
                if (Landed(git, root, headBefore, message) is { } landed)
                {
                    log($"docs: archive {name} WARNING — {step}, but our commit {landed} is on HEAD: it happened, so nothing is rolled back");
                    log($"docs: archive {name} committed {landed} — {done.Count} move(s), {IndexRel}, {CurrentDoc}");
                    return new ArchiveResult(true, landed, null, done);
                }
            }
        }

        // 6. Any failure after the moves puts everything back.
        if (step != null)
        {
            log($"docs: archive {name} — {step}");
            return RolledBack(name, step, Rollback(git, root, name, done, before, created, log), log);
        }

        var (shaOk, shaOut, shaErr) = Call(git, root, "rev-parse HEAD");
        var sha = shaOk && shaOut.Trim().Length > 0 ? shaOut.Trim() : null;
        log(sha != null
            ? $"docs: archive {name} committed {sha} — {done.Count} move(s), {IndexRel}, {CurrentDoc}"
            : $"docs: archive {name} committed, but rev-parse HEAD failed: {Stderr(shaErr)}");
        return new ArchiveResult(true, sha, null, done);
    }

    /// <summary>
    /// <c>docs current @repo</c>: write <paramref name="text"/> to docs/CURRENT.md (UTF-8 without
    /// BOM, \n endings) under <paramref name="root"/> and commit it alone with
    /// <c>docs(current): regenerate</c>, limited by pathspec so another session's staged work
    /// stays staged. Every git call names the path literally. A staged change to CURRENT.md (or a
    /// failed check for one) refuses before anything is written. On any failure the previous bytes
    /// come back and the file is unstaged; a file this call created is removed, since it is
    /// huddle's own output. Nothing is ever pushed.
    /// </summary>
    public static ArchiveResult WriteCurrent(string root, string text, Action<string> log, GitRunner? git = null)
    {
        git ??= DefaultGit;
        var name = $"{CurrentDoc} in {root}";

        var (diffOk, staged, diffErr) = Call(git, root, $"{Literal}diff --cached --name-only --relative -- {Quote(CurrentDoc)}");
        var refusal = !diffOk ? $"git diff --cached failed for {CurrentDoc}: {FirstLine(diffErr)}"
            : Lines(staged).Any() ? $"staged changes to {CurrentDoc} — commit or unstage them first"
            : null;
        if (refusal != null)
        {
            log($"docs: current {name} not written — {refusal}");
            return new ArchiveResult(false, null, refusal, []);
        }

        byte[]? before = null;
        var unreadable = Try(() => { if (File.Exists(Full(root, CurrentDoc))) before = File.ReadAllBytes(Full(root, CurrentDoc)); });
        if (unreadable != null)
        {
            log($"docs: current {name} not written — cannot read it: {unreadable}");
            return new ArchiveResult(false, null, $"cannot read {CurrentDoc}: {unreadable}", []);
        }

        var created = new List<string>();
        var step = Try(() =>
        {
            MakeParent(root, CurrentDoc, created);
            File.WriteAllBytes(Full(root, CurrentDoc), Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n")));
        });
        if (step != null) step = $"cannot write {CurrentDoc}: {step}";
        else
        {
            var (ok, _, stderr) = Call(git, root, $"{Literal}add -- {Quote(CurrentDoc)}");
            if (!ok) step = $"git add failed: {Stderr(stderr)}";
        }
        if (step == null)
        {
            var headBefore = HeadSha(git, root);
            const string message = "docs(current): regenerate";
            var (ok, _, stderr) = Call(git, root, $"{Literal}commit -m \"{message}\" -- {Quote(CurrentDoc)}");
            if (!ok)
            {
                step = $"git commit failed: {Stderr(stderr)}";
                if (Landed(git, root, headBefore, message) is { } landed)
                {
                    log($"docs: current {name} WARNING — {step}, but our commit {landed} is on HEAD: it happened, so nothing is rolled back");
                    log($"docs: current {name} committed {landed}");
                    return new ArchiveResult(true, landed, null, []);
                }
            }
        }
        if (step != null)
        {
            log($"docs: current {name} — {step}");
            return RolledBack(name, step, Rollback(git, root, name, [], [(CurrentDoc, before)], created, log), log);
        }

        var (shaOk, shaOut, shaErr) = Call(git, root, "rev-parse HEAD");
        var sha = shaOk && shaOut.Trim().Length > 0 ? shaOut.Trim() : null;
        log(sha != null
            ? $"docs: current {name} committed {sha}"
            : $"docs: current {name} committed, but rev-parse HEAD failed: {Stderr(shaErr)}");
        return new ArchiveResult(true, sha, null, []);
    }

    // Undo a failed archive: reverse the moves last first, then (when files is given) put the
    // generated files' bytes back, unstage them, and remove the ones this call created. Every
    // step runs even when an earlier one fails. Returns the paths not restored and the moves
    // still in effect.
    private static (List<string> Unrestored, List<ArchiveMove> StillMoved, bool LockHeld) Rollback(GitRunner git, string root,
        string name, List<ArchiveMove> done, List<(string Rel, byte[]? Bytes)>? files, List<string> created, Action<string> log)
    {
        var unrestored = new List<string>();
        var stillMoved = new List<ArchiveMove>();
        var lockHeld = false;
        void Report(string rel, string? failure, string what)
        {
            if (failure == null) { log($"docs: archive {name} rollback — {what}"); return; }
            lockHeld |= failure.Contains("index.lock", StringComparison.OrdinalIgnoreCase);
            log($"docs: archive {name} rollback — FAILED to restore {rel} ({what}): {failure}");
            if (!unrestored.Contains(rel, StringComparer.OrdinalIgnoreCase)) unrestored.Add(rel);
        }

        for (var i = done.Count - 1; i >= 0; i--)
        {
            var move = done[i];
            var failure = Try(() => Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(Full(root, move.FromRel)))!));
            if (failure == null)
            {
                var (ok, _, stderr) = CallRetryingLock(git, root, $"{Literal}mv -- {Quote(move.ToRel)} {Quote(move.FromRel)}");
                if (!ok) failure = Stderr(stderr);
            }
            Report(move.FromRel, failure, $"moved {move.ToRel} back to {move.FromRel}");
            if (failure != null) stillMoved.Insert(0, move);
        }

        if (files != null)
        {
            foreach (var (rel, bytes) in files.Where(f => f.Bytes != null))
                Report(rel, Try(() => File.WriteAllBytes(Full(root, rel), bytes!)), $"restored the bytes of {rel}");

            // Only the files this call wrote: WriteCurrent never touches another session's staged INDEX.md.
            var (ok, _, stderr) = CallRetryingLock(git, root, $"{Literal}reset -q -- {string.Join(' ', files.Select(f => Quote(f.Rel)))}");
            foreach (var (rel, _) in files)
                Report(rel, ok ? null : Stderr(stderr), $"unstaged {rel}");

            // A file absent before this call is huddle's own output from this call, never a doc.
            foreach (var (rel, _) in files.Where(f => f.Bytes == null))
            {
                var (rmOk, _, rmErr) = CallRetryingLock(git, root, $"{Literal}rm --cached -q --ignore-unmatch -- {Quote(rel)}");
                var failure = rmOk ? null : Stderr(rmErr);
                failure ??= Try(() => File.Delete(Full(root, rel)));
                Report(rel, failure, $"removed {rel}, which this call created");
            }
        }

        // Folders this call made that are empty again; one still holding anything stays.
        for (var i = created.Count - 1; i >= 0; i--)
        {
            var dir = created[i];
            if (!Directory.Exists(dir) || Directory.EnumerateFileSystemEntries(dir).Any()) continue;
            if (Try(() => Directory.Delete(dir)) is { } failure)
                log($"docs: archive {name} rollback — empty folder {dir} left in place: {failure}");
        }
        return (unrestored, stillMoved, lockHeld);
    }

    private static ArchiveResult RolledBack(string name, string error,
        (List<string> Unrestored, List<ArchiveMove> StillMoved, bool LockHeld) rollback, Action<string> log)
    {
        if (rollback.Unrestored.Count == 0)
        {
            log($"docs: archive {name} rollback finished — every file is back");
            return new ArchiveResult(false, null, $"{error} (rolled back)", rollback.StillMoved);
        }
        var paths = string.Join(", ", rollback.Unrestored);
        // A git process huddle killed on timeout cannot clean up its index.lock, and that lock
        // then blocks every session's git writes in this worktree until someone removes it.
        var hint = rollback.LockHeld
            ? " — a git process may have left a stale index.lock: if no git command is running in this repo, remove the repo's .git/index.lock and restore those paths"
            : "";
        log($"docs: archive {name} rollback INCOMPLETE — not restored: {paths}{hint}");
        return new ArchiveResult(false, null, $"{error}; rollback could not restore: {paths}{hint}", rollback.StillMoved, RollbackIncomplete: true);
    }

    // Create the folder that will hold rel, recording each folder that did not exist yet.
    private static void MakeParent(string root, string rel, List<string> created)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(Full(root, rel)))!;
        var missing = new List<string>();
        for (var d = dir; d != null && !Directory.Exists(d); d = Path.GetDirectoryName(d)) missing.Add(d);
        missing.Reverse();
        created.AddRange(missing);
        Directory.CreateDirectory(dir);
    }

    private static string Cell(string text) =>
        string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Replace("|", "\\|", StringComparison.Ordinal);

    private static string Full(string root, string rel) => Path.Combine(root, rel);

    private static string Quote(string rel) => $"\"{rel}\"";

    private static string Stderr(string stderr) => stderr.Trim() is { Length: > 0 } s ? s : "(no stderr)";

    private static string? Try(Action action)
    {
        try { action(); return null; }
        catch (Exception ex) { return ex.Message; }
    }

    // One move per doc, except that every doc in one feature subfolder shares one folder move.
    private static List<ArchiveMove> Moves(DocSet set)
    {
        var moves = new List<ArchiveMove>();
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var doc in set.Docs)
        {
            var rel = Slashes(doc.RelPath);
            var folder = set.Kind == DocKind.Feature ? DocClassifier.FeatureFolder(rel) : null;
            if (folder == null) moves.Add(new ArchiveMove(rel, TargetFor(set, rel), false));
            else if (folders.Add(folder)) moves.Add(new ArchiveMove(folder, TargetFor(set, folder), true));
        }
        moves.Sort((a, b) => string.CompareOrdinal(a.FromRel, b.FromRel));
        return moves;
    }

    // The folder directly under docs/archive/ (feature: the slug) or docs/archive/sessions/
    // (session: the series key without docs/, with / turned into -) that receives relPath.
    private static string SetFolder(DocSet set, string rel) => set.Kind == DocKind.Session
        ? BelowDocs(DocClassifier.SeriesKey(rel)).Replace('/', '-')
        : set.Key;

    // A slug or series comes from agent-written front matter, so it must name one plain folder:
    // not empty, no "..", no separator or other character Windows refuses in a name, not hidden
    // (a leading dot, which the link scan also skips), no trailing dot or space (Windows drops
    // them, so the folder git records and the one on disk differ), and for a feature not
    // "sessions", which would land the feature among the session series.
    private static bool SafeFolder(string folder, DocKind kind) =>
        folder.Length > 0 && !folder.Contains("..", StringComparison.Ordinal)
        && folder.IndexOfAny(['/', '\\', ':']) < 0
        && folder.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && !folder.StartsWith('.')
        && !folder.EndsWith('.') && !folder.EndsWith(' ')
        && !(kind == DocKind.Feature && folder.Equals("sessions", StringComparison.OrdinalIgnoreCase));

    private static bool Under(string dirFull, string root, string rel)
    {
        try { return Path.GetFullPath(Path.Combine(root, rel)).StartsWith(dirFull, StringComparison.OrdinalIgnoreCase); }
        catch (Exception) { return false; }   // a path the OS cannot resolve is not a safe target
    }

    private static string BelowDocs(string rel) =>
        rel.StartsWith("docs/", StringComparison.OrdinalIgnoreCase) ? rel[5..] : rel;

    private static string FileName(string rel) => rel[(rel.LastIndexOf('/') + 1)..];

    private static string Slashes(string path) => path.Replace('\\', '/');

    // HEAD's sha, or null when it cannot be read (no commit yet, or a failed call).
    private static string? HeadSha(GitRunner git, string root)
    {
        var (ok, stdout, _) = Call(git, root, "rev-parse HEAD");
        var sha = stdout.Trim();
        return ok && sha.Length > 0 ? sha : null;
    }

    // The sha of OUR commit when a commit reported as failed actually landed, else null.
    // HEAD merely moving is not proof: in a shared worktree another session may move it in the
    // same instant. So HEAD's first parent must be the HEAD read before the commit and its
    // subject must be our message. Anything unreadable — HEAD before or after — is no proof,
    // and the caller rolls back.
    private static string? Landed(GitRunner git, string root, string? before, string message)
    {
        if (before == null) return null;
        var (ok, stdout, _) = Call(git, root, "log -1 --format=%H%n%P%n%s HEAD");
        if (!ok) return null;
        var lines = stdout.Replace("\r", "").Split('\n');
        if (lines.Length < 3) return null;
        var (sha, parent, subject) = (lines[0].Trim(), lines[1].Split(' ')[0].Trim(), lines[2]);
        return sha.Length > 0
            && !string.Equals(sha, before, StringComparison.OrdinalIgnoreCase)
            && string.Equals(parent, before, StringComparison.OrdinalIgnoreCase)
            && string.Equals(subject, message, StringComparison.Ordinal)
            ? sha : null;
    }

    // The runner used when a caller passes none. A whole-repo read gets DocInventory's 30 s; a
    // commit runs the repo's own hooks, which may spawn a process per file, so it gets far longer.
    private static (bool ok, string stdout, string stderr) DefaultGit(string cwd, string args) =>
        GitHelper.RunRaw(cwd, args, args.StartsWith(Literal + "commit ", StringComparison.Ordinal) ? CommitTimeoutMs : DocInventory.GitTimeoutMs);

    // A rollback's git call, tried up to three times 200 ms apart while another git process
    // holds index.lock (a live session's status or commit), since a failed rollback leaves the
    // worktree half moved.
    private static (bool ok, string stdout, string stderr) CallRetryingLock(GitRunner git, string root, string args)
    {
        for (var attempt = 1; ; attempt++)
        {
            var result = Call(git, root, args);
            if (result.ok || attempt == 3 || !result.stderr.Contains("index.lock", StringComparison.OrdinalIgnoreCase))
                return result;
            Thread.Sleep(200);
        }
    }

    private static (bool ok, string stdout, string stderr) Call(GitRunner git, string root, string args)
    {
        try { return git(root, args); }
        catch (Exception ex) { return (false, "", ex.Message); }
    }

    private static IEnumerable<string> Lines(string text) =>
        text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0);

    private static string FirstLine(string text) => Lines(text).FirstOrDefault() ?? "(no stderr)";

    // The path of one `status --porcelain` line ("XY path", or "XY from -> to" for a rename),
    // as git prints it: relative to the git top.
    private static string PorcelainPath(string line)
    {
        var path = line.Length > 3 ? line[3..] : line;
        var arrow = path.IndexOf(" -> ", StringComparison.Ordinal);
        return arrow >= 0 ? path[(arrow + 4)..] : path;
    }
}
