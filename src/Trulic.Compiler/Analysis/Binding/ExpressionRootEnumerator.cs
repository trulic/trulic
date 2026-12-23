using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

internal readonly record struct ExpressionRoot(
    SyntaxView Node,
    IReadOnlyDictionary<string, string> Scope,
    IReadOnlyDictionary<string, WrittenType>? Types = null,
    WrittenType? PredicateSubject = null)
{
    public bool Expectation { get; init; }

    public bool RejectsRowInput { get; init; }

    public bool PayloadOnly { get; init; }

    public HashSet<string>? HostFields { get; init; }

    public (TransitionSyntax Decoration, int At)? SecondaryOverload { get; init; }
}

[Flags]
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
        ParsedModule module, IReadOnlyList<ParsedModule>? modules = null, TransitionFold? fold = null) =>
        Roots(module, RootFilter.None, modules, fold);

    /// <summary>Enumerates roots for <paramref name="analysis"/>: only the single changed function during incremental
    /// analysis, or the entire module otherwise.</summary>
    internal static IEnumerable<ExpressionRoot> EnumerateFor(ParsedModule module, ModuleAnalysis analysis) =>
        analysis.SingleFunction is { } onlyFn && ReferenceEquals(onlyFn.Node.Tree, module.SyntaxTree)
            ? EnumerateFunction(module, onlyFn)
            : Enumerate(module, analysis.BuiltOver, analysis.TransitionFold);

    /// <summary>Enumerates all expression roots within a single function declaration.</summary>
    internal static IEnumerable<ExpressionRoot> EnumerateFunction(ParsedModule module, FunctionDeclarationSyntax fn)
    {
        foreach (var root in CodeRootEnumerator.Enumerate(module, fn))
            yield return new ExpressionRoot(root.Node, root.Scope, root.Types)
            {
                HostFields = root.HostFields,
                SecondaryOverload = root.SecondaryOverload,
            };
        foreach (var root in SpecificationRoots(fn, RootFilter.None))
            yield return root;
        foreach (var (tag, _) in SyntaxWalk.DeclarationTags(fn, false))
            foreach (var argument in tag.Args)
                if (argument.Value is { } value)
                    yield return new ExpressionRoot(value, EmptyScope);
    }

    internal static IEnumerable<SyntaxView> WrittenNodes(ParsedModule module)
    {
        foreach (var root in Enumerate(module))
            yield return root.Node;
        if (module.SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
            yield break;
        foreach (var declaration in syntax.Declarations)
            if (TransitionOwnership.BlockOf(declaration) is { } block)
                foreach (var entry in block.Entries)
                    if (entry.Clauses is { } clauses)
                        foreach (var node in ArrowNodes(clauses))
                            yield return node;
    }

    internal static IEnumerable<SyntaxView> ArrowNodes(TransitionArrowSyntax arrow)
    {
        if (arrow.Guard is { } guard) yield return guard;
        if (arrow.TargetVariant is { } target) yield return target;
        foreach (var check in arrow.Checks)
        {
            if (check.Condition is { } condition) yield return condition;
            if (check.RejectsExpr is { } rejectsExpr) yield return rejectsExpr;
        }
        foreach (var value in arrow.Events) yield return value;
        foreach (var update in arrow.WithUpdates)
            if (update.Value is { } value)
                yield return value;
    }

    public static IEnumerable<ExpressionRoot> EmittedRoots(
        ParsedModule module, IReadOnlyList<ParsedModule>? modules = null, TransitionFold? fold = null) =>
        Roots(module, RootFilter.Emitted, modules, fold);

    internal static IEnumerable<ExpressionRoot> EmittedSpecificationRoots(DeclarationSyntax decl) =>
        SpecificationRoots(decl, RootFilter.Emitted);

    internal static IEnumerable<ExpressionRoot> ExampleValueRoots(DeclarationSyntax decl) => ExampleRoots(decl);

    private const int PerModule = 8;

    private sealed class RootCacheEntry(ParsedModule[] modules, RootFilter filter, ExpressionRoot[] roots)
    {
        public ParsedModule[] Modules { get; } = modules;
        public RootFilter Filter { get; } = filter;
        public ExpressionRoot[] Roots { get; } = roots;
    }

    private sealed class StandaloneRoots
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<RootFilter, ExpressionRoot[]> _byFilter = new();

        public ExpressionRoot[] GetOrAdd(RootFilter filter, Func<ExpressionRoot[]> factory) =>
            _byFilter.TryGetValue(filter, out var existing) ? existing : _byFilter.GetOrAdd(filter, _ => factory());
    }

    private static readonly ConditionalWeakTable<ParsedModule, StandaloneRoots> StandaloneCache = new();
    private static readonly ConditionalWeakTable<ParsedModule, List<RootCacheEntry>> RootsCache = new();

    private static ExpressionRoot[] Roots(
        ParsedModule module, RootFilter filter, IReadOnlyList<ParsedModule>? modules, TransitionFold? fold = null)
    {
        var syntax = VariantDomains.TryModuleSyntax(module);
        var skipCache = ReferenceEquals(fold, TransitionFold.WithoutFold);

        // Modules without transitions depend only on their own parse, not on the surrounding program list.
        if (!skipCache && (syntax is null || !syntax.DeclaresTransitions))
        {
            return StandaloneCache.GetOrCreateValue(module).GetOrAdd(
                filter,
                () => BuildRoots(module, filter, modules, TransitionFold.Empty));
        }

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
        var roots = BuildRoots(module, filter, modules, resolvedFold);
        if (entries is not null)
        {
            var key = modules is null || modules.Count == 0 ? Array.Empty<ParsedModule>() : modules.ToArray();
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

    private static ExpressionRoot[] BuildRoots(
        ParsedModule module, RootFilter filter, IReadOnlyList<ParsedModule>? modules, TransitionFold resolvedFold)
    {
        var list = new List<ExpressionRoot>();
        foreach (var root in CodeRootEnumerator.Enumerate(module, modules, fold: resolvedFold))
            list.Add(new ExpressionRoot(root.Node, root.Scope, root.Types)
            {
                HostFields = root.HostFields,
                SecondaryOverload = root.SecondaryOverload,
            });
        foreach (var root in ConstantRoots(module))
            list.Add(root);
        foreach (var root in NonExecutableRoots(module, filter, resolvedFold))
            list.Add(root);
        return list.ToArray();
    }

    private static bool SameModules(ParsedModule[] cached, IReadOnlyList<ParsedModule>? modules)
    {
        var count = modules?.Count ?? 0;
        if (cached.Length != count) return false;
        for (var i = 0; i < count; i++)
            if (!ReferenceEquals(cached[i], modules![i]))
                return false;
        return true;
    }

    /// <summary>The initializer of each module constant: executable and emitted, with nothing in scope. It is no
    /// verification obligation of its own (<see cref="CodeRootEnumerator"/>): the build evaluates it.</summary>
    internal static IEnumerable<ExpressionRoot> ConstantRoots(ParsedModule module)
    {
        if (module.SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
            yield break;
        foreach (var decl in syntax.Declarations)
            if (decl is ConstDeclarationSyntax { Value: { } value })
                yield return new ExpressionRoot(value, EmptyScope);
    }

    public static IEnumerable<ExpressionRoot> EmittedNonExecutableValueRoots(ParsedModule module) =>
        NonExecutableRoots(module, RootFilter.Emitted | RootFilter.ValueReferencesOnly);

    public static IEnumerable<ExpressionRoot> ClaimValueRoots(ParsedModule module)
    {
        if (module.SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
            yield break;
        foreach (var decl in syntax.Declarations)
            foreach (var root in ClaimRootsOf(decl, RootFilter.ValueReferencesOnly))
                yield return root;
    }

    public static IEnumerable<ExpressionRoot> ClaimRoots(ParsedModule module)
    {
        if (module.SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
            yield break;
        foreach (var decl in syntax.Declarations)
            foreach (var root in ClaimRootsOf(decl, RootFilter.None))
                yield return root;
    }

    private static IEnumerable<ExpressionRoot> ClaimRootsOf(
        DeclarationSyntax decl, RootFilter filter, TransitionFold.Decoration? decoration = null)
    {
        if (decl is FunctionDeclarationSyntax fn)
        {
            foreach (var block in fn.ForallBlocks)
                foreach (var root in QuantifiedRoots(block.Bindings, block.Where, block.Assertions, fn, filter))
                    yield return root;
            yield break;
        }
        if (decoration is { Refused: true }) yield break;
        var (transitions, host) = decl switch
        {
            RecordDeclarationSyntax r => (r.Transitions, r.Name is { } name ? WrittenType.Simple(name, r.Location) : null),
            UnionDeclarationSyntax u => (u.Transitions, u.Name is { } name ? WrittenType.Simple(name, u.Location) : null),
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
        ParsedModule module, RootFilter filter, TransitionFold? fold = null)
    {
        if (module.SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
            yield break;
        foreach (var decl in syntax.Declarations)
        {
            var decoration = fold?.Of(decl);
            foreach (var root in SpecificationRoots(decl, filter, decoration))
                yield return root;
            foreach (var root in ExampleRoots(decl))
                yield return root;
            foreach (var (tag, attribute) in SyntaxWalk.DeclarationTags(decl, decoration is { Refused: true }))
                if (attribute || !filter.HasFlag(RootFilter.Emitted))
                    foreach (var argument in tag.Args)
                        if (argument.Value is { } value)
                            yield return new ExpressionRoot(value, EmptyScope);
        }
    }

    public static IEnumerable<ExpressionRoot> RootsOf(VerifyRowSyntax assertion) => RootsOf(assertion, transitionRows: false);

    public static IEnumerable<ExpressionRoot> RootsOf(VerifyRowSyntax assertion, bool transitionRows) =>
        AssertionRoots(new[] { assertion }, EmptyScope, RootFilter.None, transitionRows);

    private static IEnumerable<ExpressionRoot> SpecificationRoots(
        DeclarationSyntax decl, RootFilter filter, TransitionFold.Decoration? decoration = null)
    {
        switch (decl)
        {
            case TypeAliasDeclarationSyntax alias:
            {
                var subject = alias.Name is { } aliasName ? WrittenType.Simple(aliasName, alias.Location) : null;
                foreach (var block in alias.VerifyBlocks)
                    foreach (var root in AssertionRoots(
                        block.Assertions, EmptyScope, filter, transitionRows: false,
                        predicateSubject: subject))
                        yield return root;
                break;
            }

            case FunctionDeclarationSyntax fn:
            {
                var subject = SuccessTypeOf(fn);
                foreach (var block in fn.VerifyBlocks)
                    foreach (var root in AssertionRoots(
                        block.Assertions, EmptyScope, filter, transitionRows: false,
                        predicateSubject: subject))
                        yield return root;
                if (!filter.HasFlag(RootFilter.Emitted))
                    foreach (var root in ClaimRootsOf(fn, filter))
                        yield return root;
                break;
            }

            case RecordDeclarationSyntax record:
                if (decoration is not { Refused: true })
                {
                    var subject = record.Name is { } recordName ? WrittenType.Simple(recordName, record.Location) : null;
                    foreach (var root in TransitionVerifyRoots(record.Transitions, filter, subject))
                        yield return root;
                    if (!filter.HasFlag(RootFilter.Emitted))
                        foreach (var root in ClaimRootsOf(record, filter, decoration))
                            yield return root;
                }
                break;

            case UnionDeclarationSyntax union:
            {
                var subject = union.Name is { } unionName ? WrittenType.Simple(unionName, union.Location) : null;
                foreach (var root in TransitionVerifyRoots(union.Transitions, filter, subject))
                    yield return root;
                if (!filter.HasFlag(RootFilter.Emitted))
                    foreach (var root in ClaimRootsOf(union, filter))
                        yield return root;
                break;
            }
        }
    }

    private static WrittenType? SuccessTypeOf(FunctionDeclarationSyntax fn)
    {
        if (fn.FunctionKind == FunctionKind.Extern
            && fn.ReturnType is { Name: "Result", TypeArgs: { Count: 2 } args })
            return WrittenType.Of(args[0]);
        return fn.ReturnType is { } returnType ? WrittenType.Of(returnType) : null;
    }

    private static IEnumerable<ExpressionRoot> ExampleRoots(DeclarationSyntax decl)
    {
        if (decl is not RecordDeclarationSyntax record)
            yield break;

        foreach (var example in record.Examples)
            foreach (var assignment in example.Assignments)
                if (assignment.Value is { } value)
                    yield return new ExpressionRoot(value, EmptyScope);
    }

    private static IEnumerable<ExpressionRoot> TransitionVerifyRoots(
        TransitionsBlockSyntax? transitions, RootFilter filter, WrittenType? predicateSubject)
    {
        if (transitions is null) yield break;
        Func<VerifyRowSyntax, SyntaxView, bool>? withheld = transitions.WholeRecord
            ? (assertion, input) => input.Equals(TransitionFacts.FromStateOf(assertion))
            : null;
        foreach (var block in transitions.VerifyBlocks)
            foreach (var root in AssertionRoots(
                block.Assertions, EmptyScope, filter, transitionRows: true,
                predicateSubject: predicateSubject, withheld: withheld))
                yield return root;
    }

    private static IEnumerable<ExpressionRoot> QuantifiedRoots(
        IReadOnlyList<ForallBindingSyntax> bindings, SyntaxView? where, IReadOnlyList<VerifyRowSyntax> assertions,
        FunctionDeclarationSyntax owner, RootFilter filter)
    {
        var (scope, types) = ClaimScope(bindings, owner);

        if (where is not null)
            yield return new ExpressionRoot(where, scope, types);
        foreach (var root in AssertionRoots(
                     assertions, scope, filter, transitionRows: false, types,
                     predicateSubject: SuccessTypeOf(owner)))
            yield return root;
    }

    internal static (Dictionary<string, string> Scope, Dictionary<string, WrittenType> Types) ClaimScope(
        IReadOnlyList<ForallBindingSyntax> bindings, FunctionDeclarationSyntax owner)
    {
        var scope = new Dictionary<string, string>(StringComparer.Ordinal);
        var types = new Dictionary<string, WrittenType>(StringComparer.Ordinal);
        foreach (var binding in bindings)
        {
            if (binding.Name is not { } bindingName) continue;
            var declaredType = ForallBindingTypes.BeforeTyping(binding, owner);
            var declared = declaredType?.Head;
            scope[bindingName] = declared ?? "";
            if (declaredType is not null) types[bindingName] = declaredType;
            else types.Remove(bindingName);
        }
        return (scope, types);
    }

    internal static IEnumerable<ExpressionRoot> FunctionClaimValueRoots(
        ForallBlockSyntax block, FunctionDeclarationSyntax owner) =>
        QuantifiedRoots(block.Bindings, block.Where, block.Assertions, owner, RootFilter.ValueReferencesOnly);

    internal static IEnumerable<ExpressionRoot> TransitionClaimValueRoots(ParsedModule module)
    {
        if (module.SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
            yield break;
        foreach (var decl in syntax.Declarations)
        {
            if (decl is FunctionDeclarationSyntax) continue;
            foreach (var root in ClaimRootsOf(decl, RootFilter.ValueReferencesOnly))
                yield return root;
        }
    }

    private static IEnumerable<ExpressionRoot> AssertionRoots(
        IReadOnlyList<VerifyRowSyntax> assertions, IReadOnlyDictionary<string, string> scope,
        RootFilter filter, bool transitionRows,
        IReadOnlyDictionary<string, WrittenType>? types = null,
        WrittenType? predicateSubject = null,
        Func<VerifyRowSyntax, SyntaxView, bool>? withheld = null)
    {
        var valueReferencesOnly = filter.HasFlag(RootFilter.ValueReferencesOnly);
        foreach (var assertion in assertions)
        {
            var head = transitionRows ? assertion.TransitionHead() : null;
            var synthesizedHead = valueReferencesOnly ? head : null;
            var rejectsRow = assertion.Expected?.RejectsValue is not null;
            foreach (var instance in assertion.Given ?? [])
                yield return new ExpressionRoot(instance, scope, types);
            foreach (var instance in assertion.Results ?? [])
                yield return new ExpressionRoot(instance, scope, types) { Expectation = true };
            foreach (var input in assertion.Inputs)
            {
                if (synthesizedHead is not null && input.Equals(synthesizedHead))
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
                    PayloadOnly = transitionRows && head is not null && input.Equals(head),
                };
            }

            if (assertion.Expected is not { } expected)
                continue;
            if (expected.EqualityValue is not null)
                yield return new ExpressionRoot(expected.EqualityValue, scope, types) { Expectation = true };
            if (expected.Law is not null)
                yield return new ExpressionRoot(expected.Law, scope, types) { Expectation = true };
            if (expected.RejectsValue is not null && !valueReferencesOnly)
                yield return new ExpressionRoot(expected.RejectsValue, scope, types) { Expectation = true, PayloadOnly = true };
            if (expected.EmitsValues is not null)
                foreach (var emitted in expected.EmitsValues)
                    yield return new ExpressionRoot(emitted, scope, types) { Expectation = true };
            if (expected.PatternItems is not null)
                foreach (var root in ItemRoots(expected.PatternItems, scope, types, predicateSubject))
                    yield return root;
            foreach (var payload in expected.PayloadExpectations)
                if (!valueReferencesOnly || !ReferenceEquals(payload, expected.RejectsValue))
                    foreach (var root in ItemRoots(
                        payload.ExpectationItems, scope, types, payload.Type is { } caseType ? WrittenType.Of(caseType) : null))
                        yield return root;
        }
    }

    private static IEnumerable<ExpressionRoot> ItemRoots(
        IReadOnlyList<FieldExpectationSyntax> items, IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType>? types, WrittenType? predicateSubject)
    {
        foreach (var item in items)
        {
            if (item.Value is not null)
                yield return new ExpressionRoot(item, scope, types) { Expectation = true };
            else if (item.Predicate is not null)
                yield return new ExpressionRoot(item.Predicate, scope, types, predicateSubject) { Expectation = true };
        }
    }
}
