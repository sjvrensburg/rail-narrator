using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using RailNarrator.Domain;
using RailNarrator.Infrastructure;
using RailNarrator.Speech;
using Xunit;

namespace RailNarrator.Infrastructure.Tests;

/// <summary>
/// Voices the reader adds to Phonon (ADR-0022): a voice file read from its header and refused with
/// a reason when Phonon cannot use it, the store that keeps them, and the folder Gradium's library
/// opens to find them beside the model's own. With RAIL_NARRATOR_PHONON_DIR set, the library itself
/// lists and speaks an added voice and the revision that keys cached audio does not move.
/// </summary>
public sealed class AddedVoiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rn-voices-" + Guid.NewGuid().ToString("N"));

    public AddedVoiceTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }

    // ---- a voice file, written as Gradium Studio writes one -------------------------------------

    /// <summary>A safetensors file: one tensor (or more), its metadata, and data of the size the shape says unless told otherwise.</summary>
    private static byte[] VoiceBytes(string tensor = "speaker_wavs", long[]? shape = null, string? sig = "ba7a5a45", string? epoch = "300",
        string dtype = "F32", long? dataBytes = null, string? secondTensor = null, long? declaredEnd = null)
    {
        shape ??= [1, 512, 125];
        long elements = shape.Aggregate(1L, (a, b) => a * b);
        long data = dataBytes ?? elements * 4;
        var header = new Dictionary<string, object>();
        var metadata = new Dictionary<string, string>();
        if (sig is not null) metadata["sig"] = sig;
        if (epoch is not null) metadata["epoch"] = epoch;
        if (metadata.Count > 0) header["__metadata__"] = metadata;
        header[tensor] = new { dtype, shape, data_offsets = new[] { 0L, declaredEnd ?? elements * 4 } };
        if (secondTensor is not null) header[secondTensor] = new { dtype, shape = new[] { 1L }, data_offsets = new[] { 0L, 4L } };
        byte[] json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(header));
        var bytes = new byte[8 + json.Length + data];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, (ulong)json.Length);
        json.CopyTo(bytes, 8);
        for (long i = 8 + json.Length; i < bytes.Length; i++) bytes[i] = (byte)(i * 31);
        return bytes;
    }

    private string Write(byte[] bytes, string name = "8DIo7Jo8c1B0o4pf.ba7a5a45@300.safetensors")
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void AStudioVoice_IsReadFromItsHeader()
    {
        var voice = PhononVoiceFile.Read(Write(VoiceBytes()));
        Assert.Equal(PhononVoiceFile.SpeakerLatents, voice.Tensor);
        Assert.Equal([1L, 512, 125], voice.Shape);
        Assert.Equal("ba7a5a45", voice.Signature);
        Assert.Equal("300", voice.Epoch);
        Assert.Equal(512, voice.Width);
        Assert.Contains("ba7a5a45@300", voice.Describe());
    }

    [Fact]
    public void AnEmbedding_OfTwoDimensions_IsAVoiceToo()
    {
        var voice = PhononVoiceFile.Read(Write(VoiceBytes(tensor: "emb", shape: [125, 1024], sig: null, epoch: null)));
        Assert.Equal(PhononVoiceFile.Embedding, voice.Tensor);
        Assert.Equal(1024, voice.Width);
        Assert.Null(voice.Signature);
    }

    public static TheoryData<string, byte[]> NotVoices => new()
    {
        { "is not a Phonon voice file", Encoding.UTF8.GetBytes("%PDF-1.7 not a voice at all, but long enough") },
        { "is not a Phonon voice file", [1, 2, 3] },
        { "holds a tensor named 'weight'", VoiceBytes(tensor: "weight") },
        { "holds 2 tensors", VoiceBytes(secondTensor: "flow_lm.weight") },
        { "stored as BF16", VoiceBytes(dtype: "BF16") },
        { "two or three dimensions", VoiceBytes(shape: [1, 1, 512, 125]) },
        { "holds 2 voices at once", VoiceBytes(shape: [2, 512, 125]) },
        { "damaged or cut short", VoiceBytes(dataBytes: 1000) },
        { "damaged or cut short", VoiceBytes(declaredEnd: 12) },
    };

    [Theory]
    [MemberData(nameof(NotVoices))]
    public void AFileThatIsNotAVoice_IsRefusedWithAReason(string reason, byte[] bytes)
    {
        var ex = Assert.Throws<InvalidDataException>(() => PhononVoiceFile.Read(Write(bytes, "file.safetensors")));
        Assert.Contains(reason, ex.Message);
    }

    [Fact]
    public void AHeaderClaimingMoreThanTheFile_IsRefused_WithoutReadingIt()
    {
        var bytes = VoiceBytes();
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, ulong.MaxValue);
        Assert.Throws<InvalidDataException>(() => PhononVoiceFile.Read(Write(bytes)));
    }

    [Fact]
    public void AVoiceForAnotherModel_IsRefused_AndOneThatNamesNone_IsLeftToTheTrial()
    {
        var model = PhononVoiceFile.Read(Write(VoiceBytes(), "default-voice.safetensors"));
        var other = PhononVoiceFile.Read(Write(VoiceBytes(sig: "0badf00d")));
        Assert.Contains("another Phonon model (0badf00d)", PhononVoiceFile.Incompatibility(other, model));

        var narrower = PhononVoiceFile.Read(Write(VoiceBytes(shape: [1, 256, 125], sig: null), "narrow.safetensors"));
        Assert.Contains("256 wide", PhononVoiceFile.Incompatibility(narrower, model));

        var unsigned = PhononVoiceFile.Read(Write(VoiceBytes(sig: null, epoch: null), "unsigned.safetensors"));
        Assert.Null(PhononVoiceFile.Incompatibility(unsigned, model));
        Assert.Null(PhononVoiceFile.Incompatibility(PhononVoiceFile.Read(Write(VoiceBytes())), model));
        Assert.Null(PhononVoiceFile.Incompatibility(other, null));
    }

    // ---- the store ------------------------------------------------------------------------------

    private AddedVoiceStore Store() => new(Path.Combine(_dir, "added-voices"));

    private static string Sha(string path) => CacheKey.Sha256HexOfFile(path);

    [Fact]
    public void AVoiceAdded_IsCopiedIn_UnderAnIdFromItsContent()
    {
        var store = Store();
        string source = Write(VoiceBytes());
        var voice = store.Add(source, Sha(source), " Studio ", "en-gb", "female", "ba7a5a45", new DateTime(2026, 12, 11, 7, 0, 0, DateTimeKind.Utc));

        Assert.Equal("added-" + Sha(source)[..16], voice.Id);
        Assert.Equal("Studio", voice.Name);
        Assert.Equal("8DIo7Jo8c1B0o4pf.ba7a5a45@300.safetensors", voice.SourceFileName);
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(store.FileOf(voice)));
        Assert.Equal(voice, Assert.Single(new AddedVoiceStore(store.Directory).Load()));

        File.Delete(source);   // the copy is the store's own
        Assert.Single(store.Load());
    }

    [Fact]
    public void TheSameFileAddedAgain_IsOneVoice_WithTheNewName_AndADifferentFileIsAnother()
    {
        var store = Store();
        string source = Write(VoiceBytes());
        var first = store.Add(source, Sha(source), "Studio", "en-gb", "female", "ba7a5a45");
        var again = store.Add(source, Sha(source), "Narrator", "en-us", null, "ba7a5a45");
        Assert.Equal(first.Id, again.Id);
        Assert.Equal(first.Added, again.Added);
        Assert.Equal("Narrator", Assert.Single(store.Load()).Name);

        var changed = VoiceBytes();
        changed[^1] ^= 0xFF;
        string other = Write(changed, "other.safetensors");
        var second = store.Add(other, Sha(other), "Other", "en", null, null);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(2, store.Load().Count);
    }

    [Fact]
    public void Removing_ForgetsTheVoice_AndDeletesItsFile()
    {
        var store = Store();
        string source = Write(VoiceBytes());
        var voice = store.Add(source, Sha(source), "Studio", "en-gb", null, null);
        Assert.True(store.Remove(voice.Id));
        Assert.Empty(store.Load());
        Assert.False(File.Exists(store.FileOf(voice)));
        Assert.False(store.Remove(voice.Id));
    }

    [Fact]
    public void Names_AreChecked_AgainstPhononsVoicesAndTheOnesAdded()
    {
        var store = Store();
        string source = Write(VoiceBytes());
        var voice = store.Add(source, Sha(source), "Studio", "en-gb", null, null);
        string[] own = ["Maeve", "Hugh"];

        Assert.Null(store.CheckName("Narrator", "added-0000000000000000", own));
        Assert.Null(store.CheckName("studio", voice.Id, own));   // a voice keeps its own name
        Assert.Contains("already added", store.CheckName("STUDIO", "added-0000000000000000", own));
        Assert.Contains("already has a voice called Maeve", store.CheckName(" maeve ", null, own));
        Assert.Contains("Give the voice a name", store.CheckName("  ", null, own));
        Assert.Contains("at most", store.CheckName(new string('a', AddedVoiceStore.MaxNameLength + 1), null, own));
        Assert.NotNull(store.CheckName("tab\there", null, own));
    }

    [Fact]
    public void ADamagedList_IsSetAside_AndTheStoreStartsAgain()
    {
        var store = Store();
        Directory.CreateDirectory(store.Directory);
        File.WriteAllText(Path.Combine(store.Directory, "voices.json"), "{ not json");
        Assert.Empty(store.Load());
        Assert.Single(Directory.GetFiles(store.Directory, "voices.unreadable-*.json"));

        string source = Write(VoiceBytes());
        store.Add(source, Sha(source), "Studio", "en-gb", null, null);
        Assert.Single(store.Load());
    }

    [Fact]
    public void AnEntryWhoseFileIsGone_OrWhoseIdIsNotOurs_IsNotListed()
    {
        var store = Store();
        string source = Write(VoiceBytes());
        var voice = store.Add(source, Sha(source), "Studio", "en-gb", null, null);
        File.Delete(store.FileOf(voice));
        Assert.Empty(store.Load());

        File.WriteAllText(Path.Combine(store.Directory, "voices.json"),
            """[{ "Id": "../../escape", "Name": "x", "Accent": "en", "Sha256": "00", "SourceFileName": "x", "Added": "2026-12-11T00:00:00Z" }]""");
        Assert.Empty(store.Load());
    }

    // ---- the folder the library opens -----------------------------------------------------------

    /// <summary>A model folder as a release carries it: the model's files, voices.tsv and two voices.</summary>
    private string ModelFolder()
    {
        string model = Path.Combine(_dir, "phonon-31m-en");
        Directory.CreateDirectory(Path.Combine(model, "voices"));
        foreach (string f in new[] { "config.json", "tokenizer.json", "model.q8.gguf" }) File.WriteAllText(Path.Combine(model, f), f);
        File.WriteAllBytes(Path.Combine(model, "default-voice.safetensors"), VoiceBytes());
        File.WriteAllBytes(Path.Combine(model, "voices", "Maeve.safetensors"), VoiceBytes());
        File.WriteAllBytes(Path.Combine(model, "voices", "Hugh.safetensors"), VoiceBytes());
        File.WriteAllText(Path.Combine(model, "voices.tsv"), "Maeve\ten-gb\tfemale\nHugh\ten-gb\tmale\n");
        return model;
    }

    private (AddedVoice, string) Added(string name = "Studio", string? gender = "female")
    {
        var store = Store();
        string source = Write(VoiceBytes());
        var voice = store.Add(source, Sha(source), name, "en-gb", gender, "ba7a5a45");
        return (voice, store.FileOf(voice));
    }

    [Fact]
    public void WithNothingAdded_TheModelFolderIsOpenedAsItIs()
    {
        string model = ModelFolder();
        Assert.Equal(model, PhononVoiceFolder.Prepare(model, [], Path.Combine(_dir, "folders")));
        Assert.False(Directory.Exists(Path.Combine(_dir, "folders")));
    }

    [Fact]
    public void WithAVoiceAdded_TheFolderHoldsTheModel_ItsVoices_AndTheAddedOne_Named()
    {
        string model = ModelFolder();
        var (voice, file) = Added();
        string folder = PhononVoiceFolder.Prepare(model, [(voice, file)], Path.Combine(_dir, "folders"));

        Assert.NotEqual(model, folder);
        foreach (string f in new[] { "config.json", "tokenizer.json", "model.q8.gguf", "default-voice.safetensors", "voices/Maeve.safetensors", "voices/Hugh.safetensors" })
            Assert.Equal(File.ReadAllBytes(Path.Combine(model, f)), File.ReadAllBytes(Path.Combine(folder, f)));
        Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(Path.Combine(folder, "voices", voice.Id + ".safetensors")));
        Assert.Equal($"Maeve\ten-gb\tfemale\nHugh\ten-gb\tmale\n{voice.Id}\ten-gb\tfemale\tStudio\n",
            File.ReadAllText(Path.Combine(folder, "voices.tsv")));

        // What the provider makes of that list.
        var info = PhononTtsProvider.ReadVoiceInfo(Path.Combine(folder, "voices.tsv"));
        Assert.Equal("Studio (British, female; added)", PhononTtsProvider.Describe(voice.Id, info[voice.Id], false).DisplayName);
        Assert.Equal("Maeve (British, female)", PhononTtsProvider.Describe("Maeve", info["Maeve"], true).DisplayName);
    }

    [Fact]
    public void TheSameVoices_OpenTheSameFolder_AndAChangeMakesANewOne_TheOldOneDeleted()
    {
        string model = ModelFolder(), root = Path.Combine(_dir, "folders");
        var (voice, file) = Added();
        string first = PhononVoiceFolder.Prepare(model, [(voice, file)], root);
        Assert.Equal(first, PhononVoiceFolder.Prepare(model, [(voice, file)], root));

        string renamed = PhononVoiceFolder.Prepare(model, [(voice with { Name = "Narrator" }, file)], root);
        Assert.NotEqual(first, renamed);
        Assert.False(Directory.Exists(first));
        Assert.Contains("\tNarrator\n", File.ReadAllText(Path.Combine(renamed, "voices.tsv")));

        File.WriteAllBytes(Path.Combine(model, "voices", "Zoey.safetensors"), VoiceBytes());   // a model folder that changed
        string grown = PhononVoiceFolder.Prepare(model, [(voice with { Name = "Narrator" }, file)], root);
        Assert.NotEqual(renamed, grown);
        Assert.True(File.Exists(Path.Combine(grown, "voices", "Zoey.safetensors")));
        Assert.Single(Directory.GetDirectories(root));
    }

    [Fact]
    public void WhereLinksAreRefused_TheFilesAreCopied()
    {
        string model = ModelFolder();
        var (voice, file) = Added();
        var made = new List<string>();
        string folder = PhononVoiceFolder.Prepare(model, [(voice, file)], Path.Combine(_dir, "folders"), (at, target) =>
        {
            made.Add(Path.GetFileName(at));
            File.Copy(target, at);   // what LinkOrCopy falls back to
        });
        Assert.Contains(voice.Id + ".safetensors", made);
        Assert.Contains("model.q8.gguf", made);
        Assert.DoesNotContain("voices.tsv", made);   // written, not linked: it is merged
        Assert.False(new FileInfo(Path.Combine(folder, "model.q8.gguf")).Attributes.HasFlag(FileAttributes.ReparsePoint));
    }

    [Fact]
    public void DeletingAFolderOfLinks_LeavesTheModelAndTheVoices()
    {
        string model = ModelFolder(), root = Path.Combine(_dir, "folders");
        var (voice, file) = Added();
        PhononVoiceFolder.Prepare(model, [(voice, file)], root);
        PhononVoiceFolder.Prepare(model, [(voice with { Name = "Other" }, file)], root);   // deletes the first
        Assert.True(File.Exists(Path.Combine(model, "model.q8.gguf")));
        Assert.True(File.Exists(Path.Combine(model, "voices", "Maeve.safetensors")));
        Assert.True(File.Exists(file));
    }

    // ---- with the real library (RAIL_NARRATOR_PHONON_DIR) ---------------------------------------

    [Fact]
    public async Task RealRuntime_ListsAndSpeaksAnAddedVoice_AndTheRevisionDoesNotMove()
    {
        string? dir = Environment.GetEnvironmentVariable("RAIL_NARRATOR_PHONON_DIR");
        if (dir is null) return;   // skipped without an install
        string library = Path.Combine(dir, PhononTtsProvider.LibraryFileName), model = Path.Combine(dir, "phonon-31m-en");
        if (!PhononTtsProvider.IsInstalled(library, model)) return;

        // One of Phonon's own voices, added as the reader's: a real voice the library can speak.
        string source = Directory.GetFiles(Path.Combine(model, "voices"), "*.safetensors").Order(StringComparer.Ordinal).First();
        var store = Store();
        var voice = store.Add(source, Sha(source), "Studio", "en-gb", "female", PhononVoiceFile.Read(source).Signature);
        string folder = PhononVoiceFolder.Prepare(model, [(voice, store.FileOf(voice))], Path.Combine(_dir, "folders"));

        await using var plain = new PhononTtsProvider(new PhononProviderSettings(library, model));
        await using var withAdded = new PhononTtsProvider(new PhononProviderSettings(library, model, LoadDirectory: folder));
        var caps = await withAdded.GetCapabilitiesAsync();
        Assert.True(caps.IsAvailable, caps.Unavailable);
        Assert.Equal((await plain.GetCapabilitiesAsync()).ModelRevision, caps.ModelRevision);   // cached audio stays valid

        var listed = Assert.Single(await withAdded.ListVoicesAsync(), v => v.Id == voice.Id);
        Assert.Equal("Studio (British, female; added)", listed.DisplayName);
        Assert.Contains(await withAdded.ListVoicesAsync(), v => v.Id == PhononTtsProvider.DefaultVoice);

        var result = await withAdded.SynthesizeAsync(new TtsSynthesisRequest(
            "The estimator is consistent under mild conditions.", voice.Id, "en-GB", AudioFormat.Mono24000Float32));
        Assert.Empty(result.Warnings);   // spoken in the added voice, not the default
        Assert.True(Pcm.Peak(result.Pcm.Span, result.Format) > 0.05);
    }
}
