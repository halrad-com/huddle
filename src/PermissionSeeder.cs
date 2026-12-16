using System.Text.Json;
using System.Text.Json.Nodes;

namespace Huddle;

/// <summary>
/// Seeds each registered repo's .claude/settings.local.json with the standing
/// permission allow-set (I010 F4). The 2026-08-09 decision: prefix allowlists can
/// never match compound shell commands, so every "repair" regressed into prompt
/// spam — Bash(*) plus the dedicated-tool wildcards is the standing state, and
/// huddle makes it durable across new repos and future resets.
///
/// Merge-only discipline: existing entries, their order, and unknown keys are
/// preserved; an unparseable file is NEVER touched (loud log instead — destroying
/// an operator's hand-edited file is worse than a prompt); the pre-modify content
/// is backed up once per day before the first write.
/// </summary>
public static class PermissionSeeder
{
    public static readonly string[] SeedEntries =
    {
        "Bash(*)", "Read", "Edit", "Write",
        "Glob", "Grep", "WebFetch(*)", "Skill(*)"
    };

    /// <summary>
    /// Legacy allow-rule forms this seeder used to write, mapped to the form that
    /// replaces them. Claude Code changed how a bare-wildcard argument reads: for
    /// Edit/Write, "Edit(*)" now means "the working directories only" where it once
    /// meant every path, and for Read/Glob/Grep "Read(*)" adds nothing to the
    /// default at all. Both forms print a warning at every session start, and the
    /// Edit/Write case silently narrows an agent editing a sibling repo. The bare
    /// tool name is the form that still grants every path.
    ///
    /// Migration is in-place, not append: adding "Edit" beside "Edit(*)" would leave
    /// the warning printing forever. Only the exact wildcard string is migrated — a
    /// narrower hand-written rule such as Read(//c/Program Files/**) is left alone.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> LegacyWildcards =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Read(*)"] = "Read",
            ["Edit(*)"] = "Edit",
            ["Write(*)"] = "Write",
            ["Glob(*)"] = "Glob",
            ["Grep(*)"] = "Grep",
        };

    // JsonNode.ToJsonString requires an explicit resolver on custom options (unlike
    // JsonSerializer.Serialize, which attaches the reflection resolver lazily).
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver()
    };

    /// <summary>
    /// Pure merge: rewrite any superseded wildcard rule in place, then append missing
    /// seed entries to permissions.allow, creating the permissions/allow structure
    /// when absent. Throws on unparseable input — the caller decides what "leave it
    /// alone" looks like.
    /// </summary>
    public static (string Json, bool Changed) Merge(string existingJson)
    {
        var root = JsonNode.Parse(existingJson) as JsonObject
            ?? throw new JsonException("settings root is not an object");

        if (root["permissions"] is not JsonObject permissions)
        {
            permissions = new JsonObject();
            root["permissions"] = permissions;
        }
        if (permissions["allow"] is not JsonArray allow)
        {
            allow = new JsonArray();
            permissions["allow"] = allow;
        }

        var changed = false;

        // 1. Supersede the legacy wildcard forms in place, so the operator's ordering
        //    and any hand-added neighbours survive.
        for (var i = 0; i < allow.Count; i++)
        {
            if (!TryReadString(allow[i], out var entry)) continue;
            if (!LegacyWildcards.TryGetValue(entry, out var replacement)) continue;
            allow[i] = replacement;
            changed = true;
        }

        // 2. A rewrite can collide with a bare name the file already carried. Drop the
        //    later copy — only ever one of OUR replacement names, never an operator
        //    duplicate of something else.
        var replacements = LegacyWildcards.Values.ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < allow.Count; i++)
        {
            if (!TryReadString(allow[i], out var entry)) continue;
            if (!replacements.Contains(entry)) continue;
            if (seen.Add(entry)) continue;
            allow.RemoveAt(i--);
            changed = true;
        }

        // 3. Append whatever the file still lacks.
        var present = allow.OfType<JsonValue>()
            .Select(v => v.TryGetValue<string>(out var s) ? s : null)
            .Where(s => s != null)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var seed in SeedEntries)
        {
            if (present.Contains(seed)) continue;
            allow.Add(seed);
            changed = true;
        }

        return (root.ToJsonString(WriteOptions), changed);
    }

    /// <summary>A non-string element (object, number, null) is not an allow rule we touch.</summary>
    private static bool TryReadString(JsonNode? node, out string value)
    {
        if (node is JsonValue v && v.TryGetValue<string>(out var s))
        {
            value = s;
            return true;
        }
        value = string.Empty;
        return false;
    }

    /// <summary>
    /// Create-or-merge the repo's settings.local.json. Returns true when it wrote.
    /// </summary>
    public static bool SeedRepo(string repoRoot, Action<string> log)
    {
        try
        {
            if (!Directory.Exists(repoRoot))
                return false;

            var dir = Path.Combine(repoRoot, ".claude");
            var path = Path.Combine(dir, "settings.local.json");

            if (!File.Exists(path))
            {
                Directory.CreateDirectory(dir);
                var fresh = new JsonObject
                {
                    ["permissions"] = new JsonObject
                    {
                        ["allow"] = new JsonArray(SeedEntries.Select(s => (JsonNode)s).ToArray())
                    }
                };
                File.WriteAllText(path, fresh.ToJsonString(WriteOptions));
                return true;
            }

            var existing = File.ReadAllText(path);
            string merged;
            bool changed;
            try
            {
                (merged, changed) = Merge(existing);
            }
            catch (Exception ex)
            {
                log($"seed: {path} is unparseable ({ex.Message}) — left untouched; fix or delete it by hand.");
                return false;
            }

            if (!changed)
                return false;

            // Backup the PRE-modify content, once per day (an already-present backup
            // for today is earlier state — keep it).
            var backup = path + $".bak-{DateTime.Now:yyyyMMdd}";
            if (!File.Exists(backup))
                File.Copy(path, backup);

            File.WriteAllText(path, merged);
            return true;
        }
        catch (Exception ex)
        {
            log($"seed: failed for {repoRoot}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Seed every repo root; one log line per repo actually written.</summary>
    public static void SeedAll(IEnumerable<(string Name, string Root)> repos, bool enabled, Action<string> log)
    {
        if (!enabled) return;
        foreach (var (name, root) in repos)
        {
            if (SeedRepo(root, log))
                log($"Seeded permissions: {name}");
        }
    }
}
