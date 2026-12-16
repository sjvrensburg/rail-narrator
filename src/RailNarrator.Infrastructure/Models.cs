using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RailNarrator.Infrastructure;

/// <summary>One downloadable or expected model asset.</summary>
/// <param name="Id">Stable identifier used on disk and in settings.</param>
/// <param name="Description">What it is for, in user-facing terms.</param>
/// <param name="Url">Where to fetch it. Never fetched without explicit user approval.</param>
/// <param name="Revision">The exact upstream release or commit the URL points at.</param>
/// <param name="Bytes">Size, so the UI can show what a download will cost before starting it.</param>
/// <param name="Sha256">Expected digest, or null when not yet verified on this machine.</param>
/// <param name="Licence">The asset's own licence. Weights, code and voice data are licensed separately.</param>
/// <param name="Required">True when the application cannot narrate without it.</param>
/// <param name="FileName">Name to store it under.</param>
public sealed record ModelAsset(
    string Id,
    string Description,
    string Url,
    string Revision,
    long Bytes,
    string? Sha256,
    string Licence,
    bool Required,
    string FileName)
{
    /// <summary>
    /// True when the host gives the file only to an account that has accepted its terms: it is
    /// asked for with that account's token (<see cref="HubToken"/>), and not at all without one.
    /// </summary>
    public bool Gated { get; init; }

    public string HumanSize => Bytes switch
    {
        >= 1_000_000_000 => $"{Bytes / 1_000_000_000.0:F2} GB",
        >= 1_000_000 => $"{Bytes / 1_000_000.0:F1} MB",
        >= 1_000 => $"{Bytes / 1_000.0:F1} kB",
        _ => $"{Bytes} B",
    };
};

/// <summary>
/// The model manifest: exact revisions, checksums, sizes and licences for every asset this build
/// expects.
/// </summary>
/// <remarks>
/// <para>
/// The application never fetches a model implicitly. The UI shows
/// <see cref="ModelAsset.HumanSize"/> and the licence before a download starts, and a user approves
/// each one. A release carries what reading aloud needs (Phonon's model, the INT8 layout model, the
/// word aligner) in folders beside the application, put there by the package build and read after
/// the reader's own directories; everything else here is downloaded only when asked for. Downloading a whole model repository when one file is needed is exactly the kind of
/// surprise this avoids.
/// </para>
/// <para>
/// Sizes and digests here were measured on the reference machine, not copied from a web page, so a
/// corrupt or truncated download is detectable rather than silently producing bad audio.
/// </para>
/// </remarks>
public static class ModelManifest
{
    /// <summary>ZONOS3-Mini backbone. Only needed if the user selects the ZONOS3 provider.</summary>
    public static ModelAsset ZonosBackbone { get; } = new(
        Id: "zonos-backbone-ptq",
        Description: "ZONOS3-Mini language-model backbone, post-training quantised (Q4_0 experts, Q8_0 mixers).",
        Url: "https://huggingface.co/Zyphra/ZONOS3-Mini",
        Revision: "ZONOS3-Mini, converted with tools/convert_gguf.py lm",
        Bytes: 663_150_624,
        Sha256: "66fceb6d73a8c30bde80249e4112bb308380ab7f3384fa11c8e4048115e4ceec",
        Licence: "Apache-2.0 (weights); zonos3.cpp runtime MIT",
        Required: false,
        FileName: "backbone-ptq.gguf");

    /// <summary>ZONOS3 full-size waveform decoder. The small decoder has an audible edge.</summary>
    public static ModelAsset ZonosDecoderFull { get; } = new(
        Id: "zonos-zac-full",
        Description: "ZONOS3 full-size waveform decoder (head variant full_mr).",
        Url: "https://huggingface.co/Zyphra/ZONOS3-Mini",
        Revision: "ZONOS3-Mini, converted with tools/convert_gguf.py codec-decoder",
        Bytes: 2_199_903_264,
        Sha256: "9dc8e29cb681dae320bd77329c0f7a39806ad5de6c231ad111adab1a1f6774d8",
        Licence: "Apache-2.0 (weights); zonos3.cpp runtime MIT",
        Required: false,
        FileName: "zac.gguf");

    /// <summary>
    /// PP-DocLayoutV4, INT8 convolutions: the layout model on the CPU, the one a release carries and
    /// the menu offers (ADR-0020). PP-DocLayoutV3's 25 classes, so it names references, titles and
    /// equation numbers itself, and it supplies its own reading order. URL and checksum are Core's
    /// <c>LayoutModelRegistry.PPDocLayoutV4Int8</c>: the file is <c>-v2</c> on the hub and is saved
    /// without that suffix, as Core and RailReader2 save it.
    /// </summary>
    public static ModelAsset LayoutPpDocV4Int8 { get; } = new(
        Id: "pp-doclayout-v4-int8",
        Description: "PP-DocLayoutV4 layout model, INT8 (25 classes, model-supplied reading order). For the CPU.",
        Url: "https://huggingface.co/stefanj0/PP-DocLayoutV4-int8-onnx/resolve/main/PP-DocLayoutV4-int8-v2.onnx",
        Revision: "PP-DocLayoutV4 INT8 v2 (RailReaderCore LayoutModelRegistry.PPDocLayoutV4Int8)",
        Bytes: 63_312_950,
        Sha256: "1fb0d383267d168e4ce2d7970ad56264517d5538d149d24440f27cdbe01bd186",
        Licence: "Apache-2.0 (PaddlePaddle model)",
        Required: false,
        FileName: "PP-DocLayoutV4-int8.onnx");

    /// <summary>
    /// PP-DocLayoutV4, FP32: the layout model on a GPU (Core routes GPU requests here), and on the
    /// CPU when the INT8 file is missing. URL and checksum are Core's
    /// <c>LayoutModelRegistry.PPDocLayoutV4</c>.
    /// </summary>
    public static ModelAsset LayoutPpDocV4 { get; } = new(
        Id: "pp-doclayout-v4",
        Description: "PP-DocLayoutV4 layout model, FP32. For the GPU (WebGPU); also runs on the CPU.",
        Url: "https://huggingface.co/stefanj0/PP-DocLayoutV4-ONNX/resolve/main/PP-DocLayoutV4.onnx",
        Revision: "PP-DocLayoutV4 FP32 (RailReaderCore LayoutModelRegistry.PPDocLayoutV4)",
        Bytes: 136_047_592,
        Sha256: "16474a93e29625c039920b2b07dee8ec5c1690fbde42b491582a45c664e2705b",
        Licence: "Apache-2.0 (PaddlePaddle model)",
        Required: false,
        FileName: "PP-DocLayoutV4.onnx");

    /// <summary>The layout model a release carries and the application offers to download: for the CPU.</summary>
    public static ModelAsset Layout => LayoutPpDocV4Int8;

    /// <summary>The same model's file for a GPU, downloaded only when the reader asks.</summary>
    public static ModelAsset LayoutGpu => LayoutPpDocV4;

    /// <summary>
    /// PP-DocLayoutV3 layout model: block roles (headings, formulas, tables, figures, footnotes,
    /// references, page furniture) and its own reading order. Optional; without it the model-free
    /// analyzer labels every block as text. The URL and checksum are RailReaderCore's registry entry.
    /// </summary>
    public static ModelAsset LayoutPpDocV3 { get; } = new(
        Id: "pp-doclayout-v3",
        Description: "PP-DocLayoutV3 layout model (25 classes, model-supplied reading order).",
        Url: "https://huggingface.co/stefanj0/PP-DocLayoutV3-ONNX/resolve/main/PP-DocLayoutV3.onnx",
        Revision: "PP-DocLayoutV3 FP32 (RailReaderCore LayoutModelRegistry)",
        Bytes: 130_502_049,
        Sha256: "d24809294b2f9f1a9a2767043a64df2714b66e5be056887be2233d1117d784f6",
        Licence: "Apache-2.0 (PaddlePaddle model)",
        Required: false,
        FileName: "PP-DocLayoutV3.onnx");

    /// <summary>
    /// Docling Heron, INT8 backbone: the layout model before PP-DocLayoutV4 (ADR-0008), still used
    /// when it is the one installed or the one the reader names. RailReaderCore's recommended
    /// default (2.6-3x faster than FP32 at about 0.99 detection agreement). URL and checksum are
    /// Core's <c>LayoutModelRegistry.HeronInt8</c>.
    /// </summary>
    public static ModelAsset LayoutHeronInt8 { get; } = new(
        Id: "heron-int8",
        Description: "Docling Heron layout model, INT8 (17 classes; reading order from Core's XY-cut++). For the CPU.",
        Url: "https://huggingface.co/stefanj0/docling-layout-heron-int8-onnx/resolve/main/docling-layout-heron-int8.onnx",
        Revision: "Docling Heron INT8 backbone (RailReaderCore LayoutModelRegistry.HeronInt8)",
        Bytes: 69_498_410,
        Sha256: "087ed4fa1ae3ee03003d8f02f8e5c4d1497cb45e4122e62dfa531acbbe841364",
        Licence: "Apache-2.0 (Docling model)",
        Required: false,
        FileName: "docling-layout-heron-int8.onnx");

    /// <summary>
    /// Docling Heron, FP32: Heron on a GPU (Core routes GPU requests here; its FP16 export
    /// under-detects on a GPU). Core's registry has no checksum for it; the digest is of the file
    /// RailReader2 downloaded, measured on this machine.
    /// </summary>
    public static ModelAsset LayoutHeron { get; } = new(
        Id: "heron",
        Description: "Docling Heron layout model, FP32. For the GPU (WebGPU); also runs on the CPU.",
        Url: "https://huggingface.co/docling-project/docling-layout-heron-onnx/resolve/main/model.onnx",
        Revision: "Docling Heron FP32 (RailReaderCore LayoutModelRegistry.Heron)",
        Bytes: 171_220_471,
        Sha256: "59c81a3a2923042d85034ffc487f8f47e4854117e879aef89b2b9f728fb4922a",
        Licence: "Apache-2.0 (Docling model)",
        Required: false,
        FileName: "docling-layout-heron.onnx");

    /// <summary>
    /// PP-FormulaNet_plus-M (Baidu), the formula model: a display equation's image to LaTeX, on the
    /// CPU. The file is OpenDataLab's ONNX export (the one MinerU 4 runs), with the decoding loop
    /// inside the graph. Their repository carries no licence tag of its own and says "Original model
    /// licenses and attribution remain applicable": the weights are Baidu's, Apache-2.0. The URL is
    /// pinned to the repository commit; size and digest are of the file downloaded on the reference
    /// machine and equal those in OpenDataLab's manifest. ADR-0011.
    /// </summary>
    public static ModelAsset FormulaModel { get; } = new(
        Id: "pp-formulanet-plus-m",
        Description: "PP-FormulaNet_plus-M formula model: reads a display equation's image to LaTeX, on the CPU.",
        Url: "https://huggingface.co/opendatalab/MinerU-4_models_onnx/resolve/358310b4f64b95f9fefc372ad899356e4111f376/MFR/pp_formulanet_plus_m/PP-FormulaNet_plus-M.onnx",
        Revision: "opendatalab/MinerU-4_models_onnx @ 358310b4 (ONNX export of PaddlePaddle/PP-FormulaNet_plus-M)",
        Bytes: 591_263_297,
        Sha256: "20a32595c2b30282dcd069e6295e9fad96115697beb66acb9b681b814006d193",
        Licence: "Apache-2.0 (PaddlePaddle PP-FormulaNet_plus-M weights; ONNX export by OpenDataLab)",
        Required: false,
        FileName: "PP-FormulaNet_plus-M.onnx");

    /// <summary>The formula model's <c>inference.yml</c>: its tokeniser's vocabulary. Needed beside <see cref="FormulaModel"/>.</summary>
    public static ModelAsset FormulaModelConfig { get; } = new(
        Id: "pp-formulanet-plus-m-config",
        Description: "PP-FormulaNet_plus-M vocabulary (inference.yml). Needed beside the formula model.",
        Url: "https://huggingface.co/opendatalab/MinerU-4_models_onnx/resolve/358310b4f64b95f9fefc372ad899356e4111f376/MFR/pp_formulanet_plus_m/PP-FormulaNet_plus-M_inference.yml",
        Revision: "opendatalab/MinerU-4_models_onnx @ 358310b4 (PaddleX inference.yml of PP-FormulaNet_plus-M)",
        Bytes: 2_244_564,
        Sha256: "87b5f3d7f2b2fe553627d77b37f496608ca150ebd0ef62d362591edca47b5538",
        Licence: "Apache-2.0 (PaddlePaddle)",
        Required: false,
        FileName: "PP-FormulaNet_plus-M_inference.yml");

    public static IReadOnlyList<ModelAsset> All { get; } = [ZonosBackbone, ZonosDecoderFull, LayoutPpDocV4Int8, LayoutPpDocV4, LayoutHeronInt8, LayoutHeron, LayoutPpDocV3, FormulaModel, FormulaModelConfig];

    public static ModelAsset? Find(string id) => All.FirstOrDefault(a => a.Id == id);

    /// <summary>Total download size of the required assets, shown before anything is fetched.</summary>
    public static long RequiredDownloadBytes => All.Where(a => a.Required && a.Url.StartsWith("http", StringComparison.Ordinal)).Sum(a => a.Bytes);
}

/// <summary>Progress of a model download.</summary>
public sealed record DownloadProgress(string AssetId, long BytesReceived, long BytesTotal, string Phase);

/// <summary>
/// Downloads model assets with size disclosure, digest verification and resumable-free simplicity.
/// </summary>
/// <remarks>
/// Verification is not optional. A truncated download produces a model that loads and then emits
/// silence or garbage, and the failure surfaces as "the reader says nothing" long after the download
/// that caused it.
/// </remarks>
public sealed class ModelDownloader
{
    private readonly HttpClient _http;
    private readonly bool _ownsClient;
    private readonly string _destination;

    private readonly Func<string?> _hubToken;

    /// <param name="hubToken">Where a gated asset's token comes from; the environment (<see cref="HubToken.FromEnvironment"/>) when not given.</param>
    public ModelDownloader(string? destinationDirectory = null, HttpClient? httpClient = null, Func<string?>? hubToken = null)
    {
        _hubToken = hubToken ?? HubToken.FromEnvironment;
        _destination = destinationDirectory ?? XdgPaths.Models;
        Directory.CreateDirectory(_destination);
        if (httpClient is not null) { _http = httpClient; _ownsClient = false; }
        else { _http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan }; _ownsClient = true; }
    }

    public string Destination => _destination;

    /// <summary>True when the asset is present and, where a digest is known, matches it.</summary>
    public bool IsPresent(ModelAsset asset)
    {
        string path = PathFor(asset);
        if (!File.Exists(path)) return false;
        if (asset.Sha256 is null) return true;
        return Verify(path, asset.Sha256);
    }

    public string PathFor(ModelAsset asset) => Path.Combine(_destination, asset.FileName);

    /// <summary>Verifies a file's SHA-256 against the manifest.</summary>
    public static bool Verify(string path, string expectedSha256)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[1024 * 1024];
            int read;
            while ((read = stream.Read(buffer)) > 0) sha.AppendData(buffer.AsSpan(0, read));
            string actual = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            return string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>
    /// Downloads an asset. Never overwrites a verified existing file.
    /// </summary>
    /// <exception cref="InvalidOperationException">The digest did not match, or the size was wrong.</exception>
    public async Task<string> DownloadAsync(ModelAsset asset, IProgress<DownloadProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(asset);
        if (!asset.Url.StartsWith("http", StringComparison.Ordinal))
            throw new InvalidOperationException($"Asset '{asset.Id}' is not downloadable; it is supplied by {asset.Url}.");

        string path = PathFor(asset);
        if (IsPresent(asset)) return path;

        string temp = path + ".part";
        progress?.Report(new DownloadProgress(asset.Id, 0, asset.Bytes, "connecting"));

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, asset.Url);
            if (asset.Gated)
            {
                // Before anything is asked for: without a token the host's answer is a bare 401.
                string token = _hubToken() is { Length: > 0 } t ? t : throw new InvalidOperationException(HubToken.Missing(asset));
                // On this request only. A redirect to the host that serves the bytes does not carry it.
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            }
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (asset.Gated && response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                throw new InvalidOperationException(HubToken.Refused(asset));
            response.EnsureSuccessStatusCode();

            long total = response.Content.Headers.ContentLength ?? asset.Bytes;
            progress?.Report(new DownloadProgress(asset.Id, 0, total, $"downloading {asset.HumanSize}"));

            await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var sink = File.Create(temp))
            {
                var buffer = new byte[256 * 1024];
                long received = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await sink.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    received += read;
                    progress?.Report(new DownloadProgress(asset.Id, received, total, "downloading"));
                }
            }

            progress?.Report(new DownloadProgress(asset.Id, asset.Bytes, asset.Bytes, "verifying"));
            long actual = new FileInfo(temp).Length;
            if (actual != asset.Bytes)
                throw new InvalidOperationException(
                    $"Downloaded {actual} bytes for '{asset.Id}' but the manifest expects {asset.Bytes}. The download is incomplete or the release has changed.");
            if (asset.Sha256 is { } expected && !Verify(temp, expected))
                throw new InvalidOperationException($"Checksum mismatch for '{asset.Id}'. The file was not kept.");

            File.Move(temp, path, overwrite: true);
            progress?.Report(new DownloadProgress(asset.Id, asset.Bytes, asset.Bytes, "complete"));
            return path;
        }
        finally
        {
            // A failed or cancelled download must not leave a file that later looks like a real asset.
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    public void Dispose()
    {
        if (_ownsClient) _http.Dispose();
    }
}

/// <summary>
/// The Hugging Face token a gated model is asked for with. It is the reader's own, read from the
/// environment, sent to the model's host with a gated file's request and nowhere else, and never
/// stored, logged or put in a message.
/// </summary>
public static class HubToken
{
    /// <summary>The variables Hugging Face's own tools read, in their order.</summary>
    public static readonly IReadOnlyList<string> Variables = ["HF_TOKEN", "HUGGING_FACE_HUB_TOKEN"];

    public static string? FromEnvironment()
        => Variables.Select(Environment.GetEnvironmentVariable).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    /// <summary>The model's page, where its terms are accepted: the asset's address up to the file.</summary>
    public static string Page(ModelAsset asset)
    {
        int at = asset.Url.IndexOf("/resolve/", StringComparison.Ordinal);
        return at > 0 ? asset.Url[..at] : asset.Url;
    }

    public static string Missing(ModelAsset asset)
        => $"{asset.Description} is given only to an account that has accepted its terms. Accept them at {Page(asset)}, "
           + $"then start Rail Narrator with {Variables[0]} set to a token of that account. A release of Rail Narrator carries this model, so it downloads nothing.";

    public static string Refused(ModelAsset asset)
        => $"The token in {Variables[0]} was refused for {asset.Description}. Its account must have accepted the model's terms at {Page(asset)}.";
}

/// <summary>Status of a managed sidecar process.</summary>
public enum SidecarState { NotStarted, Starting, Ready, Failed, Stopped }

/// <summary>
/// Lifecycle for a local sidecar server (the ZONOS3 ggml runtime).
/// </summary>
/// <remarks>
/// <para>
/// Managed separately from the GUI process on purpose. The server holds gigabytes of model weights and
/// its own thread pool; letting it inherit the UI's lifetime or its working directory makes both
/// harder to reason about.
/// </para>
/// <para>
/// Rules this enforces: bind to loopback only, pin the binary and model revisions the user selected,
/// wait for a real health check rather than a fixed sleep, keep only a bounded tail of the child's
/// output for diagnostics, and terminate only the process this instance started. A server the user
/// runs themselves is adopted through <see cref="UseExisting"/> and never killed.
/// </para>
/// <para>
/// No argument is ever interpolated from document text or model output into a command line, and the
/// process is started with an argument array rather than a shell string, so a PDF cannot inject a
/// command.
/// </para>
/// </remarks>
public sealed class SidecarManager : IAsyncDisposable
{
    private readonly SidecarOptions _options;
    private readonly HttpClient _http;
    private Process? _process;
    private readonly LinkedList<string> _log = new();
    private readonly object _gate = new();
    private bool _ownsProcess;

    public SidecarManager(SidecarOptions options, HttpClient? httpClient = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));

        if (_options.ModelPaths is null || _options.ModelPaths.Count == 0)
            throw new ArgumentException("At least the backbone model path is required.", nameof(options));
        // Binding anywhere other than loopback would expose a model endpoint that accepts arbitrary
        // text to every host on the network. This is a hard requirement, not a default.
        if (_options.BindHost is not ("127.0.0.1" or "localhost" or "::1"))
            throw new ArgumentException($"The sidecar must bind to loopback only, not '{_options.BindHost}'.", nameof(options));
        if (_options.Port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(options), "Port must be a valid TCP port.");

        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    }

    public SidecarState State { get; private set; } = SidecarState.NotStarted;

    public string? FailureReason { get; private set; }

    /// <summary>The bounded tail of the sidecar's combined output, for a diagnostics pane.</summary>
    public IReadOnlyList<string> RecentLog { get { lock (_gate) return _log.ToArray(); } }

    public string BaseUrl => $"http://{_options.BindHost}:{_options.Port}";

    /// <summary>
    /// Adopts an already-running server instead of starting one. Rail Narrator must never terminate a
    /// process it did not start.
    /// </summary>
    public async Task<bool> UseExistingAsync(CancellationToken ct = default)
    {
        if (await ProbeHealthAsync(ct).ConfigureAwait(false))
        {
            State = SidecarState.Ready;
            _ownsProcess = false;
            return true;
        }
        return false;
    }

    public async Task<bool> StartAsync(CancellationToken ct = default)
    {
        if (State == SidecarState.Ready) return true;
        if (await UseExistingAsync(ct).ConfigureAwait(false)) return true;

        if (!File.Exists(_options.Executable))
        {
            FailureReason = $"Sidecar executable not found at '{_options.Executable}'.";
            State = SidecarState.Failed;
            return false;
        }
        foreach (string model in _options.ModelPaths)
        {
            if (!File.Exists(model))
            {
                FailureReason = $"Required model not found: '{model}'.";
                State = SidecarState.Failed;
                return false;
            }
        }

        State = SidecarState.Starting;
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = _options.Executable,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = _options.WorkingDirectory ?? Path.GetDirectoryName(_options.Executable)!,
            };
            // An argument list, never a shell string: document text and model output must have no path
            // into a command line.
            foreach (string arg in BuildArguments()) startInfo.ArgumentList.Add(arg);

            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            _process = process;
            process.OutputDataReceived += (_, e) => { if (e.Data is not null) AppendLog(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data is not null) AppendLog(e.Data); };
            // The process this handler was attached to, not the field: StopAsync clears the field
            // before the process exits, and reading it here threw on a thread-pool thread, which
            // ended the application. An exit that StopAsync asked for is not a failure.
            process.Exited += (_, _) =>
            {
                if (!ReferenceEquals(_process, process)) return;
                if (State == SidecarState.Ready || State == SidecarState.Starting)
                {
                    string code;
                    try { code = process.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture); }
                    catch (InvalidOperationException) { code = "unknown"; }
                    State = SidecarState.Failed;
                    FailureReason = $"Sidecar exited with code {code}. See the diagnostics log.";
                }
            };

            _process.Start();
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
            _ownsProcess = true;
        }
        catch (Exception ex)
        {
            FailureReason = $"Could not start the sidecar: {ex.Message}";
            State = SidecarState.Failed;
            return false;
        }

        // Wait for a real health check. A fixed sleep either wastes time or races a slow model load,
        // and a 2.9 GB decoder takes seconds to read.
        var deadline = DateTime.UtcNow + _options.StartupTimeoutValue;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (_process.HasExited)
            {
                FailureReason = $"Sidecar exited during startup with code {_process.ExitCode}. Last output: {string.Join(" | ", RecentLog.TakeLast(3))}";
                State = SidecarState.Failed;
                return false;
            }
            if (await ProbeHealthAsync(ct).ConfigureAwait(false))
            {
                State = SidecarState.Ready;
                FailureReason = null;
                return true;
            }
            await Task.Delay(250, ct).ConfigureAwait(false);
        }

        FailureReason = $"Sidecar did not become healthy within {_options.StartupTimeoutValue.TotalSeconds:F0} s.";
        await StopAsync().ConfigureAwait(false);
        State = SidecarState.Failed;
        return false;
    }

    private IEnumerable<string> BuildArguments()
    {
        yield return _options.ModelPaths[0];           // backbone
        yield return "--port";
        yield return _options.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        yield return "--host";
        yield return _options.BindHost;                // loopback only
        foreach (string extra in _options.Arguments) yield return extra;
    }

    public async Task<bool> ProbeHealthAsync(CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.GetAsync($"{BaseUrl}/v2/health", ct).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    /// <summary>Stops the sidecar, but only when this instance started it.</summary>
    public async Task StopAsync()
    {
        var process = _process;
        _process = null;
        if (process is null || !_ownsProcess)
        {
            State = SidecarState.Stopped;
            return;
        }
        try
        {
            if (!process.HasExited)
            {
                // Ask first: a graceful shutdown lets the runtime release its model memory and any GPU
                // allocation, which a kill can leave behind. A console server has no main window
                // to close, so on Linux and macOS it is sent SIGTERM; CloseMainWindow did nothing
                // there, and every stop waited out the timeout before the kill.
                if (OperatingSystem.IsWindows()) process.CloseMainWindow();
                else _ = PosixSignal.Terminate(process.Id);
                if (!process.WaitForExit((int)_options.ShutdownTimeoutValue.TotalMilliseconds))
                    process.Kill(entireProcessTree: true);
            }
        }
        catch { /* a process that is already gone is the outcome we wanted */ }
        finally
        {
            process.Dispose();
            State = SidecarState.Stopped;
        }
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private static class PosixSignal
    {
        private const int SigTerm = 15;

        [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "kill", SetLastError = true)]
        private static extern int Kill(int pid, int signal);

        public static bool Terminate(int pid)
        {
            try { return Kill(pid, SigTerm) == 0; }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
        }
    }

    private void AppendLog(string line)
    {
        lock (_gate)
        {
            _log.AddLast(line.Length > 500 ? line[..500] : line);
            // Bounded: an unbounded log of a chatty server grows without limit for the life of the app.
            while (_log.Count > _options.MaxLogLines) _log.RemoveFirst();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _http.Dispose();
    }
}

/// <summary>Sidecar launch configuration.</summary>
/// <param name="Executable">Absolute path to the server binary.</param>
/// <param name="ModelPaths">Backbone first, then any extra model files to pass through.</param>
/// <param name="ExtraArguments">Additional flags, e.g. a decoder or a speaker-encoder path.</param>
/// <param name="Port">Loopback port.</param>
/// <param name="BindHost">Must stay loopback. Binding elsewhere would expose the endpoint to the network.</param>
/// <param name="StartupTimeout">How long to wait for the health check.</param>
/// <param name="ShutdownTimeout">How long to wait for a graceful exit before killing.</param>
/// <param name="MaxLogLines">Bounded diagnostic tail.</param>
/// <param name="WorkingDirectory">Defaults to the executable's directory.</param>
public sealed record SidecarOptions(
    string Executable,
    IReadOnlyList<string> ModelPaths,
    IReadOnlyList<string>? ExtraArguments = null,
    int Port = 19191,
    string BindHost = "127.0.0.1",
    TimeSpan? StartupTimeout = null,
    TimeSpan? ShutdownTimeout = null,
    int MaxLogLines = 400,
    string? WorkingDirectory = null)
{
    public IReadOnlyList<string> ExtraArgumentsSafe => ExtraArguments ?? [];
    public TimeSpan StartupTimeoutValue => StartupTimeout ?? TimeSpan.FromSeconds(120);
    public TimeSpan ShutdownTimeoutValue => ShutdownTimeout ?? TimeSpan.FromSeconds(5);

    public IReadOnlyList<string> Arguments => ExtraArguments ?? [];
}

/// <summary>The layout model chosen and the file each device runs.</summary>
/// <param name="Id"><c>pp-doclayout-v4</c>, <c>heron</c> or <c>pp-doclayout-v3</c>.</param>
/// <param name="GpuModelPath">The file for a GPU, or null when none is installed.</param>
/// <param name="CpuModelPath">The file for the CPU.</param>
public sealed record LayoutModelChoice(string Id, string? GpuModelPath, string CpuModelPath);

/// <summary>
/// Picks the layout model from the <c>LayoutAnalyzer</c> setting and the files installed. ADR-0020.
/// </summary>
/// <remarks>
/// PP-DocLayoutV4 is preferred, then Docling Heron (the choice before it, ADR-0008), then
/// PP-DocLayoutV3: the first of which a file is found. A model is chosen before a directory, so a
/// release's PP-DocLayoutV4 is used although the reader has Heron of their own; naming a model in
/// the setting is how to keep another. V4's and Heron's files follow Core's registry routing: FP32
/// for a GPU, INT8 for the CPU (FP32 there when INT8 is missing). Files are looked for in the
/// application's models directory, then in RailReader2's, then in the folder a release carries
/// beside the application, all read only. Nothing is downloaded.
/// </remarks>
public static class LayoutModelResolver
{
    public const string PPDocLayoutV4 = "pp-doclayout-v4";
    public const string Heron = "heron";
    public const string PPDocLayoutV3 = "pp-doclayout-v3";

    /// <summary>A model's name for a person, from its id ("PP-DocLayoutV4"); an id not known is given back.</summary>
    public static string DisplayName(string id) => id switch
    {
        PPDocLayoutV4 => "PP-DocLayoutV4",
        Heron => "Docling Heron",
        PPDocLayoutV3 => "PP-DocLayoutV3",
        _ => id,
    };

    /// <summary>The folder beside the application in which a release carries its layout model.</summary>
    public static string BundledDirectory => Path.Combine(AppContext.BaseDirectory, "layout");

    /// <summary>
    /// Where layout models are looked for, in order: the reader's own first, so a model they
    /// installed (the FP32 export for a GPU, say) is used before the one a release carries.
    /// </summary>
    public static IReadOnlyList<string> DefaultDirectories => [XdgPaths.Models, XdgPaths.RailReader2Models, BundledDirectory];

    /// <summary>The model to use, or null for the model-free analyzer.</summary>
    /// <param name="setting">The <c>LayoutAnalyzer</c> setting.</param>
    /// <param name="explicitPath">The <c>LayoutModelPath</c> setting: one file used on both devices.</param>
    /// <param name="searchDirectories">Where to look, in order; defaults to <see cref="DefaultDirectories"/>.</param>
    public static LayoutModelChoice? Resolve(string? setting, string? explicitPath, IReadOnlyList<string>? searchDirectories = null)
    {
        string choice = (setting ?? "").Trim().ToLowerInvariant();
        if (choice == "none") return null;

        if (explicitPath is { Length: > 0 })
        {
            if (!File.Exists(explicitPath)) return null;
            // The setting says which model the file is; without it, the file's name does.
            string name = Path.GetFileName(explicitPath);
            string id = choice is PPDocLayoutV4 or Heron or PPDocLayoutV3 ? choice
                : name.Contains("heron", StringComparison.OrdinalIgnoreCase) ? Heron
                : name.Contains("V4", StringComparison.OrdinalIgnoreCase) ? PPDocLayoutV4
                : PPDocLayoutV3;
            return new LayoutModelChoice(id, explicitPath, explicitPath);
        }

        var dirs = searchDirectories ?? DefaultDirectories;
        string? Find(string fileName) => dirs.Select(d => Path.Combine(d, fileName)).FirstOrDefault(File.Exists);

        // FP32 for a GPU and INT8 for the CPU, either standing in where the other is missing on the CPU.
        LayoutModelChoice? Pair(string id, ModelAsset fp32Asset, ModelAsset int8Asset)
        {
            string? fp32 = Find(fp32Asset.FileName);
            string? cpu = Find(int8Asset.FileName) ?? fp32;
            return cpu is null ? null : new LayoutModelChoice(id, fp32, cpu);
        }
        LayoutModelChoice? V4Model() => Pair(PPDocLayoutV4, ModelManifest.LayoutPpDocV4, ModelManifest.LayoutPpDocV4Int8);
        LayoutModelChoice? HeronModel() => Pair(Heron, ModelManifest.LayoutHeron, ModelManifest.LayoutHeronInt8);
        LayoutModelChoice? V3Model()
            => Find(ModelManifest.LayoutPpDocV3.FileName) is { } v3 ? new LayoutModelChoice(PPDocLayoutV3, v3, v3) : null;

        return choice switch
        {
            PPDocLayoutV4 => V4Model(),
            Heron => HeronModel(),
            PPDocLayoutV3 => V3Model(),
            _ => V4Model() ?? HeronModel() ?? V3Model(),
        };
    }
}
