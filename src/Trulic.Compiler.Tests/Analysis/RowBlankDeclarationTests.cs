using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// <c>___</c> is the blank of a suggested row (#1276 Q2), the one <c>__</c>
/// word the lexer takes as a name so that a row with it parses. It is no
/// name a program may declare: in every declaration and binding position it
/// is <see cref="DiagnosticCodes.DoubleUnderscoreIdentifier"/>, as every
/// other <c>__</c> word is (review N9).
/// </summary>
public class RowBlankDeclarationTests
{
    private static string[] Errors(string source) =>
    [
        .. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"),
    ];

    private const string Reserved =
        "Identifier '___' may not start with a double underscore: `___` is only the blank of a suggested row's expected value";

    [Theory]
    [InlineData("parameter",
        "pure Twice(___: Integer): Integer\n  verify \"t\" {\n    (1) == 2\n  }\n{\n  return 2;\n}", 3, 12)]
    [InlineData("let binding",
        "pure Twice(n: Integer): Integer\n  verify \"t\" {\n    (1) == 2\n  }\n{\n  let ___ = n;\n  return n * 2;\n}", 8, 3)]
    [InlineData("lambda parameter",
        "pure Twice(xs: List<Integer>): List<Integer>\n  verify \"t\" {\n    ([1]) == [2]\n  }\n{\n  return xs.map(___ => 2);\n}", 8, 17)]
    [InlineData("forall binding",
        "pure Twice(n: Integer): Integer\n  verify \"t\" {\n    (1) == 2\n  }\n  verify \"all\" forall (___: Integer) {\n    (1) == 2\n  }\n{\n  return n * 2;\n}", 7, 24)]
    [InlineData("arm binding",
        "pure Twice(n: Option<Integer>): Integer\n  verify \"t\" {\n    (Some(1)) == 2\n    (None) == 0\n  }\n{\n  return match n {\n    Some(___) => 2\n    None => 0\n  };\n}", 10, 10)]
    public void TheRowBlank_IsRefusedAsAValueName(string kind, string function, int line, int column)
    {
        Assert.NotEmpty(kind);
        Assert.Equal(
            [$"TRULIC1008 {line}:{column} {Reserved}"],
            Errors("module Probe.App\n\n" + function));
    }

    /// <summary>A field or a variant is a PascalCase name, so the parser
    /// already refuses <c>___</c> there.</summary>
    [Theory]
    [InlineData("shape Pair {\n  ___: Integer\n}\n", "TRULIC1001 4:3 expected a name for the field name, found `___`")]
    [InlineData("union Light {\n  ___\n}\n", "TRULIC1001 4:3 expected a name for the variant name, found `___`")]
    public void TheRowBlank_IsRefusedAsAFieldOrVariantName_ByTheParser(string declaration, string error)
    {
        var (module, diagnostics) = TrulicParser.TryParse("module Probe.App\n\n" + declaration);

        Assert.Null(module);
        Assert.Equal([error], diagnostics.Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }
}
