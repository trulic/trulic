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
    internal sealed record Projection(TransitionOwners.Owner Owner, FunctionDecl Function,
        IReadOnlyDictionary<OutcomeKey, OutcomeKey> Keys,
        IReadOnlyDictionary<(SourceLocation, BranchSiteKind), AstNode> Conditions,
        IReadOnlyList<FunctionDecl> Dependencies)
    {
        internal OutcomeKey? Map(OutcomeKey key) => Keys.TryGetValue(key, out var mapped) ? mapped
            : key.Column > 0 ? key : null;
    }

    internal static IEnumerable<Projection> Build(BoundModule hir, IReadOnlyDictionary<string, ModuleDecl> modules)
    {
        foreach (var owner in TransitionOwners.Of(hir.Syntax))
            if (Build(hir, modules, owner) is { } projection) yield return projection;
    }

    private static Projection? Build(BoundModule hir, IReadOnlyDictionary<string, ModuleDecl> modules, TransitionOwners.Owner owner)
    {
        var module = hir.Syntax;
        var analysis = hir.Analysis;
        if (owner.Block.Capabilities.Count != 0) return null;
        var at = owner.Command?.Location ?? owner.Facts!.Location;
        var declaration = module.Declarations.First(decl => ReferenceEquals(owner.Block, decl switch
        {
            ShapeDecl shape => shape.Transitions,
            EntityDecl entity => entity.Transitions,
            UnionDecl union => union.Transitions,
            _ => null,
        }));
        var fields = declaration switch { ShapeDecl shape => shape.Fields, EntityDecl entity => entity.Fields, _ => [] };
        var stateType = TransitionFacts.FromStateType(owner.Host[(module.Name.Length + 1)..], fields, owner.Block);
        var keys = new Dictionary<OutcomeKey, OutcomeKey>();
        var conditions = new Dictionary<(SourceLocation, BranchSiteKind), AstNode>();
        var next = -100000;
        SourceLocation Synthetic() => new(at.Line, next--);
        AstNode False() => new LiteralExpr(LiteralKind.Boolean, "false", Synthetic());
        AstNode True() => new LiteralExpr(LiteralKind.Boolean, "true", Synthetic());
        AstNode Evaluate(IEnumerable<AstNode> nodes, AstNode result) =>
            new Block(nodes.Select(node => (AstNode)new LetStatement("__evaluated" + next--, null, node, node.Location)).ToList(), result, Synthetic());
        AstNode Selected(TransitionArrow arrow)
        {
            var values = new List<AstNode>();
            if (arrow.TargetVariant is { } target)
                values.Add(new LetStatement("__target" + next--, stateType,
                    stateType is null ? target : TransitionClaimFunctions.Qualify(target, stateType,
                        new HashSet<string>((owner.Command?.Params.Select(p => p.Name) ?? [])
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
        AstNode state = owner.Block.TargetField is { } field
            ? new MemberAccessExpr(self, field, Synthetic()) : self;
        var parameters = new List<ParamDecl>();
        var host = owner.Host[(module.Name.Length + 1)..];
        if (owner.Command?.IsCreation != true)
            parameters.Add(new ParamDecl("self", TypeRef.Simple(host), [], at));
        if (owner.Command is { } command) parameters.AddRange(command.Params);
        else parameters.Add(new ParamDecl("__fact", owner.Facts!.Union, [], at));

        // A guard, check or update reads a host field bare, as `Cap`, and the projection takes the host as
        // `self`: each field a parameter does not shadow is bound to the field of `self`, so the written node
        // reads the field in the encoder and in the typed IR alike.
        List<AstNode> HostFields() => owner.Command?.IsCreation == true ? [] : [.. fields
            .Where(field => parameters.All(parameter => !string.Equals(parameter.Name, field.Name, StringComparison.Ordinal)))
            .Select(field => (AstNode)new LetStatement(field.Name, null,
                new MemberAccessExpr(new IdentifierExpr("self", Synthetic()), field.Name, Synthetic()), Synthetic()))];

        var dependencies = new List<FunctionDecl>();
        FunctionDecl? delegated = null;
        if (owner.Command is { } decorated && decorated.Arrows.Any(arrow => arrow.Inherited))
        {
            if (TransitionOwnership.GovernedUnion(module, fields, owner.Block, modules) is not { } governed
                || governed.Union.TypeParams.Count != 0
                || TransitionDecoration.LentEntry(decorated, governed.Union) is not { } lent) return null;
            var sourceHir = hir.Declaring(governed.Module);
            if (governed.Module.Name != module.Name && !Portable(lent, sourceHir)) return null;
            var sourceOwner = new TransitionOwners.Owner(
                TransitionOwners.CommandTarget(governed.Module.Name + "." + governed.Union.Name, governed.Union.Transitions!, lent),
                governed.Module.Name + "." + governed.Union.Name, governed.Union.Transitions!, lent, null);
            if (Build(sourceHir, modules, sourceOwner) is not { } source) return null;
            delegated = source.Function with { Name = "__delegated_" + owner.Target };
            dependencies.Add(delegated);
        }

        AstNode fallback = False();
        if (owner.Command?.OtherwiseRejects is { } otherwise)
        {
            var marker = Synthetic();
            keys[OutcomeKey.At(marker, BranchSiteKind.If, 1)] =
                OutcomeKey.At(owner.Command.OtherwiseLocation ?? otherwise.Location, BranchSiteKind.Otherwise, 0);
            fallback = new IfExpr(True(), Evaluate([otherwise], False()), False(), marker);
            if (!owner.Command.IsCreation && !owner.Block.WholeRecord)
                fallback = new MatchExpr(state, [.. TransitionChains.OpenSources(owner.Command)
                    .Select(source => new MatchArm(new IdentifierExpr(source, Synthetic()), null,
                        new ExprStatement(fallback, fallback.Location), Synthetic())),
                    new MatchArm(new IdentifierExpr("_", Synthetic()), null, False(), Synthetic())], Synthetic());
        }
        var arrows = owner.Command is { } commandOwner
            ? owner.Arrows.Select(arrow => (Entry: commandOwner, Arrow: arrow)).ToList()
            : owner.Facts!.Facts.SelectMany(fact => fact.Arrows.Select(arrow => (Entry: fact, Arrow: arrow))).ToList();
        AstNode body = fallback;
        foreach (var (entry, arrow) in arrows.AsEnumerable().Reverse())
        {
            var selected = Selected(arrow);
            if (arrow.Guard is { } guard) conditions[(guard.Location, BranchSiteKind.Guard)] = guard;
            if (arrow.FromInit || owner.Block.WholeRecord || arrow.Inherited)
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
            if (owner.Facts is { } facts)
            {
                AstNode pattern = entry.HeadPattern ?? new QualifiedIdentifierExpr([facts.Union.Name, "Variants", entry.Name], Synthetic());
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
                [state, .. owner.Command!.Params.Take(delegated.Params.Count - 1)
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
