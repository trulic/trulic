using System.Collections.Concurrent;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Internal;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>A literal beside a value of each type, in a body and as the expected value of a row: Trulic reports the
/// comparison when the literal cannot spell the type, and otherwise the C# compiles and both engines agree.</summary>
public sealed class ComparedLiteralTests
{
    /// <summary>A type or a literal: a scalar, or a container and what it holds.</summary>
    private sealed record Form(string Name, Form? Held = null)
    {
        public string AsType => Held is null ? Name : $"{Name}<{Held.AsType}>";

        public string AsLiteral => Name switch
        {
            "List" => $"[{Held!.AsLiteral}]",
            "Option" => $"Some({Held!.AsLiteral})",
            _ => Name,
        };

        /// <summary>A value of this type, in which each scalar has its own.</summary>
        public string Sample => Held is null
            ? Name switch { "Integer" => "0", "Kg" => "Kg(1)", "Decimal" => "0.5", "String" => "\"a\"", "Boolean" => "false", _ => "Date(\"2024-05-05\")" }
            : new Form(Name, new Form(Held.Sample)).AsLiteral;
    }

    private static bool Spells(Form literal, Form type) =>
        (literal.Held, type.Held) switch
        {
            ({ } value, { } slot) => literal.Name == type.Name && Spells(value, slot),
            (null, null) => literal.Name switch
            {
                "7" => type.Name is "Integer" or "Kg" or "Decimal",
                "true" => type.Name == "Boolean",
                "\"2024-01-01\"" => type.Name is "String" or "Date",
                _ => type.Name == "String",
            },
            _ => false,
        };

    /// <summary>In a body, an alias compares with a number only through its <c>Value</c>. A row's expected value is
    /// written at the declared type.</summary>
    private static bool Runs(Form type, Form literal, bool inRow) =>
        Spells(literal, type) && (inRow || type.Name != "Kg");

    private static Form[] Nested(params string[] scalars)
    {
        Form[] flat = [.. scalars.Select(name => new Form(name))];
        Form[] once = [.. flat.SelectMany(form => new[] { new Form("List", form), new Form("Option", form) })];
        return [.. flat, .. once, .. once.Take(4).SelectMany(form => new[] { new Form("List", form), new Form("Option", form) })];
    }

    [Fact]
    public void ALiteral_IsReported_OrItsComparisonRuns()
    {
        var wrong = new ConcurrentBag<string>();
        var ran = 0;
        var cases =
            (from type in Nested("Integer", "String", "Boolean", "Date", "Kg", "Decimal")
             from literal in Nested("7", "\"text\"", "true", "\"2024-01-01\"")
             from inRow in new[] { true, false }
             select (type, literal, inRow)).ToList();

        Parallel.ForEach(cases, new ParallelOptions { MaxDegreeOfParallelism = 4 }, item =>
        {
            var (type, literal, inRow) = item;
            var name = $"{type.AsType} == {literal.AsLiteral} in a {(inRow ? "row" : "body")}";
            var module = TrulicParser.Parse(inRow
                ? $$"""
                    module Test.Compared
                    type Kg: Integer
                    pure Same(value: {{type.AsType}}): {{type.AsType}} {
                      return value

                      verify "row" { ({{type.Sample}}) == {{literal.AsLiteral}} }
                    }
                    """
                : $$"""
                    module Test.Compared
                    type Kg: Integer
                    pure Is(value: {{type.AsType}}): Boolean {
                      return value == {{literal.AsLiteral}}

                      verify "row" { ({{type.Sample}}) == false }
                    }
                    """);
            var analysis = SemanticAnalyzer.Analyze([module]);
            var errors = analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            if (Runs(type, literal, inRow) != (errors.Count == 0))
                wrong.Add($"{name}: {(errors.Count == 0 ? "no error" : errors[0].Message)}");
            else if (errors.Count == 0)
            {
                var both = CoreEvaluatorParity.Compare([.. analysis.Modules], ["Compared.trulic"], config: null);
                if (!both.Ran || both.Compared != 1 || both.Mismatches.Count > 0)
                    wrong.Add($"{name}: {both.Report}");
                Interlocked.Increment(ref ran);
            }
        });

        Assert.Empty(wrong.Order(StringComparer.Ordinal));
        Assert.Equal(cases.Count(item => Runs(item.type, item.literal, item.inRow)), ran);
        Assert.True(ran > 40, $"only {ran} comparisons ran");
    }
}
