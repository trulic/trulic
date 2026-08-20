using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The contextual-capability vocabulary: which names a <c>using [...]</c> clause
/// may declare, and what type each one's slot holds.
/// <para>
/// One owner because three tiers read it — the checker refuses an undeclared
/// name, <c>Binding.RowInputSlots</c> types a verify row's capability input, and
/// codegen coerces that input into the parameter it emitted. While two of them
/// stated the type separately they disagreed about the type itself, about which
/// spellings they matched, and about what to do with a name neither declares.
/// </para>
/// <para>
/// The C# side stays where the ABI is written: <c>CommonEmitter.MapCapabilityType</c>
/// is what every emitted signature's parameter is built from, and
/// <c>CapabilityVocabularyAgreementTests</c> holds it against the type named
/// here so the two are one type rather than two.
/// </para>
/// </summary>
internal static class Capabilities
{
    /// <summary>
    /// The capabilities a <c>using [...]</c> clause may declare. <c>Seed</c> was
    /// withdrawn (ADR-0017): its only documented consumption API never existed,
    /// so <c>using [Seed]</c> resolves to the unknown-capability diagnostic like
    /// any other typo.
    /// </summary>
    public static IReadOnlyCollection<string> Declared { get; } =
        new HashSet<string>(StringComparer.Ordinal) { "Moment", "CauseId" };

    /// <summary>
    /// The declared capability a written spelling names, or null when it names
    /// none. A verify row labels its capability inputs freely — the label is not
    /// checked against the declaration's casing — so the match is
    /// case-insensitive, and every consumer reads the DECLARED name back rather
    /// than re-casing whatever the author wrote.
    /// </summary>
    public static string? Resolve(string? spelling)
    {
        if (string.IsNullOrEmpty(spelling))
            return null;
        foreach (var declared in Declared)
            if (string.Equals(declared, spelling, StringComparison.OrdinalIgnoreCase))
                return declared;
        return null;
    }

    /// <summary>
    /// The Trulic type a capability's slot holds, or null when the spelling
    /// names no capability. Null is a DECLINE: a consumer must not name the slot
    /// after the spelling, which would state a type nothing declares.
    /// </summary>
    public static TypeRef? DeclaredType(string? spelling) => Resolve(spelling) switch
    {
        // `Instant` is the Trulic name for a zoned point in time, and it is what
        // the emitted parameter's `DateTimeOffset` is the C# mapping of.
        "Moment" => TypeRef.Simple("Instant"),
        "CauseId" => TypeRef.Simple("Uuid"),
        _ => null,
    };
}
