namespace Huddle;

/// <summary>
/// Which console host huddle's OWN window is launched under.
///
/// <para>Under Windows Terminal a console process owns no top-level window — the window
/// belongs to the shared WindowsTerminal process (see SessionWindow) — so there is no
/// taskbar button, and ConsoleIcon's WM_SETICON has nothing to bite on. Under conhost the
/// process owns a real window and the embedded icon shows. Measured 2026-09-05: the same
/// build reports MainWindowHandle 0 under Terminal and a real handle under conhost.</para>
///
/// <para>This decides only how huddle launches HUDDLE (the Start-menu shortcut, and the
/// peek launcher's start-one branch). Session consoles belong to SessionManager and are
/// untouched; the machine's own default-terminal setting is never edited.</para>
/// </summary>
public static class ConsoleHost
{
    public const string Conhost = "conhost";
    public const string Terminal = "terminal";

    public static bool IsValid(string? value) =>
        Conhost.Equals(value, StringComparison.OrdinalIgnoreCase)
        || Terminal.Equals(value, StringComparison.OrdinalIgnoreCase);

    /// <summary>Full path to the system conhost, not the bare name: a bare "conhost.exe"
    /// resolves against PATH, and a shortcut written today would break if PATH ever
    /// disagreed with it later.</summary>
    public static string ConhostPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.System), "conhost.exe");

    /// <summary>
    /// The (FileName, Arguments) pair to launch <paramref name="exePath"/> with. Pure —
    /// no shell, no process, no registry — so the decision is testable without a desktop.
    /// </summary>
    public static (string FileName, string Arguments) Wrap(string exePath, string args, string setting)
    {
        var extra = string.IsNullOrWhiteSpace(args) ? "" : args.Trim();
        if (Terminal.Equals(setting, StringComparison.OrdinalIgnoreCase))
            return (exePath, extra);

        var quoted = QuoteArg(exePath);
        return (ConhostPath, extra.Length == 0 ? quoted : quoted + " " + extra);
    }

    /// <summary>
    /// One argument, quoted so the receiving process's argv parse (the CRT rules, which
    /// CommandLineToArgvW shares) hands it back unchanged.
    ///
    /// <para>Wrapping in quotes when there is a space is not enough. A trailing backslash
    /// escapes the closing quote — <c>--config "C:\My Repos\"</c> came back as one argument
    /// that ran on into the next — and an embedded quote ended the argument early. Either way
    /// a relaunched huddle resolved a different config from the one that was typed.</para>
    /// </summary>
    public static string QuoteArg(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0) return arg;

        var sb = new System.Text.StringBuilder("\"");
        int backslashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\') { backslashes++; continue; }
            // Backslashes are literal unless they precede a quote; before one, each must be
            // doubled and the quote itself escaped.
            if (c == '"') sb.Append('\\', backslashes * 2 + 1);
            else sb.Append('\\', backslashes);
            sb.Append(c);
            backslashes = 0;
        }
        sb.Append('\\', backslashes * 2);   // they precede the closing quote
        sb.Append('"');
        return sb.ToString();
    }
}
