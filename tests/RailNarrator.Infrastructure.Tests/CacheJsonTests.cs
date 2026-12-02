using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using RailNarrator.Domain;
using RailNarrator.TestFixtures;
using Xunit;

namespace RailNarrator.Infrastructure.Tests;

/// <summary>
/// The caches on disk leave out computed properties, which are never read back, and plans are
/// written gzipped. Neither may change what is read back, and files written before either must
/// still be read: no cache key moved with this.
/// </summary>
public sealed class CacheJsonTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rn-cache-json-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    // The options the stores used before: every public property written.
    private static readonly JsonSerializerOptions Before = new()
    {
        WriteIndented = false,
        Converters = { new FollowModeJsonConverter(), new JsonStringEnumConverter() },
    };

    private static readonly JsonSerializerOptions After = CacheJson.Options(new FollowModeJsonConverter(), new JsonStringEnumConverter());

    private static ExtractionSnapshot Snapshot() => SyntheticNarration.Snapshot(
    [
        new("Volatility clusters in returns, as the first section shows.", 100f),
        new("The estimator is efficient under the stated condi-", 116f),
        new("tions, and its variance is given below.", 132f),
    ], pageCount: 2);

    private static async Task<NarrationPlan> Plan(ExtractionSnapshot snapshot)
    {
        var units = new ReadingUnitBuilder(new ReadingUnitBuilderOptions(NarrationFilterSettings.Default)).Build(snapshot, out _);
        return await new NarrationPlanner().BuildPlanAsync(snapshot, units, NarrationFilterSettings.Default);
    }

    [Fact]
    public void ComputedProperties_AreNotWritten()
    {
        string json = JsonSerializer.Serialize(Snapshot(), After);
        string before = JsonSerializer.Serialize(Snapshot(), Before);

        foreach (var computed in new[] { "\"Width\"", "\"MidX\"", "\"Area\"", "\"IsEmpty\"", "\"End\"" })
        {
            Assert.Contains(computed, before);
            Assert.DoesNotContain(computed, json);
        }
        // Stored properties, constructor parameters included, are kept.
        Assert.Contains("\"Left\"", json);
        Assert.Contains("\"Length\"", json);
        Assert.True(json.Length < before.Length * 0.8, $"{json.Length} of {before.Length}");
    }

    [Fact]
    public void ASnapshot_ReadsBackTheSame_WrittenEitherWay()
    {
        var snapshot = Snapshot();
        string expected = JsonSerializer.Serialize(snapshot, Before);

        var fromNew = JsonSerializer.Deserialize<ExtractionSnapshot>(JsonSerializer.Serialize(snapshot, After), After)!;
        var fromOld = JsonSerializer.Deserialize<ExtractionSnapshot>(expected, After)!;

        Assert.Equal(expected, JsonSerializer.Serialize(fromNew, Before));
        Assert.Equal(expected, JsonSerializer.Serialize(fromOld, Before));
    }

    [Fact]
    public async Task APlan_ReadsBackTheSame_AndIsStoredGzipped()
    {
        var plan = await Plan(Snapshot());
        var store = new DiskPlanStore(_root);
        await store.StorePlanAsync(plan);

        string file = Path.Combine(_root, plan.Header.Extraction.DocumentContentHash, "plan.json");
        var head = new byte[2];
        using (var f = File.OpenRead(file)) f.ReadExactly(head);
        Assert.Equal(new byte[] { 0x1F, 0x8B }, head);

        var read = await store.TryGetPlanAsync(plan.Header.Extraction.DocumentContentHash);
        Assert.NotNull(read);
        Assert.Equal(JsonSerializer.Serialize(plan, Before), JsonSerializer.Serialize(read, Before));
    }

    [Fact]
    public async Task APlanWrittenByAnEarlierVersion_IsStillRead()
    {
        var plan = await Plan(Snapshot());
        string hash = plan.Header.Extraction.DocumentContentHash;
        string dir = Path.Combine(_root, hash);
        Directory.CreateDirectory(dir);
        // As versions up to 0.1.13 wrote it: plain JSON, computed properties and all.
        File.WriteAllText(Path.Combine(dir, "plan.json"), JsonSerializer.Serialize(plan, Before));

        var read = await new DiskPlanStore(_root).TryGetPlanAsync(hash);
        Assert.NotNull(read);
        Assert.Equal(JsonSerializer.Serialize(plan, Before), JsonSerializer.Serialize(read, Before));
    }

    [Fact]
    public async Task ASnapshotCachedByAnEarlierVersion_IsStillRead()
    {
        string pdf = Path.Combine(_root, "doc.pdf");
        Directory.CreateDirectory(_root);
        File.WriteAllText(pdf, "%PDF-1.4 stand-in bytes");
        var request = new ExtractionRequest(pdf, null, null, ExtractionOptions.ModelFree, NarrationFilterSettings.Default, 0);
        var inner = new FixedSource(Snapshot());
        string cacheDir = Path.Combine(_root, "cache");

        await new CachingExtractionSource(inner, cacheDir).ExtractAsync(request);
        // Rewrite the entry as an earlier version wrote it.
        string entry = Directory.GetFiles(cacheDir, "*.json.gz").Single();
        using (var f = File.Create(entry))
        using (var gz = new GZipStream(f, CompressionLevel.Fastest))
            JsonSerializer.Serialize(gz, Snapshot(), Before);

        var reopened = new CachingExtractionSource(inner, cacheDir);
        var snapshot = await reopened.ExtractAsync(request);
        Assert.True(reopened.LastWasCacheHit);
        Assert.Equal(1, inner.Calls);
        Assert.Equal(JsonSerializer.Serialize(Snapshot(), Before), JsonSerializer.Serialize(snapshot, Before));
    }

    [Fact]
    public async Task APlanHeaderWithoutAUnitsKey_ReadsAsEmpty_AndSoNeverMatchesBeforeThePages()
    {
        var plan = await Plan(Snapshot());
        string hash = plan.Header.Extraction.DocumentContentHash;
        string dir = Path.Combine(_root, hash);
        Directory.CreateDirectory(dir);
        var json = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(plan, Before))!.AsObject();
        json["Header"]!.AsObject().Remove("UnitsKey");
        File.WriteAllText(Path.Combine(dir, "plan.json"), json.ToJsonString());

        var read = await new DiskPlanStore(_root).TryGetPlanAsync(hash);
        Assert.NotNull(read);
        Assert.Equal("", read.Header.UnitsKey);
    }

    [Fact]
    public async Task PlansAreWrittenInTheOrderGiven()
    {
        var plan = await Plan(Snapshot());
        var store = new DiskPlanStore(_root);
        var writes = Enumerable.Range(0, 20)
            .Select(i => store.StorePlanAsync(plan with { Header = plan.Header with { PlanId = $"plan-{i}" } }))
            .ToList();
        await Task.WhenAll(writes);
        var read = await store.TryGetPlanAsync(plan.Header.Extraction.DocumentContentHash);
        Assert.Equal("plan-19", read!.Header.PlanId);
    }

    [Fact]
    public async Task TheExtractionCache_SaysWhetherItHoldsTheSnapshot_UnderItsEntryKey()
    {
        string pdf = Path.Combine(_root, "doc.pdf");
        Directory.CreateDirectory(_root);
        File.WriteAllText(pdf, "%PDF-1.4 stand-in bytes");
        var request = new ExtractionRequest(pdf, null, null, ExtractionOptions.ModelFree, NarrationFilterSettings.Default, 0);
        string hash = CacheKey.Sha256HexOfFile(pdf);
        bool degraded = true;
        var cache = new CachingExtractionSource(new FixedSource(Snapshot()), Path.Combine(_root, "cache"), isDegraded: () => degraded);

        Assert.False((await cache.ExtractCachedAsync(request, hash)).Cached);
        degraded = false;
        Assert.True((await cache.ExtractCachedAsync(request, hash)).Cached);   // stored
        Assert.True((await cache.ExtractCachedAsync(request, hash)).Cached);   // read back
        Assert.Equal(cache.EntryKey(request), cache.EntryKey(request, hash));
        Assert.True(File.Exists(Path.Combine(_root, "cache", cache.EntryKey(request) + ".json.gz")));
    }

    private sealed class FixedSource(ExtractionSnapshot snapshot) : IExtractionSource
    {
        public int Calls { get; private set; }

        public Task<ExtractionSnapshot> ExtractAsync(ExtractionRequest request, IProgress<ExtractionProgress>? progress = null, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(snapshot);
        }

        public Task<ReadOnlyMemory<byte>?> RenderCropPngAsync(ExtractionIdentity extraction, int pageIndex, PageRect region, int targetPixelWidth, CancellationToken ct = default)
            => Task.FromResult<ReadOnlyMemory<byte>?>(null);
    }
}
