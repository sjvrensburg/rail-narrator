using RailNarrator.Domain;
using Xunit;

namespace RailNarrator.Domain.Tests;

/// <summary>"ϱ" restored where a text layer gives it as U+033A COMBINING INVERTED BRIDGE BELOW (issue #97).</summary>
public sealed class MisreadMathsLettersTests
{
    // As extracted from arXiv 2204.07115 (Computer Modern), 0907.4866 (txfonts) and 0906.3827.
    [Theory]
    [InlineData("P and for all X ∈ L∞(P), ̺ P (X) := inf", "P and for all X ∈ L∞(P), ϱ P (X) := inf")]
    [InlineData("Proof. Let ̺ ∈ N and set ̺ε(x) := ε −d̺(x/ε).", "Proof. Let ϱ ∈ N and set ϱε(x) := ε −dϱ(x/ε).")]
    [InlineData("(3)R − 2Λ − 6̺ = 0,", "(3)R − 2Λ − 6ϱ = 0,")]
    public void TheMark_IsTheLetter_CharacterForCharacter(string extracted, string expected)
    {
        string restored = MisreadMathsLetters.Restore(extracted);

        Assert.Equal(expected, restored);
        Assert.Equal(extracted.Length, restored.Length);
    }

    [Fact]
    public void TextWithoutTheMark_IsTheSameInstance()
    {
        const string text = "Other combining marks stay: x̂ and ỹ, ρ and ϱ.";
        Assert.Same(text, MisreadMathsLetters.Restore(text));
    }

    [Fact]
    public void TheFormulaCheck_NoLongerSaysThePageLacksTheRho()
    {
        const string extracted = "̺ P (X) := inf {Xe∈X:P(Xe=X)=1} ̺(Xe) for α ∈ (0, 1).";
        const string latex = @"\varrho_{P}(X):=\inf_{\{\tilde{X}\in\mathcal{X}:P(\tilde{X}=X)=1\}}\varrho(\tilde{X})\text{ for }\alpha\in(0,1).";

        Assert.True(FormulaTextLayerCheck.Reconcile(latex, extracted).Disagrees);

        var checkedAgainstRestored = FormulaTextLayerCheck.Reconcile(latex, MisreadMathsLetters.Restore(extracted));
        Assert.False(checkedAgainstRestored.Disagrees);
        Assert.Empty(checkedAgainstRestored.Notes);
    }
}
