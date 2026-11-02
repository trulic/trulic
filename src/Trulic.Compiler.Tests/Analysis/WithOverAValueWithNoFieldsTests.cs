using System;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A <c>with</c> copies a shape, an entity or the union case a pattern binds.
/// Over any other value (a scalar, a list, an option, an enum, a whole union,
/// an alias over one) it passed analysis and failed the host compile
/// (TRULIC0001, "'long' does not contain a definition for 'X'"). It is
/// <c>TRULIC2010</c> at the <c>with</c>, which says the value has no fields to
/// set.
/// </summary>
public class WithOverAValueWithNoFieldsTests
{
    private const string Declarations = """
        module P4.NoFields

        type Count: Integer
          check value >= 0 rejects Neg("never negative")

        union Light {
          Red
          Green(Level: Integer)
        }

        enum Mode {
          On
          Off
        }

        shape Box {
          N: Integer
        }

        """;

    private static string Function(string parameter, string type, string row, string body) => $$"""
        pure F({{parameter}}: {{type}}): {{type}}
          verify "f" {
            {{row}}
          }
        {
          {{body}}
        }
        """;

    private static System.Collections.Generic.List<Diagnostic> Errors(string function) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(Declarations + function)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

    [Theory]
    [InlineData("n", "Integer", "(1) == 1", "`n` is a `Integer`, which has no fields to set")]
    [InlineData("s", "String", "(\"a\") == \"a\"", "`s` is a `String`, which has no fields to set")]
    [InlineData("c", "Count", "(1) == 1", "`c` is a `Count`, an alias over `Integer`, which has no fields to set")]
    [InlineData("xs", "List<Integer>", "([1]) == [1]", "`xs` is a `List<Integer>`, which has no fields to set")]
    [InlineData("o", "Option<Integer>", "(None) == None", "`o` is a `Option<Integer>`, which has no fields to set")]
    [InlineData("m", "Mode", "(Mode.On) == Mode.On", "`m` is a `Mode`, which has no fields to set")]
    public void AWithOverAValueWithNoFields_IsRefused(string parameter, string type, string row, string described)
    {
        var errors = Errors(Function(parameter, type, row, $"return {parameter} with {{ X: 1 }};"));
        var refused = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.InvalidFieldAccess, refused.Code);
        Assert.StartsWith("`with` copies a shape or an entity, and " + described, refused.Message, StringComparison.Ordinal);
        Assert.Contains("shape or an entity", refused.Help, StringComparison.Ordinal);
    }

    [Fact]
    public void AWithOverAWholeUnion_IsRefused_NamingTheCaseToCopy()
    {
        var errors = Errors(Function("l", "Light", "(Light.Red) == Light.Red", "return l with { Level: 1 };"));
        var refused = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.InvalidFieldAccess, refused.Code);
        Assert.StartsWith("`with` copies a shape or an entity, and `l` is a `Light`, a union, which has no fields to set",
            refused.Message, StringComparison.Ordinal);
        Assert.Contains("Green g => g with", refused.Help, StringComparison.Ordinal);
    }

    [Fact]
    public void AWithOverACaseAPatternBinds_OrARecord_IsCopied()
    {
        Assert.Empty(Errors(Function("l", "Light", "(Light.Red) == Light.Red",
            "return match l {\n    Red => l\n    Green g => g with { Level: g.Level + 1 }\n  };")));
        Assert.Empty(Errors(Function("b", "Box", "(Box { N: 1 }) is { N: 2 }", "return b with { N: 2 };")));
    }
}
