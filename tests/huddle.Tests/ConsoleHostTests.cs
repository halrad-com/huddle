using Huddle;
using Xunit;

namespace HuddleTests;

// consoleHost setting (spec 2026-09-05-console-host-setting-design.md).
public class ConsoleHostTests
{
    [Fact]
    public void Conhost_wraps_the_exe_as_an_argument()
    {
        var (file, args) = ConsoleHost.Wrap(@"C:\x\huddle.exe", "", ConsoleHost.Conhost);
        Assert.EndsWith(@"\conhost.exe", file, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(@"C:\x\huddle.exe", args);
    }

    [Fact]
    public void Terminal_leaves_the_launch_untouched()
    {
        var (file, args) = ConsoleHost.Wrap(@"C:\x\huddle.exe", "", ConsoleHost.Terminal);
        Assert.Equal(@"C:\x\huddle.exe", file);
        Assert.Equal("", args);
    }

    // A published huddle under "C:\Program Files\..." is the ordinary case, and an
    // unquoted space would hand conhost two arguments instead of one path.
    [Fact]
    public void A_path_with_spaces_is_quoted_for_conhost()
    {
        var (_, args) = ConsoleHost.Wrap(@"C:\Program Files\h\huddle.exe", "", ConsoleHost.Conhost);
        Assert.Equal("\"C:\\Program Files\\h\\huddle.exe\"", args);
    }

    [Fact]
    public void Extra_arguments_follow_the_exe_under_conhost()
    {
        var (_, args) = ConsoleHost.Wrap(@"C:\x\huddle.exe", "--peek", ConsoleHost.Conhost);
        Assert.Equal(@"C:\x\huddle.exe --peek", args);
    }

    [Fact]
    public void Extra_arguments_survive_under_terminal()
    {
        var (file, args) = ConsoleHost.Wrap(@"C:\x\huddle.exe", "--peek", ConsoleHost.Terminal);
        Assert.Equal(@"C:\x\huddle.exe", file);
        Assert.Equal("--peek", args);
    }

    // Judged by the parser that will actually read it, not by the string we expect: the
    // relaunched huddle's argv comes from CommandLineToArgvW's rules, so round-trip through
    // it. A trailing backslash used to escape the closing quote and run the argument on.
    [Theory]
    [InlineData("plain")]
    [InlineData(@"C:\My Repos\huddle.json")]
    [InlineData(@"C:\My Repos\")]
    [InlineData(@"\\server\share dir\")]
    [InlineData("say \"hi\"")]
    [InlineData(@"a\\""b c")]
    [InlineData("")]
    public void A_quoted_argument_reaches_the_child_unchanged(string arg)
    {
        var line = "huddle.exe " + ConsoleHost.QuoteArg(arg) + " --peek";
        Assert.Equal(["huddle.exe", arg, "--peek"], ParseArgv(line));
    }

    [Fact]
    public void An_argument_with_nothing_to_quote_is_left_alone()
        => Assert.Equal(@"C:\x\huddle.json", ConsoleHost.QuoteArg(@"C:\x\huddle.json"));

    private static string[] ParseArgv(string commandLine)
    {
        var argv = CommandLineToArgvW(commandLine, out var count);
        try
        {
            var result = new string[count];
            for (int i = 0; i < count; i++)
                result[i] = System.Runtime.InteropServices.Marshal.PtrToStringUni(
                    System.Runtime.InteropServices.Marshal.ReadIntPtr(argv, i * IntPtr.Size))!;
            return result;
        }
        finally { LocalFree(argv); }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string lpCmdLine, out int pNumArgs);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [Theory]
    [InlineData("conhost", true)]
    [InlineData("terminal", true)]
    [InlineData("CONHOST", true)]
    [InlineData("wt", false)]
    [InlineData("", false)]
    public void IsValid_accepts_only_the_two_hosts(string value, bool expected)
        => Assert.Equal(expected, ConsoleHost.IsValid(value));
}

public class ConsoleHostSettingTests
{
    [Fact]
    public void Default_is_conhost_so_the_icon_works_without_configuring_anything()
    {
        var s = ResolvedSettings.Defaults();
        Assert.Equal(ConsoleHost.Conhost, s.Get("consoleHost").Value);
    }

    [Fact]
    public void Terminal_is_accepted_and_stored_lowercased()
    {
        Assert.True(SettingsCatalog.TryGet("consoleHost", out var def));
        Assert.True(SettingsLoader.TryParseRaw(def, "  TERMINAL ", out var value, out _));
        Assert.Equal("terminal", value);
    }

    [Fact]
    public void An_unknown_host_is_refused_and_the_message_names_both_legal_values()
    {
        Assert.True(SettingsCatalog.TryGet("consoleHost", out var def));
        Assert.False(SettingsLoader.TryParseRaw(def, "wt", out _, out var why));
        Assert.Contains("conhost", why);
        Assert.Contains("terminal", why);
    }

    // Startup, not Live: it changes what a LAUNCH writes, nothing in the running process.
    [Fact]
    public void Applies_at_startup()
    {
        Assert.True(SettingsCatalog.TryGet("consoleHost", out var def));
        Assert.Equal(SettingApplies.Startup, def.Applies);
    }
}
