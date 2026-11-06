using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// An identifier is read in NFC, but a position is a place in the text the
/// author wrote. A name spelled decomposed (NFD) is wider in the source than
/// the name it reads as, so a column or a span computed from the name's
/// length lands short of where the source puts it. Each case spells its
/// names with two decomposable letters, composed and decomposed, and asserts
/// the column against the source text or the edited text exactly.
/// </summary>
public class NameSourceWidthTests
{
    public static readonly TheoryData<string> Spellings = new() { "NFC", "NFD" };

    private static string Spelled(string name, string spelling) =>
        spelling == "NFC" ? name.Normalize(NormalizationForm.FormC) : name.Normalize(NormalizationForm.FormD);

    /// <summary>The 1-based line and column of <paramref name="text"/>'s
    /// first occurrence in <paramref name="source"/>, counted in the source's
    /// own characters.</summary>
    private static (int Line, int Column) Where(string source, string text)
    {
        var lines = source.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains(text, StringComparison.Ordinal));
        return (line + 1, lines[line].IndexOf(text, StringComparison.Ordinal) + 1);
    }

    private static List<Diagnostic> Analyze(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics];

    /// <summary>A path headed by a value (a parameter), read as a value and
    /// as a call. The analysis reads the value form as a member access, whose
    /// name it places from the access's own end.</summary>
    private static string Dotted(string spelling, string read)
    {
        var name = Spelled("fäcë", spelling);
        return $"module Test.Width\n\npure Size({name}: String): Integer\n  verify \"two\" {{ (\"ab\") == 2 }}\n{{\n  return {name}.{read};\n}}\n";
    }

    public static readonly TheoryData<string, string> DottedCells = new()
    {
        { "NFC", "length" }, { "NFD", "length" }, { "NFC", "length()" }, { "NFD", "length()" },
    };

    [Theory]
    [MemberData(nameof(DottedCells))]
    public void AnOldSpellingAfterADottedReceiver_IsReportedAtItsName(string spelling, string read)
    {
        var source = Dotted(spelling, read);
        var reported = Assert.Single(Analyze(source), d => d.Code == DiagnosticCodes.MemberSpelling);

        var (line, column) = Where(source, ".length");
        Assert.Equal((line, column + 1), (reported.Location.Line, reported.Location.Column));
    }

    [Theory]
    [MemberData(nameof(DottedCells))]
    public void AnOldSpellingAfterADottedReceiver_IsFixedInPlace(string spelling, string read)
    {
        var source = Dotted(spelling, read);

        Assert.Equal(source.Replace("." + read + ";", ".Length;", StringComparison.Ordinal), MemberSpellingRewriter.Rewrite(source).Output);
    }

    private static string Expectation(string spelling)
    {
        var field = Spelled("Nämë", spelling);
        return $"module Test.Width\n\nshape Tag {{\n  {field}: String\n}}\n\npure Make(): Tag\n"
            + $"  verify \"made\" {{ () is {{ {field}.length: 2 }} }}\n{{\n  return Tag {{ {field}: \"ab\" }};\n}}\n";
    }

    [Theory]
    [MemberData(nameof(Spellings))]
    public void AnOldSpellingInAnExpectationPath_IsReportedAtItsName(string spelling)
    {
        var source = Expectation(spelling);
        var reported = Assert.Single(Analyze(source), d => d.Code == DiagnosticCodes.MemberSpelling);

        var (line, column) = Where(source, ".length");
        Assert.Equal((line, column + 1), (reported.Location.Line, reported.Location.Column));
    }

    [Theory]
    [MemberData(nameof(Spellings))]
    public void AnOldSpellingInAnExpectationPath_IsFixedInPlace(string spelling)
    {
        var source = Expectation(spelling);

        Assert.Equal(source.Replace(".length", ".Length", StringComparison.Ordinal), MemberSpellingRewriter.Rewrite(source).Output);
    }

    /// <summary>A path headed by a type reaches the old spelling through its
    /// segments, each of which may be written decomposed.</summary>
    private static string TypeHeaded(string spelling, string read)
    {
        var (union, open, closed) = (Spelled("Stätüs", spelling), Spelled("Öpën", spelling), Spelled("Clösëd", spelling));
        return $"module Test.Width\n\nunion {union} {{\n  {open}\n  {closed}\n}}\n\npure Label(): String\n"
            + $"  verify \"open\" {{ () == \"x\" }}\n{{\n  return {union}.{open}.{read};\n}}\n";
    }

    [Theory]
    [InlineData("NFC", "text")]
    [InlineData("NFD", "text")]
    public void AnOldSpellingAfterATypeHeadedPath_IsReportedAtItsName(string spelling, string read)
    {
        var source = TypeHeaded(spelling, read);
        var reported = Assert.Single(Analyze(source), d => d.Code == DiagnosticCodes.MemberSpelling);

        var (line, column) = Where(source, ".text");
        Assert.Equal((line, column + 1), (reported.Location.Line, reported.Location.Column));
    }

    [Theory]
    [InlineData("NFC", "text")]
    [InlineData("NFD", "text")]
    public void AnOldSpellingAfterATypeHeadedPath_IsFixedInPlace(string spelling, string read)
    {
        var source = TypeHeaded(spelling, read);

        Assert.Equal(source.Replace("." + read + ";", ".Text;", StringComparison.Ordinal), MemberSpellingRewriter.Rewrite(source).Output);
    }

    /// <summary>A chained expectation writes its path once, before the
    /// comparisons, joined by either chain operator.</summary>
    private static string Chain(string spelling, string join)
    {
        var field = Spelled("Nämë", spelling);
        return $"module Test.Width\n\nshape Tag {{\n  {field}: String\n}}\n\npure Make(): Tag\n"
            + $"  verify \"made\" {{ () is {{ {field}.length: > 1 {join} < 3 }} }}\n{{\n  return Tag {{ {field}: \"ab\" }};\n}}\n";
    }

    public static readonly TheoryData<string, string> ChainCells = new()
    {
        { "NFC", "&&" }, { "NFD", "&&" }, { "NFC", "||" }, { "NFD", "||" },
    };

    [Theory]
    [MemberData(nameof(ChainCells))]
    public void AnOldSpellingInAChainedExpectation_IsReportedAtItsName(string spelling, string join)
    {
        var source = Chain(spelling, join);
        var reported = Assert.Single(Analyze(source), d => d.Code == DiagnosticCodes.MemberSpelling);

        var (line, column) = Where(source, ".length");
        Assert.Equal((line, column + 1), (reported.Location.Line, reported.Location.Column));
    }

    [Theory]
    [MemberData(nameof(ChainCells))]
    public void AnOldSpellingInAChainedExpectation_IsFixedInPlace(string spelling, string join)
    {
        var source = Chain(spelling, join);

        Assert.Equal(source.Replace(".length", ".Length", StringComparison.Ordinal), MemberSpellingRewriter.Rewrite(source).Output);
    }

    /// <summary>A nested block writes its entries' paths inside the outer
    /// field's braces, as a plain value and as a chained comparison.</summary>
    private static string Nested(string spelling, string expectation)
    {
        var field = Spelled("Nämë", spelling);
        return $"module Test.Width\n\nshape Inner {{\n  {field}: String\n}}\n\nshape Tag {{\n  Child: Inner\n}}\n\npure Make(): Tag\n"
            + $"  verify \"made\" {{ () is {{ Child: {{ {field}.length: {expectation} }} }} }}\n{{\n"
            + $"  return Tag {{ Child: Inner {{ {field}: \"ab\" }} }};\n}}\n";
    }

    public static readonly TheoryData<string, string> NestedCells = new()
    {
        { "NFC", "2" }, { "NFD", "2" }, { "NFC", "> 1 && < 3" }, { "NFD", "> 1 && < 3" },
        { "NFC", "> 1 || < 3" }, { "NFD", "> 1 || < 3" },
    };

    [Theory]
    [MemberData(nameof(NestedCells))]
    public void AnOldSpellingInANestedExpectation_IsReportedAtItsName(string spelling, string expectation)
    {
        var source = Nested(spelling, expectation);
        var reported = Assert.Single(Analyze(source), d => d.Code == DiagnosticCodes.MemberSpelling);

        var (line, column) = Where(source, ".length");
        Assert.Equal((line, column + 1), (reported.Location.Line, reported.Location.Column));
    }

    [Theory]
    [MemberData(nameof(NestedCells))]
    public void AnOldSpellingInANestedExpectation_IsFixedInPlace(string spelling, string expectation)
    {
        var source = Nested(spelling, expectation);

        Assert.Equal(source.Replace(".length", ".Length", StringComparison.Ordinal), MemberSpellingRewriter.Rewrite(source).Output);
    }

    /// <summary>A <c>forall</c> binding named in PascalCase is underlined
    /// across its name as written, in a function's claim and in a
    /// transition block's.</summary>
    [Theory]
    [InlineData("NFC", "function")]
    [InlineData("NFD", "function")]
    [InlineData("NFC", "transitions")]
    [InlineData("NFD", "transitions")]
    public void APascalCaseForallBinding_SpansItsNameAsWritten(string spelling, string owner)
    {
        var name = Spelled("Fäcë", spelling);
        var source = owner == "function"
            ? $"module Test.Width\n\npure Same(n: Integer): Integer\n  verify \"one\" {{ (1) == 1 }}\n"
              + $"  verify \"any\" forall ({name}: Integer) {{ ({name}) == {name} }}\n{{\n  return n;\n}}\n"
            : "module Test.Width\n\nunion Job {\n  Candidate\n  Failed\n\n  transitions {\n    Fail(tries: Integer): Candidate => Failed\n\n"
              + $"    verify \"fails\" forall (state, {name}: Integer) where {name} > 0 {{\n      Fail(state, {name}) == Failed\n    }}\n  }}\n}}\n";
        var reported = Assert.Single(Analyze(source), d => d.Code == DiagnosticCodes.PascalCaseValueName);

        var (line, column) = Where(source, name);
        Assert.Equal((line, column, name.Length), (reported.Location.Line, reported.Location.Column, reported.Length));
    }

    /// <summary>A row label that names no parameter is underlined across its
    /// label as written.</summary>
    [Theory]
    [MemberData(nameof(Spellings))]
    public void AnUnknownRowLabel_SpansItsLabelAsWritten(string spelling)
    {
        var label = Spelled("fäcë", spelling);
        var source = $"module Test.Width\n\npure Same(n: Integer): Integer\n  verify \"one\" {{ ({label}: 1) == 1 }}\n{{\n  return n;\n}}\n";
        var reported = Assert.Single(Analyze(source), d => d.Code == DiagnosticCodes.UnknownRowLabel);

        var (line, column) = Where(source, label);
        Assert.Equal((line, column, label.Length), (reported.Location.Line, reported.Location.Column, reported.Length));
    }

    /// <summary>A value member the receiver does not carry, written
    /// decomposed, is reported at a place the source holds: the receiver or
    /// the member's name, the same one in either spelling.</summary>
    [Theory]
    [MemberData(nameof(Spellings))]
    public void AnUnknownValueMemberSpelledDecomposed_IsReportedWhereTheSourceHasIt(string spelling)
    {
        var member = Spelled("Lëngthÿ", spelling);
        var source = $"module Test.Width\n\npure Size(s: String): Integer\n  verify \"two\" {{ (\"ab\") == 2 }}\n{{\n  return s.{member};\n}}\n";
        var error = Assert.Single(Analyze(source), d => d.Severity == DiagnosticSeverity.Error
                                                        && d.Code != DiagnosticCodes.MissingHappyPathVerification);

        var receiver = Where(source, "s." + member);
        var name = Where(source, member);
        Assert.True(
            (error.Location.Line, error.Location.Column) == receiver || (error.Location.Line, error.Location.Column) == name,
            $"{error.Code} at {error.Location.Line}:{error.Location.Column}; the receiver is at {receiver}, the name at {name}: {error.Message}");
    }

    /// <summary>A member the receiver does not carry is reported at the call
    /// (its receiver), which no name's length places, written composed or
    /// decomposed.</summary>
    [Theory]
    [MemberData(nameof(Spellings))]
    public void AnUnknownMemberSpelledDecomposed_IsReportedAtTheCall(string spelling)
    {
        var member = Spelled("cöünt", spelling);
        var source = $"module Test.Width\n\npure Size(s: String): Integer\n  verify \"two\" {{ (\"ab\") == 2 }}\n{{\n  return s.{member}(1);\n}}\n";
        var error = Assert.Single(Analyze(source), d => d.Code == DiagnosticCodes.UndefinedSymbol);

        Assert.Equal(Where(source, "s." + member), (error.Location.Line, error.Location.Column));
    }

    /// <summary>A parameter named in PascalCase is underlined across its
    /// name as written, and <c>compile fix</c> renames every use.</summary>
    private static string PascalValue(string spelling)
    {
        var name = Spelled("Fäcë", spelling);
        return $"module Test.Width\n\npure Twice({name}: Integer): Integer\n  verify \"two\" {{ (1) == 2 }}\n{{\n"
            + $"  return {name} + {name};\n}}\n";
    }

    [Theory]
    [MemberData(nameof(Spellings))]
    public void APascalCaseValueName_SpansItsNameAsWritten(string spelling)
    {
        var source = PascalValue(spelling);
        var name = Spelled("Fäcë", spelling);
        var reported = Assert.Single(Analyze(source), d => d.Code == DiagnosticCodes.PascalCaseValueName);

        var (line, column) = Where(source, name);
        Assert.Equal((line, column, name.Length), (reported.Location.Line, reported.Location.Column, reported.Length));
    }

    [Theory]
    [MemberData(nameof(Spellings))]
    public void APascalCaseValueName_IsFixedAtEveryUse(string spelling)
    {
        var source = PascalValue(spelling);

        Assert.Equal(
            source.Replace(Spelled("Fäcë", spelling), "fäcë", StringComparison.Ordinal),
            ValueNameCaseRewriter.Rewrite(source).Output);
    }

    /// <summary>A row input supplied twice is underlined across its label as
    /// written.</summary>
    [Theory]
    [MemberData(nameof(Spellings))]
    public void ADuplicateRowLabel_SpansItsLabelAsWritten(string spelling)
    {
        var name = Spelled("fäcë", spelling);
        var source = $"module Test.Width\n\npure Same({name}: Integer): Integer\n"
            + $"  verify \"one\" {{ ({name}: 1) == 1 }}\n  verify \"twice\" {{ ({name}: 1, {name}: 2) == 1 }}\n{{\n  return {name};\n}}\n";
        var reported = Assert.Single(Analyze(source), d => d.Code == DiagnosticCodes.DuplicateRowInput);

        var lines = source.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains("\"twice\"", StringComparison.Ordinal));
        var column = lines[line].LastIndexOf(name, StringComparison.Ordinal) + 1;
        Assert.Equal((line + 1, column, name.Length), (reported.Location.Line, reported.Location.Column, reported.Length));
    }

    /// <summary>A positional input that fills a parameter or a capability a
    /// label already filled is underlined across the input as written, not by
    /// the length of the name it repeats.</summary>
    [Theory]
    [InlineData("NFC", "parameter")]
    [InlineData("NFD", "parameter")]
    [InlineData("NFC", "capability")]
    public void ADuplicatePositionalInput_SpansTheInputAsWritten(string spelling, string slot)
    {
        var name = Spelled("fäcë", spelling);
        var (source, repeated) = slot == "parameter"
            ? ($"module Test.Width\n\npure Same({name}: Integer): Integer\n  verify \"one\" {{ ({name}: 1, 2) == 1 }}\n{{\n  return {name};\n}}\n",
                "2")
            : ("module Test.Width\n\ncontextual Stamp(): Integer using [Moment]\n"
               + "  verify \"one\" { (Moment: \"2026-01-01T00:00:00Z\", \"2026-01-02T00:00:00Z\") == 1 }\n{\n  return 1;\n}\n",
                "\"2026-01-02T00:00:00Z\"");
        var reported = Assert.Single(Analyze(source), d => d.Code == DiagnosticCodes.DuplicateRowInput);

        var (line, column) = Where(source, repeated + ")");
        Assert.Equal((line, column, repeated.Length), (reported.Location.Line, reported.Location.Column, reported.Length));
    }

    /// <summary>A bare variant two unions declare, with no slot to pick one,
    /// is underlined across its name as written, not across its payload:
    /// payload-free, positional, a named record, and a named record written
    /// over several lines.</summary>
    [Theory]
    [InlineData("NFC", "free")]
    [InlineData("NFD", "free")]
    [InlineData("NFC", "positional")]
    [InlineData("NFD", "positional")]
    [InlineData("NFC", "named")]
    [InlineData("NFD", "named")]
    [InlineData("NFC", "multiline")]
    [InlineData("NFD", "multiline")]
    public void ABareVariantWithoutItsUnion_SpansItsNameAsWritten(string spelling, string form)
    {
        var variant = Spelled("Öpën", spelling);
        var declared = form == "free" ? "Öpën" : "Öpën(Item: Integer)";
        var value = form switch
        {
            "free" => variant,
            "positional" => variant + "(1)",
            "named" => variant + " { Item: 1 }",
            _ => variant + " {\n    Item: 1\n  }",
        };
        var source = $"module Test.Width\n\nunion Door {{\n  {declared}\n  Shut\n}}\n\nunion Gate {{\n  {declared}\n  Locked\n}}\n\n"
            + $"pure Check(): Boolean\n  verify \"no\" {{ () == false }}\n{{\n  let d = {value};\n  return false;\n}}\n";
        var reported = Assert.Single(Analyze(source), d => d.Code == DiagnosticCodes.BareVariantValueWithoutUnion);

        var (line, column) = Where(source, "= " + variant);
        Assert.Equal((line, column + 2, variant.Length), (reported.Location.Line, reported.Location.Column, reported.Length));
    }

    /// <summary>The removed <c>namespace</c> clause's span covers the clause
    /// as written, so <c>compile fix</c> deletes it whole.</summary>
    [Theory]
    [MemberData(nameof(Spellings))]
    public void TheRemovedNamespaceClause_SpansItsOperandAsWritten(string spelling)
    {
        var clause = $"namespace Acme.{Spelled("Bïllïng", spelling)}";
        var source = $"module Test.Width\n{clause}\n\nshape Tag {{\n  Name: String\n}}\n";

        var reported = Assert.Single(TrulicParser.TryParse(source).Diagnostics, d => d.Code == DiagnosticCodes.NamespaceClauseRemoved);

        Assert.Equal((2, 1, clause.Length), (reported.Location.Line, reported.Location.Column, reported.Length));
    }
}
