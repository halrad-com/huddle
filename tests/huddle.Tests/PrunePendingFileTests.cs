using Huddle;
namespace Huddle.Tests;

/// <summary>
/// The prune against a real directory tree: which lines leave the queue file, which stay,
/// and what it refuses to touch. The pure line filter is covered in PendingPruneTests; this
/// is the half that claims a file the session's hook may also be claiming.
/// </summary>
public class PrunePendingFileTests : IDisposable
{
    private readonly string _root;
    private readonly IpcManager _ipc;
    private const string Session = "myapp_architect";

    public PrunePendingFileTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "huddle-prune-" + Guid.NewGuid().ToString("N"));
        _ipc = new IpcManager(_root, _ => { });
    }

    public void Dispose()
    {
        _ipc.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private void Inbox(params string[] names)
    {
        var dir = Path.Combine(_root, Session, "inbox");
        Directory.CreateDirectory(dir);
        foreach (var n in names) File.WriteAllText(Path.Combine(dir, n), "{}");
    }

    private void Queue(params string[] lines)
        => File.WriteAllLines(_ipc.PendingPath(Session), lines);

    private string[] QueueNow()
        => File.Exists(_ipc.PendingPath(Session))
            ? File.ReadAllLines(_ipc.PendingPath(Session)).Where(l => l.Length > 0).ToArray()
            : Array.Empty<string>();

    private static string Line(string mail) => $"[huddle mail from otherapp:architect] v7 — read ipc/{Session}/inbox/{mail}";

    [Fact]
    public void A_line_for_filed_mail_goes_and_the_rest_stays()
    {
        Inbox("002.json");
        Queue(Line("001.json"), Line("002.json"));

        Assert.Equal(1, _ipc.PrunePending(Session));
        Assert.Equal(new[] { Line("002.json") }, QueueNow());
    }

    [Fact]
    public void A_queue_with_nothing_stale_is_not_even_claimed()
    {
        Inbox("001.json");
        Queue(Line("001.json"));
        var before = File.GetLastWriteTimeUtc(_ipc.PendingPath(Session));

        Assert.Equal(0, _ipc.PrunePending(Session));
        Assert.Equal(before, File.GetLastWriteTimeUtc(_ipc.PendingPath(Session)));
    }

    [Fact]
    public void A_queue_of_nothing_but_dead_letters_empties()
    {
        Inbox();   // inbox exists, holds nothing
        Queue(Line("001.json"), Line("002.json"));

        Assert.Equal(2, _ipc.PrunePending(Session));
        Assert.Empty(QueueNow());
        Assert.False(MailWake.HasPending(_ipc.PendingPath(Session)));
    }

    [Fact]
    public void A_session_with_no_inbox_directory_keeps_its_whole_queue()
    {
        // Nothing can be proven without an inbox to check against, and emptying the queue
        // on that basis would silently delete real obligations.
        Directory.CreateDirectory(Path.Combine(_root, Session));
        Queue(Line("001.json"));

        Assert.Equal(0, _ipc.PrunePending(Session));
        Assert.Equal(new[] { Line("001.json") }, QueueNow());
    }

    [Fact]
    public void An_info_line_survives_a_prune_that_clears_the_mail_beside_it()
    {
        Inbox();
        Queue(Line("001.json"), IpcManager.InfoPendingSentinel + "[huddle] ack:claim — 4 file(s)");

        Assert.Equal(1, _ipc.PrunePending(Session));
        Assert.Single(QueueNow());
        Assert.Contains("ack:claim", QueueNow()[0]);
    }

    [Fact]
    public void No_queue_file_is_no_work()
    {
        Inbox("001.json");
        Assert.Equal(0, _ipc.PrunePending(Session));
    }

    [Fact]
    public void The_claim_file_is_not_left_behind()
    {
        Inbox();
        Queue(Line("001.json"));
        _ipc.PrunePending(Session);

        Assert.False(File.Exists(_ipc.PendingPath(Session) + ".pruning"));
    }
}
