using Trulic.Compiler.Analysis;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Hir;

internal sealed record StructuralFold(BoundType Input, BoundType Result, string? Shape, IReadOnlyDictionary<string, StructuralFold.Child[]> Children)
{
    internal enum Route { Direct, List, Option }
    internal sealed record Child(string Field, int Index, BoundType Type, Route Route);

    internal static FunctionDeclarationSyntax? Owner(MatchExpressionSyntax match)
    {
        for (var node = match.Node.Parent; node is not null; node = node.Parent)
        {
            if (node.Kind == SyntaxKind.LambdaExpression) return null;
            if (node.Kind == SyntaxKind.FunctionDeclaration) return SyntaxView.Of(node) as FunctionDeclarationSyntax;
        }
        return null;
    }

    internal static Route? RouteOf(BoundType field, BoundType input, bool openDeclaration = false)
    {
        bool Same(BoundType type) => openDeclaration ? type.Identity == input.Identity : ModuleAnalysis.SameType(type, input);
        if (Same(field)) return Route.Direct;
        if (field is not { Identity: BoundTypeIdentity.BuiltIn builtin, TypeArguments: [var held] }
            || !Same(held)) return null;
        return builtin.Name switch { "List" => Route.List, "Option" => Route.Option, _ => null };
    }

    internal IEnumerable<(BoundBinderPattern Binder, Route Route)> ChildBindings(BoundPattern pattern)
    {
        foreach (var binder in pattern.Descendants().OfType<BoundBinderPattern>())
            if (binder.Slot is { } slot && RouteOf(slot, Input) is { } route)
                yield return (binder, route);
    }

    /// <summary>Follows just the child fields of constructors. A computed subtree can contain any case, so
    /// its case is unknown and the expression that supplies it determines its structure.</summary>
    internal IEnumerable<(BoundExpr Value, string? Case)> InputNodes(BoundModule module, BoundExpr subject)
    {
        var seen = new HashSet<SyntaxNode>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        var pending = new Stack<BoundExpr>();
        pending.Push(subject);
        while (pending.Count > 0)
        {
            var value = HirBinder.UnwrapConversions(pending.Pop());
            if (!seen.Add(value.Syntax)) continue;
            switch (value)
            {
                case BoundLocalReference { Symbol: BoundLocalSymbol local } when module.Node(local.Declaration) is BoundLet let:
                    pending.Push(let.Value);
                    continue;
                case BoundList list:
                    foreach (var element in list.Elements) pending.Push(element);
                    continue;
                case BoundSome some:
                    pending.Push(some.Value);
                    continue;
                case BoundNone:
                    continue;
            }
            var name = value switch
            {
                BoundCall { Target: BoundVariantSymbol variant } => variant.Name,
                BoundRecord record => Shape ?? record.Written.CaseName,
                BoundVariantReference { Symbol: BoundVariantSymbol variant } => variant.Name,
                _ => null,
            };
            if (name is null || !Children.TryGetValue(name, out var children))
            {
                yield return (value, null);
                continue;
            }
            yield return (value, name);
            foreach (var child in children)
            {
                var next = value switch
                {
                    BoundCall call when child.Index < call.Arguments.Length => call.Arguments[child.Index],
                    BoundRecord record => record.Fields.FirstOrDefault(f => f.Path is [var field] && field == child.Field)?.Value,
                    _ => null,
                };
                if (next is null) yield return (value, null);
                else pending.Push(next);
            }
        }
    }

    internal static BoundType Project(BoundType field, BoundType input, BoundType result, ModuleAnalysis analysis) =>
        RouteOf(field, input) switch
        {
            Route.Direct => result,
            Route.List or Route.Option => analysis.BuiltInType(field.Name.Head, [result], field.Location),
            _ => field,
        };

    internal static StructuralFold? Bind(MatchExpressionSyntax match, BoundType? input, ModuleAnalysis analysis,
        Action<SyntaxView, string> report)
    {
        if (Owner(match) is not { FunctionKind: FunctionKind.Pure, ReturnType: { } written }
            || analysis.BindType(written) is not { } result)
        {
            report(match, "Use `return fold` in a pure function with a declared result type.");
            return null;
        }
        if (input is null) return null;
        if (analysis.ResolveBaseType(input) is { AliasHops: > 0 } alias)
        {
            report(match, $"A fold needs the recursive type itself. Use `{alias.Base.Name.Format()}` instead of its alias `{input.Name.Format()}`.");
            return null;
        }
        if (analysis.DeclarationOf(input) is not { Kind: TypeDeclarationKind.Shape or TypeDeclarationKind.Union, TypeCaseCount: 0 } owner)
        {
            report(match, $"A fold needs a recursive shape or a union with named cases. The input has type `{input.Name.Format()}`.");
            return null;
        }
        var cases = Fields(input, owner, analysis);
        var children = new Dictionary<string, Child[]>(StringComparer.Ordinal);
        foreach (var item in cases)
        {
            var fields = new List<Child>();
            for (var i = 0; i < item.Payload.Count; i++)
            {
                var (member, type) = item.Payload[i];
                if (RouteOf(type, input) is { } route)
                    fields.Add(new Child(member!, i, type, route));
                else if (ReachesInput(type, input, analysis))
                {
                    report(match, $"The fold reaches `{owner.Name}` through `{item.Name}.{member}`. Use the same type directly or inside one List or Option.");
                    return null;
                }
            }
            children[item.Name] = [.. fields];
        }
        if (!children.Values.Any(fields => fields.Length > 0) || children.Values.All(fields => fields.Any(f => f.Route == Route.Direct)))
        {
            report(match, $"A fold needs a recursive type with a finite leaf. Check the fields of `{owner.Name}`.");
            return null;
        }

        var shape = owner.IsRecord ? owner.Name : null;
        var missing = new HashSet<string>(children.Keys, StringComparer.Ordinal);
        foreach (var arm in match.Arms)
        {
            var name = shape is not null && arm.Pattern is RecordPatternSyntax { Type: not null }
                ? shape
                : MatchArmSubsumption.VariantName(arm.Pattern);
            if (name is null || !missing.Remove(name) || arm.Pattern is BoundCasePatternSyntax
                || !MatchArmSubsumption.IsTotalVariantPattern(arm.Pattern) || arm.Guard is not null)
                report(arm, $"Write one unguarded fold arm per case of `{owner.Name}`. Use a name or `_` for each field.");
            if (arm.Body is not ExpressionStatementSyntax)
                report(arm, "A fold arm must give a value. Check the input before the fold or return a decision as a value.");
        }
        if (missing.Count > 0)
            report(match, $"The fold over `{owner.Name}` needs an arm for {string.Join(", ", missing)}.");
        return new StructuralFold(input, result, shape, children);
    }

    private static List<CheckCarriers.UnionCaseWalk> Fields(BoundType type, BoundTypeDeclaration owner, ModuleAnalysis analysis)
    {
        if (!owner.IsRecord) return CheckCarriers.CasesOf(type, owner, analysis);
        var fields = new List<(string? Member, BoundType Type)>();
        foreach (var name in owner.FieldNames)
            if (analysis.MemberTypeOf(type, name) is { } field)
                fields.Add((name, field));
        return [new(owner.Name, false, fields)];
    }

    private static bool ReachesInput(BoundType root, BoundType input, ModuleAnalysis analysis)
    {
        var pending = new Stack<BoundType>();
        var seen = new HashSet<BoundTypeIdentity>();
        pending.Push(root);
        while (pending.Count != 0)
        {
            var type = pending.Pop();
            if (type.Identity == input.Identity) return true;
            foreach (var arg in type.TypeArguments) pending.Push(arg);
            if (!seen.Add(type.Identity)) continue;
            if (analysis.ResolveBaseType(type) is { AliasHops: > 0 } resolved)
                pending.Push(resolved.Base);
            else if (analysis.DeclarationOf(type) is { Kind: TypeDeclarationKind.Shape or TypeDeclarationKind.Entity or TypeDeclarationKind.Union } owner)
                foreach (var item in Fields(type, owner, analysis))
                    foreach (var field in item.Payload) pending.Push(field.Type);
        }
        return false;
    }
}
