using KokoroSharp.Core;
using RailNarrator.Domain;
using Xunit;

namespace RailNarrator.Speech.Tests;

public sealed class AlignmentTests
{
    [Fact]
    public void NativePhonemesUseRawStepOffsetsAndOneActualTrim()
    {
        var cue = KokoroTtsProvider.PhonemeCue(new PhonemeTimestamp { Phoneme = 'a', StartSecond = 0.2f, EndSecond = 0.3f }, 24000);
        var shifted = Assert.Single(KokoroTtsProvider.ShiftCues([cue], 2400, 48000));
        Assert.Equal(26400, shifted.StartSample);
        Assert.Equal(28800, shifted.EndSample);
    }
}
