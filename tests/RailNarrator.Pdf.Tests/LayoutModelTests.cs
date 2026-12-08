using RailNarrator.Domain;
using RailNarrator.TestFixtures;
using Xunit;

namespace RailNarrator.Pdf.Tests;

/// <summary>Opt-in: the real PP-DocLayoutV3 model through the adapter.</summary>
public sealed class LayoutModelTests
{
    [LayoutModelFact]
    public async Task ALayoutModelAnalysesEveryPage_AndSuppliesBlocks()
    {
        // The adapter used to hand the model the high-resolution raster used for line detection
        // (up to 8192 px). The model accepts only its input size (800 px) and threw on every page,
        // so a configured layout model produced no blocks and nothing was narrated.
        string path = SyntheticPdf.WriteTwoColumn(SyntheticPdf.TempPath("layout-model"),
            ["The left column opens the argument of the paper.", "It continues on a second line of text."],
            ["The right column closes the argument again.", "Nothing follows the right column at all."]);
        string model = Environment.GetEnvironmentVariable("RAIL_NARRATOR_LAYOUT_MODEL")!;

        using var source = new RailReaderExtractionSource();
        source.WithBackend(ExtractionBackend.OnnxLayout(model));
        var snapshot = await source.ExtractAsync(new ExtractionRequest(path, null, null,
            new ExtractionOptions("pp-doclayout-v3", OcrPolicy.Off, 1024, false, ExtractorVersions.Current),
            NarrationFilterSettings.Default));

        Assert.DoesNotContain(snapshot.AllWarnings(), w => w.Contains("Layout analysis failed", StringComparison.Ordinal));
        Assert.NotEmpty(snapshot.Pages[0].Blocks);
        Assert.NotEmpty(snapshot.Pages[0].Lines);
        var units = new ReadingUnitBuilder().Build(snapshot);
        Assert.Contains(units, u => u.OriginalText.Contains("left column opens", StringComparison.Ordinal));
    }
}

/// <summary>
/// Opt-in: Docling Heron (ADR-0008) through the adapter, ordered by Core's XY-cut++ since Heron
/// gives no reading order of its own; and on a GPU, the same reading as on the CPU.
/// </summary>
public sealed class HeronModelTests
{
    private static string TwoColumns(string name) => SyntheticPdf.WriteTwoColumn(SyntheticPdf.TempPath(name),
        ["The left column opens the argument of the paper.", "It continues on a second line of text."],
        ["The right column closes the argument again.", "Nothing follows the right column at all."]);

    private static readonly ExtractionOptions Options = new("heron", OcrPolicy.Off, 1024, false, ExtractorVersions.Current);

    private static async Task<ExtractionSnapshot> ExtractAsync(string path, ExtractionBackend backend)
    {
        using var source = new RailReaderExtractionSource();
        source.WithBackend(backend);
        return await source.ExtractAsync(new ExtractionRequest(path, null, null, Options, NarrationFilterSettings.Default));
    }

    private static LayoutModelFiles Heron(string? gpu, string cpu) => LayoutModelFiles.For("heron", gpu, cpu);

    [HeronModelFact]
    public async Task Heron_ReadsTheLeftColumnBeforeTheRight()
    {
        string model = Environment.GetEnvironmentVariable("RAIL_NARRATOR_HERON_MODEL")!;
        var snapshot = await ExtractAsync(TwoColumns("heron"), ExtractionBackend.OnnxLayout(Heron(null, model)));

        Assert.DoesNotContain(snapshot.AllWarnings(), w => w.Contains("Layout analysis failed", StringComparison.Ordinal));
        string text = string.Join(" ", new ReadingUnitBuilder().Build(snapshot).Select(u => u.OriginalText));
        int left = text.IndexOf("left column opens", StringComparison.Ordinal);
        int right = text.IndexOf("right column closes", StringComparison.Ordinal);
        Assert.True(left >= 0 && right > left, $"left column first: {text}");
    }

    /// <summary>
    /// Heron's FP32 export, the file Core routes a GPU to, gives the same reading on the GPU as on
    /// the CPU. Core measured the same on a 42-page corpus (0 missed, 0 extra detections).
    /// </summary>
    [HeronWebGpuFact]
    public async Task OnTheGpu_HeronGivesTheSameReadingAsOnTheCpu()
    {
        string fp32 = Environment.GetEnvironmentVariable("RAIL_NARRATOR_HERON_GPU_MODEL")!;
        string path = TwoColumns("heron-gpu");

        var gpuBackend = ExtractionBackend.OnnxLayout(Heron(fp32, fp32), acceleration: LayoutAcceleration.Auto);
        Assert.True(gpuBackend.ResolvedDevice.IsGpu, gpuBackend.ResolvedDevice.FallbackReason);
        var gpu = await ExtractAsync(path, gpuBackend);
        var cpu = await ExtractAsync(path, ExtractionBackend.OnnxLayout(Heron(null, fp32), acceleration: LayoutAcceleration.Cpu));

        Assert.Empty(gpu.AllWarnings());
        for (int p = 0; p < cpu.Pages.Count; p++)
        {
            Assert.Equal(cpu.Pages[p].OrderedBlocks.Select(b => b.Kind), gpu.Pages[p].OrderedBlocks.Select(b => b.Kind));
            Assert.Equal(cpu.Pages[p].OrderedBlocks.Select(b => b.LineIndices.Count), gpu.Pages[p].OrderedBlocks.Select(b => b.LineIndices.Count));
        }
        Assert.Equal(new ReadingUnitBuilder().Build(cpu).Select(u => u.OriginalText),
            new ReadingUnitBuilder().Build(gpu).Select(u => u.OriginalText));
    }
}

/// <summary>
/// A model's id becomes its analyzer in one place, and the ids are the layout resolver's: the
/// application and three tools each mapped "not Heron" to PP-DocLayoutV3 before there was a third.
/// </summary>
public sealed class LayoutModelFilesTests
{
    [Theory]
    [InlineData(RailNarrator.Infrastructure.LayoutModelResolver.PPDocLayoutV4, RailReader.Core.Models.LayoutModelArchitecture.PPDocLayoutV4)]
    [InlineData(RailNarrator.Infrastructure.LayoutModelResolver.Heron, RailReader.Core.Models.LayoutModelArchitecture.Heron)]
    [InlineData(RailNarrator.Infrastructure.LayoutModelResolver.PPDocLayoutV3, RailReader.Core.Models.LayoutModelArchitecture.PPDocLayoutV3)]
    public void AResolversId_IsItsAnalyzer(string id, RailReader.Core.Models.LayoutModelArchitecture architecture)
    {
        var files = LayoutModelFiles.For(id, "gpu.onnx", "cpu.onnx");

        Assert.Equal(new LayoutModelFiles(architecture, id, "gpu.onnx", "cpu.onnx"), files);
        Assert.Contains(id, LayoutModelFiles.KnownIds);
    }

    [Fact]
    public void TheIdsKnown_AreTheResolversAndNoOthers()
        => Assert.Equal(
            new[] { RailNarrator.Infrastructure.LayoutModelResolver.PPDocLayoutV4, RailNarrator.Infrastructure.LayoutModelResolver.Heron, RailNarrator.Infrastructure.LayoutModelResolver.PPDocLayoutV3 },
            LayoutModelFiles.KnownIds);

    [Theory]
    [InlineData("none")]
    [InlineData("auto")]
    [InlineData("pp-doclayout-v5")]
    public void AnIdThatNamesNoModel_IsRefused_NotRunAsAnother(string id)
        => Assert.Throws<ArgumentException>(() => LayoutModelFiles.For(id, null, "model.onnx"));
}

/// <summary>
/// Opt-in: PP-DocLayoutV4 (ADR-0020) through the adapter, in the order the model gives; and on a
/// GPU, the same reading as on the CPU.
/// </summary>
public sealed class PPDocLayoutV4ModelTests
{
    private static string TwoColumns(string name) => SyntheticPdf.WriteTwoColumn(SyntheticPdf.TempPath(name),
        ["The left column opens the argument of the paper.", "It continues on a second line of text."],
        ["The right column closes the argument again.", "Nothing follows the right column at all."]);

    private static readonly ExtractionOptions Options = new("pp-doclayout-v4", OcrPolicy.Off, 1024, false, ExtractorVersions.Current);

    private static async Task<ExtractionSnapshot> ExtractAsync(string path, ExtractionBackend backend)
    {
        using var source = new RailReaderExtractionSource();
        source.WithBackend(backend);
        return await source.ExtractAsync(new ExtractionRequest(path, null, null, Options, NarrationFilterSettings.Default));
    }

    private static LayoutModelFiles V4(string? gpu, string cpu) => LayoutModelFiles.For("pp-doclayout-v4", gpu, cpu);

    [V4ModelFact]
    public async Task PPDocLayoutV4_ReadsTheLeftColumnBeforeTheRight_InItsOwnOrder()
    {
        string model = Environment.GetEnvironmentVariable("RAIL_NARRATOR_V4_MODEL")!;
        var backend = ExtractionBackend.OnnxLayout(V4(null, model));
        var snapshot = await ExtractAsync(TwoColumns("v4"), backend);

        Assert.True(backend.Capabilities.ProvidesReadingOrder);
        Assert.DoesNotContain(snapshot.AllWarnings(), w => w.Contains("Layout analysis failed", StringComparison.Ordinal));
        string text = string.Join(" ", new ReadingUnitBuilder().Build(snapshot).Select(u => u.OriginalText));
        int left = text.IndexOf("left column opens", StringComparison.Ordinal);
        int right = text.IndexOf("right column closes", StringComparison.Ordinal);
        Assert.True(left >= 0 && right > left, $"left column first: {text}");
    }

    /// <summary>PP-DocLayoutV4's FP32 export, the file Core routes a GPU to, reads the same on the GPU as on the CPU.</summary>
    [V4WebGpuFact]
    public async Task OnTheGpu_PPDocLayoutV4GivesTheSameReadingAsOnTheCpu()
    {
        string fp32 = Environment.GetEnvironmentVariable("RAIL_NARRATOR_V4_GPU_MODEL")!;
        string path = TwoColumns("v4-gpu");

        var gpuBackend = ExtractionBackend.OnnxLayout(V4(fp32, fp32), acceleration: LayoutAcceleration.Auto);
        Assert.True(gpuBackend.ResolvedDevice.IsGpu, gpuBackend.ResolvedDevice.FallbackReason);
        var gpu = await ExtractAsync(path, gpuBackend);
        var cpu = await ExtractAsync(path, ExtractionBackend.OnnxLayout(V4(null, fp32), acceleration: LayoutAcceleration.Cpu));

        Assert.Empty(gpu.AllWarnings());
        for (int p = 0; p < cpu.Pages.Count; p++)
        {
            Assert.Equal(cpu.Pages[p].OrderedBlocks.Select(b => b.Kind), gpu.Pages[p].OrderedBlocks.Select(b => b.Kind));
            Assert.Equal(cpu.Pages[p].OrderedBlocks.Select(b => b.LineIndices.Count), gpu.Pages[p].OrderedBlocks.Select(b => b.LineIndices.Count));
        }
        Assert.Equal(new ReadingUnitBuilder().Build(cpu).Select(u => u.OriginalText),
            new ReadingUnitBuilder().Build(gpu).Select(u => u.OriginalText));
    }
}

public sealed class V4ModelFactAttribute : FactAttribute
{
    public V4ModelFactAttribute()
    {
        if (!File.Exists(Environment.GetEnvironmentVariable("RAIL_NARRATOR_V4_MODEL")))
            Skip = "Set RAIL_NARRATOR_V4_MODEL to PP-DocLayoutV4-int8.onnx to run PP-DocLayoutV4 through the adapter.";
    }
}

public sealed class V4WebGpuFactAttribute : FactAttribute
{
    public V4WebGpuFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("RN_WEBGPU_INTEGRATION") != "1"
            || !File.Exists(Environment.GetEnvironmentVariable("RAIL_NARRATOR_V4_GPU_MODEL")))
            Skip = "Set RN_WEBGPU_INTEGRATION=1 and RAIL_NARRATOR_V4_GPU_MODEL (PP-DocLayoutV4.onnx) on a machine with a WebGPU-capable GPU.";
    }
}

public sealed class HeronModelFactAttribute : FactAttribute
{
    public HeronModelFactAttribute()
    {
        if (!File.Exists(Environment.GetEnvironmentVariable("RAIL_NARRATOR_HERON_MODEL")))
            Skip = "Set RAIL_NARRATOR_HERON_MODEL to docling-layout-heron-int8.onnx to run Heron through the adapter.";
    }
}

public sealed class HeronWebGpuFactAttribute : FactAttribute
{
    public HeronWebGpuFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("RN_WEBGPU_INTEGRATION") != "1"
            || !File.Exists(Environment.GetEnvironmentVariable("RAIL_NARRATOR_HERON_GPU_MODEL")))
            Skip = "Set RN_WEBGPU_INTEGRATION=1 and RAIL_NARRATOR_HERON_GPU_MODEL (docling-layout-heron.onnx) on a machine with a WebGPU-capable GPU.";
    }
}

public sealed class LayoutModelFactAttribute : FactAttribute
{
    public LayoutModelFactAttribute()
    {
        if (!File.Exists(Environment.GetEnvironmentVariable("RAIL_NARRATOR_LAYOUT_MODEL")))
            Skip = "Set RAIL_NARRATOR_LAYOUT_MODEL to a PP-DocLayoutV3.onnx to run the layout model through the adapter.";
    }
}
