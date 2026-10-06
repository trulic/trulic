using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.CodeGen.TypeMappingPolicy;

namespace Trulic.Compiler.Analysis;

internal sealed record OrderabilityResult(bool IsOrderable, string? Reason)
{
    public static readonly OrderabilityResult Orderable = new(true, null);
}

internal static class Orderability
{
    public static OrderabilityResult Of(BoundType type, ModuleAnalysis analysis) =>
        Of(type, analysis, analysis.VariantInjectionScope(),
            new HashSet<string>(StringComparer.Ordinal), classifyArguments: false);

    private static OrderabilityResult Of(
        BoundType type,
        ModuleAnalysis analysis,
        VariantDomains.InjectionScope injectionScope,
        HashSet<string> visiting,
        bool classifyArguments)
    {
        if (type.Identity is BoundTypeIdentity.TypeParameter unresolvedParameter)
            return new(false, $"type parameter `{unresolvedParameter.Name}` has no ordering constraint");

        var resolved = analysis.ResolveBaseType(type)?.Base;
        if (resolved is null)
            return new(false, $"`{type.Type.Format()}` cannot be resolved");

        if (resolved.Identity is BoundTypeIdentity.BuiltIn builtIn)
        {
            return BuiltInOrderable(builtIn.Name)
                ? OrderabilityResult.Orderable
                : new(false, builtIn.Name == MapEntry.TypeName
                    ? "an entry is not orderable"
                    : $"`{builtIn.Name}` is not orderable");
        }

        var visitKey = VisitKey(resolved, analysis, injectionScope, classifyArguments);
        if (!visiting.Add(visitKey))
            return OrderabilityResult.Orderable;

        var declaration = analysis.DeclarationOf(resolved);
        if (declaration is null)
            return new(false, $"`{resolved.Type.Format()}` cannot be resolved");

        OrderabilityResult result;
        switch (declaration.Declaration)
        {
            case ShapeDecl shape:
                result = Fields(
                    shape.Fields, shape.TypeParams, "field", resolved,
                    analysis, injectionScope, visiting, classifyArguments);
                break;
            case UnionDecl:
            case ErrorDecl:
                var domain = analysis.VariantDomainOf(resolved, injectionScope);
                result = domain is null
                    ? new(false, $"`{resolved.Type.Format()}` has no variant domain")
                    : Variants(
                        domain.EffectiveVariants, domain.TypeParameters,
                        resolved, analysis, injectionScope, visiting, classifyArguments);
                break;
            case EnumDecl:
                // Ordinal comparison over enum members is deferred (#353): no
                // order is defined between a declaration's position and its
                // discriminant yet, so no ordering is claimed.
                result = new(false, $"enum `{resolved.Type.Format()}` is not orderable");
                break;
            case EntityDecl:
                result = new(false, $"entity `{resolved.Type.Format()}` is not orderable");
                break;
            case TraitDecl:
                result = new(false, $"trait `{resolved.Type.Format()}` is not orderable");
                break;
            default:
                result = new(false, $"`{resolved.Type.Format()}` is not orderable");
                break;
        }

        visiting.Remove(visitKey);
        return result;
    }

    private static string VisitKey(
        BoundType type,
        ModuleAnalysis analysis,
        VariantDomains.InjectionScope injectionScope,
        bool classifyArguments)
    {
        // Recursive generic spellings can grow forever, while orderability only
        // changes when an argument's eligibility changes. The identity guard
        // bounds the subsidiary classification that computes those states.
        var arguments = classifyArguments
            ? type.TypeArguments.Select(argument => argument.Identity.ToString())
            : type.TypeArguments.Select(argument =>
                Of(argument, analysis, injectionScope,
                    new HashSet<string>(StringComparer.Ordinal), classifyArguments: true).IsOrderable
                    ? "orderable"
                    : "unorderable");
        return $"{type.Identity}|{string.Join(",", arguments)}";
    }

    private static OrderabilityResult Variants(
        IReadOnlyList<UnionVariant> variants,
        IReadOnlyList<string> typeParameters,
        BoundType owner,
        ModuleAnalysis analysis,
        VariantDomains.InjectionScope injectionScope,
        HashSet<string> visiting,
        bool classifyArguments)
    {
        foreach (var variant in variants)
        {
            var result = Fields(
                variant.Fields, typeParameters, $"variant `{variant.Name}` field", owner,
                analysis, injectionScope, visiting, classifyArguments);
            if (!result.IsOrderable) return result;
        }
        return OrderabilityResult.Orderable;
    }

    private static OrderabilityResult Fields(
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<string> typeParameters,
        string label,
        BoundType owner,
        ModuleAnalysis analysis,
        VariantDomains.InjectionScope injectionScope,
        HashSet<string> visiting,
        bool classifyArguments)
    {
        var substitutions = typeParameters
            .Select((name, index) => (name, type: index < owner.TypeArguments.Count
                ? owner.TypeArguments[index]
                : null))
            .ToDictionary(pair => pair.name, pair => pair.type, StringComparer.Ordinal);
        foreach (var field in fields)
        {
            var bound = analysis.BindType(field.Type);
            if (bound is null)
                return new(false, $"{label} `{field.Name}` has unresolved type `{field.Type.Format()}`");
            bound = Substitute(bound, substitutions);
            var result = Of(bound, analysis, injectionScope, visiting, classifyArguments);
            if (!result.IsOrderable)
                return new(false, $"{label} `{field.Name}` has type `{bound.Type.Format()}`, and {result.Reason}");
        }
        return OrderabilityResult.Orderable;
    }

    private static BoundType Substitute(
        BoundType type, IReadOnlyDictionary<string, BoundType?> substitutions)
    {
        if (type.Identity is BoundTypeIdentity.TypeParameter parameter
            && substitutions.TryGetValue(parameter.Name, out var replacement)
            && replacement is not null)
            return replacement;
        if (type.TypeArguments.Count == 0) return type;
        var arguments = type.TypeArguments.Select(argument => Substitute(argument, substitutions)).ToList();
        return type with
        {
            Type = new TypeRef(type.Type.Name, arguments.Select(argument => argument.Type).ToList(), type.Type.Location),
            TypeArguments = arguments,
        };
    }

    private static bool BuiltInOrderable(string name) =>
        TypeMappingPolicyFunctions.IsOrderable(name);
}

internal static class OrderabilityAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        var injectionScope = analysis.VariantInjectionScope();
        CheckMapTypes(module, analysis, injectionScope, diagnostics);
        CheckSorts(module, analysis, diagnostics);
        CheckRelations(module, analysis, diagnostics);
        return diagnostics;
    }

    internal static void CheckRelation(
        BinaryExpr comparison,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        if (!ExpressionTypes.IsOrderingOperator(comparison.Operator)) return;
        var types = new Dictionary<string, TypeRef>();
        var (leftBound, rightBound) = OptionOrdering.OperandTypes(
            comparison.Left, comparison.Right,
            node => ExpressionTypes.ResolveDeclaredTypeRef(node, scope, types, analysis) is { } declared
                ? analysis.BindType(declared)
                : null,
            analysis);
        if (Refusal(comparison, leftBound, rightBound, analysis) is { } refusal)
            diagnostics.Add(refusal);
    }

    /// <summary>
    /// The <c>TRULIC2126</c> refusal of an ordering over the two operand
    /// types, or null when the ordering is defined or an operand has no type.
    /// Two scalars order. An <c>Option</c> orders by <see cref="OptionOrdering"/>.
    /// </summary>
    private static Diagnostic? Refusal(
        BinaryExpr comparison, BoundType? left, BoundType? right, ModuleAnalysis analysis)
    {
        if (left is null || right is null) return null;
        if (OptionOrdering.IsOption(left, analysis) || OptionOrdering.IsOption(right, analysis))
        {
            return OptionOrdering.Refusal(left, right, analysis) is { } reason
                ? Diagnostic(
                    DiagnosticCodes.NonScalarRelationalOperand,
                    $"`{comparison.Operator}` orders two `Option` values only when they hold one payload "
                    + $"type that orders. {ScalarSlotFit.Capitalised(MapEntry.Spell(left))} and "
                    + $"{MapEntry.Spell(right)} do not: {reason}.",
                    comparison)
                : null;
        }
        if (IsScalar(left, analysis) && IsScalar(right, analysis)) return null;
        return Diagnostic(
            DiagnosticCodes.NonScalarRelationalOperand,
            $"`{comparison.Operator}` requires scalar operands. "
            + $"{ScalarSlotFit.Capitalised(MapEntry.Spell(left))} and {MapEntry.Spell(right)} are not a scalar pair.",
            comparison);
    }

    private static void CheckMapTypes(
        ModuleDecl module,
        ModuleAnalysis analysis,
        VariantDomains.InjectionScope injectionScope,
        List<Diagnostic> diagnostics)
    {
        foreach (var type in DeclaredTypes(module, injectionScope))
        foreach (var nested in SelfAndArguments(type))
            Check(nested);

        foreach (var root in ExpressionRootEnumerator.EmittedRoots(module))
        foreach (var site in BoundSites.Collect(root, analysis, node => node is ConstructExpr))
        foreach (var nested in SelfAndArguments(((ConstructExpr)site.Node).Type))
            Check(nested);

        void Check(TypeRef nested)
        {
            if (nested.Name != "Map" || nested.TypeArgs.Count != 2) return;
            var key = analysis.BindType(nested.TypeArgs[0]);
            if (key is null) return;
            var result = Orderability.Of(key, analysis);
            if (result.IsOrderable) return;
            diagnostics.Add(Diagnostic(
                DiagnosticCodes.UnorderableKey,
                $"Map key `{nested.TypeArgs[0].Format()}` is not orderable: {result.Reason}.",
                nested.TypeArgs[0]));
        }
    }

    private static void CheckSorts(
        ModuleDecl module, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        foreach (var root in ExpressionRootEnumerator.EmittedRoots(module))
        foreach (var site in BoundSites.CollectMemberOperations(root, analysis, node => node is CallExpr))
        {
            var attempt = IntrinsicOperations.Resolve(site, analysis);
            // `min` and `max` order their key as `sort` does (#750), so the
            // same rule judges it.
            if (attempt?.Member.MemberName is not ("sort" or "min" or "max") || attempt.Arguments.Count != 1
                || attempt.Arguments[0] is not LambdaExpr selector
                || attempt.ResolvedCollectionReceiver?.Element is not { } element
                || ExpressionTypes.CollectionLambdaResult(selector, element, site, analysis) is not { } key)
                continue;
            var result = Orderability.Of(key, analysis);
            if (result.IsOrderable) continue;
            var label = attempt.Member.MemberName == "sort" ? "sort key" : $"`{attempt.Member.MemberName}` key";
            diagnostics.Add(Diagnostic(
                DiagnosticCodes.UnorderableKey,
                MapEntry.Describe(key) is { } entry
                    ? $"The {label} is {entry}, and {result.Reason}."
                    : attempt.Member.MemberName == "sort"
                        ? $"Sort key `{key.Type.Format()}` is not orderable: {result.Reason}."
                        : $"{label} `{key.Type.Format()}` is not orderable: {result.Reason}.",
                selector));
        }
    }

    private static void CheckRelations(
        ModuleDecl module, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
        foreach (var site in BoundSites.Collect(root, analysis,
                     node => node is BinaryExpr binary && ExpressionTypes.IsOrderingOperator(binary.Operator)))
        {
            var comparison = (BinaryExpr)site.Node;
            var (left, right) = OptionOrdering.OperandTypes(
                comparison.Left, comparison.Right,
                node => ExpressionTypes.ResolveBoundType(
                    node, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders),
                analysis);
            if (Refusal(comparison, left, right, analysis) is { } refusal)
                diagnostics.Add(refusal);
        }
    }

    private static bool IsScalar(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn builtIn
        && !ExpressionTypes.IsAggregateBuiltIn(type, analysis)
        && builtIn.Name != "ExternFault";

    private static Diagnostic Diagnostic(string code, string message, AstNode node) =>
        new(code, message, DiagnosticSeverity.Error, node.Location)
        {
            Length = node.End is { } end && end.Line == node.Location.Line
                ? Math.Max(1, end.Column - node.Location.Column)
                : 1,
        };

    private static IEnumerable<TypeRef> SelfAndArguments(TypeRef type)
    {
        yield return type;
        foreach (var argument in type.TypeArgs)
        foreach (var nested in SelfAndArguments(argument))
            yield return nested;
    }

    private static IEnumerable<TypeRef> DeclaredTypes(
        ModuleDecl module, VariantDomains.InjectionScope injectionScope)
    {
        foreach (var declaration in module.Declarations)
        {
            switch (declaration)
            {
                case TypeAliasDecl alias:
                    yield return alias.BaseType;
                    if (alias.RejectsType is not null) yield return alias.RejectsType;
                    break;
                case ShapeDecl shape:
                    foreach (var type in ShapeTypes(shape.Fields, shape.TraitImpls, shape.Transitions)) yield return type;
                    break;
                case EntityDecl entity:
                    foreach (var type in ShapeTypes(entity.Fields, entity.TraitImpls, entity.Transitions)) yield return type;
                    break;
                case UnionDecl union:
                    foreach (var field in VariantDomains.DomainOf(module.Name, union, injectionScope)!
                                 .EffectiveVariants.SelectMany(variant => variant.Fields))
                        yield return field.Type;
                    break;
                case ErrorDecl error:
                    foreach (var field in VariantDomains.DomainOf(module.Name, error, injectionScope)!
                                 .EffectiveVariants.SelectMany(variant => variant.Fields))
                        yield return field.Type;
                    break;
                case TraitDecl trait:
                    foreach (var field in trait.Fields) yield return field.Type;
                    break;
                case TagDecl tag:
                    foreach (var field in tag.Fields) yield return field.Type;
                    break;
                case FunctionDecl function:
                    foreach (var parameter in function.Params) yield return parameter.Type;
                    yield return function.ReturnType;
                    if (function.Rejects is not null) yield return function.Rejects;
                    foreach (var binding in function.ProofBlocks.SelectMany(block => block.Bindings)
                                 .Concat(function.ConjectureBlocks.SelectMany(block => block.Bindings)))
                        if (binding.Type is not null) yield return binding.Type;
                    break;
                case ProjectionDecl projection:
                    yield return projection.EventUnion;
                    if (projection.Rejects is not null) yield return projection.Rejects;
                    break;
            }
        }
    }

    private static IEnumerable<TypeRef> ShapeTypes(
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<TypeRef> traits,
        TransitionsBlock? transitions)
    {
        foreach (var field in fields) yield return field.Type;
        foreach (var trait in traits) yield return trait;
        if (transitions is null) yield break;
        foreach (var parameter in transitions.Entries.SelectMany(entry => entry.Params))
            yield return parameter.Type;
    }
}
