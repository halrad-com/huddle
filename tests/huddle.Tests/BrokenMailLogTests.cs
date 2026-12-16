using Huddle;
namespace Huddle.Tests;

/// <summary>
/// A broken mail file is reported once, not once per scan.
///
/// <para>On 2026-10-24 a mail missing its closing brace sat in otherapp_architect's inbox,
/// and the every-few-seconds inbox sweep logged "unparseable JSON" for it on every pass —
/// a line every four seconds until the recipient cleared it. The file had not changed
/// between passes, so neither had the news.</para>
/// </summary>
public class BrokenMailLogTests : IDisposable
{
    private readonly string _root;
    private readonly List<string> _logged = new();
    private readonly IpcManager _ipc;

    public BrokenMailLogTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "huddle-brokenmail-" + Guid.NewGuid().ToString("N"));
        _ipc = new IpcManager(_root, _logged.Add);
        _ipc.MailSeen = (_, _, _) => { };
    }

    public void Dispose()
    {
        _ipc.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string WriteMail(string json, DateTime stampUtc)
    {
        var dir = Path.Combine(_root, "app_architect", "inbox");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "029-broken.json");
        File.WriteAllText(path, json);
        File.SetLastWriteTimeUtc(path, stampUtc);
        return path;
    }

    private int Reports() => _logged.Count(l => l.Contains("unparseable JSON"));

    // Missing the final brace — the exact shape of the 2026-10-24 mail.
    private const string Broken = """{"from":"app:dev","subject":"s","body":{"a":{"b":"c"}}""";

    [Fact]
    public void An_unchanged_broken_file_is_reported_once_across_sweeps()
    {
        WriteMail(Broken, new DateTime(2026, 10, 24, 22, 9, 34, DateTimeKind.Utc));

        _ipc.SweepAllInboxes();
        _ipc.SweepAllInboxes();
        _ipc.SweepAllInboxes();

        Assert.Equal(1, Reports());
    }

    [Fact]
    public void A_broken_file_that_is_rewritten_is_reported_again()
    {
        WriteMail(Broken, new DateTime(2026, 10, 24, 22, 9, 34, DateTimeKind.Utc));
        _ipc.SweepAllInboxes();

        WriteMail(Broken + " ", new DateTime(2026, 10, 24, 22, 15, 0, DateTimeKind.Utc));
        _ipc.SweepAllInboxes();

        Assert.Equal(2, Reports());
    }

    [Fact]
    public void A_broken_file_that_is_fixed_and_broken_again_is_reported_again()
    {
        var stamp = new DateTime(2026, 10, 24, 22, 9, 34, DateTimeKind.Utc);
        WriteMail(Broken, stamp);
        _ipc.SweepAllInboxes();

        WriteMail("""{"from":"app:dev","subject":"s","body":{}}""", stamp.AddMinutes(1));
        _ipc.SweepAllInboxes();

        WriteMail(Broken, stamp);   // same stamp as the first report: the fix in between resets it
        _ipc.SweepAllInboxes();

        Assert.Equal(2, Reports());
    }
}
