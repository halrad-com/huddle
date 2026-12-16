using Huddle;
using Xunit;

namespace HuddleTests;

/// <summary>
/// A wake line names the mail it announces. Once that mail has left the inbox the line is a
/// dead letter, and re-typing it sends the agent hunting for a file that is not there.
/// 2026-12-06: myapp:architect was re-sent a notice for mail it had already filed, could
/// not find the named inbox file, and reported the mail system as broken. Nothing had ever
/// pruned the queue — acknowledgement cleared the inbox original and left the line behind.
/// </summary>
public class PendingPruneTests
{
    private const string Live =
        "[huddle mail from golib:architect] Proposal — read ipc/myapp_architect/inbox/032-from-golib.json";
    private const string Dead =
        "[huddle mail from otherapp:architect] FYI v7 — read ipc/myapp_architect/inbox/2051-from-otherapp.json";

    private static bool Has(string name) => name.StartsWith("032");

    [Fact]
    public void The_mail_file_a_line_names_is_read_out_of_it()
    {
        Assert.Equal("032-from-golib.json", PendingPrune.MailNameIn(Live));
        Assert.Equal("2051-from-otherapp.json", PendingPrune.MailNameIn(Dead));
    }

    [Fact]
    public void A_line_naming_no_mail_file_names_nothing()
    {
        Assert.Null(PendingPrune.MailNameIn("[huddle] broadcast: schema 7 is not closed"));
    }

    [Fact]
    public void A_forward_slash_or_a_backslash_path_both_parse()
    {
        Assert.Equal("7.json", PendingPrune.MailNameIn(@"read ipc\otherapp_architect\inbox\7.json"));
        Assert.Equal("7.json", PendingPrune.MailNameIn("read ipc/otherapp_architect/inbox/7.json"));
    }

    [Fact]
    public void A_clean_queue_is_left_entirely_alone()
    {
        // null means "nothing stale" — the caller must not touch the file, because claiming
        // it races the hook's own drain for no reason.
        Assert.Null(PendingPrune.Keep(new[] { Live }, Has));
    }

    [Fact]
    public void A_line_whose_mail_has_left_the_inbox_is_dropped()
    {
        var keep = PendingPrune.Keep(new[] { Dead, Live }, Has);

        Assert.NotNull(keep);
        Assert.Equal(new[] { Live }, keep);
    }

    [Fact]
    public void A_line_that_names_no_mail_is_never_dropped()
    {
        // Nothing can prove a broadcast or an operator note stale, so it survives a prune
        // that drops the mail line beside it.
        var keep = PendingPrune.Keep(new[] { Dead, "[huddle] broadcast: stand down" }, Has);

        Assert.Equal(new[] { "[huddle] broadcast: stand down" }, keep);
    }

    [Fact]
    public void Every_line_can_go()
    {
        var keep = PendingPrune.Keep(new[] { Dead, Dead }, Has);

        Assert.NotNull(keep);
        Assert.Empty(keep);
    }
}
