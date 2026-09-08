using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Validates what a <c>rejects</c> EXPECTATION names, against the error channel
/// its subject returns. A verify, proof or conjecture row is not a construction,
/// so <see cref="VariantConstructionAnalyzer"/> declines the position and this
/// rule answers it instead — with two differences that matter:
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
/// Every code here is one an existing rule already owns, and the two positional
/// rules share <see cref="VariantConstructionAnalyzer"/>'s own wording so one
/// code never speaks two ways: an owner naming no visible type is
/// <see cref="DiagnosticCodes.UndefinedType"/>, a member outside the channel is
/// <see cref="DiagnosticCodes.ClosedRejectionSetViolation"/> — the same
/// violation a <c>reject</c> statement draws one position over — a row on a
/// subject that rejects nothing is
/// <see cref="DiagnosticCodes.UndeclaredRejection"/>, a payload writes its
/// fields under the two codes ADR-0013 states, and a value the field's declared
/// type cannot hold is <see cref="DiagnosticCodes.ScalarSlotTypeMismatch"/>,
/// through <see cref="ScalarSlotFit"/>.
/// </para>
/// </summary>
public static class RejectionRowAnalyzer
{
    /// <summary>One rejection expectation: the value the row wrote, the error
    /// channel its subject returns (null when the subject rejects nothing), and
    /// the subject named in a message.</summary>
    private readonly record struct Row(AstNode Value, string? Channel, string Subject);

    public static IEnumerable<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules)
    {
        var scope = new List<ModuleDecl>(importedModules.Count + 1) { module };
        scope.AddRange(importedModules);
        var index = VariantDomains.BuildIndex(scope);

        foreach (var row in Rows(module))
        {
            if (row.Channel is null)
            {
                if (RejectionForms.Resolve(row.Value) is { } spelled)
                {
                    yield return new Diagnostic(
                        DiagnosticCodes.UndeclaredRejection,
                        $"Verify row rejects '{spelled.Spelling}', but {row.Subject} declares no "
                        + "`rejects` clause, so it can only succeed.",
                        DiagnosticSeverity.Error,
                        row.Value.Location);
                }
                continue;
            }

            var target = RejectionForms.ResolveTarget(row.Value, row.Channel, index);
            switch (target.Kind)
            {
                case RejectionTargetKind.UnknownOwner:
                    yield return new Diagnostic(
                        DiagnosticCodes.UndefinedType,
                        $"Verify row rejects '{target.Form.Spelling}', but "
                        + $"'{target.Form.OwnerType}' is not a declared error type; "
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
                        row.Value.Location)
                    {
                        Help = DeclaredMembersHelp(target.Domain, row.Channel),
                    };
                    break;

                // A member of another error type is a claim the call can never
                // meet, which the manifest fails and names. Refusing it here
                // would refuse a false claim rather than a malformed program.
                case RejectionTargetKind.ForeignOwner:
                case RejectionTargetKind.Resolved:
                    foreach (var diagnostic in PayloadDiagnostics(target, row.Value.Location))
                        yield return diagnostic;
                    break;
            }
        }
    }

    /// <summary>The members the channel does carry, so the author can pick one.
    /// Null when the channel resolved to nothing, where there is no list to
    /// offer.</summary>
    private static string? DeclaredMembersHelp(VariantDomain? domain, string channel) =>
        domain is null
            ? null
            : $"'{channel}' declares: "
              + string.Join(", ", domain.EffectiveVariants.Select(v => v.Name)) + ".";

    private static IEnumerable<Diagnostic> PayloadDiagnostics(
        RejectionTarget target, SourceLocation rowLocation)
    {
        var member = target.Member!;
        var owner = target.Domain!.Name;

        foreach (var diagnostic in NamedPayloadDiagnostics(target, owner, member))
            yield return diagnostic;

        if (target.Form.PositionalPayload is not { } positional)
            yield break;

        // ADR-0013: two or more payload fields are spelled by name, so a
        // positional expectation past arity 1 states what the construction rule
        // refuses. Both rules read one wording, so one code never says two
        // things.
        if (member.Fields.Count >= 2)
        {
            yield return new Diagnostic(
                DiagnosticCodes.PositionalVariantConstruction,
                VariantConstructionAnalyzer.PositionalConstructionMessage(owner, member),
                DiagnosticSeverity.Error,
                rowLocation);
            yield break;
        }

        if (positional.Count == member.Fields.Count)
        {
            for (var i = 0; i < positional.Count; i++)
                foreach (var diagnostic in SlotDiagnostics(
                    positional[i], member.Fields[i], owner, member.Name))
                {
                    yield return diagnostic;
                }
            yield break;
        }

        yield return new Diagnostic(
            DiagnosticCodes.PositionalVariantArity,
            VariantConstructionAnalyzer.PositionalArityMessage(owner, member, positional.Count),
            DiagnosticSeverity.Error,
            rowLocation);
    }

    /// <summary>
    /// A braced payload's fields: each must be one the member declares, each may
    /// be written once — a field written twice states two values for one slot,
    /// which no rejection can meet — and each value must fit the field's
    /// declared type. An omitted field is not reported: an expectation states
    /// which fields must match.
    /// </summary>
    private static IEnumerable<Diagnostic> NamedPayloadDiagnostics(
        RejectionTarget target, string owner, UnionVariant member)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var assignment in target.Form.NamedPayload ?? [])
        {
            var name = assignment.Path.Count == 1 ? assignment.Path[0] : null;
            if (name is null)
                continue;

            var field = member.Fields.FirstOrDefault(f => f.Name == name);
            if (field is null)
            {
                yield return new Diagnostic(
                    DiagnosticCodes.InvalidVariantConstructionField,
                    VariantConstructionAnalyzer.UnknownFieldMessage(owner, member, name),
                    DiagnosticSeverity.Error,
                    assignment.Location);
                continue;
            }

            if (!seen.Add(name))
            {
                yield return new Diagnostic(
                    DiagnosticCodes.InvalidVariantConstructionField,
                    $"Variant '{owner}.{member.Name}' expectation names field '{name}' twice. "
                    + "An expectation states one value per field.",
                    DiagnosticSeverity.Error,
                    assignment.Location);
                continue;
            }

            foreach (var diagnostic in SlotDiagnostics(
                assignment.Value, field, owner, member.Name))
            {
                yield return diagnostic;
            }
        }
    }

    /// <summary>
    /// Whether a written value can fill the field it is compared against. The
    /// rule and its table are <see cref="ScalarSlotFit"/>'s, so a payload slot
    /// answers exactly as every other governed slot does; a pair the rule does
    /// not govern declines, and the emitter declines the row rather than build a
    /// comparison it cannot write.
    /// </summary>
    private static IEnumerable<Diagnostic> SlotDiagnostics(
        AstNode value, FieldDecl field, string owner, string member)
    {
        var written = LiteralClass(value);
        var slot = field.Type.Name;
        if (written is null
            || !ScalarSlotFit.Governs(written, slot)
            || ScalarSlotFit.Accepts(written, slot))
        {
            yield break;
        }

        yield return new Diagnostic(
            DiagnosticCodes.ScalarSlotTypeMismatch,
            $"{ScalarSlotFit.Describe(written)} cannot fill the `{slot}` slot required here by "
            + $"field '{field.Name}' of '{owner}.{member}': "
            + ScalarSlotFit.Remedy(written, slot) + ".",
            DiagnosticSeverity.Error,
            value.Location);
    }

    /// <summary>
    /// The built-in a LITERAL positively is. A bare constant target-types to its
    /// slot, so only a literal whose class the slot cannot hold is this rule's;
    /// anything computed declines, which is the same line
    /// <c>NumericNarrowingAnalyzer</c> draws for the same table.
    /// </summary>
    private static string? LiteralClass(AstNode value) => value switch
    {
        UnaryExpr { Operator: "-", Operand: LiteralExpr } negated => LiteralClass(negated.Operand),
        LiteralExpr { Kind: LiteralKind.String } => "String",
        LiteralExpr { Kind: LiteralKind.Boolean } => "Boolean",
        _ => null,
    };

    /// <summary>
    /// Every rejection expectation a module writes, paired with the channel its
    /// subject returns: a function's <c>rejects</c> clause (its EFFECTIVE one,
    /// so an extern's <c>ExternFault</c> resolves), a transitions block's error
    /// type, and a projection's contract. A function that declares none yields
    /// its rows with a null channel, because a row there is refused rather than
    /// skipped.
    /// <para>
    /// A function's PROOF and CONJECTURE blocks carry rejection rows too, and
    /// they are read here for the same reason the verify blocks are:
    /// <see cref="VariantConstructionAnalyzer"/> withholds every rejection head
    /// it finds, over all three block kinds.
    /// </para>
    /// </summary>
    private static IEnumerable<Row> Rows(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl fn:
                {
                    var channel = ExternContracts.GetEffectiveRejects(fn)?.Name;
                    var subject = $"function '{fn.Name}'";
                    foreach (var assertion in VariantConstructionAnalyzer.AssertionsOf(fn))
                        if (assertion.Expected.RejectsValue is { } value)
                            yield return new Row(value, channel, subject);
                    break;
                }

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
