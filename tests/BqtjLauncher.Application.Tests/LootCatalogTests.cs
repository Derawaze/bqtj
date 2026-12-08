using System.IO;
using System.Text.Json.Nodes;
using BqtjLauncher.Runtime.Flash;

namespace BqtjLauncher.Application.Tests;

/// <summary>外置资源按关卡和用途选目标，兼容旧目录并冻结本轮规则；全部使用匿名夹具。</summary>
public sealed class LootCatalogTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bqtj-loot-" + Guid.NewGuid().ToString("N"));
    public LootCatalogTests()
    {
        Directory.CreateDirectory(_directory);
        foreach (var file in Directory.EnumerateFiles(SkyTopDropVision.ResourceDirectory, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(_directory, Path.GetRelativePath(SkyTopDropVision.ResourceDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    [Fact]
    public void DifferentMapUsesOnlyItsOwnTargetsAndExplicitlyEnabledSharedChests()
    {
        AddTestMap();
        var catalog = SkyTopDropVision.Load("测试关卡", directory: _directory);
        var drops = SkyTopDropVision.Find(ReadFixture(), null, null, catalog);
        Assert.Equal(4, drops.Count);
        Assert.Equal(3, drops.Count(item => item.ShouldPickup));
        Assert.DoesNotContain(drops, item => item.Required);
        Assert.Contains(drops, item => item.Name == "血石" && !item.ShouldPickup);
        Assert.DoesNotContain(drops, item => item.Name == "超能石");
        Assert.False(catalog.DetectCold);
        // 不应读取天空顶清单或图片；其他关卡资源损坏也不影响本关。
        File.Delete(MapCatalog);
        Assert.NotEmpty(SkyTopDropVision.Load("测试关卡", directory: _directory).Patterns);
    }

    [Fact]
    public void FileUpdateAppliesNextRunAndDoesNotChangeAnExistingSnapshot()
    {
        var before = SkyTopDropVision.Load("天空顶", directory: _directory);
        Edit(MapCatalog, root => root["profiles"]![0]!["pickup"]!.AsArray().Add("super-stone"));
        var after = SkyTopDropVision.Load("天空顶", directory: _directory);
        Assert.False(Assert.Single(SkyTopDropVision.Find(ReadFixture(), null, null, before), item => item.Name == "超能石").ShouldPickup);
        Assert.True(Assert.Single(SkyTopDropVision.Find(ReadFixture(), null, null, after), item => item.Name == "超能石").ShouldPickup);
    }

    [Fact]
    public void MissingReferencedImageFailsRatherThanPretendingTheBattlefieldIsEmpty()
    {
        File.Delete(Path.Combine(_directory, "maps", "sky-top", "guard-gem.png"));
        Assert.Throws<FileNotFoundException>(() => SkyTopDropVision.Load("天空顶", directory: _directory));
    }

    [Fact]
    public void SharedDefinitionsDoNotEnablePickupForAnotherPurpose()
    {
        Edit(MapCatalog, root => root["profiles"]!.AsArray().Add(JsonNode.Parse("""
            {"purpose":"observe-only","includeSharedPickup":false,"pickup":[],"recognize":["blood-stone"]}
            """)));
        var catalog = SkyTopDropVision.Load("天空顶", "observe-only", _directory);
        Assert.All(catalog.Patterns, pattern => Assert.Equal(SkyTopDropVision.DropKind.BloodStone, pattern.Kind));
        Assert.DoesNotContain(SkyTopDropVision.Find(ReadFixture(), null, null, catalog), item => item.ShouldPickup);
    }

    [Fact]
    public void BattleOnlyPurposeLoadsNoLootImagesOrSharedChests()
    {
        Edit(MapCatalog, root => root["profiles"]!.AsArray().Add(JsonNode.Parse("""
            {"purpose":"battle-only","includeSharedPickup":false,"pickup":[],"recognize":[]}
            """)));
        // 共享图案未启用时不打开图片；此用途只为后续不拾取流程验证资源边界。
        foreach (var file in Directory.EnumerateFiles(_directory, "*.png", SearchOption.AllDirectories)) File.Delete(file);
        var catalog = SkyTopDropVision.Load("天空顶", "battle-only", _directory);
        Assert.Empty(catalog.Patterns);
        Assert.False(catalog.DetectCold);
        Assert.False(catalog.PickupCold);
    }

    [Fact]
    public void LegacyVersionThreeKeepsTheSameSkyTopPatternsAndDetections()
    {
        var current = SkyTopDropVision.Load("天空顶", directory: _directory);
        var pack = JsonNode.Parse(File.ReadAllText(MapCatalog))!;
        var shared = JsonNode.Parse(File.ReadAllText(Path.Combine(_directory, "shared", "catalog.json")))!;
        var profile = pack["profiles"]![0]!.DeepClone();
        profile["map"] = "天空顶";
        var legacy = new JsonObject
        {
            ["version"] = 3,
            ["globalPickup"] = shared["pickup"]!.DeepClone(),
            ["profiles"] = new JsonArray(profile),
            ["items"] = new JsonArray(shared["items"]!.AsArray().Concat(pack["items"]!.AsArray()).Select(item => item!.DeepClone()).ToArray())
        };
        var legacyDirectory = Path.Combine(_directory, "legacy");
        Directory.CreateDirectory(legacyDirectory);
        foreach (var file in Directory.EnumerateFiles(_directory, "*.png", SearchOption.AllDirectories).ToArray())
            File.Copy(file, Path.Combine(legacyDirectory, Path.GetFileName(file)));
        File.WriteAllText(Path.Combine(legacyDirectory, "catalog.json"), legacy.ToJsonString());
        var previous = SkyTopDropVision.Load("天空顶", directory: legacyDirectory);
        Assert.Equal(current.Patterns.Select(item => (item.Kind, item.Name, item.Pickup, item.Threshold, item.Width, item.Height, item.Mean, item.Energy)),
            previous.Patterns.Select(item => (item.Kind, item.Name, item.Pickup, item.Threshold, item.Width, item.Height, item.Mean, item.Energy)));
        var image = ReadFixture();
        Assert.Equal(SkyTopDropVision.Find(image, null, null, current), SkyTopDropVision.Find(image, null, null, previous));
    }

    private string MapCatalog => Path.Combine(_directory, "maps", "sky-top", "catalog.json");

    /// <summary>注册只有血石观察规则的虚构地图，检验其与天空顶专属素材完全隔离。</summary>
    private void AddTestMap()
    {
        Edit(Path.Combine(_directory, "catalog.json"), root => root["maps"]!.AsArray().Add(JsonNode.Parse("""
            {"map":"测试关卡","catalog":"maps/test/catalog.json"}
            """)));
        var path = Path.Combine(_directory, "maps", "test", "catalog.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """
            {"map":"测试关卡","profiles":[{"purpose":"daily-materials","includeSharedPickup":true,"pickup":[],"recognize":["blood-stone"]}],"items":[]}
            """);
    }

    private static void Edit(string path, Action<JsonNode> edit)
    {
        var root = JsonNode.Parse(File.ReadAllText(path))!;
        edit(root); File.WriteAllText(path, root.ToJsonString());
    }
    private static BqtjLauncher.Application.ScriptPixels ReadFixture()
    {
        using var bitmap = new System.Drawing.Bitmap(Path.Combine(AppContext.BaseDirectory, "Fixtures", "sky-top-new-materials.png"));
        var bytes = new byte[950 * 600 * 3];
        for (var y = 0; y < 600; y++) for (var x = 0; x < 950; x++)
        {
            var value = bitmap.GetPixel(x, y); var at = (y * 950 + x) * 3;
            bytes[at] = value.B; bytes[at + 1] = value.G; bytes[at + 2] = value.R;
        }
        return new(950, 600, bytes);
    }
    public void Dispose() => Directory.Delete(_directory, true);
}
