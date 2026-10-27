namespace Trulic.Compiler.Syntax;

/// <summary>
/// The <c>compile fix</c> rename table for the retired <c>transitions</c>
/// vocabulary (#744). The parser still reads each old word so that it
/// builds the AST the fix rewrites; analysis refuses it with
/// <see cref="Diagnostics.DiagnosticCodes.RetiredTransitionSpelling"/>. This file
/// is the one place the old words are spelled, which
/// <c>RetiredTransitionVocabularyTests</c> holds.
/// </summary>
public static class RetiredTransitionSpellings
{
    /// <summary>The keyword that <c>never</c> replaces.</summary>
    public const string Forbidden = "forbidden";

    /// <summary>The injected member that the block-owned <c>NotAllowed</c> replaces.</summary>
    public const string InjectedMember = "InvalidState";

    /// <summary>The runtime error type that carried <see cref="InjectedMember"/>.</summary>
    public const string SynthesizedChannel = "InvalidStateError";

    /// <summary>The declaration a shape's whole-record <c>transitions</c> block replaces.</summary>
    public const string Projection = "projection";

    /// <summary>
    /// The word that headed a group of facts before the union's name alone
    /// did (#744). It was never released as a group's head, so nothing
    /// rewrites it: the parser refuses it and names the head to write. It is
    /// still lexed, since the retired <c>projection Name handles Union</c>
    /// declaration spells it.
    /// </summary>
    public const string Handles = "handles";
}
