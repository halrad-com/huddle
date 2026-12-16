using System.Diagnostics;
using System.Text;

namespace HuddleTests;

/// <summary>
/// A throwaway git repo for the document-lifecycle tests. Fixtures mirror topology (spec
/// section 9): <see cref="Top"/> is the git top and <see cref="Root"/> is its <c>app</c>
/// subdirectory, the registered repo root, so every git call is proven from a subdirectory.
/// Identity, line endings and signing are configured locally so the developer's global git
/// config cannot change a result. Git failures throw, so a broken fixture fails loudly.
/// Dispose deletes the repo and every linked worktree the fixture created.
/// </summary>
internal sealed class DocFixtureRepo : IDisposable
{
    private readonly List<string> _ownedDirs = new();

    /// <summary>The git repo top.</summary>
    public string Top { get; }

    /// <summary>The registered repo root: <c>Top/app</c>.</summary>
    public string Root { get; }

    public DocFixtureRepo()
    {
        Top = NewTempDir("huddle-docfix-");
        Root = Path.Combine(Top, "app");
        Directory.CreateDirectory(Root);

        Git("init -q", Top);
        Git("config user.name huddle-test", Top);
        Git("config user.email huddle-test@example.invalid", Top);
        Git("config core.autocrlf false", Top);
        Git("config commit.gpgsign false", Top);
    }

    /// <summary>Write a file under <see cref="Root"/> (an absolute path is used as is), creating its folders.</summary>
    public string Write(string rel, string text = "# T")
    {
        var full = Path.GetFullPath(Path.Combine(Root, rel));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text, new UTF8Encoding(false));
        return full;
    }

    /// <summary>Stage a path (relative to <see cref="Root"/>).</summary>
    public void Stage(string rel) => Run(Root, null, "add", "--", rel);

    /// <summary>
    /// Commit the given paths (relative to <see cref="Root"/>) with author and committer
    /// dates set to <paramref name="when"/>. Only the named paths are committed; anything
    /// else already staged stays staged. With no paths, commits whatever is staged.
    /// </summary>
    public void Commit(string message, DateTime when, params string[] rel) => CommitIn(Root, message, when, rel);

    /// <summary>As <see cref="Commit"/>, run from <paramref name="cwd"/> (for example a linked worktree's app dir).</summary>
    public void CommitIn(string cwd, string message, DateTime when, params string[] rel)
    {
        var utc = when.Kind == DateTimeKind.Local ? when.ToUniversalTime() : DateTime.SpecifyKind(when, DateTimeKind.Utc);
        var stamp = $"{new DateTimeOffset(utc).ToUnixTimeSeconds()} +0000";
        var env = new Dictionary<string, string> { ["GIT_AUTHOR_DATE"] = stamp, ["GIT_COMMITTER_DATE"] = stamp };

        if (rel.Length == 0)
        {
            Run(cwd, env, "commit", "-q", "-m", message);
            return;
        }
        Run(cwd, null, ["add", "--", .. rel]);
        Run(cwd, env, ["commit", "-q", "-m", message, "--", .. rel]);
    }

    /// <summary>
    /// Create <paramref name="branch"/> at HEAD and check it out as a linked worktree in a
    /// sibling temp dir. Returns that worktree's <c>app</c> directory.
    /// </summary>
    public string AddWorktree(string branch)
    {
        var dir = NewTempDir("huddle-docfix-wt-");
        Directory.Delete(dir);                     // git worktree add wants to create it
        Run(Top, null, "branch", branch);
        Run(Top, null, "worktree", "add", "-q", dir, branch);
        return Path.Combine(dir, "app");
    }

    /// <summary>Run git with a raw argument string from <paramref name="cwd"/> (default <see cref="Root"/>); returns stdout.</summary>
    public string Git(string args, string? cwd = null)
    {
        var psi = NewPsi(cwd ?? Root);
        psi.Arguments = args;
        return Exec(psi, args);
    }

    private string Run(string cwd, Dictionary<string, string>? env, params string[] argv)
    {
        var psi = NewPsi(cwd);
        foreach (var a in argv) psi.ArgumentList.Add(a);
        if (env != null)
            foreach (var (k, v) in env) psi.Environment[k] = v;
        return Exec(psi, string.Join(' ', argv));
    }

    private static ProcessStartInfo NewPsi(string cwd) => new("git")
    {
        WorkingDirectory = cwd,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardOutputEncoding = new UTF8Encoding(false),
        StandardErrorEncoding = new UTF8Encoding(false),
        UseShellExecute = false,
        CreateNoWindow = true,
    };

    private static string Exec(ProcessStartInfo psi, string describe)
    {
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"git {describe}: did not start");
        var stderrTask = p.StandardError.ReadToEndAsync();
        var stdout = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(30_000))
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"git {describe}: timed out");
        }
        var stderr = stderrTask.Result;
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"git {describe} (in {psi.WorkingDirectory}) exited {p.ExitCode}: {stderr}");
        return stdout;
    }

    private string NewTempDir(string prefix)
    {
        var dir = Path.GetFullPath(Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(dir);
        _ownedDirs.Add(dir);
        return dir;
    }

    // Git writes its object files read-only; clear that before deleting the throwaway dirs.
    public void Dispose()
    {
        foreach (var dir in _ownedDirs)
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(dir, recursive: true);
            }
            catch { /* best effort: a leftover temp dir must not fail a test */ }
        }
    }
}
