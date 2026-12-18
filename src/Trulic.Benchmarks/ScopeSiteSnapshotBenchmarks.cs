using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Benchmarks;

/// <summary>
/// Whole binder walks with 64 parameter references or 32 typed lets and 33 identifier sites.
/// Parsing, semantic analysis, and complete site checks run only in setup.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class ScopeSiteSnapshotBenchmarks
{
    private CodeRoot _empty;
    private CodeRoot _typed;
    private ModuleAnalysis _emptyAnalysis = null!;
    private ModuleAnalysis _typedAnalysis = null!;

    [GlobalSetup]
    public void Setup()
    {
        var (emptyRoot, emptyAnalysis, emptyBody) = Prepare("Empty", "return " + string.Join(" + ", Enumerable.Repeat("input", 64)) + ";", 0, 64);
        (_empty, _emptyAnalysis) = (emptyRoot, emptyAnalysis);
        var statements = string.Join("\n", Enumerable.Range(0, 32).Select(index =>
            $"let value{index}: Integer = {(index == 0 ? "input" : "value" + (index - 1))} + 1;"));
        var (typedRoot, typedAnalysis, typedBody) = Prepare("Typed", statements + "\nreturn value31;", 32, 33);
        (_typed, _typedAnalysis) = (typedRoot, typedAnalysis);
        var empty = (IReadOnlyList<BoundSite>)Collect_EmptyLets64Sites();
        var typed = (IReadOnlyList<BoundSite>)Collect_TypedLets33Sites();
        var declarations = typedBody.Statements.OfType<BoundLet>().ToArray();
        if (declarations.Length != 32 || declarations.Any(declaration => declaration.Annotation is not
            { Head: "Integer", Arity: 0 }))
            throw new InvalidOperationException("Typed-let declaration population changed.");
        AssertSites(empty, _empty, emptyBody, []);
        AssertSites(typed, _typed, typedBody, declarations);
    }

    [Benchmark]
    public object Collect_EmptyLets64Sites() => HirReader.After.Collect(_empty, _emptyAnalysis, static node => node is NameExpressionSyntax);

    [Benchmark]
    public object Collect_TypedLets33Sites() => HirReader.After.Collect(_typed, _typedAnalysis, static node => node is NameExpressionSyntax);

    private static void AssertSites(IReadOnlyList<BoundSite> sites, CodeRoot root, BoundBlock block, BoundLet[] declarations)
    {
        var nodes = new List<SyntaxNode>();
        if (declarations.Length == 0)
        {
            if (block.Statements is not [BoundReturn { Value: var sum }])
                throw new InvalidOperationException("Empty-let return changed.");
            for (var index = 63; index > 0; index--)
            {
                if (HirBinder.Unwrap(sum) is not BoundBinary { Operator: "+", Right: var rawRight } binary
                    || HirBinder.Unwrap(rawRight) is not BoundReference { Name: "input" } right)
                    throw new InvalidOperationException("Empty-let addition tree changed.");
                nodes.Add(right.Syntax);
                sum = binary.Left;
            }
            if (HirBinder.Unwrap(sum) is not BoundReference { Name: "input" } leaf)
                throw new InvalidOperationException("Empty-let addition leaf changed.");
            nodes.Add(leaf.Syntax);
            nodes.Reverse();
        }
        else
        {
            for (var index = 0; index < 32; index++)
            {
                var declaration = declarations[index];
                if (!ReferenceEquals(block.Statements[index], declaration) || declaration.Name != "value" + index
                    || HirBinder.Unwrap(declaration.Value) is not BoundBinary
                        { Operator: "+", Left: var rawInput, Right: var rawRight }
                    || HirBinder.Unwrap(rawInput) is not BoundReference input
                    || HirBinder.Unwrap(rawRight) is not BoundLiteral { Kind: LiteralKind.Integer, Value: "1" }
                    || input.Name != (index == 0 ? "input" : "value" + (index - 1)))
                    throw new InvalidOperationException("Typed-let addition tree changed.");
                nodes.Add(input.Syntax);
            }
            if (block.Statements[^1] is not BoundReturn { Value: var rawResult }
                || HirBinder.Unwrap(rawResult) is not BoundReference { Name: "value31" } result)
                throw new InvalidOperationException("Typed-let return changed.");
            nodes.Add(result.Syntax);
        }
        if (sites.Count != nodes.Count)
            throw new InvalidOperationException("Selected identifier population changed.");
        for (var index = 0; index < sites.Count; index++)
        {
            var site = sites[index];
            var count = declarations.Length == 0 ? 0 : index;
            var names = Enumerable.Range(0, count).Select(value => "value" + value).Prepend("input").ToArray();
            if (!ReferenceEquals(site.Node.Node, nodes[index]) || !ReferenceEquals(site.Root.Node, root.Node.Node)
                || site.Guards.Count != 0 || site.UntypedCallbacks.Count != 0
                || !site.Binders.SetEquals(names) || !SameKeys(site.Scope.Keys, names)
                || site.Scope.Values.Any(value => value != "Integer") || !SameKeys(site.Types.Keys, names)
                || !SameKeys(site.BoundTypes.Keys, names) || !SameKeys(site.Lets.Keys, names.Skip(1))
                || !SameKeys(site.BindingInitializers.Keys, names.Skip(1)))
                throw new InvalidOperationException("Complete site snapshot population changed.");
            foreach (var name in names)
            {
                if (name == "input")
                {
                    var inputType = root.Types![name];
                    if (!ReferenceEquals(site.Types[name], inputType) || site.BoundTypes[name].Location != inputType.Location
                        || site.BoundTypes[name] is not
                        { Identity: BoundTypeIdentity.BuiltIn { Name: "Integer" }, TypeArguments.Count: 0,
                          Name: { Head: "Integer", Arguments.Count: 0 } })
                        throw new InvalidOperationException("Site type identity changed.");
                    continue;
                }
                var annotationSyntax = declarations[int.Parse(name[5..], System.Globalization.CultureInfo.InvariantCulture)].Annotation?.Syntax;
                if (annotationSyntax is null || !ReferenceEquals(site.Types[name].Syntax?.Node, annotationSyntax)
                    || site.BoundTypes[name].Location != annotationSyntax.Location
                    || site.BoundTypes[name] is not
                    { Identity: BoundTypeIdentity.BuiltIn { Name: "Integer" }, TypeArguments.Count: 0,
                      Name: { Head: "Integer", Arguments.Count: 0 } })
                    throw new InvalidOperationException("Site type identity changed.");
                var value = declarations[int.Parse(name[5..], System.Globalization.CultureInfo.InvariantCulture)].Value.Syntax;
                if (!ReferenceEquals(site.Lets[name].Node, value) || !ReferenceEquals(site.BindingInitializers[name].Node, value))
                    throw new InvalidOperationException("Site initializer identity changed.");
            }
        }
    }

    private static bool SameKeys(IEnumerable<string> actual, IEnumerable<string> expected) =>
        actual.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal));

    private static (CodeRoot Root, ModuleAnalysis Analysis, BoundBlock Body) Prepare(string name, string body, int zeroResult, int oneResult)
    {
        var source = $$"""
            module Bench.ScopeSites{{name}}
            pure Use(input: Integer): Integer
            {
              {{body}}

              verify "arithmetic" {
                (0) == {{zeroResult}}
                (1) == {{oneResult}}
              }
            }
            """;
        var (module, diagnostics) = TrulicParser.TryParse(source);
        if (module is null || diagnostics.Count != 0)
            throw new InvalidOperationException("Whole-walk benchmark parse/population guard failed.");
        var analyzed = SemanticAnalyzer.Analyze([module]);
        if (analyzed.Diagnostics.Count != 0 || analyzed.ModuleDiagnostics.Count != 0)
            throw new InvalidOperationException("Whole-walk benchmark is not analysis-clean: " + string.Join("\n", analyzed.Diagnostics));
        var hir = analyzed.Hir.Single();
        if (hir.Name != "Bench.ScopeSites" + name
            || hir.IsExtern || hir.Imports.Length != 0 || hir.Declarations.Length != 1
            || hir.Declarations[0] is not BoundFunctionDecl function || function.Name != "Use"
            || function.Kind != FunctionKind.Pure || function.Parameters.Length != 1
            || function.Parameters[0].Name != "input" || function.Parameters[0].Type.Head != "Integer"
            || function.Parameters[0].Type.Arity != 0 || function.ReturnType.Head != "Integer"
            || function.ReturnType.Arity != 0 || function.Body is null
            || function.Rejects.Length != 0 || function.Capabilities.Length != 0 || function.Checks.Length != 0
            || function.Fulfills.Length != 0 || function.Forall.Length != 0
            || function.ReturnTags.Length != 0
            || function.Body.Statements.Length != (name == "Empty" ? 1 : 33)
            || function.Verify.Length != 1 || function.Verify[0].Name != "arithmetic"
            || function.Verify[0].Rows.Length != 2 || function.Verify[0].Fulfills.Length != 0)
            throw new InvalidOperationException("Whole-walk benchmark parse/population guard failed.");
        var root = CodeRootEnumerator.Enumerate(module).Single(value => value.Kind == CodeRootKind.FunctionBody);
        if (!ReferenceEquals(root.Node.Node, function.Body.Syntax) || root.Kind != CodeRootKind.FunctionBody
            || root.ContextName != "Use" || root.TargetFqn != module.Name + ".Use"
            || !root.SyntacticExhaustiveness || root.CheckLabel is not null || root.InitialGuards.Count != 0
            || root.Scope.Count != 1 || root.Scope["input"] != "Integer"
            || root.Types is null || root.Types.Count != 1 || !ReferenceEquals(root.Types["input"].Syntax?.Node, function.Parameters[0].Type.Syntax)
            || function.Body.Result is not null)
            throw new InvalidOperationException("Whole-walk benchmark root changed.");
        for (var row = 0; row < 2; row++)
        {
            var assertion = function.Verify[0].Rows[row];
            if (assertion.Inputs.Length != 1 || HirBinder.Unwrap(assertion.Inputs[0].Value) is not BoundLiteral
                    { Kind: LiteralKind.Integer } input || input.Value != row.ToString(System.Globalization.CultureInfo.InvariantCulture)
                || assertion.SubjectExplicit || assertion.Expectation is not
                    { Equality: { } rawExpected, Comparison: "==",
                      PatternItems: null, Rejects: null, Emits: null, TaggedWith: null }
                || HirBinder.Unwrap(rawExpected) is not BoundLiteral { Kind: LiteralKind.Integer } expected
                || expected.Value != (row == 0 ? zeroResult : oneResult).ToString(System.Globalization.CultureInfo.InvariantCulture))
                throw new InvalidOperationException("Whole-walk benchmark arithmetic rows changed.");
        }
        return (root, ModuleAnalysis.Build(module), function.Body);
    }
}
