using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Huddle;

/// <summary>
/// Double-clicking huddle.exe must give a window with huddle's icon on it.
///
/// <para>It did not, and no shortcut fix could make it. A shortcut only shapes launches
/// THROUGH the shortcut; clicking the exe in Explorer goes straight to whatever console
/// host Windows defaults to. On Windows 11 that is Windows Terminal, where the console
/// window belongs to the shared WindowsTerminal process — huddle owns no top-level window
/// (MainWindowHandle 0), gets no taskbar button, and ConsoleIcon's WM_SETICON has nothing
/// to bite on.</para>
///
/// <para>So huddle checks who owns its console and, if it is not conhost, relaunches itself
/// under conhost and exits. The second process owns a real window and its embedded icon
/// shows.</para>
///
/// <para>Three fences, because a relaunch that misfires is worse than no icon:
/// an environment variable the child carries, so a relaunch can never loop;
/// redirected stdin is left alone, so scripts and test harnesses are never handed a
/// window they did not ask for; and the whole thing is off when consoleHost is
/// <c>terminal</c>.</para>
/// </summary>
public static class ConsoleHostRelaunch
{
    /// <summary>Set on the child. Its presence is what makes a loop impossible.</summary>
    public const string GuardVariable = "HUDDLE_CONSOLE_HOST_RELAUNCHED";

    /// <summary>True in the process a relaunch started.</summary>
    public static bool IsRelaunchedChild =>
        Environment.GetEnvironmentVariable(GuardVariable) == "1";

    /// <summary>
    /// Whether the relaunched child should keep its window open after exiting. The child's
    /// conhost window closes the moment it returns, and the parent tab has already exited
    /// 0, so a startup failure would otherwise be a flash and nothing else. Only the child,
    /// only on failure, and never with redirected input — a script must not hang on a key.
    /// </summary>
    public static bool ShouldHoldWindow(int exitCode, bool relaunchedChild, bool inputRedirected) =>
        exitCode != 0 && relaunchedChild && !inputRedirected;

    /// <summary>Hold the window per <see cref="ShouldHoldWindow"/>. Never throws.</summary>
    public static void HoldWindowIfFailed(int exitCode)
    {
        try
        {
            if (!ShouldHoldWindow(exitCode, IsRelaunchedChild, Console.IsInputRedirected)) return;
            Console.Error.WriteLine();
            Console.Error.WriteLine($"huddle exited with code {exitCode}. Press any key to close this window.");
            Console.ReadKey(intercept: true);
        }
        catch { /* no console to hold: nothing to show anyway */ }
    }

    /// <summary>
    /// The decision, computed pure for tests. <paramref name="hostProcessName"/> is the
    /// process owning this console ("windowsterminal", "conhost", "openconsole"), or null
    /// when it cannot be determined — in which case huddle stays put rather than guessing.
    /// </summary>
    public static bool ShouldRelaunch(
        string? hostProcessName, string setting, bool alreadyRelaunched, bool inputRedirected)
    {
        if (alreadyRelaunched) return false;
        if (inputRedirected) return false;
        if (!ConsoleHost.Conhost.Equals(setting, StringComparison.OrdinalIgnoreCase)) return false;
        if (string.IsNullOrEmpty(hostProcessName)) return false;
        return !hostProcessName.Equals("conhost", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Relaunch under conhost if this console's host cannot give huddle a window. Returns
    /// true when the caller should exit because a replacement is starting. Never throws:
    /// a failed relaunch falls through to running here, iconless but working.
    /// </summary>
    public static bool TryRelaunch(string[] args, Action<string> log)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe) || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return false;   // dotnet-run host: not a binary anyone double-clicks

            var configPath = Path.GetFullPath(
                ConfigPathResolver.Resolve(args, Directory.GetCurrentDirectory(), ShellRegistration.RegisteredRoot));
            var setting = PeekLauncher.ReadConsoleHostSetting(configPath);

            if (!ShouldRelaunch(
                    HostProcessName(),
                    setting,
                    Environment.GetEnvironmentVariable(GuardVariable) == "1",
                    Console.IsInputRedirected))
                return false;

            var quotedArgs = string.Join(" ", args.Select(ConsoleHost.QuoteArg));
            var (file, launchArgs) = ConsoleHost.Wrap(exe, quotedArgs, ConsoleHost.Conhost);

            var psi = new ProcessStartInfo(file)
            {
                Arguments = launchArgs,
                UseShellExecute = false,   // false, so the guard variable is inherited
                WorkingDirectory = Directory.GetCurrentDirectory(),
            };
            psi.Environment[GuardVariable] = "1";
            Process.Start(psi);
            // Said in the tab being left behind, so a window appearing elsewhere is never a
            // mystery — and so is the way to stop it.
            log("huddle: opened in its own window, so it gets a taskbar icon. To stay in this tab: huddle /set consoleHost terminal");
            return true;
        }
        catch (Exception ex)
        {
            // An icon is never worth failing a launch over.
            log($"console host: staying put ({ex.Message})");
            return false;
        }
    }

    /// <summary>The process that owns this console window, or null. Thin by convention —
    /// the decision above is what the tests cover.</summary>
    private static string? HostProcessName()
    {
        try
        {
            var hwnd = ConsoleIcon.ConsoleWindow();
            if (hwnd == IntPtr.Zero) return null;
            _ = GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return null;
            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch { return null; }
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
}
