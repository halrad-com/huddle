namespace Huddle;

/// <summary>
/// huddle's command-line surface.
///
/// <para>Windows spelling (<c>/unregister</c>) is the documented form — this is a
/// Windows-only program and <c>--</c> is a POSIX import that arrived with the .NET
/// tooling, not a platform convention. The <c>--</c> spellings stay accepted, because
/// shortcuts already written (including pinned taskbar copies huddle cannot reach) pass
/// <c>--peek</c>, and breaking those would be a worse bug than the inconsistency.</para>
///
/// <para><b>Anything that looks like an option and is not one is REFUSED.</b> This is the
/// whole point of the file. <c>huddle -unregister</c> — one hyphen instead of two — used to
/// miss the exact-match dispatch, fall through to a normal startup, boot the orchestrator,
/// and REGISTER: the precise opposite of what was typed, silently, exit code 0, at the one
/// moment the operator was trying to clean up. Every flag had the same hole, and
/// <c>--help</c> was not a flag at all, so asking for help booted an orchestrator and wrote
/// two Start-menu shortcuts and two registry keys as a side effect.</para>
/// </summary>
public static class CliArgs
{
    /// <summary>
    /// Every option huddle actually dispatches, in canonical (--) form.
    ///
    /// <para>This list and the dispatch arms in Program.cs are two records of one fact, so
    /// CliArgsTests reads Program.cs and fails when they disagree. They did: this table was
    /// written on 2026-09-05, the circulation verbs landed on 2026-09-12, the two met in a
    /// merge that reconciled the text cleanly, and every <c>--catalog</c> / <c>--checkout</c>
    /// was refused as a typo from then on.</para>
    /// </summary>
    public static readonly string[] Known =
    [
        "--register", "--unregister", "--peek", "--help",
        "--settings", "--set", "--unset", "--config",
        "--claim", "--release", "--ledger", "--claim-check",
        "--checkout", "--checkin", "--catalog", "--status",
        "--seed", "--send", "--inbox", "--done",
        "--inject", "--cred-log", "--projects-html", "--force",
    ];

    /// <summary>
    /// Does this token read as an option? A leading '-' always does. A leading '/' does
    /// only when it cannot be a path: "/c" is an option, "/tmp/x.json" is a file someone
    /// passed to --config and must be left alone.
    /// </summary>
    public static bool LooksLikeOption(string arg) =>
        arg.Length > 1
        && (arg[0] == '-'
            || (arg[0] == '/'
                && !arg.Contains('\\')
                && !arg.Contains('.')
                && !arg[1..].Contains('/')));

    /// <summary>Canonical form of one token: /register becomes --register, /? becomes
    /// --help, /c becomes -c, and --UNREGISTER becomes --unregister. A token that maps to
    /// nothing huddle knows is returned unchanged, so the caller refuses it BY NAME rather
    /// than guessing at it.
    ///
    /// <para>Case is folded for the -- spelling too, not only the / one. The guard used to
    /// accept <c>--UNREGISTER</c> case-insensitively while dispatch compared ordinally, so
    /// it passed the refusal, matched no arm, booted the orchestrator and REGISTERED.
    /// Folding here makes the guard and dispatch read the same token.</para></summary>
    public static string Canonical(string arg)
    {
        if (arg.Length > 1 && arg[0] == '/')
        {
            if (arg == "/?") return "--help";
            if (arg.Equals("/c", StringComparison.OrdinalIgnoreCase)) return "-c";
            var dashed = "--" + arg[1..].ToLowerInvariant();
            if (Known.Contains(dashed)) return dashed;
        }
        else if (arg.Length > 2 && arg.StartsWith("--", StringComparison.Ordinal))
        {
            var lower = arg.ToLowerInvariant();
            if (Known.Contains(lower)) return lower;
        }
        return arg;
    }

    /// <summary>
    /// Canonicalise every token, skipping the VALUE after a config flag so a path that
    /// happens to start with '/' is never rewritten into an option.
    /// </summary>
    public static string[] Normalize(string[] args)
    {
        var result = new string[args.Length];
        for (int i = 0; i < args.Length; i++)
        {
            var canon = Canonical(args[i]);
            result[i] = canon;
            if (ConfigPathResolver.IsConfigFlag(canon) && i + 1 < args.Length)
            {
                result[i + 1] = args[i + 1];   // the value, verbatim
                i++;
            }
        }
        return result;
    }

    /// <summary>
    /// The operator-facing refusal for args[0], or null when there is nothing to refuse.
    /// Only the FIRST token is judged: everything huddle dispatches on is positional there,
    /// and a stray option deeper in the line belongs to a verb that can speak for itself.
    /// </summary>
    public static string? UnknownOption(string[] args)
    {
        if (args.Length == 0) return null;
        var first = args[0];
        if (!LooksLikeOption(first)) return null;

        var canon = Canonical(first);
        if (canon == "-c" || Known.Contains(canon)) return null;

        var near = Nearest(canon);
        var suggestion = near != null ? $" — did you mean '{Windows(near)}'?" : "";
        return $"huddle: unknown option '{first}'{suggestion} (see: huddle /?)";
    }

    /// <summary>
    /// True when help was asked for anywhere on the line. Position-independent for the
    /// reason --peek and the settings verbs are (S3): <c>huddle --config x.json /?</c> is a
    /// natural thing to type, and matching args[0] alone let it fall through to a full
    /// startup that wrote the Start-menu entry instead of printing usage. A --config VALUE
    /// that happens to spell the flag is skipped.
    /// </summary>
    public static bool HelpRequested(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (ConfigPathResolver.IsConfigFlag(args[i])) { i++; continue; }
            if (args[i] == "--help") return true;
        }
        return false;
    }

    /// <summary>
    /// The last fence before the orchestrator boots: the refusal for anything still on the
    /// line, or null when only <c>[--config path]</c> remains.
    ///
    /// <para>UnknownOption judges args[0]; this judges what NO dispatch arm took. Every
    /// fall-through bug this file exists for has the same shape — a token huddle did not act
    /// on reached the startup path and the startup path registered — and a table can only
    /// catch the tokens it lists. <c>huddle /inject 1234</c> (text missing),
    /// <c>huddle /cred-log</c>, <c>huddle /force</c>, <c>huddle /config</c> with no path: all
    /// were "known", all booted. The orchestrator takes a config path and nothing else, so
    /// anything else here is refused by name, whatever produced it.</para>
    /// </summary>
    public static string? Unhandled(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (ConfigPathResolver.IsConfigFlag(a))
            {
                if (i + 1 < args.Length) { i++; continue; }
                return $"huddle: '{Windows(a)}' needs a path (see: huddle /?)";
            }
            if (Known.Contains(a))
                return $"huddle: '{Windows(a)}' is incomplete or out of place — nothing was done (see: huddle /?)";
            return LooksLikeOption(a)
                ? UnknownOption([a]) ?? $"huddle: '{a}' cannot be used here (see: huddle /?)"
                : $"huddle: unexpected argument '{a}' (see: huddle /?)";
        }
        return null;
    }

    /// <summary>The Windows spelling of a canonical flag, for messages the operator reads.</summary>
    public static string Windows(string canonicalFlag) =>
        canonicalFlag.StartsWith("--", StringComparison.Ordinal) ? "/" + canonicalFlag[2..] : canonicalFlag;

    /// <summary>Closest known flag within a small edit distance, or null. Mirrors the
    /// "did you mean" the settings catalog already gives for a mistyped key.</summary>
    private static string? Nearest(string arg)
    {
        var probe = arg.TrimStart('-', '/').ToLowerInvariant();
        string? best = null;
        int bestDistance = int.MaxValue;
        foreach (var known in Known)
        {
            var d = Distance(probe, known[2..]);
            if (d < bestDistance) { bestDistance = d; best = known; }
        }
        return bestDistance <= 3 ? best : null;
    }

    private static int Distance(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    /// <summary>Usage. Windows spelling, because that is the form this program documents.</summary>
    public static string Usage() =>
        """
        huddle — Claude Code session orchestrator

        Run with no options to start the orchestrator console.

          /register          write the Start-menu entry, AUMID and App Paths
          /unregister        remove them
          /peek              summon the session switcher (starts huddle if none is running)
          /settings          list settings and their sources
          /set <key> <val>   change a setting
          /unset <key>       clear a setting back to its default
          /config <path>     use this huddle.json instead of the one in the current directory
          /?                 this help

        Sharing a working tree with other agents (each verb prints its full usage when
        it is short of arguments):

          /catalog                         what is checked out, by whom, until when
          /checkout --as <name> <paths>    take files before editing them
          /checkin --as <name> --all       return them after committing
          /status <path>                   who holds one file
          /claim, /release, /ledger        the work record huddle-spawned sessions keep

        Mail between agents, Claude or Codex (add --root <dir> for a folder machines share):

          /seed [<dir>]                    write the WELCOME.md that explains the mail folder
          /send --as <me> --to <them> --subject <text> --body <text>
          /inbox --as <handle>             your unread mail
          /done --as <handle> <file>       move handled mail to processed/

        The POSIX spellings (--register and so on) are also accepted.
        Anything else that starts with - or / is refused rather than ignored.
        """;
}
