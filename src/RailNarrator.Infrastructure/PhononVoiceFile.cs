using System.Buffers.Binary;
using System.Text.Json;

namespace RailNarrator.Infrastructure;

/// <summary>
/// What a Phonon voice file holds, read from its safetensors header alone: the voice tensor, its
/// shape, and the model it was made for. A voice made in Gradium Studio is one of these: a
/// <c>speaker_wavs</c> tensor of speaker latents, <c>[1, 512, 125]</c> F32, with <c>sig</c> and
/// <c>epoch</c> metadata naming the checkpoint (<c>ba7a5a45</c> and <c>300</c> for phonon-6.8m-en, as for phonon-31m-en),
/// downloaded as <c>&lt;id&gt;.&lt;sig&gt;@&lt;epoch&gt;.safetensors</c> (ADR-0022).
/// </summary>
/// <remarks>
/// The header is parsed here so that a file is refused, with a reason a reader can act on, before
/// it is copied or handed to Gradium's library. Only what the library itself accepts is accepted
/// (<c>ptts::loader::voice_emb_from_vb</c>, the same at v0.7.1 and v0.8.4; since v0.8.5 the library also refuses a voice whose <c>sig</c> or <c>epoch</c> is another model's): an <c>emb</c> tensor or a <c>speaker_wavs</c>
/// one, of two or three dimensions; F32, which every voice Gradium publishes is.
/// </remarks>
/// <param name="Tensor"><see cref="SpeakerLatents"/> or <see cref="Embedding"/>.</param>
/// <param name="Shape">As the header gives it.</param>
/// <param name="Signature">The <c>sig</c> metadata: the checkpoint the voice was made for, or null when it records none.</param>
/// <param name="Epoch">The <c>epoch</c> metadata, or null.</param>
/// <param name="Bytes">The file's length.</param>
public sealed record PhononVoiceFile(string Tensor, IReadOnlyList<long> Shape, string? Signature, string? Epoch, long Bytes)
{
    /// <summary>Speaker latents, which the model's speaker projection turns into a voice.</summary>
    public const string SpeakerLatents = "speaker_wavs";

    /// <summary>A voice embedding already projected.</summary>
    public const string Embedding = "emb";

    /// <summary>A voice is about 250 kB; anything this large is not one.</summary>
    public const long MaxBytes = 16L << 20;

    /// <summary>A voice's header is about 130 bytes.</summary>
    public const int MaxHeaderBytes = 64 << 10;

    /// <summary>
    /// The width the model reads the voice at: the channels of speaker latents (<c>[1, C, T]</c> or
    /// <c>[C, T]</c>), the last dimension of an embedding.
    /// </summary>
    public long Width => Tensor == SpeakerLatents ? Shape[^2] : Shape[^1];

    /// <summary>For a reader: what the file holds.</summary>
    public string Describe()
        => $"{(Tensor == SpeakerLatents ? "speaker latents" : "a voice embedding")} [{string.Join(", ", Shape)}]"
           + (Signature is null ? ", for no model it names" : $", made for model {Signature}{(Epoch is null ? "" : "@" + Epoch)}");

    /// <summary>
    /// Reads the header of <paramref name="path"/>. Throws <see cref="InvalidDataException"/>, with
    /// a message for the reader, when the file is not a voice Phonon can use; I/O errors pass through.
    /// </summary>
    public static PhononVoiceFile Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        long length = stream.Length;
        if (length > MaxBytes)
            throw new InvalidDataException($"This file is {length / 1_048_576.0:F0} MB; a Phonon voice is about a quarter of a megabyte.");
        Span<byte> prefix = stackalloc byte[8];
        if (length < 8 || stream.ReadAtLeast(prefix, 8, throwOnEndOfStream: false) < 8)
            throw NotSafetensors();
        ulong headerLength = BinaryPrimitives.ReadUInt64LittleEndian(prefix);
        if (headerLength < 2 || headerLength > MaxHeaderBytes || (long)headerLength > length - 8)
            throw NotSafetensors();
        var header = new byte[(int)headerLength];
        if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length)
            throw NotSafetensors();
        long dataLength = length - 8 - (long)headerLength;

        JsonDocument json;
        try { json = JsonDocument.Parse(header); }
        catch (JsonException) { throw NotSafetensors(); }
        using (json)
        {
            if (json.RootElement.ValueKind != JsonValueKind.Object) throw NotSafetensors();
            string? signature = null, epoch = null;
            var tensors = new List<(string Name, JsonElement Entry)>();
            foreach (var property in json.RootElement.EnumerateObject())
            {
                if (property.Name == "__metadata__")
                {
                    if (property.Value.ValueKind == JsonValueKind.Object)
                    {
                        signature = Text(property.Value, "sig");
                        epoch = Text(property.Value, "epoch");
                    }
                    continue;
                }
                tensors.Add((property.Name, property.Value));
            }
            if (tensors.Count != 1)
                throw new InvalidDataException(tensors.Count == 0
                    ? "This file holds no tensor; a Phonon voice holds one."
                    : $"This file holds {tensors.Count} tensors ({string.Join(", ", tensors.Select(t => t.Name).Take(4))}); a Phonon voice holds one. It may be a model rather than a voice.");
            var (name, entry) = tensors[0];
            if (name is not (SpeakerLatents or Embedding))
                throw new InvalidDataException($"This file holds a tensor named '{name}'; a Phonon voice holds '{SpeakerLatents}' (as Gradium Studio writes it) or '{Embedding}'.");
            if (entry.ValueKind != JsonValueKind.Object || Text(entry, "dtype") is not { } dtype
                || !entry.TryGetProperty("shape", out var shapeElement) || shapeElement.ValueKind != JsonValueKind.Array
                || !entry.TryGetProperty("data_offsets", out var offsets) || offsets.ValueKind != JsonValueKind.Array || offsets.GetArrayLength() != 2)
                throw NotSafetensors();
            if (dtype != "F32")
                throw new InvalidDataException($"This voice is stored as {dtype}; Phonon's voices are F32.");

            var shape = new List<long>();
            foreach (var d in shapeElement.EnumerateArray())
            {
                if (!d.TryGetInt64(out long n) || n < 1) throw NotSafetensors();
                shape.Add(n);
            }
            if (shape.Count is not (2 or 3))
                throw new InvalidDataException($"This voice has the shape [{string.Join(", ", shape)}]; Phonon reads a voice of two or three dimensions.");
            if (shape.Count == 3 && shape[0] != 1)
                throw new InvalidDataException($"This file holds {shape[0]} voices at once ([{string.Join(", ", shape)}]); Phonon reads one.");

            long elements = 1;
            foreach (long d in shape)
            {
                elements *= d;
                if (elements > MaxBytes) throw NotSafetensors();
            }
            if (!offsets[0].TryGetInt64(out long begin) || !offsets[1].TryGetInt64(out long end)
                || begin < 0 || end < begin || end > dataLength || end - begin != elements * 4)
                throw new InvalidDataException("This voice file is damaged or cut short: its tensor does not fit the file.");

            return new PhononVoiceFile(name, shape, signature, epoch, length);
        }
    }

    /// <summary>
    /// Why <paramref name="voice"/> cannot be spoken by the model whose own voice is
    /// <paramref name="model"/> (its <c>default-voice.safetensors</c>), or null when nothing says
    /// it cannot. A voice that names no model is not refused here: a trial in the library decides.
    /// </summary>
    public static string? Incompatibility(PhononVoiceFile voice, PhononVoiceFile? model)
    {
        ArgumentNullException.ThrowIfNull(voice);
        if (model is null) return null;
        if (voice.Signature is not null && model.Signature is not null && voice.Signature != model.Signature)
            return $"This voice was made for another Phonon model ({voice.Signature}); the one installed is {model.Signature}. " +
                   "Make the voice again in Gradium Studio for Phonon's English models.";
        if (voice.Tensor == model.Tensor && voice.Width != model.Width)
            return $"This voice is {voice.Width} wide where the installed model's voices are {model.Width}; it was made for another model.";
        return null;
    }

    private static string? Text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static InvalidDataException NotSafetensors()
        => new("This is not a Phonon voice file: a voice is a .safetensors file, as Gradium Studio downloads it.");
}
