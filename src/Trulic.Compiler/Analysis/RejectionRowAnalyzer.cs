using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class RejectionRowAnalyzer
{
    private readonly record struct Row(
        BoundExpr Value,
        BoundExpectation Expectation,
        string? Channel,
        string Subject,
        HashSet<string>? AliasRejections = null,
        bool TransitionRow = false,
        IReadOnlyList<(string Module, TypeAliasDecl Alias)>? AliasChain = null,
        ChannelSet? Channels = null,
        TransitionRejections.HiddenError? Hidden = null,
        bool IsFunction = false,
        bool ThrowingCheck = false);

    public static IEnumerable<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> scopeModules) =>
        Analyze(module, scopeModules, analysis: null);

    internal static IEnumerable<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> scopeModules, ModuleAnalysis? analysis)
    {
        if (!HasRejectionRows(module))
            return [];
        var hir = analysis is not null
            ? HirBinder.BindOver(module, analysis)
            : HirBinder.Bind(module, scopeModules);
        return Analyze(hir);
    }

    internal static IEnumerable<Diagnostic> Analyze(BoundModule hir)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));
        if (!HasRejectionRows(hir))
            return [];
        return AnalyzeCore(hir);
    }

    private static IEnumerable<Diagnostic> AnalyzeCore(BoundModule hir)
    {
        var analysis = hir.Analysis;
        var module = analysis.Module;
        var scopeModules = analysis.BuiltOver.Count > 0 ? analysis.BuiltOver : [module];
        var names = RejectionScope.For(module, scopeModules);
        var slots = NumericNarrowingAnalyzer.VisibleAliases.For(module, scopeModules);
        var helps = new Lazy<IReadOnlyDictionary<AstNode, string>>(
            () => VariantConstructionAnalyzer.Helps(module, scopeModules));

        foreach (var row in Rows(hir, scopeModules, names, analysis))
        {
            if (row.Value.WrittenName == TrulicIdentifier.RowBlank)
            {
                yield return UndefinedReferenceAnalyzer.SuggestedRowBlank(row.Value.Location);
                continue;
            }
            if (RejectionForms.IsMalformedApplication(row.Value.Syntax))
            {
                yield return new Diagnostic(
                    DiagnosticCodes.InvalidVariantConstructionField,
                    "A `rejects` expectation applies an error member to one argument "
                    + "list, written positionally or by name. "
                    + $"{row.Value.Spelling} is neither.",
                    DiagnosticSeverity.Error,
                    row.Value.Location);
                continue;
            }

            if (row.AliasRejections is { } aliasRejections)
            {
                if (row.Expectation.RejectsForm is { Owner: not null } qualified
                    && RejectionHeads.Judge(qualified, ChannelSet.Empty, names)
                        is { Verdict: HeadVerdict.UnknownOwner })
                {
                    yield return new Diagnostic(
                        DiagnosticCodes.UndefinedType,
                        $"Verify row rejects '{qualified.Spelling}', but "
                        + $"'{qualified.Owner}' is not a declared error type; "
                        + $"{row.Subject} rejects only what its checks declare.",
                        DiagnosticSeverity.Error,
                        row.Value.Location)
                    {
                        Help = qualified.OwnerPrefix is { } prefix
                            ? $"'{prefix}' does not bring '{qualified.OwnerType}' into scope. "
                              + "A qualifier reaches only the names its import brings in."
                            : null,
                    };
                    continue;
                }
                var identity = AliasRejectionKinds.RowIdentity(row.Value.Syntax, row.AliasChain ?? [], names)
                    ?? row.Expectation.RejectsKind
                    ?? TransitionGraph.ResolveVariantName(row.Value.Syntax);
                if (!aliasRejections.Contains(identity))
                {
                    yield return new Diagnostic(
                        DiagnosticCodes.ClosedRejectionSetViolation,
                        $"Rejection '{identity}' is not declared by a check on {row.Subject}.",
                        DiagnosticSeverity.Error,
                        row.Value.Location)
                    {
                        Help = aliasRejections.Count == 0
                            ? "The alias declares no rejected check outcomes."
                            : "Declared check outcomes: " + string.Join(", ", aliasRejections.OrderBy(x => x, StringComparer.Ordinal)) + ".",
                    };
                }
                continue;
            }

            if (row.Channel is null)
            {
                if (row.Expectation.RejectsForm is { } spelled)
                {
                    yield return new Diagnostic(
                        DiagnosticCodes.UndeclaredRejection,
                        row.TransitionRow
                            ? $"Verify row rejects '{spelled.Spelling}', but {row.Subject} declares no "
                              + "`check … rejects` clause, so it refuses only with `NotAllowed`."
                            : $"Verify row rejects '{spelled.Spelling}', but {row.Subject} declares no "
                              + "`rejects` clause, so it can only succeed.",
                        DiagnosticSeverity.Error,
                        row.Value.Location);
                }
                continue;
            }

            var target = row.Channels is { } channels
                ? row.Expectation.RejectsTarget(channels, names)
                : row.Expectation.RejectsTarget(row.Channel, names);
            switch (target.Kind)
            {
                case RejectionTargetKind.UnknownOwner:
                    // The import collision already explains why this spelling has no owner.
                    if (row.TransitionRow && target.Form.OwnerPrefix is null && target.Form.OwnerType is { } owner
                        && VariantDomains.ResolveTypeOwnership(module, owner, analysis.ModuleLookup).HasVisibleContest)
                        break;
                    yield return new Diagnostic(
                        DiagnosticCodes.UndefinedType,
                        $"Verify row rejects '{target.Form.Spelling}', but "
                        + $"'{target.Form.Owner}' is not a declared error type; "
                        + $"{row.Subject} rejects '{row.Channel}'.",
                        DiagnosticSeverity.Error,
                        row.Value.Location)
                    {
                        Help = JoinHelp(
                            target.Form.OwnerPrefix is { } prefix
                                ? $"'{prefix}' does not bring '{target.Form.OwnerType}' into scope. "
                                  + "A qualifier reaches only the names its import brings in."
                                : null,
                            row.Hidden is { } hidden && target.Form.OwnerType == hidden.Error.Name
                                ? HiddenErrorHelp(hidden, target.Form.Variant, analysis)
                                : null),
                    };
                    break;

                case RejectionTargetKind.UnknownMember:
                {
                    var several = target.Form.Owner is null && row.Channels is { ListsChannels: true };
                    yield return new Diagnostic(
                        DiagnosticCodes.ClosedRejectionSetViolation,
                        $"Rejection '{target.Form.Variant}' is not a variant of "
                        + $"'{(several ? row.Channel : target.Domain?.Name ?? row.Channel)}' in {row.Subject}.",
                        DiagnosticSeverity.Error,
                        row.Value.Location)
                    {
                        Help = several
                            ? $"'{row.Channel}' carries: " + string.Join(", ", row.Channels!.Kinds.Select(k => k.Spelling)) + "."
                            : DeclaredMembersHelp(target.Domain, row.Channel!),
                    };
                    break;
                }

                case RejectionTargetKind.Ambiguous:
                    if (row.ThrowingCheck)
                        yield return new Diagnostic(
                            DiagnosticCodes.AmbiguousRejection,
                            $"Rejection '{target.Form.Variant}' in a verify row of {row.Subject} names more than one throwing check's error.",
                            DiagnosticSeverity.Error, row.Value.Location)
                        {
                            Help = "Qualify the rejection with its declared owner.",
                        };
                    break;

                case RejectionTargetKind.ForeignOwner when RejectionHeads.RefusesForeignOwnedRow(target, row.IsFunction):
                    yield return new Diagnostic(
                        DiagnosticCodes.ClosedRejectionSetViolation,
                        $"Rejection '{target.Form.Spelling}' belongs to '{target.Domain!.Name}', not to '{row.Channel}', in {row.Subject}.",
                        DiagnosticSeverity.Error,
                        row.Value.Location);
                    break;
                case RejectionTargetKind.ForeignOwner:
                case RejectionTargetKind.Resolved:
                    foreach (var diagnostic in PayloadDiagnostics(target, row.Value.Location, slots))
                        yield return diagnostic.Code == DiagnosticCodes.PositionalVariantConstruction
                            && helps.Value.TryGetValue(row.Value.Syntax, out var help)
                            ? diagnostic with { Help = help }
                            : diagnostic;
                    break;
            }
        }
    }

    private static string? JoinHelp(string? first, string? second) =>
        first is null ? second : second is null ? first : $"{first} {second}";

    private static string HiddenErrorHelp(TransitionRejections.HiddenError hidden, string member, ModuleAnalysis analysis)
    {
        var name = hidden.Error.Name;
        var alone = $"A row that writes the member alone (`rejects {member}`) is read in the block's error and needs no import.";
        if (hidden.Holder is not { } holder)
            return $"'{name}' is declared in '{hidden.Error.DeclaringModule}', and this module does not import it by name. "
                + $"A row that names the block's error needs it in scope: `{hidden.Import}`. {alone}";
        var here = hidden.HeldHere(analysis);
        return $"'{name}' in this module is the type {(here ? "it declares" : $"module '{holder}' declares")}, so a row cannot "
            + $"name the block's error '{TransitionRejections.Spelling(hidden.Error, analysis)}'. {alone} To name the error, "
            + (here ? $"rename the '{name}' this module declares" : $"import only the names you use from '{holder}', leaving out '{name}'")
            + $", then import it: `{hidden.Import}`.";
    }

    private static string? DeclaredMembersHelp(VariantDomain? domain, string channel) =>
        domain is null
            ? null
            : $"'{channel}' declares: "
              + string.Join(", ", domain.EffectiveVariants.Select(v => v.Name)) + ".";

    private static IEnumerable<Diagnostic> PayloadDiagnostics(
        RejectionTarget target, SourceLocation rowLocation, NumericNarrowingAnalyzer.VisibleAliases slots)
    {
        var member = target.Member!;
        var owner = target.Domain!.Name;
        // TypeChecker reports braces on carried owned rejections as TRULIC2172.
        if (target.Kind == RejectionTargetKind.Resolved && target.Domain.IsAliasRejection
            && target.Form.NamedPayload is not null)
            yield break;

        foreach (var diagnostic in NamedPayloadDiagnostics(target, owner, member, slots))
            yield return diagnostic;

        if (target.Form.PositionalPayload is not { } positional)
            yield break;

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
                    positional[i], member.Fields[i], owner, member.Name, slots))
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

    private static IEnumerable<Diagnostic> NamedPayloadDiagnostics(
        RejectionTarget target, string owner, UnionVariant member, NumericNarrowingAnalyzer.VisibleAliases slots)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var assignment in target.Form.NamedPayload ?? [])
        {
            if (assignment.Path.Count != 1)
            {
                yield return new Diagnostic(
                    DiagnosticCodes.InvalidVariantConstructionField,
                    VariantConstructionAnalyzer.PayloadPathMessage(
                        owner, member, assignment.Path),
                    DiagnosticSeverity.Error,
                    assignment.Location);
                continue;
            }
            var name = assignment.Path[0];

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
                continue;

            foreach (var diagnostic in SlotDiagnostics(
                assignment.Value, field, owner, member.Name, slots))
            {
                yield return diagnostic;
            }
        }
    }

    private static IEnumerable<Diagnostic> SlotDiagnostics(
        AstNode value, FieldDecl field, string owner, string member, NumericNarrowingAnalyzer.VisibleAliases aliases)
    {
        var slot = field.Type.Name;
        if (!NumericNarrowingAnalyzer.IsTheBuiltInItself(slot, aliases)
            || !NumericNarrowingAnalyzer.IsConstant(value)
            || NumericNarrowingAnalyzer.ConstantSpellsSlot(value, slot))
        {
            yield break;
        }

        if (WrittenClass(value) is not { } written
            || !ConversionLattice.Governs(written, slot)
            || ConversionLattice.Accepts(written, slot))
        {
            yield break;
        }

        yield return new Diagnostic(
            DiagnosticCodes.ScalarSlotTypeMismatch,
            $"{TypeProse.Describe(written)} cannot fill the `{slot}` slot required here by "
            + $"field '{field.Name}' of '{owner}.{member}': "
            + TypeProse.Remedy(written, slot) + ".",
            DiagnosticSeverity.Error,
            value.Location);
    }

    private static string? WrittenClass(AstNode value) => value switch
    {
        UnaryExpr { Operator: "-" } negated => WrittenClass(negated.Operand),
        LiteralExpr { Kind: LiteralKind.String } => "String",
        LiteralExpr { Kind: LiteralKind.Boolean } => "Boolean",
        LiteralExpr { Kind: LiteralKind.Integer } => "Integer",
        LiteralExpr { Kind: LiteralKind.Decimal } => "Decimal",
        _ => null,
    };

    private static bool HasRejectionRows(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl fn:
                    foreach (var assertion in VariantConstructionAnalyzer.AssertionsOf(fn))
                        if (assertion.Expected.RejectsValue is not null)
                            return true;
                    break;
                case TypeAliasDecl alias:
                    foreach (var block in alias.VerifyBlocks)
                        foreach (var assertion in block.Assertions)
                            if (assertion.Expected.RejectsValue is not null)
                                return true;
                    break;
                case ShapeDecl { Transitions: { VerifyBlocks.Count: > 0 } st }:
                    if (HasTransitionRejectionRows(st)) return true;
                    break;
                case EntityDecl { Transitions: { VerifyBlocks.Count: > 0 } et }:
                    if (HasTransitionRejectionRows(et)) return true;
                    break;
                case UnionDecl { Transitions: { VerifyBlocks.Count: > 0 } ut }:
                    if (HasTransitionRejectionRows(ut)) return true;
                    break;
            }
        }
        return false;
    }

    private static bool HasTransitionRejectionRows(TransitionsBlock block)
    {
        foreach (var vb in block.VerifyBlocks)
            foreach (var assertion in vb.Assertions)
                if (assertion.Expected.RejectsValue is not null)
                    return true;
        return false;
    }

    private static bool HasRejectionRows(BoundModule hir)
    {
        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl fn:
                    foreach (var row in RowsOf(fn))
                        if (row.Expectation.Rejects is not null)
                            return true;
                    break;
                case BoundTypeAliasDecl alias:
                    foreach (var block in alias.Verify)
                        foreach (var row in block.Rows)
                            if (row.Expectation.Rejects is not null)
                                return true;
                    break;
                case BoundRecordDecl { Transitions: { Verify.Length: > 0 } rt }:
                    if (HasTransitionRejectionRows(rt)) return true;
                    break;
                case BoundUnionDecl { Transitions: { Verify.Length: > 0 } ut }:
                    if (HasTransitionRejectionRows(ut)) return true;
                    break;
            }
        }
        return false;
    }

    private static bool HasTransitionRejectionRows(BoundTransitions block)
    {
        foreach (var vb in block.Verify)
            foreach (var row in vb.Rows)
                if (row.Expectation.Rejects is not null)
                    return true;
        return false;
    }

    private static IEnumerable<BoundVerifyRow> RowsOf(BoundFunctionDecl fn)
    {
        foreach (var block in fn.Verify)
            foreach (var row in block.Rows)
                yield return row;
        foreach (var block in fn.Forall)
            foreach (var row in block.Rows)
                yield return row;
    }

    private static IEnumerable<Row> Rows(
        BoundModule hir,
        IReadOnlyList<ModuleDecl> scopeModules,
        RejectionScope names,
        ModuleAnalysis analysis)
    {
        Func<string, UnionDecl?>? unionsIn = null;
        var module = analysis.Module;
        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl fn:
                {
                    if (fn.Verify.Length == 0 && fn.Forall.Length == 0)
                        break;
                    var hasRejects = false;
                    foreach (var verifyRow in RowsOf(fn))
                        if (verifyRow.Expectation.Rejects is not null) { hasRejects = true; break; }
                    if (!hasRejects)
                        break;
                    var channels = fn.ChannelsIn(names.Domains);
                    var throwingCheck = channels.IsEmpty && fn.Checks.Length > 0;
                    if (throwingCheck)
                        channels = RejectionHeads.ThrowingCheckKinds(fn.Written, analysis);
                    var channel = channels.IsEmpty ? null : channels.Spelling;
                    var subject = $"function '{fn.Name}'";
                    foreach (var verifyRow in RowsOf(fn))
                        if (verifyRow.Expectation.Rejects is { } value)
                            yield return new Row(value, verifyRow.Expectation, channel, subject,
                                Channels: channels.IsEmpty ? null : channels,
                                IsFunction: true, ThrowingCheck: throwingCheck);
                    break;
                }

                case BoundTypeAliasDecl alias:
                {
                    if (alias.Verify.Length == 0)
                        break;
                    var hasRejects = false;
                    foreach (var block in alias.Verify)
                        foreach (var verifyRow in block.Rows)
                            if (verifyRow.Expectation.Rejects is not null) { hasRejects = true; break; }
                    if (!hasRejects)
                        break;
                    var kinds = AliasKinds(alias, hir, scopeModules, names, analysis);
                    var chain = AliasRejectionKinds.ChainOf(alias.Written, module, analysis);
                    foreach (var block in alias.Verify)
                        foreach (var verifyRow in block.Rows)
                            if (verifyRow.Expectation.Rejects is { } value)
                                yield return new Row(value, verifyRow.Expectation, null, $"type alias '{alias.Name}'",
                                    kinds, AliasChain: chain);
                    break;
                }

                case BoundRecordDecl { Transitions: { Verify.Length: > 0 } recordTransitions } record:
                    unionsIn ??= TransitionFacts.UnionsIn(module, scopeModules);
                    foreach (var row in TransitionRows(recordTransitions, record.Name, unionsIn, analysis))
                        yield return row;
                    break;

                case BoundUnionDecl { Transitions: { Verify.Length: > 0 } unionTransitions } union:
                    unionsIn ??= TransitionFacts.UnionsIn(module, scopeModules);
                    foreach (var row in TransitionRows(unionTransitions, union.Name, unionsIn, analysis))
                        yield return row;
                    break;
            }
        }
    }

    private static HashSet<string> AliasKinds(
        BoundTypeAliasDecl alias,
        BoundModule hir,
        IReadOnlyList<ModuleDecl> scopeModules,
        RejectionScope names,
        ModuleAnalysis analysis)
    {
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var check in alias.Checks)
            kinds.Add(check.IdentityIn(hir.Name, alias.Name, names) ?? check.Kind);
        foreach (var declaration in analysis.AliasDeclarationsOf(alias.Base.Written))
        {
            var current = (TypeAliasDecl)declaration.Declaration;
            var ownerScope = ReferenceEquals(declaration.Module, analysis.Module)
                ? names
                : RejectionScope.For(declaration.Module, scopeModules);
            foreach (var check in current.Checks)
                kinds.Add(AliasRejectionKinds.CheckIdentity(
                        check.RejectsExpr, declaration.Module.Name, current.Name, ownerScope)
                    ?? TransitionGraph.ResolveVariantName(check.RejectsExpr));
        }
        return kinds;
    }

    private static IEnumerable<Row> TransitionRows(
        BoundTransitions block, string ownerName, Func<string, UnionDecl?> unionNamed, ModuleAnalysis analysis)
    {
        foreach (var verifyRow in block.Verify.SelectMany(b => b.Rows))
        {
            if (verifyRow.Expectation.Rejects is not { } value)
                continue;
            // A row of facts (#744) rejects into its group's channel.
            if (TransitionFacts.SequenceOf(verifyRow.Written) is { } sequence)
            {
                if (TransitionFacts.GroupOf(block.Folded, sequence, analysis, unionNamed) is { } group)
                {
                    var factError = TransitionRejections.FactError(group, analysis);
                    yield return new Row(
                        value,
                        verifyRow.Expectation,
                        factError is null
                            ? TransitionRejections.FactChannelPayload(group, analysis.Facts) is null ? null : UnresolvedChannel
                            : TransitionRejections.Spelling(factError, analysis),
                        $"the `{group.Union.Name}` facts in '{ownerName}'",
                        Channels: factError is null ? null : RejectionHeads.SingleChannel(factError),
                        Hidden: factError is null ? null : TransitionRejections.HiddenOf(factError, analysis));
                }
                continue;
            }
            if (verifyRow.Expectation.RejectsNotAllowed || TransitionRejections.NamesRetiredInvalidState(value.Syntax))
                continue;
            var error = block.ErrorIn(analysis);
            yield return new Row(
                value,
                verifyRow.Expectation,
                error is null
                    ? TransitionRejections.Rejects(block.Folded) ? UnresolvedChannel : null
                    : TransitionRejections.Spelling(error, analysis),
                $"'{ownerName}' transitions",
                Channels: error is null ? null : RejectionHeads.SingleChannel(error),
                Hidden: error is null ? null : TransitionRejections.HiddenOf(error, analysis)) { TransitionRow = true };
        }
    }

    private const string UnresolvedChannel = "";

}
