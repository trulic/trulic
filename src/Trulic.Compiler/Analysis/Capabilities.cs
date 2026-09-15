using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The contextual-capability vocabulary: which names a <c>using [...]</c> clause
/// may declare, and what type each one's slot holds. One owner, because three
/// tiers read it — the checker refuses an undeclared name,
/// <c>Binding.RowInputSlots</c> types a verify row's capability input, and
/// codegen coerces that input into the parameter it emitted.
/// <para>
/// The decisions themselves live in
/// <c>Analysis/CapabilityPolicy.trulic</c> and reach here through the
/// checked-in stage-0 snapshot (ADR-0018); this type is the seam that turns
/// the policy's vocabulary into the compiler's — the empty name into a null
/// decline, and a type NAME into a <see cref="TypeRef"/>.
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
    /// <summary>The capabilities a <c>using [...]</c> clause may declare.</summary>
    public static IReadOnlyCollection<string> Declared { get; } =
        new HashSet<string>(
            CapabilityPolicy.CapabilityPolicyFunctions.DeclaredCapabilities().ToList(),
            StringComparer.Ordinal);

    /// <summary>The declared capability a written spelling names, or null when
    /// it names none.</summary>
    public static string? Resolve(string? spelling) =>
        Declined(CapabilityPolicy.CapabilityPolicyFunctions.DeclaredCapability(spelling ?? string.Empty));

    /// <summary>
    /// The Trulic type a capability's slot holds, or null when the spelling
    /// names no capability. Null is a DECLINE: a consumer must not name the slot
    /// after the spelling, which would state a type nothing declares.
    /// </summary>
    public static TypeRef? DeclaredType(string? spelling) =>
        Declined(CapabilityPolicy.CapabilityPolicyFunctions.SlotType(spelling ?? string.Empty)) is { } name
            ? TypeRef.Simple(name)
            : null;

    /// <summary>Whether a built-in type exists only as a synthesized capability slot.</summary>
    public static bool IsCapabilityOnlyType(string name) =>
        Declared.Any(capability =>
            string.Equals(DeclaredType(capability)?.Name, name, StringComparison.Ordinal));

    /// <summary>The policy spells a decline as the empty name, because a closed
    /// table returns a name of the same type it is asked for. C# spells one as
    /// null.</summary>
    private static string? Declined(string name) => name.Length == 0 ? null : name;
}
