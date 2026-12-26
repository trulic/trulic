using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>TRULIC2232 (#819): an import, or a name of an import list, that the module uses nowhere.</summary>
public class UnusedImportAnalyzerTests
{
    private const string Library = """
        module P.Lib

        type Money: Integer
        const Limit: Integer = 10
        shape Order { Total: Money }
        enum Color { Red, Blue }
        union Fig { Circle(R: Integer), Dot }
        error Refused { TooHigh(N: Integer) }
        trait Named { Label: String }
        tag Owner propagates
        private type Hidden: Integer
        pure Twice(n: Integer): Integer { return n * 2 }
        """;

    private static List<Diagnostic> Analyze(params string[] sources) =>
        [.. SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]).Diagnostics];

    private static string[] Unused(string app) =>
        [.. Analyze(Library, app).Where(d => d.Code == DiagnosticCodes.UnusedImport)
            .Select(d => $"{d.Severity} {d.Location.Line}:{d.Location.Column}+{d.Length} {d.Message} | {d.Fix?.Title}")];

    [Theory]
    [InlineData("import P.Lib", "Warning 3:1+12 `P.Lib` is imported, but nothing in this module uses it | Remove the import of `P.Lib`")]
    [InlineData("import P.Lib as L", "Warning 3:1+17 `P.Lib` is imported, but nothing in this module uses it | Remove the import of `P.Lib`")]
    [InlineData("import P.Lib { Order, Color }", "Warning 3:1+29 `P.Lib` is imported, but nothing in this module uses it | Remove the import of `P.Lib`")]
    [InlineData("import P.Lib { Twice, Color }", "Warning 3:23+5 `Color` is imported from `P.Lib`, but nothing in this module uses it | Remove `Color` from the import of `P.Lib`")]
    public void AnImportThatNothingUses_IsReportedAtWhatCanGo(string import, string expected) =>
        Assert.Equal([expected], Unused($"module P.App\n\n{import}\n\npure Run(n: Integer): Integer {{ return {(import.Contains("Twice", StringComparison.Ordinal) ? "Twice(n)" : "n")} }}\n"));

    /// <summary>Each construct that reads an imported name keeps the import.</summary>
    [Theory]
    [InlineData("Money", "pure Run(n: Money): Integer { return 1 }")]
    [InlineData("Money", "type Price: Money")]
    [InlineData("Money", "shape Line { Price: List<Option<Money>> }")]
    [InlineData("Limit", "pure Run(n: Integer): Integer { return n + Limit }")]
    [InlineData("Twice", "pure Run(n: Integer): Integer { return n\n  verify \"rows\" { (1) == Twice(1) - 1 } }")]
    [InlineData("Color", "pure Run(n: Integer): Boolean { return Color.Red == Color.Blue }")]
    [InlineData("Order", "pure Run(n: Integer): Integer { let o = Order { Total: n }; return 1 }")]
    [InlineData("Refused", "pure Run(n: Integer): Integer rejects Refused check n < 3 rejects Refused.TooHigh(n) { return n }")]
    [InlineData("Named", "shape Item : Named { Label: String }")]
    [InlineData("Owner", "@Owner\nshape Item { Label: String }")]
    [InlineData("Order", "/// Prices an `Order`.\npure Run(n: Integer): Integer { return n }")]
    [InlineData("Order", "rationale { The limit of `Order.Total`. }\npure Run(n: Integer): Integer { return n }")]
    public void AUsedName_KeepsItsImport(string name, string use) =>
        Assert.Empty(Unused($"module P.App\nimport P.Lib {{ {name} }}\n{use}\n"));

    /// <summary>A doc comment names a declaration by its identifier, which can hold combining marks.</summary>
    [Theory]
    [InlineData("Price\u0930\u093E\u0936\u093F", "Price\u0930\u093E\u0936\u093F")]
    [InlineData("Caf\u00E9", "Cafe\u0301")]
    [InlineData("Cafe\u0301", "Caf\u00E9")]
    public void ANameWithCombiningMarksInADocComment_KeepsItsImport(string declared, string written) =>
        Assert.Empty(Analyze($"module P.Lib\ntype {declared}: Integer\n",
                $"module P.App\nimport P.Lib {{ {declared} }}\n/// Prices a `{written}`.\npure Run(n: Integer): Integer {{ return n }}\n")
            .Where(d => d.Code == DiagnosticCodes.UnusedImport));

    /// <summary>A case, a qualifier and the case that an extern adds name the import without the name of a declaration.</summary>
    [Theory]
    [InlineData("import P.Lib { Fig }", "pure Run(f: Integer): Integer { return match Circle(f) { Circle(r) => r, Dot => 0 } }")]
    [InlineData("import P.Lib { Refused }", "pure Run(r: Boolean): Boolean { return r == (TooHigh(1) == TooHigh(2)) }")]
    [InlineData("import P.Lib { Refused }", "pure Run(n: Integer): Integer { let h = Unexpected { Extern: \"x\", ExceptionType: \"y\", Detail: \"z\" }; return n }")]
    [InlineData("import P.Lib as L", "pure Run(n: Integer): Integer { return L.Twice(n) }")]
    [InlineData("import P.Lib", "pure Run(n: Integer): Integer { return Lib.Twice(n) }")]
    public void ACaseOrAQualifier_KeepsItsImport(string import, string use) =>
        Assert.Empty(Unused($"module P.App\n{import}\n{use}\n"));

    /// <summary>An import with a report of its own, and one the author is still to complete, get no second report.</summary>
    [Theory]
    [InlineData("import P.Missing", "pure Run(n: Integer): Integer { return n }", DiagnosticCodes.UnresolvedImport)]
    [InlineData("import P.Lib { Ghost }", "pure Run(n: Integer): Integer { return n }", DiagnosticCodes.UnresolvedImport)]
    [InlineData("import P.Lib { Hidden }", "pure Run(n: Integer): Integer { return n }", DiagnosticCodes.PrivateDeclarationImported)]
    [InlineData("import P.Lib { Order }", "shape Line { Price: Money }", DiagnosticCodes.UndefinedType)]
    public void AnImportWithItsOwnReport_IsNotAlsoUnused(string import, string use, string code) =>
        Assert.Equal([code], Analyze(Library, $"module P.App\n{import}\n{use}\n")
            .Select(d => d.Code).Where(c => c != DiagnosticCodes.MissingHappyPathVerification).Distinct());

    [Theory]
    [InlineData("import P.Lib { Money, Color, Order, Fig }", "import P.Lib { Order }")]
    [InlineData("import P.Lib { Order, Color, Fig }", "import P.Lib { Order }")]
    [InlineData("import P.Lib {\n  Color,\n  Order,\n  Fig\n}", "import P.Lib { Order }")]
    [InlineData("import P.Lib { Order }\nimport P.Lib as L { Color }", "import P.Lib { Order }")]
    public void TheFix_RemovesEachUnusedNameAtOnce(string imports, string expected)
    {
        var app = $"module P.App\n\n{imports}\n\npure Run(o: Order): Integer {{\n  return 1\n}}\n";

        var fixedApp = QualifierSpellingRewriter.Rewrite([Library, app])[1].Output;

        Assert.Equal($"module P.App\n\n{expected}\n\npure Run(o: Order): Integer {{\n    return 1\n}}\n", Trulic.Compiler.Formatting.Formatter.Format(fixedApp).Output);
        Assert.Empty(Unused(fixedApp));
    }

    /// <summary>A comment may explain the import, so its author removes both.</summary>
    [Theory]
    [InlineData("import P.Lib // The prices.", "| ")]
    [InlineData("import P.Lib { Order, Color /* The shades. */ }", "| Remove `Color` from the import of `P.Lib`")]
    [InlineData("import P.Lib { Order, /* The shades. */ Color }", "| ")]
    public void ACommentInTheRemovedText_LeavesTheEditToTheAuthor(string import, string expected) =>
        Assert.EndsWith(expected, Assert.Single(Unused($"module P.App\n{import}\npure Run(o: Integer): Integer {{ return {(import.Contains("Order", StringComparison.Ordinal) ? "Order { Total: o }.Total" : "o")} }}\n")), StringComparison.Ordinal);
}
