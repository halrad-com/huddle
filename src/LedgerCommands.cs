namespace Huddle;

/// <summary>
/// Argument-mode entry points for direct ledger access: `huddle --claim`,
/// `--release`, `--ledger`. These run the BINARY; they never contact a running
/// huddle, which is what makes a claim survive the orchestrator being down.
/// Identity and ledger location arrive as environment variables set at spawn, so
/// an agent types only the file paths.
/// </summary>
public static class LedgerCommands
{
    private const int Ok = 0;
    private const int Usage = 2;
    // Distinct from Usage: "you typed it wrong" and "it broke" call for different
    // reactions, and a caller that cannot tell them apart will retry the wrong one.
    private const int Failed = 3;

    /// <summary>
    /// Claim ids are "A-" (agent) plus a UTC stamp plus a uniquifier, because the
    /// claim FILENAME is derived from the id and two claims by one session in the
    /// same second would otherwise overwrite each other.
    /// </summary>
    public static string NewBatchId(DateTime utcNow, string uniquifier)
        => $"A-{utcNow:yyyyMMdd-HHmmss}-{uniquifier}";

    // Every entry point is wrapped: an unhandled exception here is a stack trace on
    // stderr, no claim on disk, and an agent with no protocol for what to do next and
    // — by design — no arbiter to fall back on. That is a silent refusal, which is the
    // exact failure the ledger exists to remove. Reachable from a bad HUDDLE_CLAIMS, a
    // full disk, or a transient AV lock on a claim file.
    /// <summary>
    /// Repo name (or alias) → absolute root, built by reading huddle.json off disk — the
    /// CLI half of I013. Without it a claim made here is compared on repo NAMES, so a
    /// session holding the SAME physical file under a nested registration (`LIB-root` and
    /// `myapp` are the same tree) is invisible to the claimant: a false all-clear,
    /// the one outcome the ledger exists to prevent.
    ///
    /// It reads the config rather than taking a spawn-time variable because detecting a
    /// collision needs the OTHER claim's root too, not just the caller's — one exported
    /// root would only ever resolve half of each pair, and <see cref="WorkLedgerClaims"/>
    /// deliberately falls back to names unless BOTH resolve. Reading a file needs no
    /// running huddle, so the "works when the orchestrator is down" property is intact,
    /// and it works for the hand-typed `HUDDLE_CLAIMS=... huddle.exe --claim` form too.
    ///
    /// Location is DERIVED, not configured: IpcManager builds the claims dir as
    /// &lt;configDir&gt;/ipc/workledger/claims, so the config sits three levels up.
    ///
    /// Returns null — never throws, never logs — when the config is missing, unreadable,
    /// or malformed. Absence is normal (the CLI exists for when huddle never started) and
    /// a config problem must never cost an agent their claim; null simply keeps the
    /// pre-I013 name comparison, which over-reports rather than under-protects.
    /// </summary>
    public static Func<string, string?>? BuildRepoResolver(string claimsDir)
    {
        try
        {
            var configPath = FindConfig(claimsDir);
            if (configPath == null) return null;

            var roots = RepoRoots(HuddleConfig.Load(configPath));
            if (roots.Count == 0) return null;
            return name => name != null && roots.TryGetValue(name.Trim(), out var root) ? root : null;
        }
        catch
        {
            // Unparseable JSON, a locked file, a path the OS rejects — all the same answer.
            return null;
        }
    }

    /// <summary>
    /// Absolute root of a registered repo name or alias, or null when no config can be read and
    /// for an unknown name. A cross-repo checkout needs this: the paths belong to the NAMED
    /// repo's tree, so recording the current directory's root instead would point every reader
    /// — and the content hash — at the wrong checkout.
    /// </summary>
    public static string? RootForRepoName(string claimsDir, string repoName) =>
        BuildRepoResolver(claimsDir)?.Invoke(repoName);

    /// <summary>
    /// The registered name for a repo name or alias in any casing. Null for a name huddle.json
    /// does not know, and <paramref name="registryRead"/> says whether that means "not
    /// registered" or only "no registry could be read".
    ///
    /// <para>An alias is a way to NAME a repo, never a second repo (I019). Both stores the
    /// command line writes are read back by name, so anything recorded under an alias is
    /// invisible to whoever asks for the real one: a ledger view that says nothing is held, and
    /// a catalog that lends one file out twice. Same precedence as
    /// <see cref="RepoRoots"/>: names win over aliases, first registration wins.</para>
    /// </summary>
    public static string? RegisteredName(string claimsDir, string? name, out bool registryRead)
    {
        registryRead = false;
        try
        {
            var configPath = FindConfig(claimsDir);
            if (configPath == null) return null;
            var sessions = HuddleConfig.Load(configPath).Sessions
                .Where(s => !string.IsNullOrWhiteSpace(s.Name)).ToList();
            registryRead = sessions.Count > 0;
            var want = (name ?? "").Trim();
            bool Is(string? candidate) => string.Equals(candidate, want, StringComparison.OrdinalIgnoreCase);
            return (sessions.FirstOrDefault(s => Is(s.Name))
                    ?? sessions.FirstOrDefault(s => s.Aliases?.Any(Is) == true))?.Name;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The registered name when there is one, otherwise the name exactly as given: an
    /// unreadable config must never cost an agent its claim.</summary>
    public static string CanonicalRepo(string claimsDir, string name) =>
        string.IsNullOrWhiteSpace(name) ? name : RegisteredName(claimsDir, name, out _) ?? name;

    /// <summary>
    /// The inverse of the resolver: the REGISTERED repo name for an absolute checkout root, or
    /// null when no config can be read or no session lives there.
    ///
    /// The circulation desk needs this because a checkout's directory name and its registered
    /// repo name are routinely different — this repo sits in `myapp` and is registered as
    /// `huddle`. Keying a catalog entry on the directory name would let the same physical file
    /// be held twice under two spellings, which is ISSUES.md I013 reached by a new route.
    /// First match wins so the answer is stable; alias spellings resolve to the same root and
    /// therefore the same name.
    /// </summary>
    public static string? RepoNameForRoot(string claimsDir, string root)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(root)) return null;
            var configPath = FindConfig(claimsDir);
            if (configPath == null) return null;
            var want = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            foreach (var s in HuddleConfig.Load(configPath).Sessions)
            {
                if (string.IsNullOrWhiteSpace(s.Name) || string.IsNullOrWhiteSpace(s.Root)) continue;
                var have = Path.GetFullPath(s.Root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (have.Equals(want, StringComparison.OrdinalIgnoreCase)) return s.Name;
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// The registered repo a path belongs to, and that repo's root: the LONGEST registered root
    /// that contains the path (or is the path). Null when no config can be read, or when no
    /// registered repo contains it.
    ///
    /// Roots nest in real configs — a workspace repo holds every repo, and an outer repo can hold
    /// a registered project directory — so "the repo I am standing in" is ambiguous, while "the
    /// most specific repo holding this file" is not. It is the same rule the edit gate applies
    /// in <see cref="ClaimCheckCore"/>, and it has to be: if a checkout filed a file under the
    /// outer repo while the gate filed the same file under the nested one, the two would never
    /// meet and the gate would wave the edit through. Ties keep the first registration.
    /// </summary>
    public static (string Name, string Root)? RepoForPath(string claimsDir, string fullPath)
    {
        try
        {
            var configPath = FindConfig(claimsDir);
            if (configPath == null) return null;
            var full = Path.GetFullPath(fullPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            (string Name, string Root)? best = null;
            foreach (var s in HuddleConfig.Load(configPath).Sessions)
            {
                if (string.IsNullOrWhiteSpace(s.Name) || string.IsNullOrWhiteSpace(s.Root)) continue;
                var root = Path.GetFullPath(s.Root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var inside = full.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                             full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                if (!inside) continue;
                if (best == null || root.Length > best.Value.Root.Length) best = (s.Name, root);
            }
            return best;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// huddle.json (or the legacy myapp.json Program.cs still accepts) beside the ipc
    /// directory that holds this claims dir, or null if there is nothing there to read.
    /// A HUDDLE_CLAIMS pointed somewhere else entirely simply finds no config and degrades.
    /// </summary>
    /// <summary>&lt;configDir&gt; from &lt;configDir&gt;/ipc/workledger/claims; null when the path is too short.</summary>
    private static string? ConfigDirFor(string claimsDir)
    {
        var dir = Path.GetDirectoryName(                       // <configDir>
            Path.GetDirectoryName(                             // ipc
                Path.GetDirectoryName(                         // workledger
                    Path.GetFullPath(claimsDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))));
        return string.IsNullOrEmpty(dir) ? null : dir;
    }

    private static string? FindConfig(string claimsDir)
    {
        var dir = ConfigDirFor(claimsDir);
        if (string.IsNullOrEmpty(dir)) return null;

        var huddle = Path.Combine(dir, "huddle.json");
        if (File.Exists(huddle)) return huddle;
        var myapp = Path.Combine(dir, "myapp.json");
        return File.Exists(myapp) ? myapp : null;
    }

    /// <summary>
    /// Flatten the config's sessions into the same lookup <c>SessionManager.Register</c> +
    /// <c>ResolveRepoName</c> produce: repo names win over aliases, first registration of a
    /// name wins, and matching is case-insensitive. Divergence here would be its own defect —
    /// the CLI and the orchestrator would disagree about what a repo name means.
    /// </summary>
    private static Dictionary<string, string> RepoRoots(HuddleConfig config)
    {
        var roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in config.Sessions)
        {
            if (string.IsNullOrWhiteSpace(s.Name)) continue;
            if (!roots.ContainsKey(s.Name)) roots[s.Name] = s.Root;
        }
        // Aliases second so a real repo name always shadows an alias of the same spelling,
        // which is what ResolveRepoName does (it checks _repos before _aliases).
        foreach (var s in config.Sessions)
        {
            if (string.IsNullOrWhiteSpace(s.Name) || s.Aliases == null) continue;
            foreach (var alias in s.Aliases)
            {
                if (string.IsNullOrWhiteSpace(alias) || roots.ContainsKey(alias)) continue;
                roots[alias] = s.Root;
            }
        }
        return roots;
    }

    /// <summary>
    /// The checkout this claim's paths are relative to (ISSUES.md I014), most trustworthy
    /// first: <c>HUDDLE_REPO_ROOT</c>, exported at spawn from the session's own
    /// <c>SessionInstance.Root</c>; else the current directory, but ONLY when it is itself a
    /// checkout top.
    ///
    /// The fallback deliberately does NOT walk up to find a `.git`. A registered repo root
    /// can be a SUBDIR of its git top (`LIB/myapp` inside the LIB repo), and claim paths
    /// are relative to the registered root — so rebasing them onto the git top would produce
    /// a confidently WRONG absolute path, which is worse than no root at all. An unstamped
    /// claim degrades to the repo registry, which is exactly the pre-I014 behaviour.
    ///
    /// Returns "" when nothing can be established. Never throws.
    /// </summary>
    public static string ResolveClaimRoot(Func<string, string?> env, Func<string> currentDir)
    {
        try
        {
            var exported = env("HUDDLE_REPO_ROOT");
            if (!string.IsNullOrWhiteSpace(exported)) return Path.GetFullPath(exported.Trim());

            var cwd = currentDir();
            if (string.IsNullOrWhiteSpace(cwd)) return "";
            var full = Path.GetFullPath(cwd);
            // A worktree's `.git` is a FILE pointing at the real gitdir, not a directory —
            // both forms count as "this directory is a checkout top".
            var dotGit = Path.Combine(full, ".git");
            return Directory.Exists(dotGit) || File.Exists(dotGit) ? full : "";
        }
        catch
        {
            return "";
        }
    }

    public static int RunClaim(string[] rest, Func<string, string?> env, Action<string> outLine)
    {
        try { return ClaimCore(rest, env, outLine); }
        catch (Exception ex) { return Fail(outLine, "claim", ex); }
    }

    public static int RunRelease(string[] rest, Func<string, string?> env, Action<string> outLine)
    {
        try { return ReleaseCore(rest, env, outLine); }
        catch (Exception ex) { return Fail(outLine, "release", ex); }
    }

    public static int RunLedger(string[] rest, Func<string, string?> env, Action<string> outLine)
    {
        try { return LedgerCore(rest, env, outLine); }
        catch (Exception ex) { return Fail(outLine, "ledger", ex); }
    }

    /// <summary>
    /// One clear, actionable line (plus what to do about it) and a distinct exit code.
    /// Never swallow: the caller has to know the claim did NOT land.
    /// </summary>
    private static int Fail(Action<string> outLine, string verb, Exception ex)
    {
        outLine($"huddle --{verb} FAILED: {ex.GetType().Name}: {ex.Message}");
        // ASCII hyphens, not em dashes: these modes run in a bare cmd whose output
        // encoding is the OEM codepage, where a non-ASCII dash degrades to '?'.
        outLine("Nothing was recorded. Check HUDDLE_CLAIMS names a writable directory and retry. " +
                "If it fails again, mail the operator and do NOT start editing - with no arbiter " +
                "in this path, an unrecorded claim is invisible to everyone else.");
        return Failed;
    }

    /// <summary>
    /// `--repo <name>` anywhere in the argument list names the repo the paths belong to,
    /// overriding HUDDLE_REPO. Without it a session can only claim inside its OWN repo —
    /// and on 2026-08-22 two myapp sessions edited the same file in netlib (a build
    /// dependency) with no claim because there was no way to say "netlib" (ISSUES.md
    /// I015). Returns the remaining args; repoOverride is null when the flag is absent.
    /// </summary>
    public static string[] SplitRepoFlag(string[] rest, out string? repoOverride)
    {
        repoOverride = null;
        var kept = new List<string>();
        for (int i = 0; i < rest.Length; i++)
        {
            if (rest[i] == "--repo" && i + 1 < rest.Length) { repoOverride = rest[++i].Trim(); continue; }
            kept.Add(rest[i]);
        }
        return kept.ToArray();
    }

    private static int ClaimCore(string[] rest, Func<string, string?> env, Action<string> outLine)
    {
        rest = SplitRepoFlag(rest, out var repoOverride);
        if (rest.Length == 0)
        {
            outLine("usage: huddle --claim [--repo <name>] <repo-relative-path> [more paths...]");
            return Usage;
        }
        if (!AllRelative(rest, "claim", outLine)) return Usage;
        if (!TryContext(env, outLine, out var claimsDir, out var instance, out var repo, out var guid))
            return Usage;
        WarnIfIdentityLiveElsewhere(claimsDir, instance, guid, outLine);
        if (!string.IsNullOrEmpty(repoOverride))
        {
            // A cross-repo claim: the root is the NAMED repo's registered root, never this
            // session's cwd, or the recorded Root would point every reader at the wrong tree.
            var resolver = BuildRepoResolver(claimsDir);
            var root = resolver?.Invoke(repoOverride);
            if (root == null)
            {
                outLine($"huddle --claim: --repo '{repoOverride}' is not a registered repo in huddle.json (or no config could be read). Nothing recorded.");
                return Usage;
            }
            repo = CanonicalRepo(claimsDir, repoOverride);
            env = Override(env, "HUDDLE_REPO_ROOT", root);
        }
        if (string.IsNullOrEmpty(repo))
        {
            // Warn, don't fail: a repo-less claim collides with EVERY repo (see
            // WorkLedgerClaims.ReposCollide), which is the fail-safe direction — it
            // over-reports rather than under-protects. But it must be said, because the
            // success line below would otherwise read "claimed 1 file(s) in  as ..." with
            // a blank where the repo goes, and the claim will shout at unrelated repos
            // until it is released.
            outLine("WARNING: HUDDLE_REPO is not set - this claim is recorded with no repo, so it " +
                    "will be reported as overlapping the same path in EVERY repo.");
        }

        // The ledger's own log goes to the agent's stdout rather than being swallowed.
        // Two things it reports matter to a claimant and are otherwise invisible: a claim
        // file that failed to parse (so it is NOT being counted as a conflict), and a
        // mutex timeout (so the overlap report may be incomplete). Silence on either
        // would recreate the class of failure this whole feature exists to remove.
        // The resolver is what lets an overlap be decided on the physical file rather than
        // the repo NAME it was spelled with (I013). Null when no config can be read, which
        // is the pre-I013 behaviour and never a reason to refuse a claim.
        // The checkout this session is actually in, recorded on the claim so no reader has to
        // infer it from the repo NAME — the name is wrong for every worktree session (I014).
        var claimRoot = ResolveClaimRoot(env, Directory.GetCurrentDirectory);
        // Informational only: it makes "same file, other branch" legible in the report. A
        // failure here is silence, never an error — nothing about a claim depends on it.
        var branch = string.IsNullOrEmpty(claimRoot) ? null : GitHelper.CurrentBranch(claimRoot);

        var claims = new WorkLedgerClaims(
            claimsDir, outLine, BuildRepoResolver(claimsDir), GitWorktrees.Identify);
        // ONE timestamp: the filename stamp and the recorded ClaimedAt must agree, and two
        // reads of UtcNow can straddle a second boundary. The uniquifier is 8 hex digits,
        // not 4 — the claim FILENAME derives from the batch id and File.WriteAllText
        // overwrites, so a collision would destroy an earlier claim's file list while this
        // prints success, and same-second repeat claims are what the protocol encourages.
        var now = DateTime.UtcNow;
        var claim = new WorkLedgerClaim(
            instance, repo,
            NewBatchId(now, Guid.NewGuid().ToString("N")[..8]),
            now, "", rest, guid, Project: "", Root: claimRoot, Branch: branch ?? "");

        var result = LedgerCli.Claim(claims, claim);
        outLine($"claimed {rest.Length} file(s) in {repo} as {instance}");

        // A claim is the WORK record and always lands — dispatch-batch and every persona
        // depend on that. Exclusion is the catalog's job, so take the books too: this is what
        // makes a huddle session visible to a borrower huddle never spawned, and vice versa.
        // A refusal is reported rather than fatal, because the edit itself is now gated by
        // --claim-check reading the same catalog; the agent learns here, and is stopped there.
        var catalog = new FileCatalog(FileCatalog.DirBesideClaims(claimsDir));
        foreach (var f in rest)
        {
            var outcome = catalog.TryCheckOut(repo, f, instance, out var holder, root: claimRoot);
            if (outcome is CheckoutOutcome.CheckedOut or CheckoutOutcome.Renewed) continue;
            if (holder != null && outcome == CheckoutOutcome.HeldByOther)
                outLine($"CHECKED OUT to {holder.Borrower} until {holder.DueAt:yyyy-MM-dd HH:mm}Z: {f}" +
                        $" -> you may NOT edit this file. It is held in the catalog, which records agents" +
                        $" huddle did not start as well as those it did.");
            else
                outLine($"WARNING: could not check out {f} in the catalog - exclusion is degraded for it.");
        }

        foreach (var overlap in result.Overlaps)
        {
            // The claim time is shown because the holder may be a session that has since
            // died: with no live roster there is no way to tell from the ledger alone, and
            // an agent told to "go mail them" needs to judge for itself whether a holder
            // from days ago is worth waiting on. UTC to match every other rendering of a
            // claim time (LedgerCli.Describe, Orchestrator.HandleClaim) — a claim parsed
            // from disk is UTC, but one held in memory need not be.
            outLine($"ALSO HELD BY {overlap.B.SessionId} since {overlap.B.ClaimedAt.ToUniversalTime():yyyy-MM-dd HH:mm}Z: " +
                    $"{string.Join(", ", overlap.SharedFiles)}");
            outLine($"  -> mail {overlap.B.SessionId} and agree who goes first. Do not edit until you have.");
        }

        foreach (var warning in result.MergeWarnings)
        {
            // NOT a conflict and deliberately worded so it cannot be mistaken for one: the two
            // files are in different checkouts, so neither session can overwrite the other and
            // neither has to stop. What they will hit is a merge, and until I014 the ledger
            // reported that as silence. ASCII only - these modes run in a bare cmd on the OEM
            // codepage, where a non-ASCII dash degrades to '?'.
            var where = string.IsNullOrEmpty(warning.B.Branch)
                ? "another checkout"
                : $"branch {warning.B.Branch}";
            outLine($"MERGE RISK: {warning.B.SessionId} holds the same path in {where}: " +
                    $"{string.Join(", ", warning.SharedFiles)}");
            outLine("  -> not a conflict, nobody is blocked - different files on disk. " +
                    "Expect a merge conflict later; tell them what you are changing.");
        }
        return Ok;
    }

    private static int ReleaseCore(string[] rest, Func<string, string?> env, Action<string> outLine)
    {
        rest = SplitRepoFlag(rest, out var repoOverride);
        if (rest.Length == 0)
        {
            outLine("usage: huddle --release [--repo <name>] <repo-relative-path> [more paths...]");
            return Usage;
        }
        if (!AllRelative(rest, "release", outLine)) return Usage;
        if (!TryContext(env, outLine, out var claimsDir, out var instance, out var ownRepo, out var guid))
            return Usage;

        // Release in ONE repo, the same one `--claim` would have used (I018): the named repo, or
        // this session's own. The flag used to be parsed and thrown away, and release matched on
        // path alone, so releasing AGENTS.md in one repo dropped this session's claim on every
        // other repo's AGENTS.md too. A session with no repo recorded keeps the old reach.
        var repo = !string.IsNullOrWhiteSpace(repoOverride) ? CanonicalRepo(claimsDir, repoOverride) : ownRepo;
        var scope = string.IsNullOrWhiteSpace(repo) ? null : repo;

        // The guid keeps a session from releasing a same-named twin's claim (I016). The resolver
        // lets an alias spelling release a claim recorded under the canonical name.
        var claims = new WorkLedgerClaims(claimsDir, outLine, BuildRepoResolver(claimsDir));
        var released = LedgerCli.Release(claims, instance, rest, guid, scope);
        outLine($"released {released} file(s)");

        // Return the books as well, or the lease would hold files nobody is working on until it
        // lapsed — in the same repo the release was scoped to. Only our own checkouts move:
        // CheckIn refuses somebody else's.
        var catalog = new FileCatalog(FileCatalog.DirBesideClaims(claimsDir));
        var back = scope == null
            ? rest.Sum(f => catalog.CheckInAnywhere(f, instance))
            : rest.Count(f => catalog.CheckIn(scope, f, instance));
        if (back > 0) outLine($"checked in {back} file(s) in the catalog");
        return Ok;
    }

    private static int LedgerCore(string[] rest, Func<string, string?> env, Action<string> outLine)
    {
        var claimsDir = env("HUDDLE_CLAIMS");
        if (string.IsNullOrEmpty(claimsDir))
        {
            outLine("HUDDLE_CLAIMS is not set - cannot locate the ledger.");
            return Usage;
        }
        // Claims an older huddle recorded under an alias are shown, and matched, by the repo's
        // registered name, so both spellings of the question get the same answer (I019).
        var claims = new WorkLedgerClaims(claimsDir, outLine).ReadAll()
            .Select(c => c with { Repo = CanonicalRepo(claimsDir, c.Repo) }).ToList();

        var repoFilter = rest.Length > 0 ? rest[0] : null;
        if (!string.IsNullOrWhiteSpace(repoFilter))
        {
            var registered = RegisteredName(claimsDir, repoFilter, out var registryRead);
            // "No claims in X" is an all-clear, and it must not be given for a repo that does not
            // exist. A name that is no longer registered but still holds claims is shown.
            if (registered == null && registryRead &&
                !claims.Any(c => c.Repo.Equals(repoFilter, StringComparison.OrdinalIgnoreCase)))
            {
                outLine($"huddle --ledger: '{repoFilter}' is not a registered repo in huddle.json, so this is not an " +
                        "all-clear. Run `huddle --ledger` with no repo to see everything.");
                return Usage;
            }
            repoFilter = registered ?? repoFilter;
        }
        var text = LedgerCli.Describe(claims, repoFilter);
        foreach (var line in text.TrimEnd().Split('\n'))
            outLine(line.TrimEnd());
        return Ok;
    }

    /// <summary>
    /// Claims are matched on repo-relative paths, so an absolute one records a claim that
    /// can never collide with another session's `src/a.cs` — it prints success and protects
    /// nobody. Agents are actively primed to type absolute paths (the standing house rule
    /// is to name files in full), so this is a usage error worth being loud about rather
    /// than something to silently rewrite: huddle cannot know which repo root to strip.
    /// </summary>
    /// <summary>
    /// The PreToolUse guard: `huddle --claim-check` runs before every Edit/Write in a
    /// spawned session, reads the hook's stdin JSON, and REFUSES the edit (exit 2, reason
    /// on stderr — Claude Code feeds that back to the model) when the file sits inside a
    /// registered repo and this session holds no claim covering it. Until 2026-08-22 the
    /// claim rule was prose in a persona; two sessions edited one netlib file at once
    /// and the only thing that noticed was the operator. This is the enforcement point.
    ///
    /// Allowed without a claim: a file outside every registered repo; huddle's own traffic
    /// and scratch (`ipc/`, `logs/`, `.claude/`, `hooks/`), because mail and scratchpads
    /// are how coordination happens and must never be gated by it; and anything when the
    /// ledger context is missing (a session with no HUDDLE_* is pre-ledger and must not be
    /// stalled — the persona tells it to read the claims dir by hand).
    /// </summary>
    public static int RunClaimCheck(string hookStdinJson, Func<string, string?> env, Action<string> stderr)
    {
        try { return ClaimCheckCore(hookStdinJson, env, stderr); }
        catch (Exception ex)
        {
            // A guard that crashes must fail OPEN with a visible note, never block every edit.
            stderr($"huddle --claim-check: {ex.GetType().Name}: {ex.Message} (edit allowed; guard degraded)");
            return 0;
        }
    }

    public const int Block = 2;

    /// <summary>First 8 chars of a session guid — enough to tell two sessions apart in a
    /// message without printing a full uuid. "(unknown)" when the claim predates OwnerGuid.</summary>
    private static string Short(string? guid) =>
        string.IsNullOrEmpty(guid) ? "(unknown)" : guid.Length <= 8 ? guid : guid[..8];

    internal static int ClaimCheckCore(string hookStdinJson, Func<string, string?> env, Action<string> stderr)
    {
        var claimsDir = env("HUDDLE_CLAIMS") ?? "";
        var instance = env("HUDDLE_INSTANCE") ?? "";
        if (string.IsNullOrEmpty(claimsDir) || string.IsNullOrEmpty(instance)) return 0;

        string? filePath = null;
        using (var doc = System.Text.Json.JsonDocument.Parse(hookStdinJson))
        {
            if (doc.RootElement.TryGetProperty("tool_input", out var ti))
            {
                if (ti.TryGetProperty("file_path", out var fp)) filePath = fp.GetString();
                else if (ti.TryGetProperty("notebook_path", out var np)) filePath = np.GetString();
            }
        }
        if (string.IsNullOrWhiteSpace(filePath)) return 0;
        var full = Path.GetFullPath(filePath);

        // Which registered repo contains it? Longest root wins (roots nest: I013).
        var resolver = BuildRepoResolver(claimsDir);
        if (resolver == null) return 0;
        var configPath = FindConfig(claimsDir);
        if (configPath == null) return 0;
        string? repoName = null, repoRoot = null;
        foreach (var s in HuddleConfig.Load(configPath).Sessions)
        {
            if (string.IsNullOrEmpty(s.Root)) continue;
            var root = Path.GetFullPath(s.Root).TrimEnd('\\', '/');
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            if (repoRoot == null || root.Length > repoRoot.Length) { repoRoot = root; repoName = s.Name; }
        }
        if (repoRoot == null) return 0;

        var rel = Path.GetRelativePath(repoRoot, full).Replace('\\', '/');
        var first = rel.Split('/')[0];
        if (first is "ipc" or "logs" or ".claude" or "hooks") return 0;

        var claims = new WorkLedgerClaims(claimsDir, _ => { }, resolver, GitWorktrees.Identify).ReadAll();
        static string Norm(string p) => p.Replace('\\', '/').TrimStart('.', '/').ToLowerInvariant();

        // The catalog is consulted FIRST and is authoritative, because it is the only record a
        // borrower huddle never spawned can write (see FileCatalog). Two consequences:
        //
        //   * somebody else's live checkout blocks this edit even when no claim exists — the
        //     protection the roster-based path could not give, since IsOrphan read a foreign
        //     claim as dead and ReapOrphans archived it, handing the next agent a false
        //     all-clear on a file somebody was editing;
        //   * a checkout of MY OWN makes the edit legal without a claim, so `huddle --checkout`
        //     is a first-class way in and no agent has to learn two mechanisms.
        //
        // An expired lease is not a holder: the borrower stopped renewing, so the book is back
        // on the shelf and the next agent may take it.
        var catalog = new FileCatalog(FileCatalog.DirBesideClaims(claimsDir));

        // Every allowed edit is a HEARTBEAT. Renew when the caller already holds the file, and
        // take it when the caller is entitled to it but had not checked it out — the gate has
        // just decided this edit is legal, so recording it can only tell other agents more than
        // silence does.
        //
        // Without this a lease is a trap rather than a safeguard: check out five files for an
        // hour, work for ninety minutes, and at minute sixty-one another agent may legitimately
        // take the file you are still editing. Renewing on edit makes the lease track what an
        // agent is DOING instead of what it once intended, and an agent that stops working
        // stops renewing, which is the whole point of a lease. Failure is ignored: a book is
        // still readable when the stamp will not print, and this must never block an edit.
        void Heartbeat()
        {
            try { catalog.TryCheckOut(repoName!, rel, instance, out _, root: repoRoot); }
            catch { /* exclusion degraded, edit already judged legal */ }
        }

        var entry = catalog.Status(repoName!, rel);
        if (entry != null && !entry.IsOverdue(DateTime.UtcNow))
        {
            if (entry.Borrower.Replace(':', '_')
                     .Equals(instance.Replace(':', '_'), StringComparison.OrdinalIgnoreCase))
            {
                Heartbeat();
                return 0;
            }

            stderr($"EDIT BLOCKED by huddle: {repoName}:{rel} is CHECKED OUT to {entry.Borrower} " +
                   $"until {entry.DueAt:yyyy-MM-dd HH:mm}Z.");
            stderr("  That borrower may be an agent huddle did not start, so do not assume it is stale.");
            stderr("  Work on other files, or wait for the due date to lapse. `huddle --catalog` lists everything out.");
            return Block;
        }

        // "Mine" is this INSTANCE, not merely this name. Two sessions can share one
        // `repo:persona` (I016), and on SessionId alone each would read the other's claim
        // as its own and be waved through — the guard would certify exactly the collision
        // it exists to stop. OwnerGuid is the conversation id, unique per session; when
        // both sides carry one they must agree. A claim written before OwnerGuid existed
        // has none, so it still matches by name: an old ledger keeps working, and the
        // failure direction is the safe one (an unclaimed edit is refused, never allowed).
        var myGuid = env("HUDDLE_GUID") ?? "";
        bool IsMine(WorkLedgerClaim c)
        {
            if (!c.SessionId.Equals(instance, StringComparison.OrdinalIgnoreCase)) return false;
            if (string.IsNullOrEmpty(c.OwnerGuid) || string.IsNullOrEmpty(myGuid)) return true;
            return c.OwnerGuid.Equals(myGuid, StringComparison.OrdinalIgnoreCase);
        }

        var mine = claims.Where(IsMine).ToList();
        foreach (var c in mine)
        {
            // A claim matches when it names this file in this repo (by name, or by the
            // recorded Root resolving to the same physical file).
            var sameRepo = c.Repo.Equals(repoName, StringComparison.OrdinalIgnoreCase) ||
                           (!string.IsNullOrEmpty(c.Root) && Path.GetFullPath(c.Root).TrimEnd('\\', '/').Equals(repoRoot, StringComparison.OrdinalIgnoreCase));
            // Entitled by a claim but not yet holding the book: take it now, so a batch
            // dispatched through the claim path becomes visible to a borrower reading the
            // catalog instead of looking like an empty library.
            if (sameRepo && c.Files.Any(f => Norm(f) == Norm(rel))) { Heartbeat(); return 0; }
        }

        var holders = claims
            .Where(c => !IsMine(c))   // not "not my name": a twin sharing my identity IS another holder
            .Where(c => (c.Repo.Equals(repoName, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrEmpty(c.Root) && Path.GetFullPath(c.Root).TrimEnd('\\', '/').Equals(repoRoot, StringComparison.OrdinalIgnoreCase)))
                        && c.Files.Any(f => Norm(f) == Norm(rel)))
            .Select(c => c.SessionId.Equals(instance, StringComparison.OrdinalIgnoreCase)
                ? $"ANOTHER SESSION ALSO CALLED {c.SessionId} (session {Short(c.OwnerGuid)}, yours is {Short(myGuid)}) since {c.ClaimedAt.ToUniversalTime():yyyy-MM-dd HH:mm}Z"
                : $"{c.SessionId} since {c.ClaimedAt.ToUniversalTime():yyyy-MM-dd HH:mm}Z")
            .ToList();

        var ownRepo = (env("HUDDLE_REPO") ?? "").Equals(repoName, StringComparison.OrdinalIgnoreCase);
        var cmd = ownRepo ? $"huddle --claim {rel}" : $"huddle --claim --repo {repoName} {rel}";
        stderr($"EDIT BLOCKED by huddle: {instance} holds no claim on {repoName}:{rel}.");
        if (holders.Count > 0)
            stderr($"  HELD BY {string.Join("; ", holders)} - mail them and agree who goes first.");
        stderr($"  To proceed: run `{cmd}` (read the output - it names any other holder), then retry the edit.");
        return Block;
    }

    private static Func<string, string?> Override(Func<string, string?> env, string key, string value) =>
        k => k == key ? value : env(k);

    private static bool AllRelative(string[] paths, string verb, Action<string> outLine)
    {
        foreach (var p in paths)
        {
            if (!Path.IsPathRooted(p.Trim())) continue;
            outLine($"usage: huddle --{verb} takes REPO-RELATIVE paths (e.g. src/Foo.cs); '{p}' is absolute.");
            outLine("An absolute path never matches another session's claim on the same file, so the " +
                    "claim would be invisible to everyone. Drop the repo root and try again.");
            return false;
        }
        return true;
    }

    /// <summary>
    /// Resolve identity and ledger location. Missing context is a hard failure: writing
    /// a claim to the wrong place is worse than not writing one, because it looks like
    /// success while staying invisible to everyone else.
    /// </summary>
    private static bool TryContext(
        Func<string, string?> env, Action<string> outLine,
        out string claimsDir, out string instance, out string repo, out string guid)
    {
        claimsDir = env("HUDDLE_CLAIMS") ?? "";
        instance = env("HUDDLE_INSTANCE") ?? "";
        repo = env("HUDDLE_REPO") ?? "";
        guid = env("HUDDLE_GUID") ?? "";

        if (string.IsNullOrEmpty(claimsDir))
        {
            outLine("HUDDLE_CLAIMS is not set - cannot locate the ledger.");
            return false;
        }
        if (string.IsNullOrEmpty(instance))
        {
            outLine("HUDDLE_INSTANCE is not set - a claim with no owner is useless.");
            // A session id with no identity is a transcript resumed outside any tracked
            // instance. 2026-12-05: one such session read the identity its old system prompt
            // named, set HUDDLE_INSTANCE to it by hand, and claimed as the live session of that
            // name in another window. Say plainly not to.
            if (!string.IsNullOrEmpty(guid))
                outLine("This session was resumed from a transcript huddle does not track, so it has no identity. " +
                        "Do NOT set HUDDLE_INSTANCE to the identity your instructions name: that identity may be " +
                        "live in another window, and borrowing it makes you its twin. Ask the operator to " +
                        "`recover` this session, which adopts it under its identity.");
            return false;
        }
        repo = CanonicalRepo(claimsDir, repo);
        return true;
    }

    /// <summary>
    /// Warn when huddle's state file records this claim's identity as live under a DIFFERENT
    /// session id than the claimant's HUDDLE_GUID: two sessions are using one identity.
    /// 2026-12-05: an unadopted, recovered session claimed as `workspace:researcher` while the
    /// tracked researcher ran in another window.
    /// <para>A detector, not a gate: it must never block or refuse a claim (a stale state file
    /// would block legitimate work), and it names no culprit, only the two ids. It says
    /// nothing without a HUDDLE_GUID, because without one there is no evidence. Off switch:
    /// the <c>claimIdentityWarning</c> setting. Any read failure means silence.</para>
    /// </summary>
    private static void WarnIfIdentityLiveElsewhere(string claimsDir, string instance, string guid, Action<string> outLine)
    {
        if (string.IsNullOrEmpty(guid)) return;
        try
        {
            var configPath = FindConfig(claimsDir);
            if (configPath != null)
            {
                try { if (!HuddleConfig.Load(configPath).Settings.Bool("claimIdentityWarning")) return; }
                catch { /* unreadable config: the default (on) applies */ }
            }

            var configDir = ConfigDirFor(claimsDir);
            if (configDir == null) return;
            var live = SessionState.LoadEntries(Path.Combine(configDir, "logs", "state.json"))
                .FirstOrDefault(e => e.Status == "live" && !string.IsNullOrEmpty(e.SessionId) &&
                                     e.InstanceId.Equals(instance, StringComparison.OrdinalIgnoreCase));
            if (live == null || string.Equals(live.SessionId, guid, StringComparison.OrdinalIgnoreCase)) return;

            outLine($"WARNING: huddle's state file records '{instance}' as live under session {live.SessionId}, " +
                    $"but this shell's HUDDLE_GUID is {guid}. Two sessions are using one identity, so they share " +
                    "one mailbox and one claim owner. The claim is recorded; tell the operator before you edit.");
        }
        catch { /* a detector never costs the claim */ }
    }
}
