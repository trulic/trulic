using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// One rejection form the author wrote, resolved into the parts every consumer
/// needs: the error member it names, the owner spelled before that member (null
/// when the member was written bare), and the payload the form carries.
/// <para>
/// <see cref="Owner"/> is the SPELLING, not a resolved declaration — it may be
/// an import qualifier followed by the error type. A consumer that turns it
/// into a type resolves it in its own scope.
/// </para>
/// </summary>
internal readonly record struct RejectionForm(
    string Variant,
    string? Owner,
    IReadOnlyList<AstNode>? PositionalPayload,
    IReadOnlyList<FieldAssignment>? NamedPayload)
{
    /// <summary>Whether the form writes a payload at all. A form without one
    /// names the member and says nothing about its fields.</summary>
    public bool HasPayload => PositionalPayload is not null || NamedPayload is not null;
}

/// <summary>
/// The single owner of "which error member does this rejection spell". One
/// syntax spells a rejection four ways — a bare member (<c>Forbidden</c>), a
/// qualified member (<c>Error.Forbidden</c>), a positional payload
/// (<c>Forbidden(x)</c>) and a braced payload (<c>Forbidden { Field: x }</c>) —
/// and each of the four appears in a <c>reject</c> statement, a
/// <c>check … rejects</c> clause and a <c>verify</c> row alike.
/// <para>
/// The list comes from the parser: a rejection expression is
/// <c>ParseExpr</c>, and the name-headed forms it produces are
/// <see cref="IdentifierExpr"/>, <see cref="QualifiedIdentifierExpr"/>,
/// <see cref="CallExpr"/> over either, and <see cref="ConstructExpr"/>.
/// Anything else names no member and this owner declines.
/// </para>
/// <para>
/// Read by <see cref="ContractValidator"/> (which counts the members a module
/// verifies), by <c>ManifestEmitter</c> (which emits the row's check), and by
/// <c>RejectionWitnessIndex</c> (which credits a passing row to the member it
/// names). Those three disagreed while each read its own switch: the emitter
/// type-tested the qualified form alone, so a row naming any other form passed
/// on any rejection (#979), and the witness index saw no braced form, so a row
/// written that way credited nothing.
/// </para>
/// </summary>
internal static class RejectionForms
{
    /// <summary>The form <paramref name="node"/> spells, or null when it names
    /// no member.</summary>
    public static RejectionForm? Resolve(AstNode node)
    {
        switch (node)
        {
            case IdentifierExpr id:
                return new RejectionForm(id.Name, null, null, null);

            case QualifiedIdentifierExpr qualified:
                return new RejectionForm(
                    qualified.Parts[qualified.Parts.Count - 1],
                    OwnerOf(qualified.Parts),
                    null,
                    null);

            case CallExpr call when Resolve(call.Target) is { } target:
                return target with { PositionalPayload = call.Arguments };

            case ConstructExpr construct:
                {
                    var parts = construct.Type.Name.Split('.');
                    return new RejectionForm(
                        parts[parts.Length - 1],
                        OwnerOf(parts),
                        null,
                        construct.Assignments);
                }

            default:
                return null;
        }
    }

    /// <summary>The member name <paramref name="node"/> spells, or null. The
    /// short answer for a consumer that needs no payload.</summary>
    public static string? VariantOf(AstNode node) => Resolve(node)?.Variant;

    private static string? OwnerOf(IReadOnlyList<string> parts) =>
        parts.Count < 2 ? null : string.Join(".", parts.Take(parts.Count - 1));
}
