using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

internal readonly record struct ExpressionRoot(
    AstNode Node,
    IReadOnlyDictionary<string, string> Scope,
    IReadOnlyDictionary<string, TypeRef>? Types = null,
    TypeRef? PredicateSubject = null)
{
    public bool Expectation { get; init; }

    public bool RejectsRowInput { get; init; }

    public bool PayloadOnly { get; init; }

    public HashSet<string>? HostFields { get; init; }

    public bool SecondaryOverload { get; init; }
}

[System.Flags]
internal enum RootFilter
{
    None = 0,

    ValueReferencesOnly = 1,

    Emitted = 2,
}

internal static class ExpressionRootEnumerator
{
    private static readonly IReadOnlyDictionary<string, string> EmptyScope =
        new Dictionary<string, string>(0, StringComparer.Ordinal);

    public static IEnumerable<ExpressionRoot> Enumerate(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? modules = null, TransitionFold? fold = null) =>
        Roots(module, RootFilter.None, modules, fold);

    internal static IEnumerable<AstNode> WrittenNodes(ModuleDecl module)
    {
        foreach (var root in Enumerate(module))
            yield return root.Node;
        foreach (var declaration in module.Declarations)
            if (TransitionOwnership.BlockOf(declaration) is { } block)
                foreach (var entry in block.Entries)
                    if (entry.Clauses is { } clauses)
                        foreach (var node in ArrowNodes(clauses))
                            yield return node;
    }

    internal static IEnumerable<AstNode> ArrowNodes(TransitionArrow arrow)
    {
        if (arrow.Guard is { } guard) yield return guard;
        if (arrow.TargetVariant is { } target) yield return target;
        foreach (var check in arrow.Checks)
        {
            yield return check.Condition;
            yield return check.RejectsExpr;
        }
        foreach (var update in arrow.WithUpdates)
            yield return update.Value;
    }

    public static IEnumerable<ExpressionRoot> EmittedRoots(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? modules = null, TransitionFold? fold = null) =>
        Roots(module, RootFilter.Emitted, modules, fold);

    internal static IEnumerable<ExpressionRoot> EmittedSpecificationRoots(AstNode decl) =>
        SpecificationRoots(decl, RootFilter.Emitted);

    internal static IEnumerable<ExpressionRoot> ExampleValueRoots(AstNode decl) => ExampleRoots(decl);

    private const int PerModule = 8;

    private sealed class RootCacheEntry(ModuleDecl[] modules, RootFilter filter, ExpressionRoot[] roots)
    {
        public ModuleDecl[] Modules { get; } = modules;
        public RootFilter Filter { get; } = filter;
        public ExpressionRoot[] Roots { get; } = roots;
    }

    private static readonly ConditionalWeakTable<ModuleDecl, List<RootCacheEntry>> RootsCache = new();

    private static ExpressionRoot[] Roots(
        ModuleDecl module, RootFilter filter, IReadOnlyList<ModuleDecl>? modules, TransitionFold? fold = null)
    {
        var skipCache = ReferenceEquals(fold, TransitionFold.WithoutFold);
        var entries = skipCache ? null : RootsCache.GetOrCreateValue(module);
        if (entries is not null)
        {
            lock (entries)
            {
                for (var i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i];
                    if (entry.Filter == filter && SameModules(entry.Modules, modules))
                    {
                        if (i > 0)
                        {
                            entries.RemoveAt(i);
                            entries.Insert(0, entry);
                        }
                        return entry.Roots;
                    }
                }
            }
        }

        var resolvedFold = fold ?? TransitionDecoration.Fold(modules is { Count: > 0 } ? modules : [module]);
        var list = new List<ExpressionRoot>();
        foreach (var root in CodeRootEnumerator.Enumerate(module, modules, fold: resolvedFold))
            list.Add(new ExpressionRoot(root.Node, root.Scope, root.Types)
            {
                HostFields = root.HostFields,
                SecondaryOverload = root.SecondaryOverload,
            });
        foreach (var root in NonExecutableRoots(module, filter, resolvedFold))
            list.Add(root);
        var roots = list.ToArray();
        if (entries is not null)
        {
            var key = modules is null || modules.Count == 0 ? Array.Empty<ModuleDecl>() : modules.ToArray();
            lock (entries)
            {
                for (var i = 0; i < entries.Count; i++)
                    if (entries[i].Filter == filter && SameModules(entries[i].Modules, modules))
                        return entries[i].Roots;
                entries.Insert(0, new RootCacheEntry(key, filter, roots));
                if (entries.Count > PerModule)
                    entries.RemoveRange(PerModule, entries.Count - PerModule);
            }
        }
        return roots;
    }

    private static bool SameModules(ModuleDecl[] cached, IReadOnlyList<ModuleDecl>? modules)
    {
        var count = modules?.Count ?? 0;
        if (cached.Length != count) return false;
        for (var i = 0; i < count; i++)
            if (!ReferenceEquals(cached[i], modules![i]))
                return false;
        return true;
    }

    public static IEnumerable<ExpressionRoot> EmittedNonExecutableValueRoots(ModuleDecl module) =>
        NonExecutableRoots(module, RootFilter.Emitted | RootFilter.ValueReferencesOnly);

    public static IEnumerable<ExpressionRoot> ClaimValueRoots(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
            foreach (var root in ClaimRootsOf(decl, RootFilter.ValueReferencesOnly))
                yield return root;
    }

    public static IEnumerable<ExpressionRoot> ClaimRoots(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
            foreach (var root in ClaimRootsOf(decl, RootFilter.None))
                yield return root;
    }

    private static IEnumerable<ExpressionRoot> ClaimRootsOf(
        AstNode decl, RootFilter filter, TransitionFold.Decoration? decoration = null)
    {
        if (decl is FunctionDecl fn)
        {
            foreach (var block in fn.ForallBlocks)
                foreach (var root in QuantifiedRoots(block.Bindings, block.Where, block.Assertions, fn, filter))
                    yield return root;
            yield break;
        }
        if (decoration is { Refused: true }) yield break;
        var (transitions, host) = decl switch
        {
            ShapeDecl s => (s.Transitions, TypeRef.Simple(s.Name, s.Location)),
            EntityDecl e => (e.Transitions, TypeRef.Simple(e.Name, e.Location)),
            UnionDecl u => (u.Transitions, TypeRef.Simple(u.Name, u.Location)),
            _ => (null, null),
        };
        if (transitions is null || host is null) yield break;
        foreach (var block in transitions.ForallBlocks)
        {
            var (scope, types) = TransitionClaims.Scope(block, transitions, host, decoration);
            if (block.Where is not null)
                yield return new ExpressionRoot(block.Where, scope, types);
            foreach (var root in AssertionRoots(
                block.Assertions, scope, filter, transitionRows: true, types, predicateSubject: host))
                yield return root;
        }
    }

    private static IEnumerable<ExpressionRoot> NonExecutableRoots(
        ModuleDecl module, RootFilter filter, TransitionFold? fold = null)
    {
        foreach (var decl in module.Declarations)
        {
            var decoration = fold?.Of(decl);
            foreach (var root in SpecificationRoots(decl, filter, decoration))
                yield return root;
            foreach (var root in ExampleRoots(decl))
                yield return root;
            foreach (var root in TagArgumentRoots(decl, decoration))
                yield return root;
        }
    }

    public static IEnumerable<ExpressionRoot> RootsOf(VerifyAssertion assertion) => RootsOf(assertion, transitionRows: false);

    public static IEnumerable<ExpressionRoot> RootsOf(VerifyAssertion assertion, bool transitionRows) =>
        AssertionRoots(new[] { assertion }, EmptyScope, RootFilter.None, transitionRows);

    private static IEnumerable<ExpressionRoot> SpecificationRoots(
        AstNode decl, RootFilter filter, TransitionFold.Decoration? decoration = null)
    {
        switch (decl)
        {
            case TypeAliasDecl alias:
                foreach (var block in alias.VerifyBlocks)
                    foreach (var root in AssertionRoots(
                        block.Assertions, EmptyScope, filter, transitionRows: false,
                        predicateSubject: TypeRef.Simple(alias.Name, alias.Location)))
                        yield return root;
                break;

            case FunctionDecl fn:
                foreach (var block in fn.VerifyBlocks)
                    foreach (var root in AssertionRoots(
                        block.Assertions, EmptyScope, filter, transitionRows: false,
                        predicateSubject: ExternContracts.GetSuccessType(fn)))
                        yield return root;
                if (!filter.HasFlag(RootFilter.Emitted))
                    foreach (var root in ClaimRootsOf(fn, filter))
                        yield return root;
                break;

            case ShapeDecl shape:
                if (decoration is not { Refused: true })
                {
                    foreach (var root in TransitionVerifyRoots(
                                 shape.Transitions, filter, TypeRef.Simple(shape.Name, shape.Location)))
                        yield return root;
                    if (!filter.HasFlag(RootFilter.Emitted))
                        foreach (var root in ClaimRootsOf(shape, filter, decoration))
                            yield return root;
                }
                break;

            case EntityDecl entity:
                if (decoration is not { Refused: true })
                {
                    foreach (var root in TransitionVerifyRoots(
                                 entity.Transitions, filter, TypeRef.Simple(entity.Name, entity.Location)))
                        yield return root;
                    if (!filter.HasFlag(RootFilter.Emitted))
                        foreach (var root in ClaimRootsOf(entity, filter, decoration))
                            yield return root;
                }
                break;

            case UnionDecl union:
                foreach (var root in TransitionVerifyRoots(
                             union.Transitions, filter, TypeRef.Simple(union.Name, union.Location)))
                    yield return root;
                if (!filter.HasFlag(RootFilter.Emitted))
                    foreach (var root in ClaimRootsOf(union, filter))
                        yield return root;
                break;
        }
    }

    private static IEnumerable<ExpressionRoot> ExampleRoots(AstNode decl)
    {
        var examples = decl switch
        {
            ShapeDecl shape => shape.Examples,
            EntityDecl entity => entity.Examples,
            _ => null,
        };
        if (examples is null) yield break;

        foreach (var example in examples)
            foreach (var assignment in example.Assignments)
                yield return new ExpressionRoot(assignment.Value, EmptyScope);
    }

    private static IEnumerable<ExpressionRoot> TagArgumentRoots(AstNode decl, TransitionFold.Decoration? decoration = null)
    {
        switch (decl)
        {
            case ShapeDecl shape:
                foreach (var root in FieldTagRoots(shape.Fields)) yield return root;
                if (decoration is not { Refused: true })
                    foreach (var root in TransitionParamTagRoots(shape.Transitions)) yield return root;
                break;

            case EntityDecl entity:
                foreach (var root in FieldTagRoots(entity.Fields)) yield return root;
                if (decoration is not { Refused: true })
                    foreach (var root in TransitionParamTagRoots(entity.Transitions)) yield return root;
                break;

            case UnionDecl union:
                foreach (var root in TransitionParamTagRoots(union.Transitions)) yield return root;
                break;

            case FunctionDecl fn:
                foreach (var param in fn.Params)
                    foreach (var root in TagRoots(param.Tags))
                        yield return root;
                break;
        }
    }

    private static IEnumerable<ExpressionRoot> FieldTagRoots(IReadOnlyList<FieldDecl> fields)
    {
        foreach (var field in fields)
            foreach (var root in TagRoots(field.Tags))
                yield return root;
    }

    private static IEnumerable<ExpressionRoot> TransitionParamTagRoots(TransitionsBlock? transitions)
    {
        if (transitions is null) yield break;
        foreach (var entry in transitions.Entries)
            foreach (var param in entry.Params)
                foreach (var root in TagRoots(param.Tags))
                    yield return root;
    }

    private static IEnumerable<ExpressionRoot> TagRoots(
        IReadOnlyList<TagApplication> tags,
        IReadOnlyDictionary<string, string>? scope = null,
        IReadOnlyDictionary<string, TypeRef>? types = null)
    {
        foreach (var tag in tags)
            foreach (var arg in tag.Args)
                yield return new ExpressionRoot(arg.Value, scope ?? EmptyScope, types);
    }

    private static IEnumerable<ExpressionRoot> TransitionVerifyRoots(
        TransitionsBlock? transitions, RootFilter filter, TypeRef predicateSubject)
    {
        if (transitions is null) yield break;
        Func<VerifyAssertion, AstNode, bool>? withheld = transitions.WholeRecord
            ? (assertion, input) => ReferenceEquals(input, TransitionFacts.FromStateOf(assertion))
            : null;
        foreach (var block in transitions.VerifyBlocks)
            foreach (var root in AssertionRoots(
                block.Assertions, EmptyScope, filter, transitionRows: true,
                predicateSubject: predicateSubject, withheld: withheld))
                yield return root;
    }

    private static IEnumerable<ExpressionRoot> QuantifiedRoots(
        IReadOnlyList<ForallBinding> bindings, AstNode? where, IReadOnlyList<VerifyAssertion> assertions,
        FunctionDecl owner, RootFilter filter)
    {
        var (scope, types) = ClaimScope(bindings, owner);

        if (where is not null)
            yield return new ExpressionRoot(where, scope, types);
        foreach (var root in AssertionRoots(
                     assertions, scope, filter, transitionRows: false, types,
                     predicateSubject: ExternContracts.GetSuccessType(owner)))
            yield return root;
    }

    internal static (Dictionary<string, string> Scope, Dictionary<string, TypeRef> Types) ClaimScope(
        IReadOnlyList<ForallBinding> bindings, FunctionDecl owner)
    {
        var scope = new Dictionary<string, string>(StringComparer.Ordinal);
        var types = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        foreach (var binding in bindings)
        {
            var declaredType = ForallBindingTypes.BeforeTyping(binding, owner);
            var declared = declaredType?.Name;
            scope[binding.Name] = declared ?? "";
            if (declaredType is not null) types[binding.Name] = declaredType;
            else types.Remove(binding.Name);
        }
        return (scope, types);
    }

    internal static IEnumerable<ExpressionRoot> FunctionClaimValueRoots(
        ForallBlock block, FunctionDecl owner) =>
        QuantifiedRoots(block.Bindings, block.Where, block.Assertions, owner, RootFilter.ValueReferencesOnly);

    internal static IEnumerable<ExpressionRoot> TransitionClaimValueRoots(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            if (decl is FunctionDecl) continue;
            foreach (var root in ClaimRootsOf(decl, RootFilter.ValueReferencesOnly))
                yield return root;
        }
    }

    private static IEnumerable<ExpressionRoot> AssertionRoots(
        IReadOnlyList<VerifyAssertion> assertions, IReadOnlyDictionary<string, string> scope,
        RootFilter filter, bool transitionRows,
        IReadOnlyDictionary<string, TypeRef>? types = null,
        TypeRef? predicateSubject = null,
        Func<VerifyAssertion, AstNode, bool>? withheld = null)
    {
        var valueReferencesOnly = filter.HasFlag(RootFilter.ValueReferencesOnly);
        foreach (var assertion in assertions)
        {
            var synthesizedHead = transitionRows && valueReferencesOnly
                ? assertion.TransitionHead()
                : null;
            var rejectsRow = assertion.Expected.RejectsValue is not null;
            foreach (var input in assertion.Inputs)
            {
                if (synthesizedHead is not null && ReferenceEquals(input, synthesizedHead))
                {
                    foreach (var argument in synthesizedHead.Arguments)
                        yield return new ExpressionRoot(argument, scope, types) { RejectsRowInput = rejectsRow };
                    continue;
                }
                if (withheld?.Invoke(assertion, input) == true)
                    continue;
                yield return new ExpressionRoot(input, scope, types)
                {
                    RejectsRowInput = rejectsRow,
                    PayloadOnly = transitionRows && ReferenceEquals(input, assertion.TransitionHead()),
                };
            }

            var expected = assertion.Expected;
            if (expected.EqualityValue is not null)
                yield return new ExpressionRoot(expected.EqualityValue, scope, types) { Expectation = true };
            if (expected.RejectsValue is not null && !valueReferencesOnly)
                yield return new ExpressionRoot(expected.RejectsValue, scope, types) { Expectation = true, PayloadOnly = true };
            if (expected.EmitsValues is not null)
                foreach (var emitted in expected.EmitsValues)
                    yield return new ExpressionRoot(emitted, scope, types) { Expectation = true };
            if (expected.PatternItems is not null)
            {
                foreach (var item in expected.PatternItems)
                {
                    if (item.Field is not null)
                        yield return new ExpressionRoot(item.Field, scope, types) { Expectation = true };
                    if (item.Predicate is not null)
                        yield return new ExpressionRoot(item.Predicate, scope, types, predicateSubject) { Expectation = true };
                }
            }
            if (expected.TaggedWith is not null && !filter.HasFlag(RootFilter.Emitted))
                foreach (var root in TagRoots(expected.TaggedWith, scope, types))
                    yield return root;
        }
    }
}
