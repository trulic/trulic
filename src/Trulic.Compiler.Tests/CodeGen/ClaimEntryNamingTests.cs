using Trulic.Compiler.CodeGen;
using Trulic.Runtime.Verification;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Pins <see cref="VerifyEntryNaming.ClaimEntryName"/>, the name a
/// <c>verify … forall</c> claim is reported under. The emitted
/// <c>ClaimDescriptor.Name</c>, the verification runtime's
/// <c>ProofConjectureDispatcher</c> entry names, and the LSP CodeLens store
/// lookups must agree byte-for-byte: a mismatch means a consumer's descriptor
/// row can never be reconciled with the result the verifier eventually
/// reports, so the claim shows up twice — once skipped, once discharged.
/// <para>
/// The claim sanitiser is deliberately NOT
/// <see cref="VerifyEntryNaming.Sanitize"/>: a verify row's name drops
/// punctuation and collapses spaces, a claim's name maps every
/// non-alphanumeric character to <c>_</c>. The two conventions were fixed
/// independently and are pinned apart below so a "tidy-up" that unifies them
/// fails here instead of silently orphaning every claim row.
/// </para>
/// </summary>
public class ClaimEntryNamingTests
{
    [Theory]
    [InlineData(ClaimKind.Forall, "Double", "doubles", "forall_Double_doubles")]
    [InlineData(ClaimKind.Forall, "Add", "addition commutes", "forall_Add_addition_commutes")]
    [InlineData(ClaimKind.Forall, "Abs", "n >= 0 => f(n) == n", "forall_Abs_n____0____f_n_____n")]
    [InlineData(ClaimKind.Forall, "Keep", "already_snake", "forall_Keep_already_snake")]
    [InlineData(ClaimKind.Forall, "Blank", "", "forall_Blank_")]
    [InlineData(ClaimKind.Forall, "Digits", "1st law", "forall_Digits_1st_law")]
    public void ClaimEntryName_IsPrefixedByKindAndOwner(
        ClaimKind kind, string owner, string block, string expected) =>
        Assert.Equal(expected, VerifyEntryNaming.ClaimEntryName(kind, owner, block));

    /// <summary>
    /// The two sanitisers disagree on punctuation and on a leading digit, and
    /// that disagreement is load-bearing — see the class remarks.
    /// </summary>
    [Theory]
    [InlineData("n >= 0", "n____0", "n_0")]
    [InlineData("1st law", "1st_law", "_1st_law")]
    [InlineData("a  b", "a__b", "a_b")]
    public void ClaimSanitiser_AndVerifyRowSanitiser_AreNotInterchangeable(
        string label, string claimForm, string verifyRowForm)
    {
        Assert.Equal(
            "forall_F_" + claimForm,
            VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, "F", label));
        Assert.Equal(verifyRowForm, VerifyEntryNaming.Sanitize(label));
    }

    /// <summary>
    /// Only the two claim tiers the manifest cannot discharge get a name here.
    /// A <c>verify</c> row is named by <see cref="VerifyEntryNaming.EntryName"/>
    /// (it carries an assertion index), and a whole-module VC is synthesised at
    /// discharge time with no owning declaration — asking for either is a
    /// caller bug, not a name.
    /// </summary>
    [Theory]
    [InlineData(ClaimKind.Verify)]
    [InlineData(ClaimKind.ModuleVc)]
    public void ClaimEntryName_RefusesTheTiersThatAreNotDescriptors(ClaimKind kind) =>
        Assert.Throws<ArgumentOutOfRangeException>(
            () => VerifyEntryNaming.ClaimEntryName(kind, "F", "block"));
}
