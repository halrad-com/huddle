using Huddle;
namespace Huddle.Tests;

/// <summary>
/// A mail file whose invalid escapes huddle can repair is repaired ON DISK, once.
///
/// <para>The repair used to live only in memory: huddle parsed the broken text, used the
/// repaired message, and left the file exactly as it was. Nothing rewrote it and nothing
/// but the recipient would ever clear it, so every start re-read it, re-repaired it, and
/// logged the same line again. On 2026-11-01 four mails written by otherapp:architect on
/// 2026-10-15 — Windows paths with an unescaped <c>\D</c> in "otherapp\bin\Debug\net48" —
/// had been announcing their repair at every launch for seventeen days, in the inbox of a
/// Codex agent that was never a huddle session and would never drain it.</para>
///
/// <para>Rewriting is deliberately narrow: only text that FAILED strict parse and that the
/// repair turned into something that parses, and only once the writer has gone quiet, so a
/// half-flushed mail is never overwritten with a guess at what it meant. The original write
/// time is restored, because mail chronology ('find --since', backlog ordering) is read off
/// mtime and a repair is not a new message.</para>
/// </summary>
public class MailEscapeRepairTests : IDisposable
{
    private readonly string _root;
    private readonly List<string> _logged = new();
    private readonly IpcManager _ipc;

    public MailEscapeRepairTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "huddle-escaperepair-" + Guid.NewGuid().ToString("N"));
        _ipc = new IpcManager(_root, _logged.Add);
        _ipc.MailSeen = (_, _, _) => { };
    }

    public void Dispose()
    {
        _ipc.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    // The 2026-10-15 shape: a Windows path in a string value, backslashes unescaped.
    // \b is a legal JSON escape and \D is not, which is what fails the strict parse.
    private const string BadEscapes =
        """{"from":"otherapp:architect","to":"codex:store-intent-review","subject":"T01 DONE","body":{"testCommand":"otherapp\bin\Debug\net48\otherapp.exe --self-test"}}""";

    private static readonly DateTime Stamp = new(2026, 10, 15, 9, 39, 0, DateTimeKind.Utc);

    private string WriteMail(string json, DateTime? stampUtc = null, string name = "015-from-otherapp_architect.json")
    {
        var dir = Path.Combine(_root, "codex_store-intent-review", "inbox");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, json);
        File.SetLastWriteTimeUtc(path, stampUtc ?? Stamp);
        return path;
    }

    private int Repairs() => _logged.Count(l => l.Contains("repaired invalid escapes"));

    private static bool ParsesStrictly(string path)
    {
        try
        {
            System.Text.Json.JsonSerializer.Deserialize<IpcMessage>(File.ReadAllText(path));
            return true;
        }
        catch { return false; }
    }

    [Fact]
    public void A_repairable_mail_file_is_rewritten_so_it_parses_strictly()
    {
        var path = WriteMail(BadEscapes);
        Assert.False(ParsesStrictly(path));   // precondition: the mail really is broken

        _ipc.SweepAllInboxes();

        Assert.True(ParsesStrictly(path));
    }

    [Fact]
    public void The_rewrite_preserves_what_the_mail_said()
    {
        var path = WriteMail(BadEscapes);
        _ipc.SweepAllInboxes();

        var msg = System.Text.Json.JsonSerializer.Deserialize<IpcMessage>(File.ReadAllText(path));
        Assert.Equal("otherapp:architect", msg!.From);
        Assert.Equal("T01 DONE", msg.Subject);
        Assert.Contains(@"otherapp\bin\Debug\net48\otherapp.exe", msg.BodyObject.GetProperty("testCommand").GetString());
    }

    [Fact]
    public void The_rewrite_keeps_the_original_write_time()
    {
        var path = WriteMail(BadEscapes);
        _ipc.SweepAllInboxes();

        Assert.Equal(Stamp, File.GetLastWriteTimeUtc(path), TimeSpan.FromSeconds(1));
    }

    // The regression the operator saw: the same four lines at every single launch.
    [Fact]
    public void A_repaired_file_is_not_reported_again_by_a_later_run()
    {
        WriteMail(BadEscapes);
        _ipc.SweepAllInboxes();
        Assert.Equal(1, Repairs());

        var laterLog = new List<string>();
        using var later = new IpcManager(_root, laterLog.Add);
        later.MailSeen = (_, _, _) => { };
        later.SweepAllInboxes();

        Assert.DoesNotContain(laterLog, l => l.Contains("repaired invalid escapes"));
    }

    [Fact]
    public void A_valid_mail_file_is_left_byte_for_byte_alone()
    {
        const string good = """{"from":"app:dev","to":"app:qa","subject":"s","body":{"note":"a\ttab and a\nnewline"}}""";
        var path = WriteMail(good);
        var before = File.ReadAllBytes(path);

        _ipc.SweepAllInboxes();

        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(0, Repairs());
    }

    // A file the writer may still be flushing is read and used, but never rewritten:
    // the repair would be guessing at text that has not finished arriving.
    [Fact]
    public void A_mail_still_being_written_is_not_rewritten()
    {
        var path = WriteMail(BadEscapes, DateTime.UtcNow);
        var before = File.ReadAllBytes(path);

        _ipc.SweepAllInboxes();

        Assert.Equal(before, File.ReadAllBytes(path));
    }

    // Unrepairable text is a different case and keeps its old behavior: reported, not touched.
    [Fact]
    public void An_unrepairable_mail_file_is_not_rewritten()
    {
        var path = WriteMail("""{"from":"app:dev","subject":"s","body":{"a":{"b":"c"}}""");
        var before = File.ReadAllBytes(path);

        _ipc.SweepAllInboxes();

        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Contains(_logged, l => l.Contains("unparseable JSON"));
    }
}
