using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Verification.Coverage;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Smt;

internal static class TransitionOutcomeFunctions
{
    internal sealed record Projection(BoundTransitionOwner Owner, FunctionDecl Function,
        IReadOnlyDictionary<OutcomeKey, OutcomeKey> Keys,
        IReadOnlyDictionary<(SourceLocation, BranchSiteKind), AstNode> Conditions,
        IReadOnlyList<FunctionDecl> Dependencies)
    {
        internal OutcomeKey? Map(OutcomeKey key) => Keys.TryGetValue(key, out var mapped) ? mapped
            : key.Column > 0 ? key : null;
    }

    internal static IEnumerable<Projection> Build(BoundModule hir, IReadOnlyDictionary<string, ModuleDecl> modules)
    {
        foreach (var owner in BoundTransitionOwner.Of(hir))
            if (Build(hir, modules, owner) is { } projection) yield return projection;
    }

    private static Projection? Build(BoundModule hir, IReadOnlyDictionary<string, ModuleDecl> modules, BoundTransitionOwner owner)
    {
        var module = hir.Syntax;
        var analysis = hir.Analysis;
        var writtenBlock = (TransitionsBlock)owner.Block.Syntax;
        if (writtenBlock.Capabilities.Count != 0) return null;
        var writtenCommand = owner.Command is { } boundCommand ? (TransitionEntry)boundCommand.Syntax : null;
        var writtenFacts = owner.Facts is { } boundFacts ? (HandlesGroup)boundFacts.Syntax : null;
        var lent = owner.Lent;
        if (lent is not null && !lent.Moves) return null;
        var at = lent?.Location ?? writtenCommand?.Location ?? writtenFacts!.Location;
        var declaration = module.Declarations.First(decl => ReferenceEquals(writtenBlock, decl switch
        {
            ShapeDecl shape => shape.Transitions,
            EntityDecl entity => entity.Transitions,
            UnionDecl union => union.Transitions,
            _ => null,
        }));
        var fields = declaration switch { ShapeDecl shape => shape.Fields, EntityDecl entity => entity.Fields, _ => [] };
        var host = owner.Host[(module.Name.Length + 1)..];
        var stateType = TransitionFacts.FromStateType(host, fields, writtenBlock);
        var keys = new Dictionary<OutcomeKey, OutcomeKey>();
        var conditions = new Dictionary<(SourceLocation, BranchSiteKind), AstNode>();
        var next = -100000;
        SourceLocation Synthetic() => new(at.Line, next--);
        AstNode False() => new LiteralExpr(LiteralKind.Boolean, "false", Synthetic());
        AstNode True() => new LiteralExpr(LiteralKind.Boolean, "true", Synthetic());
        AstNode Evaluate(IEnumerable<AstNode> nodes, AstNode result) =>
            new Block(nodes.Select(node => (AstNode)new LetStatement("__evaluated" + next--, null, node, node.Location)).ToList(), result, Synthetic());
        var commandParamNames = lent is not null
            ? lent.BoundParameters.Select(p => p.Name)
            : writtenCommand?.Params.Select(p => p.Name) ?? [];
        AstNode Selected(TransitionArrow arrow)
        {
            var values = new List<AstNode>();
            if (arrow.TargetVariant is { } target)
                values.Add(new LetStatement("__target" + next--, stateType,
                    stateType is null ? target : TransitionClaimFunctions.Qualify(target, stateType,
                        new HashSet<string>(commandParamNames
                            .Concat(TransitionPatterns.SourceBinders(arrow).Select(b => b.Name)), StringComparer.Ordinal), analysis), target.Location));
            values.AddRange(arrow.WithUpdates.Select(update => (AstNode)new LetStatement("__updated" + next--, null, update.Value, update.Location)));
            AstNode body = values.Count == 0 ? True() : new Block(values, True(), Synthetic());
            foreach (var check in arrow.Checks.Reverse())
            {
                var location = Synthetic();
                var compound = check.Condition is BinaryExpr { Operator: "&&" or "||" };
                var decision = compound ? check.Condition.Location : location;
                var kind = compound ? BranchSiteKind.Condition : BranchSiteKind.If;
                for (var side = 0; side < GuardLeaves.Of(check.Condition).Count * 2; side++)
                    keys[OutcomeKey.At(decision, kind, side)] = OutcomeKey.At(check.Condition.Location, BranchSiteKind.Check, side);
                conditions[(check.Condition.Location, BranchSiteKind.Check)] = check.Condition;
                body = new IfExpr(check.Condition, body, Evaluate([check.RejectsExpr], False()), location);
            }
            var marker = Synthetic();
            keys[OutcomeKey.At(marker, BranchSiteKind.If, 1)] = OutcomeKey.At(arrow.Location, BranchSiteKind.Arrow, 0);
            return new IfExpr(True(), body, False(), marker);
        }
        var self = new IdentifierExpr("self", Synthetic());
        AstNode state = writtenBlock.TargetField is { } field
            ? new MemberAccessExpr(self, field, Synthetic()) : self;
        var parameters = new List<ParamDecl>();
        var isCreation = writtenCommand?.IsCreation == true;
        if (!isCreation)
            parameters.Add(new ParamDecl("self", TypeRef.Simple(host), [], at));
        if (lent is not null) parameters.AddRange(lent.BoundParameters.Select(p => p.Written));
        else if (writtenCommand is not null) parameters.AddRange(writtenCommand.Params);
        else parameters.Add(new ParamDecl("__fact", writtenFacts!.Union, [], at));

        // A guard, check or update reads a host field bare, as `Cap`, and the projection takes the host as
        // `self`: each field a parameter does not shadow is bound to the field of `self`, so the written node
        // reads the field in the encoder and in the typed IR alike.
        List<AstNode> HostFields() => isCreation ? [] : [.. fields
            .Where(field => parameters.All(parameter => !string.Equals(parameter.Name, field.Name, StringComparison.Ordinal)))
            .Select(field => (AstNode)new LetStatement(field.Name, null,
                new MemberAccessExpr(new IdentifierExpr("self", Synthetic()), field.Name, Synthetic()), Synthetic()))];

        var dependencies = new List<FunctionDecl>();
        FunctionDecl? delegated = null;
        if (lent is not null)
        {
            if (TransitionOwnership.GovernedUnion(module, fields, writtenBlock, modules) is not { } governed
                || governed.Union.TypeParams.Count != 0
                || lent.LentFrom < 0
                || governed.Union.Transitions is not { } unionBlock
                || lent.LentFrom >= unionBlock.Entries.Count) return null;
            var unionEntry = unionBlock.Entries[lent.LentFrom];
            var sourceHir = hir.Declaring(governed.Module);
            if (governed.Module.Name != module.Name && !Portable(unionEntry, sourceHir)) return null;
            var sourceOwner = BoundTransitionOwner.Of(sourceHir)
                .FirstOrDefault(candidate => candidate.Command is { } candidateCommand && ReferenceEquals(candidateCommand.Syntax, unionEntry));
            if (sourceOwner is null || Build(sourceHir, modules, sourceOwner) is not { } source) return null;
            delegated = source.Function with { Name = "__delegated_" + owner.Target };
            dependencies.Add(delegated);
        }

        AstNode fallback = False();
        if (writtenCommand?.OtherwiseRejects is { } otherwise)
        {
            var marker = Synthetic();
            keys[OutcomeKey.At(marker, BranchSiteKind.If, 1)] =
                OutcomeKey.At(writtenCommand.OtherwiseLocation ?? otherwise.Location, BranchSiteKind.Otherwise, 0);
            fallback = new IfExpr(True(), Evaluate([otherwise], False()), False(), marker);
            if (!writtenCommand.IsCreation && !writtenBlock.WholeRecord)
                fallback = new MatchExpr(state, [.. TransitionChains.OpenSources(writtenCommand)
                    .Select(source => new MatchArm(new IdentifierExpr(source, Synthetic()), null,
                        new ExprStatement(fallback, fallback.Location), Synthetic())),
                    new MatchArm(new IdentifierExpr("_", Synthetic()), null, False(), Synthetic())], Synthetic());
        }
        List<(TransitionEntry? Entry, TransitionArrow Arrow)> arrows;
        if (lent is not null)
        {
            var arrow = lent.Clauses is { } clauses
                ? ((TransitionArrow)clauses.Syntax) with
                {
                    Location = lent.ArrowSiteLocation,
                    End = lent.ArrowSiteEnd,
                    TargetVariant = null,
                    Guard = null,
                    Inherited = true,
                }
                : new TransitionArrow([], null, [], [], [], lent.ArrowSiteLocation) { Inherited = true };
            arrows = [(null, arrow)];
        }
        else if (writtenCommand is not null)
        {
            arrows = writtenCommand.Arrows.Select(arrow => ((TransitionEntry?)writtenCommand, arrow)).ToList();
        }
        else
        {
            arrows = writtenFacts!.Facts.SelectMany(fact => fact.Arrows.Select(arrow => ((TransitionEntry?)fact, arrow))).ToList();
        }
        AstNode body = fallback;
        foreach (var (entry, arrow) in arrows.AsEnumerable().Reverse())
        {
            var selected = Selected(arrow);
            if (arrow.Guard is { } guard) conditions[(guard.Location, BranchSiteKind.Guard)] = guard;
            if (arrow.FromInit || writtenBlock.WholeRecord || arrow.Inherited)
            {
                if (arrow.Guard is { } condition)
                {
                    var site = Synthetic();
                    var compound = condition is BinaryExpr { Operator: "&&" or "||" };
                    for (var side = 0; side < GuardLeaves.Of(condition).Count * 2; side++)
                        keys[OutcomeKey.At(compound ? condition.Location : site, compound ? BranchSiteKind.Condition : BranchSiteKind.If, side)] =
                            OutcomeKey.At(condition.Location, BranchSiteKind.Guard, side);
                    selected = new IfExpr(condition, selected, body, site);
                }
            }
            else
            {
                var patterns = arrow.FromAny ? new AstNode[] { new IdentifierExpr("_", Synthetic()) }
                    : arrow.SourceVariants.Select((source, index) => TransitionPatterns.SourceAt(arrow, index)
                        ?? new IdentifierExpr(source, Synthetic())).ToArray();
                selected = new MatchExpr(state, [.. patterns.Select(pattern => new MatchArm(pattern, arrow.Guard, new ExprStatement(selected, selected.Location), Synthetic())),
                    new MatchArm(new IdentifierExpr("_", Synthetic()), null, body, Synthetic())], Synthetic());
            }
            if (writtenFacts is not null)
            {
                AstNode pattern = entry!.HeadPattern ?? new QualifiedIdentifierExpr([writtenFacts.Union.Name, "Variants", entry.Name], Synthetic());
                if (entry.HeadPattern is null && entry.Binding is { } binding)
                    pattern = new BindingPattern(pattern, new IdentifierExpr(binding, Synthetic()), Synthetic());
                selected = new MatchExpr(new IdentifierExpr("__fact", Synthetic()), [
                    new MatchArm(pattern, null, new ExprStatement(selected, selected.Location), Synthetic()),
                    new MatchArm(new IdentifierExpr("_", Synthetic()), null, body, Synthetic())], Synthetic());
            }
            body = selected;
        }
        if (delegated is not null)
            body = new IfExpr(new CallExpr(new IdentifierExpr(delegated.Name, Synthetic()),
                [state, .. lent!.BoundParameters.Take(delegated.Params.Count - 1)
                    .Select(parameter => (AstNode)new IdentifierExpr(parameter.Name, Synthetic()))], Synthetic()), body, False(), Synthetic());
        var function = new FunctionDecl(FunctionKind.Pure, owner.Target[(module.Name.Length + 1)..], parameters,
            TypeRef.Simple("Boolean"), null, [], [], [], new Block(HostFields(), body, at), null, [], at);
        return new Projection(owner, function, keys, conditions, dependencies);
    }

    private static bool Portable(TransitionEntry entry, BoundModule hir)
    {
        foreach (var arrow in entry.Arrows)
        {
            var names = entry.Params.Select(parameter => parameter.Name)
                .Concat(TransitionPatterns.SourceBinders(arrow).Select(binder => binder.Name)).Append("self").ToArray();
            if (arrow.WithUpdates.Count != 0 || arrow.Guard is { } guard && !PortableCondition(guard, names)
                || arrow.Checks.Any(check => !PortableCondition(check.Condition, names) || !VariantValue(check.RejectsExpr))
                || arrow.TargetVariant is { } target && !VariantValue(target)
                    && !(target is IdentifierExpr identifier && names.Contains(identifier.Name, StringComparer.Ordinal))) return false;
        }
        return entry.OtherwiseRejects is null || VariantValue(entry.OtherwiseRejects);

        bool VariantValue(AstNode node) => node is IdentifierExpr or QualifiedIdentifierExpr
            && hir.SymbolOf(node) is BoundVariantSymbol;
    }

    private static bool PortableCondition(AstNode node, IReadOnlyCollection<string> names)
    {
        if (node is not (LiteralExpr or IdentifierExpr or BinaryExpr or UnaryExpr or IfExpr)
            || ModuleAnalysis.ReadsBeyond(node, names)) return false;
        return AstWalk.Children(node).All(child => PortableCondition(child, names));
    }
}
