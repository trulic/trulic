using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Validates what a <c>rejects</c> EXPECTATION names, against the error channel
/// its subject returns. A verify row is not a construction, so
/// <see cref="VariantConstructionAnalyzer"/> declines the position and this rule
/// answers it instead — with two differences that matter:
/// <list type="bullet">
///   <item>It reads the channel's EFFECTIVE variants, so an extern's injected
///   <c>Unexpected</c>, a transition union's injected <c>InvalidState</c> and
///   the built-in error unions all resolve.</item>
///   <item>It resolves a bare member in the DECLARED channel, so a second
///   visible error type sharing that member's name changes no answer.</item>
/// </list>
/// A braced expectation compares the fields it writes, so a field the member
/// does not declare is reported and an omitted field is not (§6.1.3, §7.5).
/// <para>
/// Every code here is one an existing rule already owns: an owner naming no
/// visible type is <see cref="DiagnosticCodes.UndefinedType"/>, a member outside
/// the channel is <see cref="DiagnosticCodes.ClosedRejectionSetViolation"/> —
/// the same violation a <c>reject</c> statement draws one position over — and a
/// payload writes its fields under the two codes ADR-0013 states.
/// </para>
/// </summary>
public static class RejectionRowAnalyzer
{
    /// <summary>One rejection expectation: the value the row wrote, the error
    /// channel its subject returns, and the subject named in a message.</summary>
    private readonly record struct Row(AstNode Value, string Channel, string Subject);

    public static IEnumerable<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules)
    {
        var scope = new List<ModuleDecl>(importedModules.Count + 1) { module };
        scope.AddRange(importedModules);
        var index = VariantDomains.BuildIndex(scope);

        foreach (var row in Rows(module))
        {
            var target = RejectionForms.ResolveTarget(row.Value, row.Channel, index);
            switch (target.Kind)
            {
                case RejectionTargetKind.UnknownOwner:
                    yield return new Diagnostic(
                        DiagnosticCodes.UndefinedType,
                        $"Verify row rejects '{target.Form.Owner}.{target.Form.Variant}', but "
                        + $"'{target.Form.Owner}' is not a declared error type; "
                        + $"{row.Subject} rejects '{row.Channel}'.",
                        DiagnosticSeverity.Error,
                        row.Value.Location);
                    break;

                case RejectionTargetKind.UnknownMember:
                    yield return new Diagnostic(
                        DiagnosticCodes.ClosedRejectionSetViolation,
                        $"Rejection '{target.Form.Variant}' is not a variant of "
                        + $"'{target.Domain?.Name ?? row.Channel}' in {row.Subject}.",
                        DiagnosticSeverity.Error,
                        row.Value.Location);
                    break;

                // A member of another error type is a claim the call can never
                // meet, which the manifest fails and names. Refusing it here
                // would refuse a false claim rather than a malformed program.
                case RejectionTargetKind.ForeignOwner:
                case RejectionTargetKind.Resolved:
                    foreach (var diagnostic in PayloadDiagnostics(target))
                        yield return diagnostic;
                    break;
            }
        }
    }

    private static IEnumerable<Diagnostic> PayloadDiagnostics(RejectionTarget target)
    {
        var member = target.Member!;
        var owner = $"{target.Domain!.Name}.{member.Name}";

        foreach (var assignment in target.Form.NamedPayload ?? [])
        {
            var name = assignment.Path.Count == 1 ? assignment.Path[0] : null;
            if (name is null || member.Fields.Any(f => f.Name == name))
                continue;
            yield return new Diagnostic(
                DiagnosticCodes.InvalidVariantConstructionField,
                $"Variant '{owner}' has no field '{name}'. "
                + $"Declared fields: {string.Join(", ", member.Fields.Select(f => f.Name))}.",
                DiagnosticSeverity.Error,
                assignment.Location);
        }

        if (target.Form.PositionalPayload is not { } positional)
            yield break;

        // ADR-0013: two or more payload fields are spelled by name, so a
        // positional expectation past arity 1 states the same thing the
        // construction rule refuses.
        if (member.Fields.Count >= 2)
        {
            var fieldList = string.Join(", ", member.Fields.Select(f => $"{f.Name}: …"));
            yield return new Diagnostic(
                DiagnosticCodes.PositionalVariantConstruction,
                $"Variant '{owner}' has {member.Fields.Count} payload fields "
                + $"and must be named: '{member.Name} {{ {fieldList} }}', not positional. "
                + "Positional construction can silently swap two same-typed fields (ADR-0013).",
                DiagnosticSeverity.Error,
                target.Form.PositionalPayload.Count > 0
                    ? positional[0].Location
                    : member.Location);
            yield break;
        }

        if (positional.Count == member.Fields.Count)
            yield break;

        var payload = member.Fields.Count == 0
            ? "no payload"
            : $"1 payload field ({member.Fields[0].Name}: {member.Fields[0].Type.Name})";
        yield return new Diagnostic(
            DiagnosticCodes.PositionalVariantArity,
            $"Variant '{owner}' has {payload} but is applied to {positional.Count} "
            + $"{(positional.Count == 1 ? "argument" : "arguments")}.",
            DiagnosticSeverity.Error,
            positional.Count > 0 ? positional[0].Location : member.Location);
    }

    /// <summary>
    /// Every rejection expectation a module writes, paired with the channel its
    /// subject returns: a function's <c>rejects</c> clause (its EFFECTIVE one,
    /// so an extern's <c>ExternFault</c> resolves), a transitions block's error
    /// type, and a projection's contract. A block with no rejection expectation
    /// yields nothing.
    /// </summary>
    private static IEnumerable<Row> Rows(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl fn when ExternContracts.GetEffectiveRejects(fn) is { } rejects:
                    foreach (var row in RowsIn(fn.VerifyBlocks, rejects.Name, $"function '{fn.Name}'"))
                        yield return row;
                    break;

                case ShapeDecl { Transitions: { } shapeTransitions } shape:
                    foreach (var row in TransitionRows(shapeTransitions, shape.Name))
                        yield return row;
                    break;

                case EntityDecl { Transitions: { } entityTransitions } entity:
                    foreach (var row in TransitionRows(entityTransitions, entity.Name))
                        yield return row;
                    break;

                case ProjectionDecl { Rejects: { } contract } projection:
                    foreach (var row in RowsIn(
                        projection.VerifyBlocks, contract.Name, $"projection '{projection.Name}'"))
                    {
                        yield return row;
                    }
                    break;
            }
        }
    }

    private static IEnumerable<Row> TransitionRows(TransitionsBlock block, string ownerName) =>
        RowsIn(block.VerifyBlocks, TransitionRejections.BlockErrorType(block), $"'{ownerName}' transitions");

    private static IEnumerable<Row> RowsIn(
        IReadOnlyList<VerifyBlock> blocks, string channel, string subject)
    {
        foreach (var block in blocks)
            foreach (var assertion in block.Assertions)
                if (assertion.Expected.RejectsValue is { } value)
                    yield return new Row(value, channel, subject);
    }
}
