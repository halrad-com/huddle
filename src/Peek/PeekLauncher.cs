using System.Diagnostics;

namespace Huddle;

public enum PeekLaunch { Signalled, StartHuddle, Failed }

/// <summary>
/// <c>huddle --peek</c>: the pinned taskbar button.
///
/// <para>Follows corelib's <c>mediaappLauncher.OpenOrFocus</c> shape. Detect a running
/// instance first, act accordingly, never throw, and log a typed result so an operator
/// can see why a click did or did not surface anything. One button that is correct
/// whether or not huddle is already up: it raises the switcher when huddle is running,
/// and starts huddle when it is not.</para>
/// </summary>
public static class PeekLauncher
{
    public static PeekLaunch Decide(bool signalled) =>
        signalled ? PeekLaunch.Signalled : PeekLaunch.StartHuddle;

    /// <summary>
    /// True when <c>--peek</c> appears anywhere in <paramref name="args"/>.
    ///
    /// <para>Position-independent for the reason the settings dispatch is (S3): matching
    /// <c>args[0]</c> only means <c>huddle --config x.json --peek</c> falls through the
    /// launcher and boots a second orchestrator the singleton mutex then refuses, in a
    /// red banner. A <c>--config</c> VALUE that happens to spell the verb is skipped, so
    /// a file really named <c>--peek</c> cannot hijack the dispatch.</para>
    /// </summary>
    public static bool IsPeek(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (ConfigPathResolver.IsConfigFlag(args[i])) { i++; continue; }   // skip its value
            if (args[i] == "--peek") return true;
        }
        return false;
    }

    /// <summary>
    /// The consoleHost setting, read the way the orchestrator reads it. The launcher is
    /// dispatched before config load (Program.cs), so it uses HuddleConfig.ReadSettings
    /// rather than booting the whole config — the same loader rules, not a second copy of
    /// them. Never throws: an absent, unreadable or refused config falls back to the
    /// catalog default, because a click must not fail over a setting.
    /// </summary>
    public static string ReadConsoleHostSetting(string configPath)
    {
        try
        {
            var host = HuddleConfig.ReadSettings(configPath)?.Get("consoleHost").Value?.Trim();
            return ConsoleHost.IsValid(host) ? host!.ToLowerInvariant() : ConsoleHost.Conhost;
        }
        catch { return ConsoleHost.Conhost; }
    }

    /// <summary>
    /// What the start-one branch hands the huddle it starts: the config this launcher
    /// resolved, by full path. It used to pass nothing and rely on the working directory,
    /// so <c>huddle --config D:\x\alt.json --peek</c> on a cold machine started an
    /// orchestrator on <c>D:\x\huddle.json</c> — or templated a new one — instead of alt.json.
    /// </summary>
    public static string StartArguments(string configPath) =>
        "--config " + ConsoleHost.QuoteArg(configPath);

    public static int Run(string[] args, Action<string> log)
    {
        try
        {
            // The same three-arg resolve Program.Main uses, and for the same reason: from
            // a config-less cwd (Win+R, or a pinned shortcut whose working directory has
            // moved) the cwd-only overload names a huddle.json that is not there, so the
            // signal event is computed for the wrong root, TrySignal reports false with a
            // huddle plainly running, and the "started one" branch launches an instance
            // the mutex refuses.
            var configPath = Path.GetFullPath(
                ConfigPathResolver.Resolve(args, Directory.GetCurrentDirectory(), ShellRegistration.RegisteredRoot));
            var configDir = Path.GetDirectoryName(configPath) ?? ".";

            switch (Decide(PeekSignal.TrySignal(configDir)))
            {
                case PeekLaunch.Signalled:
                    // Not decoration. TrySignal proves only that some process holds the
                    // event, never that the summon reached the screen: the listener runs
                    // PeekController.Show synchronously and Show blocks on ui.Join(), so
                    // while an overlay is already up the listener is parked and the event
                    // is still opened, still set, and still reported true. Without this
                    // line every such click exits 0 in silence, and the class doc above
                    // promises the operator can see why a click did or did not surface
                    // anything.
                    log($"peek: signalled the huddle for {configDir}");
                    return 0;

                case PeekLaunch.StartHuddle:
                    var exe = Environment.ProcessPath;
                    if (string.IsNullOrEmpty(exe))
                    { log("peek: cannot determine the running exe path"); return 3; }

                    // Same host the Start-menu shortcut uses. Without this, clicking the
                    // pinned button on a cold machine starts an instance under whatever
                    // host Windows picks — and under Terminal that instance owns no
                    // window, so it has no taskbar icon while a shortcut-launched one
                    // does. One setting, both paths.
                    var (file, launchArgs) = ConsoleHost.Wrap(
                        exe, StartArguments(configPath), ReadConsoleHostSetting(configPath));
                    Process.Start(new ProcessStartInfo(file)
                    {
                        Arguments = launchArgs,
                        UseShellExecute = true,
                        WorkingDirectory = configDir,
                    });
                    log($"peek: no huddle running for {configDir}; started one");
                    return 0;
            }

            return 3;
        }
        catch (Exception ex)
        {
            log($"peek: {ex.Message}");
            return 3;
        }
    }
}
