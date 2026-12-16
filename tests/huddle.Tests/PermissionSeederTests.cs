using System.Text.Json.Nodes;
using Huddle;
using Xunit;

namespace HuddleTests;

// I010 F4: the Bash(*) allowlist decision (2026-08-09) made durable. Merge-only —
// existing entries and unknown keys survive; unparseable files are never touched.
public class PermissionSeederTests
{
    [Fact]
    public void Merge_AppendsMissingSeeds_PreservesExisting()
    {
        var existing = """{"permissions":{"allow":["Bash(git status:*)","WebSearch"],"deny":[]}}""";
        var (json, changed) = PermissionSeeder.Merge(existing);

        Assert.True(changed);
        var node = JsonNode.Parse(json)!;
        var allow = node["permissions"]!["allow"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        Assert.Contains("Bash(git status:*)", allow);   // preserved
        Assert.Contains("WebSearch", allow);            // preserved
        foreach (var seed in PermissionSeeder.SeedEntries)
            Assert.Contains(seed, allow);
        Assert.NotNull(node["permissions"]!["deny"]);   // unknown/other keys survive
        // Existing entries keep their position at the front.
        Assert.Equal("Bash(git status:*)", allow[0]);
    }

    [Fact]
    public void Merge_AlreadySeeded_ReportsUnchanged()
    {
        var seeded = PermissionSeeder.Merge("""{"permissions":{"allow":[]}}""").Json;
        var (again, changed) = PermissionSeeder.Merge(seeded);
        Assert.False(changed);
        Assert.Equal(seeded, again);
    }

    // 2026-11-02: Claude Code started warning at every session start about the
    // "Tool(*)" forms this seeder used to write, and reads "Edit(*)"/"Write(*)" as
    // working-directories-only where they once meant every path. The bare tool name
    // replaces them IN PLACE — appending it beside the old rule would leave the
    // warning printing forever.
    [Fact]
    public void Merge_LegacyWildcard_ReplacedInPlace_NotAppended()
    {
        var existing = """
            {"permissions":{"allow":["Bash(git status:*)","Read(*)","Edit(*)","Write(*)","Glob(*)","Grep(*)","WebSearch"]}}
            """;
        var (json, changed) = PermissionSeeder.Merge(existing);

        Assert.True(changed);
        var allow = Allow(json);

        // Replaced at the position the old rule held — neighbours undisturbed.
        Assert.Equal(
            new[] { "Bash(git status:*)", "Read", "Edit", "Write", "Glob", "Grep", "WebSearch" },
            allow.Take(7));

        // Not one legacy form survives, and none was appended alongside.
        foreach (var legacy in PermissionSeeder.LegacyWildcards.Keys)
            Assert.DoesNotContain(legacy, allow);
        foreach (var bare in PermissionSeeder.LegacyWildcards.Values)
            Assert.Single(allow, e => e == bare);
    }

    [Fact]
    public void Merge_LegacyWildcard_AndBareNameAlreadyPresent_KeepsOneCopyAtFirstPosition()
    {
        // Rewriting "Edit(*)" would collide with the "Edit" already in the file.
        var existing = """{"permissions":{"allow":["Edit","Bash(*)","Edit(*)"]}}""";
        var (json, changed) = PermissionSeeder.Merge(existing);

        Assert.True(changed);
        var allow = Allow(json);
        Assert.Single(allow, e => e == "Edit");
        Assert.Equal("Edit", allow[0]);           // the original copy, at its position
        Assert.Equal("Bash(*)", allow[1]);        // the neighbour between them survives
    }

    [Fact]
    public void Merge_NarrowerPathRule_IsNotMigrated()
    {
        // Only the exact wildcard string is superseded. A hand-written path rule is
        // a different grant and must survive untouched.
        var existing = """
            {"permissions":{"allow":["Read(//c/Program Files/**)","Read(//tmp/**)","Edit(src/**)"]}}
            """;
        var allow = Allow(PermissionSeeder.Merge(existing).Json);

        Assert.Contains("Read(//c/Program Files/**)", allow);
        Assert.Contains("Read(//tmp/**)", allow);
        Assert.Contains("Edit(src/**)", allow);
    }

    [Fact]
    public void Merge_MigratedFile_IsStableOnSecondRun()
    {
        var once = PermissionSeeder.Merge(
            """{"permissions":{"allow":["Read(*)","Edit(*)","Write(*)","Glob(*)","Grep(*)"]}}""").Json;
        var (twice, changed) = PermissionSeeder.Merge(once);

        Assert.False(changed);          // nothing left to migrate or append
        Assert.Equal(once, twice);
    }

    [Fact]
    public void Merge_NonStringAllowEntry_IsLeftAlone()
    {
        // A malformed-but-parseable entry must not crash the migration walk.
        var (json, _) = PermissionSeeder.Merge("""{"permissions":{"allow":[null,{"x":1},"Read(*)"]}}""");
        var node = JsonNode.Parse(json)!["permissions"]!["allow"]!.AsArray();

        Assert.Null(node[0]);
        Assert.NotNull(node[1]!.AsObject());
        Assert.Equal("Read", node[2]!.GetValue<string>());
    }

    [Fact]
    public void SeedEntries_CarryNoSupersededForm()
    {
        // Guard against a future edit reintroducing a form that warns.
        foreach (var seed in PermissionSeeder.SeedEntries)
            Assert.False(PermissionSeeder.LegacyWildcards.ContainsKey(seed), $"{seed} is superseded");
    }

    private static List<string> Allow(string json) =>
        JsonNode.Parse(json)!["permissions"]!["allow"]!.AsArray()
            .Where(n => n is JsonValue)
            .Select(n => n!.GetValue<string>()).ToList();

    [Fact]
    public void Merge_UnparseableInput_Throws()
    {
        Assert.ThrowsAny<Exception>(() => PermissionSeeder.Merge("{not json"));
    }

    [Fact]
    public void SeedRepo_AbsentFile_CreatesSeedSet()
    {
        var root = Path.Combine(Path.GetTempPath(), $"seed-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(root);
            var wrote = PermissionSeeder.SeedRepo(root, _ => { });
            Assert.True(wrote);

            var path = Path.Combine(root, ".claude", "settings.local.json");
            Assert.True(File.Exists(path));
            var allow = JsonNode.Parse(File.ReadAllText(path))!["permissions"]!["allow"]!.AsArray()
                .Select(n => n!.GetValue<string>()).ToList();
            Assert.Equal(PermissionSeeder.SeedEntries.Length, allow.Count);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void SeedRepo_UnparseableFile_LeftUntouched()
    {
        var root = Path.Combine(Path.GetTempPath(), $"seed-{Guid.NewGuid():N}");
        try
        {
            var dir = Path.Combine(root, ".claude");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "settings.local.json");
            File.WriteAllText(path, "{broken");

            var logged = new List<string>();
            var wrote = PermissionSeeder.SeedRepo(root, logged.Add);

            Assert.False(wrote);
            Assert.Equal("{broken", File.ReadAllText(path)); // byte-identical
            Assert.Contains(logged, m => m.Contains("unparseable", StringComparison.OrdinalIgnoreCase));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void SeedRepo_ModifyWritesBackup_SecondRunSameDayKeepsIt()
    {
        var root = Path.Combine(Path.GetTempPath(), $"seed-{Guid.NewGuid():N}");
        try
        {
            var dir = Path.Combine(root, ".claude");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "settings.local.json");
            var original = """{"permissions":{"allow":["WebSearch"]}}""";
            File.WriteAllText(path, original);

            Assert.True(PermissionSeeder.SeedRepo(root, _ => { }));

            var backup = Path.Combine(dir, $"settings.local.json.bak-{DateTime.Now:yyyyMMdd}");
            Assert.True(File.Exists(backup));
            Assert.Equal(original, File.ReadAllText(backup)); // pre-modify content

            // Second run: already seeded → no write, and the backup keeps the
            // ORIGINAL content (not overwritten with the seeded version).
            Assert.False(PermissionSeeder.SeedRepo(root, _ => { }));
            Assert.Equal(original, File.ReadAllText(backup));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void SeedRepo_MissingRepoRoot_NoOp()
    {
        var logged = new List<string>();
        Assert.False(PermissionSeeder.SeedRepo(
            Path.Combine(Path.GetTempPath(), $"absent-{Guid.NewGuid():N}"), logged.Add));
    }
}
