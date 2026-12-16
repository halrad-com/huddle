using System.Text.Json;
using Huddle;
namespace Huddle.Tests;

/// <summary>
/// Mail for any agent: huddle seeds a folder with WELCOME.md, and from then on it is plain
/// folders and files that the verbs only help write.
/// </summary>
public class MailCommandsTests : IDisposable
{
    private readonly string _root;
    private readonly List<string> _out = new();
    private static readonly DateTime Now = new(2026, 10, 24, 22, 30, 0, DateTimeKind.Utc);
    private static string? NoEnv(string _) => null;

    public MailCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "huddle-mail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private int Send(params string[] args) =>
        MailCommands.RunSend([.. args, "--root", _root], NoEnv, _out.Add, _root, _root, Now);

    private string[] Inbox(string folder) =>
        Directory.GetFiles(Path.Combine(_root, folder, "inbox"), "*.json");

    // The test binary sits inside the huddle repo, so walking up from it finds mail/WELCOME.md.
    private static readonly string Bin = AppContext.BaseDirectory;

    private static string Source() =>
        MailCommands.WelcomeSource("", Bin) ?? throw new Exception("mail/WELCOME.md not found above the test binary");

    [Fact]
    public void Seed_copies_huddles_own_welcome_into_a_new_folder()
    {
        var shared = Path.Combine(_root, "sipc");

        Assert.Equal(0, MailCommands.RunSeed([shared], NoEnv, _out.Add, _root, Bin));

        Assert.Equal(File.ReadAllText(Source()), File.ReadAllText(Path.Combine(shared, MailCommands.WelcomeFile)));
    }

    [Fact]
    public void Seed_leaves_an_existing_welcome_alone()
    {
        var path = Path.Combine(_root, MailCommands.WelcomeFile);
        File.WriteAllText(path, "edited by hand");

        Assert.Equal(0, MailCommands.RunSeed([_root], NoEnv, _out.Add, _root, Bin));

        Assert.Equal("edited by hand", File.ReadAllText(path));
    }

    [Fact]
    public void The_example_mail_in_the_welcome_is_mail_huddle_can_read()
    {
        // An agent without huddle copies this line. It has to parse.
        var line = File.ReadAllLines(Source()).Single(l => l.TrimStart().StartsWith("{\"from\""));

        var msg = IpcManager.TryParse(line, "example", _ => { });

        Assert.NotNull(msg);
        Assert.Equal("one line", msg!.Subject);
    }

    [Fact]
    public void Sent_mail_is_mail_huddle_can_read()
    {
        Assert.Equal(0, Send("--as", "codex:review", "--to", "app_architect",
                             "--subject", "a \"quoted\" C:\\path", "--body", "line one\nline two"));

        var file = Assert.Single(Inbox("app_architect"));
        Assert.Equal("001-from-codex_review-20261024T223000Z.json", Path.GetFileName(file));
        var msg = IpcManager.TryParse(File.ReadAllText(file), "sent", _ => throw new Exception("needed repair"));
        Assert.NotNull(msg);
        Assert.Equal("codex:review", msg!.From);
        Assert.Equal("app_architect", msg.To);
        Assert.Equal("a \"quoted\" C:\\path", msg.Subject);
        Assert.Equal("line one\nline two", msg.BodyText);
    }

    [Fact]
    public void A_colon_handle_lands_in_the_folder_huddle_sessions_already_use()
    {
        Send("--as", "codex", "--to", "otherapp:architect", "--subject", "s", "--body", "b");

        Assert.Single(Inbox("otherapp_architect"));
    }

    [Fact]
    public void Body_file_sends_the_file()
    {
        var md = Path.Combine(_root, "review.md");
        File.WriteAllText(md, "# Review\n\nall good");

        Send("--as", "a", "--to", "b", "--subject", "s", "--body-file", md);

        var msg = IpcManager.TryParse(File.ReadAllText(Assert.Single(Inbox("b"))), "m", _ => { });
        Assert.Equal("# Review\n\nall good", msg!.BodyText);
    }

    [Fact]
    public void Numbering_never_reuses_a_name_already_in_processed()
    {
        Send("--as", "a", "--to", "b", "--subject", "first", "--body", "1");
        var first = Path.GetFileName(Assert.Single(Inbox("b")));
        MailCommands.RunDone(["--as", "b", "--root", _root, first], NoEnv, _out.Add, _root, _root);

        Send("--as", "a", "--to", "b", "--subject", "second", "--body", "2");

        Assert.NotEqual(first, Path.GetFileName(Assert.Single(Inbox("b"))));
        Assert.True(File.Exists(Path.Combine(_root, "b", "processed", first)));
    }

    [Fact]
    public void Inbox_lists_unread_and_done_moves_it_to_processed()
    {
        Send("--as", "a", "--to", "b", "--subject", "hello there", "--body", "x");
        var name = Path.GetFileName(Assert.Single(Inbox("b")));

        _out.Clear();
        MailCommands.RunInbox(["--as", "b", "--root", _root], NoEnv, _out.Add, _root, _root);
        Assert.Contains(_out, l => l.Contains(name) && l.Contains("from a: hello there"));

        Assert.Equal(0, MailCommands.RunDone(["--as", "b", "--root", _root, name], NoEnv, _out.Add, _root, _root));
        Assert.Empty(Inbox("b"));
        Assert.True(File.Exists(Path.Combine(_root, "b", "processed", name)));
    }

    [Fact]
    public void Without_root_the_mail_goes_to_the_ipc_folder_found_above()
    {
        Directory.CreateDirectory(Path.Combine(_root, "ipc", "workledger"));
        var cwd = Directory.CreateDirectory(Path.Combine(_root, "some", "repo")).FullName;

        var code = MailCommands.RunSend(["--as", "a", "--to", "b", "--subject", "s", "--body", "x"],
                                        NoEnv, _out.Add, cwd, cwd, Now);

        Assert.Equal(0, code);
        Assert.Single(Directory.GetFiles(Path.Combine(_root, "ipc", "b", "inbox"), "*.json"));
    }

    [Fact]
    public void Send_without_a_recipient_prints_usage_and_writes_nothing()
    {
        Assert.Equal(2, Send("--as", "a", "--subject", "s"));

        Assert.Contains(_out, l => l.StartsWith("usage: huddle --send"));
        Assert.Empty(Directory.GetDirectories(_root));
    }

    [Fact]
    public void A_root_that_is_not_there_is_refused_rather_than_created()
    {
        var missing = Path.Combine(_root, "S-drive-not-connected");

        var code = MailCommands.RunSend(["--as", "a", "--to", "b", "--subject", "s", "--root", missing],
                                        NoEnv, _out.Add, _root, _root, Now);

        Assert.Equal(3, code);
        Assert.False(Directory.Exists(missing));
    }
}
