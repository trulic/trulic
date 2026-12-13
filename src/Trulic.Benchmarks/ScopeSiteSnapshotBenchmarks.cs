using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Hir;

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
        (_empty, _emptyAnalysis) = Prepare("Empty", "return " + string.Join(" + ", Enumerable.Repeat("input", 64)) + ";", 0, 64);
        var statements = string.Join("\n", Enumerable.Range(0, 32).Select(index =>
            $"let value{index}: Integer = {(index == 0 ? "input" : "value" + (index - 1))} + 1;"));
        (_typed, _typedAnalysis) = Prepare("Typed", statements + "\nreturn value31;", 32, 33);
        var empty = (IReadOnlyList<BoundSite>)Collect_EmptyLets64Sites();
        var typed = (IReadOnlyList<BoundSite>)Collect_TypedLets33Sites();
        var declarations = ((Block)_typed.Node).Statements.OfType<LetStatement>().ToArray();
        if (declarations.Length != 32 || declarations.Any(declaration => declaration.TypeAnnotation is not
            { Name: "Integer", TypeArgs.Count: 0 }))
            throw new InvalidOperationException("Typed-let declaration population changed.");
        AssertSites(empty, _empty, []);
        AssertSites(typed, _typed, declarations);
    }

    [Benchmark]
    public object Collect_EmptyLets64Sites() => HirReader.After.Collect(_empty, _emptyAnalysis, static node => node is IdentifierExpr);

    [Benchmark]
    public object Collect_TypedLets33Sites() => HirReader.After.Collect(_typed, _typedAnalysis, static node => node is IdentifierExpr);

    private static void AssertSites(IReadOnlyList<BoundSite> sites, CodeRoot root, LetStatement[] declarations)
    {
        var block = (Block)root.Node;
        var nodes = new List<AstNode>();
        if (declarations.Length == 0)
        {
            if (block.Statements is not [ReturnStatement { Value: var sum }])
                throw new InvalidOperationException("Empty-let return changed.");
            for (var index = 63; index > 0; index--)
            {
                if (sum is not BinaryExpr { Operator: "+", Right: IdentifierExpr { Name: "input" } right } binary)
                    throw new InvalidOperationException("Empty-let addition tree changed.");
                nodes.Add(right);
                sum = binary.Left;
            }
            if (sum is not IdentifierExpr { Name: "input" })
                throw new InvalidOperationException("Empty-let addition leaf changed.");
            nodes.Add(sum);
            nodes.Reverse();
        }
        else
        {
            for (var index = 0; index < 32; index++)
            {
                var declaration = declarations[index];
                if (!ReferenceEquals(block.Statements[index], declaration) || declaration.Name != "value" + index
                    || declaration.Value is not BinaryExpr
                        { Operator: "+", Left: IdentifierExpr input, Right: LiteralExpr { Kind: LiteralKind.Integer, RawValue: "1" } }
                    || input.Name != (index == 0 ? "input" : "value" + (index - 1)))
                    throw new InvalidOperationException("Typed-let addition tree changed.");
                nodes.Add(input);
            }
            if (block.Statements[^1] is not ReturnStatement { Value: IdentifierExpr { Name: "value31" } result })
                throw new InvalidOperationException("Typed-let return changed.");
            nodes.Add(result);
        }
        if (sites.Count != nodes.Count)
            throw new InvalidOperationException("Selected identifier population changed.");
        for (var index = 0; index < sites.Count; index++)
        {
            var site = sites[index];
            var count = declarations.Length == 0 ? 0 : index;
            var names = Enumerable.Range(0, count).Select(value => "value" + value).Prepend("input").ToArray();
            if (!ReferenceEquals(site.Node, nodes[index]) || !ReferenceEquals(site.Root, root.Node)
                || site.Guards.Count != 0 || site.UntypedCallbacks.Count != 0
                || !site.Binders.SetEquals(names) || !SameKeys(site.Scope.Keys, names)
                || site.Scope.Values.Any(value => value != "Integer") || !SameKeys(site.Types.Keys, names)
                || !SameKeys(site.BoundTypes.Keys, names) || !SameKeys(site.Lets.Keys, names.Skip(1))
                || !SameKeys(site.BindingInitializers.Keys, names.Skip(1)))
                throw new InvalidOperationException("Complete site snapshot population changed.");
            foreach (var name in names)
            {
                var type = name == "input" ? root.Types![name]
                    : declarations[int.Parse(name[5..], System.Globalization.CultureInfo.InvariantCulture)].TypeAnnotation;
                if (!ReferenceEquals(site.Types[name], type) || type is null || site.BoundTypes[name].Location != type.Location
                    || site.BoundTypes[name] is not
                    { Identity: BoundTypeIdentity.BuiltIn { Name: "Integer" }, TypeArguments.Count: 0,
                      Name: { Head: "Integer", Arguments.Count: 0 } })
                    throw new InvalidOperationException("Site type identity changed.");
                if (name == "input") continue;
                var value = declarations[int.Parse(name[5..], System.Globalization.CultureInfo.InvariantCulture)].Value;
                if (!ReferenceEquals(site.Lets[name], value) || !ReferenceEquals(site.BindingInitializers[name], value))
                    throw new InvalidOperationException("Site initializer identity changed.");
            }
        }
    }

    private static bool SameKeys(IEnumerable<string> actual, IEnumerable<string> expected) =>
        actual.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal));

    private static (CodeRoot Root, ModuleAnalysis Analysis) Prepare(string name, string body, int zeroResult, int oneResult)
    {
        var source = $$"""
            module Bench.ScopeSites{{name}}
            pure Use(input: Integer): Integer
              verify "arithmetic" {
                (0) == {{zeroResult}}
                (1) == {{oneResult}}
              }
            {
              {{body}}
            }
            """;
        var (module, diagnostics) = TrulicParser.TryParse(source);
        if (module is null || diagnostics.Count != 0 || module.Name != "Bench.ScopeSites" + name
            || module.IsExtern || module.Imports.Count != 0 || module.Declarations.Count != 1
            || module.Declarations[0] is not FunctionDecl function || function.Name != "Use"
            || function.Kind != FunctionKind.Pure || function.Params.Count != 1
            || function.Params[0].Name != "input" || function.Params[0].Type.Name != "Integer"
            || function.Params[0].Type.TypeArgs.Count != 0 || function.ReturnType.Name != "Integer"
            || function.ReturnType.TypeArgs.Count != 0 || function.Body is null
            || function.Rejects is not null || function.Capabilities.Count != 0 || function.Checks.Count != 0
            || function.Fulfills.Count != 0 || function.ForallBlocks.Count != 0
            || function.ReturnTags.Count != 0
            || function.Body.Statements.Count != (name == "Empty" ? 1 : 33)
            || function.VerifyBlocks.Count != 1 || function.VerifyBlocks[0].Name != "arithmetic"
            || function.VerifyBlocks[0].Assertions.Count != 2 || function.VerifyBlocks[0].Fulfills.Count != 0)
            throw new InvalidOperationException("Whole-walk benchmark parse/population guard failed.");
        var analyzed = SemanticAnalyzer.Analyze([module]);
        if (analyzed.Diagnostics.Count != 0 || analyzed.ModuleDiagnostics.Count != 0)
            throw new InvalidOperationException("Whole-walk benchmark is not analysis-clean: " + string.Join("\n", analyzed.Diagnostics));
        var root = CodeRootEnumerator.Enumerate(module).Single(value => value.Kind == CodeRootKind.FunctionBody);
        if (!ReferenceEquals(root.Node, function.Body) || root.Kind != CodeRootKind.FunctionBody
            || root.ContextName != "Use" || root.TargetFqn != module.Name + ".Use"
            || !root.SyntacticExhaustiveness || root.CheckLabel is not null || root.InitialGuards.Count != 0
            || root.Scope.Count != 1 || root.Scope["input"] != "Integer"
            || root.Types is null || root.Types.Count != 1 || !ReferenceEquals(root.Types["input"], function.Params[0].Type)
            || function.Body.TrailingExpr is not null)
            throw new InvalidOperationException("Whole-walk benchmark root changed.");
        for (var row = 0; row < 2; row++)
        {
            var assertion = function.VerifyBlocks[0].Assertions[row];
            if (assertion.Inputs.Count != 1 || assertion.Inputs[0] is not LiteralExpr
                    { Kind: LiteralKind.Integer } input || input.RawValue != row.ToString(System.Globalization.CultureInfo.InvariantCulture)
                || assertion.SubjectExplicit || assertion.Expected is not
                    { EqualityValue: LiteralExpr { Kind: LiteralKind.Integer } expected, ComparisonOp: "==",
                      PatternItems: null, RejectsValue: null, EmitsValues: null, TaggedWith: null }
                || expected.RawValue != (row == 0 ? zeroResult : oneResult).ToString(System.Globalization.CultureInfo.InvariantCulture))
                throw new InvalidOperationException("Whole-walk benchmark arithmetic rows changed.");
        }
        return (root, ModuleAnalysis.Build(module));
    }
}
