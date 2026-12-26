using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Coverage;

namespace Trulic.Verification.Smt;

internal static class TransitionOutcomeFunctions
{
    private static readonly MatchArmSubsumption.MatchDecision UndecidedMatch = new(null, false, false, null);

    internal sealed record Projection(
        BoundTransitionOwner Owner,
        BoundFunctionDecl Function,
        IReadOnlyDictionary<OutcomeKey, OutcomeKey> Keys,
        IReadOnlyDictionary<(SourceLocation, BranchSiteKind), BoundExpr> Conditions,
        IReadOnlyList<BoundFunctionDecl> Dependencies)
    {
        internal OutcomeKey? Map(OutcomeKey key) => Keys.TryGetValue(key, out var mapped) ? mapped
            : key.Column > 0 ? key : null;
    }

    internal static IEnumerable<Projection> Build(BoundModule hir, IReadOnlyDictionary<string, ParsedModule> modules)
    {
        foreach (var owner in BoundTransitionOwner.Of(hir))
            if (Build(hir, modules, owner) is { } projection) yield return projection;
    }

    private static Projection? Build(BoundModule hir, IReadOnlyDictionary<string, ParsedModule> modules, BoundTransitionOwner owner)
    {
        var module = hir.Syntax;
        var analysis = hir.Analysis;
        var block = owner.Block;
        if (block.Capabilities.Length != 0) return null;
        var command = owner.Command;
        var facts = owner.Facts;
        // The projection has a state parameter and cannot represent a missing recipient.
        if (facts is { CanCreate: true }) return null;
        var lent = owner.Lent;
        if (lent is not null && !lent.Moves) return null;
        var at = lent?.Location ?? command?.Location ?? facts!.Location;
        var declaration = hir.Declarations.First(decl => ReferenceEquals(block, decl switch
        {
            BoundRecordDecl record => record.Transitions,
            BoundUnionDecl union => union.Transitions,
            _ => null,
        }));
        var fields = declaration is BoundRecordDecl rec ? rec.Fields : [];
        var host = owner.Host[(module.Name.Length + 1)..];
        var hostBoundType = analysis.BindTypeNamed(host, at)
            ?? BoundType.Made(host, new BoundTypeIdentity.Declared(module.Name, host), [], at);
        var hostTypeRef = SynthTypeRef(hostBoundType, at);
        var boolBoundType = BoundType.Made("Boolean", new BoundTypeIdentity.BuiltIn("Boolean"), [], at);
        var boolTypeRef = SynthTypeRef(boolBoundType, at);

        BoundTypeRef? stateTypeRef;
        BoundType? stateBoundType;
        string? stateUnion;
        if (block.WholeRecord)
        {
            stateTypeRef = null;
            stateBoundType = null;
            stateUnion = null;
        }
        else if (block.TargetField is { } targetFieldName)
        {
            stateTypeRef = fields.FirstOrDefault(f => string.Equals(f.Name, targetFieldName, StringComparison.Ordinal))?.Type;
            stateBoundType = stateTypeRef?.Type ?? stateTypeRef?.Bind(analysis);
            stateUnion = stateTypeRef?.BaseTypeName(analysis);
        }
        else
        {
            stateTypeRef = hostTypeRef;
            stateBoundType = hostBoundType;
            stateUnion = analysis.BaseTypeName(hostBoundType);
        }

        var keys = new Dictionary<OutcomeKey, OutcomeKey>();
        var conditions = new Dictionary<(SourceLocation, BranchSiteKind), BoundExpr>();
        var next = -100000;
        SourceLocation Synthetic() => new(at.Line, next--);
        BoundExpr False() => new BoundLiteral(Synthesis.NoSyntax, boolBoundType, LiteralKind.Boolean, "false")
        { Synthesized = true, SynthesizedAt = Synthetic() };
        BoundExpr True() => new BoundLiteral(Synthesis.NoSyntax, boolBoundType, LiteralKind.Boolean, "true")
        { Synthesized = true, SynthesizedAt = Synthetic() };
        BoundExpr Evaluate(IEnumerable<BoundExpr> nodes, BoundExpr result) =>
            new BoundBlock(
                Synthesis.NoSyntax,
                result.Type,
                [.. nodes.Select(node => (BoundStmt)new BoundLet(Synthesis.NoSyntax, "__evaluated" + next--, null, node, node.Type)
                { Synthesized = true, SynthesizedAt = node.Location })],
                result)
            { Synthesized = true, SynthesizedAt = Synthetic(), SynthesizedForm = BoundBlockForm.Block };
        BoundExpr ArmBody(BoundExpr value) =>
            new BoundBlock(Synthesis.NoSyntax, value.Type, [], value)
            { Synthesized = true, SynthesizedAt = value.Location, SynthesizedForm = BoundBlockForm.ExpressionStatement };
        BoundPattern WildcardPattern(BoundType? slot) =>
            new BoundWildcardPattern(Synthesis.NoSyntax, slot, slot)
            { Synthesized = true, SynthesizedAt = Synthetic() };
        BoundPattern VariantPattern(string union, string variant, BoundType? slot) =>
            new BoundVariantPattern(
                Synthesis.NoSyntax, slot, slot, variant,
                slot is not null ? new BoundVariantSymbol(slot, variant) : null,
                null, [])
            { Synthesized = true, SynthesizedAt = Synthetic(), UnionOwner = union };

        var commandParamNames = lent is not null
            ? lent.BoundParameters.Select(p => p.Name)
            : command?.Parameters.Select(p => p.Name) ?? [];

        BoundExpr Selected(BoundTransitionArrow arrow, SourceLocation arrowSite)
        {
            var values = new List<BoundStmt>();
            if (arrow.Target is { } target)
            {
                var boundNames = new HashSet<string>(
                    commandParamNames.Concat(arrow.SourcePatterns.SelectMany(p => p.Binders).Select(b => b.Name)),
                    StringComparer.Ordinal);
                var targetValue = stateTypeRef is null
                    ? target
                    : TransitionClaimFunctions.Qualify(target, stateTypeRef, boundNames, hir);
                values.Add(new BoundLet(Synthesis.NoSyntax, "__target" + next--, stateTypeRef, targetValue, stateBoundType ?? targetValue.Type)
                { Synthesized = true, SynthesizedAt = target.Location });
            }
            values.AddRange(arrow.Updates.Select(update =>
                (BoundStmt)new BoundLet(Synthesis.NoSyntax, "__updated" + next--, null, update.Value, update.Value.Type)
                { Synthesized = true, SynthesizedAt = update.Location }));
            BoundExpr selectedBody = values.Count == 0
                ? True()
                : new BoundBlock(Synthesis.NoSyntax, boolBoundType, [.. values], True())
                { Synthesized = true, SynthesizedAt = Synthetic(), SynthesizedForm = BoundBlockForm.Block };
            foreach (var check in arrow.Checks.Reverse())
            {
                var location = Synthetic();
                var compound = HirBinder.Unwrap(check.Condition) is BoundBinary { Operator: "&&" or "||" };
                var decision = compound ? check.Condition.Location : location;
                var kind = compound ? BranchSiteKind.Condition : BranchSiteKind.If;
                for (var side = 0; side < GuardLeaves.Of(check.Condition).Count * 2; side++)
                    keys[OutcomeKey.At(decision, kind, side)] = OutcomeKey.At(check.Condition.Location, BranchSiteKind.Check, side);
                conditions[(check.Condition.Location, BranchSiteKind.Check)] = check.Condition;
                selectedBody = new BoundConditional(Synthesis.NoSyntax, boolBoundType, check.Condition, selectedBody, Evaluate([check.Rejects], False()))
                { Synthesized = true, SynthesizedAt = location };
            }
            var marker = Synthetic();
            keys[OutcomeKey.At(marker, BranchSiteKind.If, 1)] = OutcomeKey.At(arrowSite, BranchSiteKind.Arrow, 0);
            return new BoundConditional(Synthesis.NoSyntax, boolBoundType, True(), selectedBody, False())
            { Synthesized = true, SynthesizedAt = marker };
        }

        BoundExpr SelfRef() =>
            new BoundParameterReference(Synthesis.NoSyntax, hostBoundType, "self", new BoundParameterSymbol("self"))
            { Synthesized = true, SynthesizedAt = Synthetic() };
        BoundExpr StateExpr() => block.TargetField is { } field
            ? new BoundMemberAccess(Synthesis.NoSyntax, stateBoundType, SelfRef(), field, null)
            { Synthesized = true, SynthesizedAt = Synthetic() }
            : SelfRef();

        var parameters = new List<BoundParameter>();
        var isCreation = command?.IsCreation == true;
        if (!isCreation)
            parameters.Add(new BoundParameter(Synthesis.NoSyntax, "self", hostTypeRef, [])
            { Synthesized = true, SynthesizedAt = at });
        if (lent is not null) parameters.AddRange(lent.BoundParameters);
        else if (command is not null) parameters.AddRange(command.Parameters);
        else parameters.Add(new BoundParameter(Synthesis.NoSyntax, "__fact", facts!.Union, [])
        { Synthesized = true, SynthesizedAt = at });

        // A guard, check or update reads a host field bare, as `Cap`, and the projection takes the host as
        // `self`: each field a parameter does not shadow is bound to the field of `self`, so the written node
        // reads the field in the encoder and in the typed IR alike.
        ImmutableArray<BoundStmt> HostFields() => isCreation ? [] : [.. fields
            .Where(field => parameters.All(parameter => !string.Equals(parameter.Name, field.Name, StringComparison.Ordinal)))
            .Select(field => (BoundStmt)new BoundLet(
                Synthesis.NoSyntax,
                field.Name,
                null,
                new BoundMemberAccess(Synthesis.NoSyntax, field.Type.Type, SelfRef(), field.Name, null)
                { Synthesized = true, SynthesizedAt = Synthetic() },
                field.Type.Type)
            { Synthesized = true, SynthesizedAt = Synthetic() })];

        var dependencies = new List<BoundFunctionDecl>();
        BoundFunctionDecl? delegated = null;
        if (lent is not null)
        {
            if (declaration is not BoundRecordDecl recordDecl
                || TransitionSurface.GovernedUnion(recordDecl, module, modules) is not { Arity: 0 } governed
                || lent.LentFrom < 0) return null;
            var sourceHir = hir.Declaring(governed.Module);
            var sourceUnion = sourceHir.Declaration<BoundUnionDecl>(governed.Name);
            if (sourceUnion?.Transitions is not { } unionBlock
                || lent.LentFrom >= unionBlock.Entries.Length) return null;
            var unionEntry = unionBlock.Entries[lent.LentFrom];
            var sourceOwner = BoundTransitionOwner.Of(sourceHir)
                .FirstOrDefault(candidate => candidate.Command is { } candidateCommand && SameSyntax.Instance.Equals(candidateCommand, unionEntry));
            if (sourceOwner?.Command is null) return null;
            if (governed.Module.Name != module.Name && !Portable(sourceOwner.Command, sourceHir)) return null;
            if (Build(sourceHir, modules, sourceOwner) is not { } source) return null;
            delegated = source.Function with { Name = "__delegated_" + owner.Target };
            dependencies.Add(delegated);
        }

        BoundExpr fallback = False();
        if (command?.OtherwiseRejects is { } otherwise)
        {
            var marker = Synthetic();
            var otherwiseSite = BoundTransitions.OtherwiseSite(command)?.Location ?? otherwise.Location;
            keys[OutcomeKey.At(marker, BranchSiteKind.If, 1)] = OutcomeKey.At(otherwiseSite, BranchSiteKind.Otherwise, 0);
            fallback = new BoundConditional(Synthesis.NoSyntax, boolBoundType, True(), Evaluate([otherwise], False()), False())
            { Synthesized = true, SynthesizedAt = marker };
            if (!command.IsCreation && !block.WholeRecord)
            {
                if (stateUnion is null) return null;
                fallback = new BoundMatch(
                    Synthesis.NoSyntax,
                    boolBoundType,
                    StateExpr(),
                    [
                        .. command.OpenSources.Select(source => new BoundMatchArm(
                            Synthesis.NoSyntax,
                            source == "_" ? WildcardPattern(stateBoundType) : VariantPattern(stateUnion, source, stateBoundType),
                            null,
                            ArmBody(fallback))
                        { Synthesized = true, SynthesizedAt = Synthetic() }),
                        new BoundMatchArm(Synthesis.NoSyntax, WildcardPattern(stateBoundType), null, False())
                        { Synthesized = true, SynthesizedAt = Synthetic() },
                    ],
                    UndecidedMatch)
                { Synthesized = true, SynthesizedAt = Synthetic() };
            }
        }

        List<(BoundTransitionEntry? Entry, BoundTransitionArrow Arrow, SourceLocation Site)> arrows;
        if (lent is not null)
        {
            var arrow = lent.Clauses is { } clauses
                ? clauses with { Target = null, Guard = null, Inherited = true }
                : new BoundTransitionArrow(Synthesis.NoSyntax, [], [], null, null, [], [], [], null, FromInit: false, FromAny: false)
                {
                    Synthesized = true,
                    SynthesizedAt = lent.ArrowSiteLocation,
                    SynthesizedEnd = lent.ArrowSiteEnd,
                    Inherited = true,
                };
            arrows = [(null, arrow, lent.ArrowSiteLocation)];
        }
        else if (command is not null)
        {
            arrows = command.Arrows.Select(arrow => ((BoundTransitionEntry?)command, arrow, arrow.Location)).ToList();
        }
        else
        {
            arrows = facts!.Facts.SelectMany(fact => fact.Arrows.Select(arrow => ((BoundTransitionEntry?)fact, arrow, arrow.Location))).ToList();
        }

        string? factUnion = null;
        BoundType? factBoundType = null;
        if (facts is not null)
        {
            factBoundType = facts.Union.Type ?? facts.Union.Bind(analysis);
            factUnion = facts.Union.BaseTypeName(analysis);
        }

        BoundExpr body = fallback;
        foreach (var (entry, arrow, arrowSite) in arrows.AsEnumerable().Reverse())
        {
            var selected = Selected(arrow, arrowSite);
            if (arrow.Guard is { } guard) conditions[(guard.Location, BranchSiteKind.Guard)] = guard;
            if (arrow.FromInit || block.WholeRecord || arrow.Inherited)
            {
                if (arrow.Guard is { } condition)
                {
                    var site = Synthetic();
                    var compound = HirBinder.Unwrap(condition) is BoundBinary { Operator: "&&" or "||" };
                    for (var side = 0; side < GuardLeaves.Of(condition).Count * 2; side++)
                        keys[OutcomeKey.At(compound ? condition.Location : site, compound ? BranchSiteKind.Condition : BranchSiteKind.If, side)] =
                            OutcomeKey.At(condition.Location, BranchSiteKind.Guard, side);
                    selected = new BoundConditional(Synthesis.NoSyntax, boolBoundType, condition, selected, body)
                    { Synthesized = true, SynthesizedAt = site };
                }
            }
            else
            {
                if (stateUnion is null) return null;
                var patterns = arrow.FromAny
                    ? new[] { WildcardPattern(stateBoundType) }
                    : arrow.Sources.Select((source, index) =>
                        index < arrow.SourcePatterns.Length && arrow.SourcePatterns[index].WrittenName is null
                            ? arrow.SourcePatterns[index]
                            : source == "_"
                                ? WildcardPattern(stateBoundType)
                                : VariantPattern(stateUnion, source, stateBoundType)).ToArray();
                selected = new BoundMatch(
                    Synthesis.NoSyntax,
                    boolBoundType,
                    StateExpr(),
                    [
                        .. patterns.Select(pattern => new BoundMatchArm(Synthesis.NoSyntax, pattern, arrow.Guard, ArmBody(selected))
                        { Synthesized = true, SynthesizedAt = Synthetic() }),
                        new BoundMatchArm(Synthesis.NoSyntax, WildcardPattern(stateBoundType), null, body)
                        { Synthesized = true, SynthesizedAt = Synthetic() },
                    ],
                    UndecidedMatch)
                { Synthesized = true, SynthesizedAt = Synthetic() };
            }
            if (facts is not null)
            {
                BoundPattern pattern;
                if (entry!.HeadPattern is { } head)
                {
                    pattern = head is BoundVariantPattern { Payload.Length: 0 } bare && head.WrittenName is not null
                        ? VariantPattern(factUnion!, bare.Variant, factBoundType)
                        : head;
                }
                else
                {
                    pattern = VariantPattern(factUnion!, entry.Name, factBoundType);
                    if (entry.Binding is { } binding)
                    {
                        pattern = new BoundAsPattern(
                            Synthesis.NoSyntax,
                            factBoundType,
                            factBoundType,
                            pattern,
                            new BoundBinderPattern(Synthesis.NoSyntax, factBoundType, factBoundType, binding, null)
                            { Synthesized = true, SynthesizedAt = Synthetic() })
                        { Synthesized = true, SynthesizedAt = Synthetic() };
                    }
                }
                var factRef = new BoundParameterReference(Synthesis.NoSyntax, factBoundType, "__fact", new BoundParameterSymbol("__fact"))
                { Synthesized = true, SynthesizedAt = Synthetic() };
                selected = new BoundMatch(
                    Synthesis.NoSyntax,
                    boolBoundType,
                    factRef,
                    [
                        new BoundMatchArm(Synthesis.NoSyntax, pattern, null, ArmBody(selected))
                        { Synthesized = true, SynthesizedAt = Synthetic() },
                        new BoundMatchArm(Synthesis.NoSyntax, WildcardPattern(factBoundType), null, body)
                        { Synthesized = true, SynthesizedAt = Synthetic() },
                    ],
                    UndecidedMatch)
                { Synthesized = true, SynthesizedAt = Synthetic() };
            }
            body = selected;
        }

        if (delegated is not null)
        {
            var callSymbol = new BoundDeclarationSymbol(module.Name, delegated.Name);
            var call = new BoundCall(
                Synthesis.NoSyntax,
                boolBoundType,
                new BoundFunctionReference(Synthesis.NoSyntax, null, delegated.Name, callSymbol)
                { Synthesized = true, SynthesizedAt = Synthetic() },
                [
                    StateExpr(),
                    .. lent!.BoundParameters.Take(delegated.Parameters.Length - 1)
                        .Select(parameter => (BoundExpr)new BoundParameterReference(
                            Synthesis.NoSyntax, parameter.Type.Type, parameter.Name, new BoundParameterSymbol(parameter.Name))
                        { Synthesized = true, SynthesizedAt = Synthetic() }),
                ],
                callSymbol,
                false,
                null)
            { Synthesized = true, SynthesizedAt = Synthetic() };
            body = new BoundConditional(Synthesis.NoSyntax, boolBoundType, call, body, False())
            { Synthesized = true, SynthesizedAt = Synthetic() };
        }

        var functionBody = new BoundBlock(Synthesis.NoSyntax, boolBoundType, HostFields(), body)
        {
            Synthesized = true,
            SynthesizedAt = at,
            SynthesizedForm = BoundBlockForm.Block,
        };
        var function = new BoundFunctionDecl(
            Synthesis.NoSyntax,
            owner.Target[(module.Name.Length + 1)..],
            Visibility.Public,
            null,
            FunctionKind.Pure,
            [.. parameters],
            boolTypeRef,
            [],
            [],
            [],
            [],
            [],
            [],
            functionBody,
            [],
            null)
        {
            Synthesized = true,
            SynthesizedAt = at,
        };
        return new Projection(owner, function, keys, conditions, dependencies);
    }

    private static BoundTypeRef SynthTypeRef(BoundType type, SourceLocation at) =>
        new(Synthesis.NoSyntax, type) { Synthesized = true, SynthesizedAt = at };

    private static bool Portable(BoundTransitionEntry entry, BoundModule hir)
    {
        foreach (var arrow in entry.Arrows)
        {
            var names = entry.Parameters.Select(parameter => parameter.Name)
                .Concat(arrow.SourcePatterns.SelectMany(pattern => pattern.Binders).Select(binder => binder.Name))
                .Append("self").ToArray();
            if (arrow.Updates.Length != 0
                || arrow.Guard is { } guard && !PortableCondition(guard, names)
                || arrow.Checks.Any(check => !PortableCondition(check.Condition, names) || !VariantValue(check.Rejects))
                || arrow.Target is { } target && !VariantValue(target)
                    && !(HirBinder.Unwrap(target).WrittenName is { } idName && names.Contains(idName, StringComparer.Ordinal))) return false;
        }
        return entry.OtherwiseRejects is null || VariantValue(entry.OtherwiseRejects);

        bool VariantValue(BoundExpr node) => HirBinder.Unwrap(node).IsWrittenName
            && hir.SymbolAt(HirBinder.Unwrap(node)) is BoundVariantSymbol;
    }

    private static bool PortableCondition(BoundExpr node, IReadOnlyCollection<string> names)
    {
        var unwrapped = HirBinder.Unwrap(node);
        switch (unwrapped)
        {
            case BoundLiteral:
                return true;
            case BoundFieldReference { WrittenWithSelf: true }:
                return false;
            case BoundReference reference:
                return names.Contains(reference.Name, StringComparer.Ordinal);
            case BoundBinary binary:
                return PortableCondition(binary.Left, names) && PortableCondition(binary.Right, names);
            case BoundUnary unary:
                return PortableCondition(unary.Operand, names);
            case BoundConditional conditional:
                return PortableCondition(conditional.Condition, names)
                    && PortableCondition(conditional.Then, names)
                    && PortableCondition(conditional.Else, names);
            default:
                return false;
        }
    }
}
