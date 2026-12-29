using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using CSharpSyntax = Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>A verify row runs the transition overload that a host call with the same input runs. The C# compiler gives
/// the expected overload.</summary>
public sealed class OverloadChoiceHostTests
{
    private const string Types = """
        module Host.Choice

        type Cents: Integer
        type Rate: Decimal
        type Price: Rate
        union Way { Card, Cash }
        shape Crate { Size: Integer }
        shape Box<T> { V: T }
        union Pay(Cents, Decimal)
        const Fee: Cents = 1
        const Share: Rate = 1.5
        const Cost: Price = 1.5
        const Count: Integer = 1
        const Part: Rational = 0.5

        """;

    private static readonly string[] Parameters =
    [
        "Integer", "Decimal", "Rational", "String", "Boolean", "Cents", "Rate", "Price", "Way", "Crate", "Pay",
        "Box<Integer>", "Box<Decimal>", "Option<Integer>", "Option<Decimal>", "List<Integer>", "List<String>",
    ];

    /// <summary>Each input as a row and as a host writes it.</summary>
    private static readonly (string Row, string Host)[] Inputs =
    [
        ("1", "1L"), ("1.5", "1.5m"), ("\"a\"", "\"a\""), ("true", "true"),
        ("Fee", "(Cents)1L"), ("Share", "(Rate)1.5m"), ("Cost", "(Price)(Rate)1.5m"), ("Count", "1L"), ("Part", "(Rational)0.5m"),
        ("Way.Card", "Way.Card"), ("Crate { Size: 1 }", "new Crate(1L)"),
        ("Box<Integer> { V: 1 }", "new Box<long>(1L)"), ("Box<Decimal> { V: 1 }", "new Box<decimal>(1m)"),
        ("Some(1)", "Option.Some(1L)"), ("Some(1.5)", "Option.Some(1.5m)"),
        ("[1]", "TrulicList.From([1L])"), ("[1.5]", "TrulicList.From([1.5m])"), ("[\"a\"]", "TrulicList.From([\"a\"])"),
    ];

    private static readonly string[] GenericParameters =
        ["T", "Integer", "Decimal", "String", "Cents", "Option<T>", "List<T>", "Option<Decimal>", "List<Decimal>", "Box<Decimal>"];

    /// <summary>Each state that gives a generic union its instance, and the type argument of the state in the host.</summary>
    private static readonly (string Row, string Host)[] Instances =
    [
        ("<Integer>.Held(1)", "long"), (".Held(1)", "long"), (".Held(\"a\")", "string"), (".Held(Fee)", "Cents"),
        (".Held(Some(1))", "Option<long>"), (".Held([1])", "TrulicList<long>"), (".Held(Box { V: 1 })", "Box<long>"),
    ];

    [Fact]
    public void ARowOfAUnion_RunsTheOverloadThatTheHostCallRuns() =>
        AssertSameChoice(Parameters, Inputs);

    [Fact]
    public void ARowOfAGenericUnion_RunsTheOverloadThatTheHostCallRuns() =>
        AssertSameChoice(GenericParameters, Inputs, Instances);

    [Fact]
    public void ARowWithTwoInputs_RunsTheOverloadThatTheHostCallRuns()
    {
        string[] types = ["Integer", "Decimal", "Cents", "String"];
        var inputs = Inputs.Where(input => input.Row is "1" or "1.5" or "Fee" or "\"a\"").ToList();
        AssertSameChoice(
            [.. types.SelectMany(first => types.Select(other => $"{first}, other: {other}"))],
            [.. inputs.SelectMany(first => inputs.Select(other => ($"{first.Row}, {other.Row}", $"{first.Host}, {other.Host}")))]);
    }

    private static void AssertSameChoice(
        string[] parameters, (string Row, string Host)[] inputs, (string Row, string Host)[]? instances = null)
    {
        var calls = (instances ?? [(".Off", "")]).SelectMany(state => inputs.Select(input => (State: state, Input: input))).ToList();
        var pairs = parameters.SelectMany((_, i) => parameters.Skip(i + 1).Select(second => (First: parameters[i], Second: second)))
            .Select((pair, i) => i % 2 == 0 ? pair : (First: pair.Second, Second: pair.First)).ToList();
        string Source(bool rows)
        {
            var source = new StringBuilder(Types);
            foreach (var (pair, i) in pairs.Select((pair, i) => (pair, i)))
            {
                source.Append($$"""

                    union Host{{i}}{{(instances is null ? "" : "<T>")}} {
                      {{(instances is null ? "Off" : "Held(V: T)")}}
                      On
                      Dim
                      transitions {
                        Go(first: {{pair.First}}): On => Dim
                        Go(second: {{pair.Second}}): On => Dim

                    """);
                if (rows)
                    source.AppendLine("    verify \"go\" {")
                        .AppendJoin("", calls.Select(call => $"      Go(Host{i}{call.State.Row}, {call.Input.Row}) rejects NotAllowed\n"))
                        .AppendLine("    }");
                source.AppendLine("  }").AppendLine("}");
            }
            return source.ToString();
        }

        var chosen = ChosenByTheHost(Source(rows: false), [.. Enumerable.Range(0, pairs.Count).SelectMany(host => calls.Select(call =>
            $"Host{host}Transitions.Go(default(Host{host}{(instances is null ? "" : $"<{call.State.Host}>")})!, {call.Input.Host});"))]);
        var module = TrulicParser.Parse(Source(rows: true));
        var facts = ModuleAnalysis.Build(module, [module]).Facts;
        var rows = module.Declarations.OfType<UnionDeclarationSyntax>().Where(union => union.Transitions is not null)
            .SelectMany(union => union.Transitions!.VerifyBlocks.Single().Assertions).ToList();
        Assert.Equal(chosen.Count, rows.Count);
        var selected = chosen.Zip(rows)
            .Select((call, i) => (Expected: call.First, Actual: facts.RowSlotsOf(call.Second).ElementAtOrDefault(1)?.Name,
                Pair: pairs[i / calls.Count], Row: $"{calls[i % calls.Count].State.Row}, {calls[i % calls.Count].Input.Row}"))
            .Where(call => call.Expected is not null).ToList();
        Assert.Equal("", string.Join(", ", parameters.Except(
            selected.Select(call => call.Expected == "first" ? call.Pair.First : call.Pair.Second))));
        Assert.Equal("", string.Concat(selected.Where(call => call.Expected != call.Actual)
            .Select(call => $"\n{call.Row} at {call.Pair.First} (first) and {call.Pair.Second} (second): "
                + $"C# runs {call.Expected}, the row runs {call.Actual ?? "none"}")));
    }

    /// <summary>The first parameter of the overload that C# selects for each of <paramref name="calls"/>; null where it
    /// selects none.</summary>
    private static List<string?> ChosenByTheHost(string source, List<string> calls)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        Assert.Empty(analysis.Diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error).Select(d => d.Message));
        var program = CSharpSyntaxTree.ParseText($$"""
            using Host.Choice;
            using Trulic.Runtime;

            public static class HostCode
            {
                public static void Run()
                {
                    {{string.Join("\n", calls)}}
                }
            }
            """, path: "Host.cs");
        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["Choice.trulic"], config: null, EmitMode.Production);
        var compilation = RoslynReferences.CreateCompilation(
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)).Append(program));
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error && d.Location.SourceTree != program));
        var model = compilation.GetSemanticModel(program);
        var invocations = program.GetRoot().DescendantNodes().OfType<CSharpSyntax.ExpressionStatementSyntax>()
            .Select(statement => (CSharpSyntax.InvocationExpressionSyntax)statement.Expression).ToList();
        Assert.Equal(calls.Count, invocations.Count);
        return [.. invocations.Select(call => (model.GetSymbolInfo(call).Symbol as IMethodSymbol)?.Parameters[1].Name)];
    }
}
