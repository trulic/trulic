using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Validates the <c>Zone</c> constructors (#795, ADR-0029) wherever they
/// appear.
/// <para>
/// <c>Zone.Utc</c> is a value. <c>Zone.FixedOffset(hours, minutes)</c> is
/// total and machine-independent, and it reads no bundled data.
/// <c>Zone.Of("Europe/Stockholm")</c> names a zone of the bundled release.
/// </para>
/// <para>
/// <c>Zone.Of</c> takes a string LITERAL, exactly as the <c>Bytes</c> decoders
/// do. So a misspelt zone is <c>TRULIC2110</c> at compile time, with the
/// offending text and its location, rather than a throw from a rule that
/// passed every gate. The release is bundled, so the compiler can answer.
/// </para>
/// <para>
/// The walk rides <see cref="ExpressionRootEnumerator"/>, so it reaches every
/// expression a module lowers — <c>verify</c> and <c>proof</c> rows,
/// <c>example</c> values and <c>@Tag(…)</c> arguments included, which is where
/// a zone is usually written.
/// </para>
/// </summary>
public static class ZoneConstructorAnalyzer
{
    private const string Owner = "Zone";

    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module)
    {
        if (module is null) return [];
        var diagnostics = new List<Diagnostic>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
            Walk(root.Node, diagnostics);
        return diagnostics;
    }

    /// <summary>
    /// The walk skips a CALL's own target, because that target is the
    /// constructor's NAME rather than a value written on its own. Descending
    /// into it would report every <c>Zone.Of("…")</c> twice, once as a call and
    /// once as the bare name inside it.
    /// </summary>
    private static void Walk(AstNode node, List<Diagnostic> diagnostics)
    {
        AstNode? skip = null;
        switch (node)
        {
            case CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: 2 } target } call
                when target.Parts[0] == Owner:
                ValidateCall(target.Parts[1], call, diagnostics);
                skip = target;
                break;
            case QualifiedIdentifierExpr { Parts.Count: 2 } value
                when value.Parts[0] == Owner && value.Parts[1] is "FixedOffset" or "Of":
                diagnostics.Add(Refuse(
                    $"'Zone.{value.Parts[1]}' is a constructor, not a value — "
                    + "write its arguments in parentheses.",
                    value.Location));
                break;
        }

        foreach (var child in AstWalk.Children(node))
            if (!ReferenceEquals(child, skip))
                Walk(child, diagnostics);
    }

    private static void ValidateCall(string member, CallExpr call, List<Diagnostic> diagnostics)
    {
        switch (member)
        {
            case "Utc":
                diagnostics.Add(Refuse(
                    "'Zone.Utc' is a value, not a function — write it without parentheses.",
                    call.Location));
                return;
            case "FixedOffset":
                if (call.Arguments.Count != 2)
                {
                    diagnostics.Add(Refuse(
                        "'Zone.FixedOffset' takes two arguments — the hours and the minutes.",
                        call.Location));
                }
                return;
            case "Of":
                ValidateOf(call, diagnostics);
                return;
        }
    }

    private static void ValidateOf(CallExpr call, List<Diagnostic> diagnostics)
    {
        if (call.Arguments.Count != 1
            || call.Arguments[0] is not LiteralExpr { Kind: LiteralKind.String } literal)
        {
            diagnostics.Add(Refuse(
                "'Zone.Of' is a compile-time constructor and requires exactly one string literal "
                + "argument, such as 'Zone.Of(\"Europe/Stockholm\")'. A zone chosen at run time "
                + "arrives as a `Zone` parameter.",
                call.Location));
            return;
        }

        var id = literal.RawValue;
        if (Runtime.Tzdb.ZoneDatabase.Contains(id)) return;

        var suggestion = Nearest(id);
        diagnostics.Add(Refuse(
            $"'Zone.Of(\"{id}\")' names no zone of the bundled time zone database "
            + $"({Runtime.Tzdb.ZoneDatabase.Version})."
            + (suggestion is null ? "" : $" Did you mean '{suggestion}'?"),
            literal.Location));
    }

    /// <summary>
    /// The bundled zone whose identifier differs from <paramref name="id"/>
    /// only in case, or whose last segment matches it. Positive determination
    /// only: a guess with no evidence would send an author to a zone they did
    /// not mean.
    /// </summary>
    private static string? Nearest(string id)
    {
        var ids = Runtime.Tzdb.ZoneDatabase.Ids;
        var exactIgnoringCase = ids.FirstOrDefault(
            candidate => string.Equals(candidate, id, System.StringComparison.OrdinalIgnoreCase));
        if (exactIgnoringCase is not null) return exactIgnoringCase;

        if (id.Contains('/')) return null;
        var matches = ids
            .Where(candidate => candidate.EndsWith("/" + id, System.StringComparison.Ordinal))
            .Take(2)
            .ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private static Diagnostic Refuse(string message, SourceLocation location) =>
        new(DiagnosticCodes.InvalidZoneConstructor, message, DiagnosticSeverity.Error, location);
}
