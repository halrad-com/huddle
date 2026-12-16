using System.Text.Json;
namespace Huddle;

/// <summary>
/// Mail for any agent: `--seed`, `--send`, `--inbox`, `--done`.
///
/// <para>Mail is plain folders and files: each agent has a mailbox folder,
/// <c>&lt;root&gt;/&lt;handle&gt;/inbox/</c>, the same one huddle's own sessions read, and a
/// message is a JSON file dropped into it. huddle's part is <c>--seed</c>: it copies its own
/// <c>mail/WELCOME.md</c> into a folder, and that note is the whole manual. Every agent that can see the
/// folder — Claude or Codex, on this machine or another one sharing it — just uses it, with
/// these verbs or by writing the files itself. That is how the SIPC exchange between two
/// machines worked.</para>
///
/// <para>The root is this machine's <c>ipc/</c>, found the way the circulation verbs find the
/// ledger, unless <c>--root</c> (or the folder given to <c>--seed</c>) names another.</para>
///
/// <para>The send verb exists so a serializer writes the JSON. Hand-written mail is how a file
/// missing its closing brace reached an inbox on 2026-10-24.</para>
///
/// Exit codes: 0 done, 2 usage, 3 failure.
/// </summary>
public static class MailCommands
{
    private const int Ok = 0;
    private const int Usage = 2;
    private const int Failed = 3;

    public const string WelcomeFile = "WELCOME.md";

    private const string SeedUsage = "usage: huddle --seed [<dir>]";
    private const string SendUsage =
        "usage: huddle --send --as <handle> --to <handle> --subject <text> [--body <text> | --body-file <path>] [--type <type>] [--root <dir>]";
    private const string InboxUsage = "usage: huddle --inbox --as <handle> [--root <dir>]";
    private const string DoneUsage = "usage: huddle --done --as <handle> [--root <dir>] <file> [more files...]";

    public static int RunSeed(string[] args, Func<string, string?> env, Action<string> outLine) =>
        RunSeed(args, env, outLine, Directory.GetCurrentDirectory(), AppContext.BaseDirectory);

    public static int RunSend(string[] args, Func<string, string?> env, Action<string> outLine) =>
        RunSend(args, env, outLine, Directory.GetCurrentDirectory(), AppContext.BaseDirectory, DateTime.UtcNow);

    public static int RunInbox(string[] args, Func<string, string?> env, Action<string> outLine) =>
        RunInbox(args, env, outLine, Directory.GetCurrentDirectory(), AppContext.BaseDirectory);

    public static int RunDone(string[] args, Func<string, string?> env, Action<string> outLine) =>
        RunDone(args, env, outLine, Directory.GetCurrentDirectory(), AppContext.BaseDirectory);

    public static int RunSeed(string[] args, Func<string, string?> env, Action<string> outLine,
                                string cwd, string exeDir)
    {
        if (args.Length > 1 || (args.Length == 1 && args[0].StartsWith("--")))
        {
            outLine(SeedUsage);
            return Usage;
        }

        string? root;
        if (args.Length == 1)
        {
            root = Path.GetFullPath(args[0], cwd);
            try { Directory.CreateDirectory(root); }
            catch (Exception ex) { outLine($"huddle: could not create {root}: {ex.Message}"); return Failed; }
        }
        else
        {
            root = LocalRoot(env, cwd, exeDir, outLine);
            if (root == null) return Failed;
        }

        var source = WelcomeSource(cwd, exeDir);
        if (source == null)
        {
            outLine($"huddle: could not find huddle's {Path.Combine("mail", WelcomeFile)} above this folder or the huddle binary.");
            return Failed;
        }

        var path = Path.Combine(root, WelcomeFile);
        if (File.Exists(path))
        {
            outLine($"already seeded: {path} (left as it is)");
            return Ok;
        }
        try
        {
            File.Copy(source, path);
            outLine($"seeded: {path} (from {source})");
            return Ok;
        }
        catch (Exception ex)
        {
            outLine($"huddle: could not write {path}: {ex.Message}");
            return Failed;
        }
    }

    public static int RunSend(string[] args, Func<string, string?> env, Action<string> outLine,
                                string cwd, string exeDir, DateTime nowUtc)
    {
        var o = Options.Parse(args, outLine);
        if (o == null || o.As == null || o.To == null || o.Subject == null || o.Files.Count > 0
            || (o.Body != null && o.BodyFile != null))
        {
            outLine(SendUsage);
            return Usage;
        }
        var root = ResolveRoot(o, env, cwd, exeDir, outLine);
        if (root == null) return Failed;

        var body = o.Body ?? "";
        if (o.BodyFile != null)
        {
            try { body = File.ReadAllText(Path.GetFullPath(o.BodyFile, cwd)); }
            catch (Exception ex) { outLine($"huddle: could not read {o.BodyFile}: {ex.Message}"); return Failed; }
        }

        var msg = new IpcMessage
        {
            From = o.As,
            To = o.To,
            Timestamp = nowUtc.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            Type = o.Type ?? "info",
            Subject = o.Subject,
            Body = JsonSerializer.SerializeToElement(body),
        };

        // Sending to a handle that has no mailbox yet creates it.
        var box = Path.Combine(root, Folder(o.To));
        try
        {
            Directory.CreateDirectory(Path.Combine(box, "inbox"));
            var path = NextPath(box, Folder(o.As), nowUtc);

            // Written aside and moved in: readers take *.json only, so they never see half a file.
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(msg, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, path);
            outLine($"sent: {path}");
            return Ok;
        }
        catch (Exception ex)
        {
            outLine($"huddle: could not send to {box}: {ex.Message}");
            return Failed;
        }
    }

    public static int RunInbox(string[] args, Func<string, string?> env, Action<string> outLine,
                                 string cwd, string exeDir)
    {
        var o = Options.Parse(args, outLine);
        if (o == null || o.As == null || o.Files.Count > 0)
        {
            outLine(InboxUsage);
            return Usage;
        }
        var root = ResolveRoot(o, env, cwd, exeDir, outLine);
        if (root == null) return Failed;

        var inbox = Path.Combine(root, Folder(o.As), "inbox");
        var files = Directory.Exists(inbox)
            ? Directory.GetFiles(inbox, "*.json").OrderBy(f => f, StringComparer.Ordinal).ToArray()
            : [];
        if (files.Length == 0)
        {
            outLine($"no mail in {inbox}");
            if (File.Exists(Path.Combine(root, WelcomeFile)))
                outLine($"how this mail works: {Path.Combine(root, WelcomeFile)}");
            return Ok;
        }

        outLine($"{files.Length} unread in {inbox}");
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            IpcMessage? msg = null;
            try { msg = IpcManager.TryParse(File.ReadAllText(file), name, _ => { }); }
            catch { /* unreadable right now: list it anyway */ }
            outLine(msg != null
                ? $"  {name}  from {msg.From}: {msg.Subject}"
                : $"  {name}  (not valid JSON; open it and read the raw text)");
        }
        var r = o.Root != null ? $" --root \"{root}\"" : "";
        outLine($"read: open the file.  handled: huddle --done --as {o.As}{r} <file>");
        return Ok;
    }

    public static int RunDone(string[] args, Func<string, string?> env, Action<string> outLine,
                                string cwd, string exeDir)
    {
        var o = Options.Parse(args, outLine);
        if (o == null || o.As == null || o.Files.Count == 0)
        {
            outLine(DoneUsage);
            return Usage;
        }
        var root = ResolveRoot(o, env, cwd, exeDir, outLine);
        if (root == null) return Failed;

        var box = Path.Combine(root, Folder(o.As));
        var processed = Path.Combine(box, "processed");
        var result = Ok;
        foreach (var f in o.Files)
        {
            // A bare name or a full path both mean the file of that name in your own inbox.
            var name = Path.GetFileName(f);
            var src = Path.Combine(box, "inbox", name);
            try
            {
                if (!File.Exists(src))
                {
                    outLine($"huddle: {name} is not in {Path.Combine(box, "inbox")}");
                    result = Failed;
                    continue;
                }
                Directory.CreateDirectory(processed);
                File.Move(src, Path.Combine(processed, name));
                outLine($"done: {name}");
            }
            catch (Exception ex)
            {
                outLine($"huddle: could not move {name}: {ex.Message}");
                result = Failed;
            }
        }
        return result;
    }

    // The welcome is a file in huddle, mail/WELCOME.md beside personas/, and --seed copies it
    // as it is. Found walking up from the working directory, then from the huddle binary.
    public static string? WelcomeSource(string cwd, string exeDir)
    {
        foreach (var start in new[] { cwd, exeDir })
        {
            if (string.IsNullOrWhiteSpace(start)) continue;
            try
            {
                for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
                {
                    var candidate = Path.Combine(d.FullName, "mail", WelcomeFile);
                    if (File.Exists(candidate)) return candidate;
                }
            }
            catch { /* unreadable parent: try the next start */ }
        }
        return null;
    }

    // A handle names a folder. huddle's sessions are repo:persona and live in repo_persona,
    // so a colon maps to an underscore; anything a file name cannot hold does the same.
    public static string Folder(string handle)
    {
        var bad = Path.GetInvalidFileNameChars();
        return new string(handle.Trim().Select(c => c == ':' || bad.Contains(c) ? '_' : c).ToArray());
    }

    // NNN-from-<sender>-<time>.json, the shape huddle's own mail uses. Numbered past
    // everything in inbox/ and processed/ so a handled file is never overwritten.
    private static string NextPath(string box, string fromFolder, DateTime nowUtc)
    {
        static int Count(string dir) => Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json").Length : 0;
        var n = Count(Path.Combine(box, "inbox")) + Count(Path.Combine(box, "processed")) + 1;
        string path;
        do
        {
            path = Path.Combine(box, "inbox", $"{n:D3}-from-{fromFolder}-{nowUtc:yyyyMMdd'T'HHmmss'Z'}.json");
            n++;
        } while (File.Exists(path) || File.Exists(Path.Combine(box, "processed", Path.GetFileName(path))));
        return path;
    }

    private static string? ResolveRoot(Options o, Func<string, string?> env, string cwd, string exeDir,
                                       Action<string> outLine)
    {
        if (o.Root == null) return LocalRoot(env, cwd, exeDir, outLine);
        var root = Path.GetFullPath(o.Root, cwd);
        if (Directory.Exists(root)) return root;
        outLine($"huddle: mail root {root} does not exist (is the drive connected?)");
        return null;
    }

    // ipc/workledger is found the way the circulation verbs find it; the mailboxes are its
    // siblings under ipc/.
    private static string? LocalRoot(Func<string, string?> env, string cwd, string exeDir, Action<string> outLine)
    {
        var found = CatalogCommands.FindLedgerRoot(env, cwd, exeDir);
        var ipc = found is { } f ? Path.GetDirectoryName(f.LedgerDir) : null;
        if (ipc != null) return ipc;
        outLine("huddle: could not find huddle's ipc folder above this folder or the huddle binary;");
        outLine("pass --root <dir> to say where the mailboxes are.");
        return null;
    }

    private sealed class Options
    {
        public string? As, To, Subject, Body, BodyFile, Type, Root;
        public List<string> Files = new();

        public static Options? Parse(string[] args, Action<string> outLine)
        {
            var o = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                var more = i + 1 < args.Length;
                switch (args[i])
                {
                    case "--as" when more: o.As = args[++i].Trim(); break;
                    case "--to" when more: o.To = args[++i].Trim(); break;
                    case "--subject" when more: o.Subject = args[++i]; break;
                    case "--body" when more: o.Body = args[++i]; break;
                    case "--body-file" when more: o.BodyFile = args[++i]; break;
                    case "--type" when more: o.Type = args[++i].Trim(); break;
                    case "--root" when more: o.Root = args[++i]; break;
                    default:
                        if (args[i].StartsWith("--"))
                        {
                            outLine($"huddle: unknown or incomplete option '{args[i]}'.");
                            return null;
                        }
                        o.Files.Add(args[i]);
                        break;
                }
            }
            if (o.As?.Length == 0 || o.To?.Length == 0) return null;
            return o;
        }
    }
}
