using System.Globalization;
using System.Text.RegularExpressions;

namespace Huddle;

/// <summary>The lifecycle kind of a markdown doc (spec 2026-12-05, section 4).</summary>
public enum DocKind { Durable, Feature, Session, Unsorted, Archived }

/// <summary>Which source decided a doc's kind.</summary>
public enum DocClassSource { FrontMatter, Manifest, Path }

/// <summary>A scratchpad manifest tag (#durable, #feature=slug, #session). Kind is Durable, Feature or Session.</summary>
public sealed record ManifestTag(DocKind Kind, string? Slug);

/// <summary>A doc's classification. Slug is set only for Feature, Series only for Session.</summary>
public sealed record DocClass(DocKind Kind, string? Slug, string? Series, DocClassSource Source);

/// <summary>
/// Pure classifier for the document lifecycle. docs/archive/** is archived before anything
/// else is consulted; then inline front matter, then a manifest tag, then the path rules of
/// spec section 4, then unsorted. Paths are repo-relative and matched case-insensitively.
/// </summary>
public static partial class DocClassifier
{
    // Folders whose immediate subfolders name a feature (spec section 4, feature row).
    private static readonly string[] FeatureRoots =
    [
        "docs/superpowers/specs/", "docs/superpowers/plans/", "docs/superpowers/reviews/",
        "docs/superpowers/audits/", "docs/superpowers/analysis/", "docs/superpowers/handoff/",
        "docs/superpowers/prompts/", "docs/plans/", "docs/reviews/", "docs/specs/", "docs/handoff/",
    ];

    private static readonly string[] RootDurables = ["readme.md", "design.md", "claude.md", "changelog.md", "start-here.md"];
    private static readonly string[] ProjectDurables = ["project.md", "roadmap.md", "backlog.md", "sprint.md", "issues.md"];

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}-")]
    private static partial Regex LeadingDate();

    [GeneratedRegex(@"-(design|spec|plan|impl|review|notes|handoff)$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingDocSuffix();

    [GeneratedRegex(@"-phase\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingPhase();

    // A YYYY-MM-DD at the start of a stem or after a dash, with the dash that follows it if any.
    [GeneratedRegex(@"(?<=^|-)(\d{4}-\d{2}-\d{2})(-|$)")]
    private static partial Regex StemDate();

    public static DocClass Classify(string relPath, IReadOnlyDictionary<string, string>? frontMatter, ManifestTag? manifest)
    {
        if (IsArchived(Normalize(relPath).ToLowerInvariant()))
            return new DocClass(DocKind.Archived, null, null, DocClassSource.Path);

        if (frontMatter != null)
        {
            var kind = ParseKind(Lookup(frontMatter, "kind"));
            var feature = Lookup(frontMatter, "feature");
            if (kind == null && !string.IsNullOrEmpty(feature)) kind = DocKind.Feature;
            if (kind != null)
                return Build(relPath, kind.Value, string.IsNullOrEmpty(feature) ? null : feature.ToLowerInvariant(), DocClassSource.FrontMatter);
        }

        if (manifest != null && manifest.Kind is DocKind.Durable or DocKind.Feature or DocKind.Session)
        {
            var slug = manifest.Slug?.Trim();
            return Build(relPath, manifest.Kind, string.IsNullOrEmpty(slug) ? null : slug.ToLowerInvariant(), DocClassSource.Manifest);
        }

        return Build(relPath, PathKind(relPath), null, DocClassSource.Path);
    }

    /// <summary>
    /// True when a path lies under a repo's docs/archive/: a repo-relative path that starts
    /// with it, or an absolute path that contains /docs/archive/. Backslashes normalize and
    /// case is ignored. The docs listings use it to hide archived docs and find to label them.
    /// </summary>
    public static bool IsArchivedPath(string fullOrRelPath)
    {
        var p = Normalize(fullOrRelPath).ToLowerInvariant();
        return IsArchived(p) || p.Contains("/docs/archive/", StringComparison.Ordinal);
    }

    public static DocKind PathKind(string relPath)
    {
        var p = Normalize(relPath).ToLowerInvariant();
        var segments = p.Split('/');
        var name = segments[^1];

        // The archive row is checked first so an archived runbook or handoff stays archived.
        if (IsArchived(p)) return DocKind.Archived;

        if (segments.Length == 1 && RootDurables.Contains(name)) return DocKind.Durable;

        // huddle's own generated list of current docs: durable, so `docs sort` never asks the
        // operator to sort it (CurrentDoc never lists it).
        if (p == "docs/current.md") return DocKind.Durable;

        if (Starts(p, "docs/reference/") || Starts(p, "docs/runbooks/")
            || segments[..^1].Contains("runbooks")
            || (segments.Length == 4 && segments[0] == "docs" && segments[1] == "projects" && ProjectDurables.Contains(name))
            || (name.Contains("playbook", StringComparison.Ordinal) && Ends(name, ".md"))
            || Starts(p, "docs/ledger/"))
            return DocKind.Durable;

        if (FeatureRoots.Any(r => Starts(p, r)) || (Starts(name, "handoff-") && Ends(name, ".md")))
            return DocKind.Feature;

        if ((Starts(name, "resume-") && Ends(name, ".md")) || name.Contains("starting-prompt", StringComparison.Ordinal))
            return DocKind.Session;

        return DocKind.Unsorted;
    }

    public static string FeatureSlug(string relPath)
    {
        var folder = FeatureFolder(relPath);
        var stem = Stem(Normalize(relPath));
        var basis = folder != null ? folder[(folder.LastIndexOf('/') + 1)..] : stem;

        var slug = LeadingDate().Replace(basis, "");
        slug = TrailingDocSuffix().Replace(slug, "");
        slug = TrailingPhase().Replace(slug, "");
        slug = slug.ToLowerInvariant();
        return slug.Length > 0 ? slug : stem.ToLowerInvariant();
    }

    public static string? FeatureFolder(string relPath)
    {
        var p = Normalize(relPath);
        var lower = p.ToLowerInvariant();
        foreach (var root in FeatureRoots)
        {
            if (!Starts(lower, root)) continue;
            var rest = p[root.Length..];
            var slash = rest.IndexOf('/');
            return slash > 0 ? p[..(root.Length + slash)] : null;
        }
        return null;
    }

    public static string SeriesKey(string relPath)
    {
        var p = Normalize(relPath);
        var slash = p.LastIndexOf('/');
        var folder = slash >= 0 ? p[..slash] : "";
        var stem = StemDate().Replace(Stem(p), "", 1).TrimEnd('-');
        var key = folder.Length > 0 ? folder + "/" + stem : stem;
        return key.ToLowerInvariant();
    }

    public static DateOnly? SeriesDate(string relPath)
    {
        var m = StemDate().Match(Stem(Normalize(relPath)));
        if (!m.Success) return null;
        return DateOnly.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : null;
    }

    private static DocClass Build(string relPath, DocKind kind, string? declaredSlug, DocClassSource source) => kind switch
    {
        DocKind.Feature => new DocClass(kind, declaredSlug ?? FeatureSlug(relPath), null, source),
        DocKind.Session => new DocClass(kind, null, SeriesKey(relPath), source),
        _ => new DocClass(kind, null, null, source),
    };

    private static DocKind? ParseKind(string? value) => value?.ToLowerInvariant() switch
    {
        "durable" => DocKind.Durable,
        "feature" => DocKind.Feature,
        "session" => DocKind.Session,
        _ => null,
    };

    // Front matter keys compare case-insensitively and trimmed, whatever comparer the dictionary uses.
    private static string? Lookup(IReadOnlyDictionary<string, string> frontMatter, string key)
    {
        foreach (var (k, v) in frontMatter)
            if (string.Equals(k.Trim(), key, StringComparison.OrdinalIgnoreCase))
                return v?.Trim();
        return null;
    }

    private static bool IsArchived(string lowerPath) => Starts(lowerPath, "docs/archive/");

    private static bool Starts(string s, string prefix) => s.StartsWith(prefix, StringComparison.Ordinal);
    private static bool Ends(string s, string suffix) => s.EndsWith(suffix, StringComparison.Ordinal);

    private static string Normalize(string relPath)
    {
        var p = relPath.Replace('\\', '/');
        return Starts(p, "./") ? p[2..] : p;
    }

    private static string Stem(string normalizedPath)
    {
        var name = normalizedPath[(normalizedPath.LastIndexOf('/') + 1)..];
        var dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }
}
