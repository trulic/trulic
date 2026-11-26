using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class RejectionContract1517Tests
{
    private const string Alias = "type Code: Integer check value > 0 rejects Worse verify \"code\" { (1) == 1\n(0) rejects Worse }\n";

    [Theory]
    [InlineData("reject Mk(n);", "E")]
    [InlineData("reject n.Mk();", "E")]
    [InlineData("check", "E")]
    [InlineData("check-ufcs", "E")]
    [InlineData("reject Mk(n);", "E | Other")]
    [InlineData("reject n.Mk();", "E | Other")]
    [InlineData("check", "E | Other")]
    [InlineData("check-ufcs", "E | Other")]
    public void ErrorProducingCall_IsAValue(string head, string clause)
    {
        var source = "module Test.Calls\nerror E { Bad }\nerror Other { Spare }\n"
            + "pure Mk(n: Integer): E verify \"mk\" { (7) == E.Bad } { return E.Bad; }\n"
            + $"pure F(n: Integer): Integer rejects {clause}\n"
            + (head.StartsWith("check", StringComparison.Ordinal) ? "check n != 7 rejects " + (head == "check-ufcs" ? "n.Mk()" : "Mk(n)") + "\n" : "")
            + (clause.Contains('|') ? "check n != 8 rejects Other.Spare\n" : "")
            + "verify \"f\" { (1) == 1\n(7) rejects E.Bad\n"
            + (clause.Contains('|') ? "(8) rejects Other.Spare\n" : "") + "}\n{ "
            + (head.StartsWith("check", StringComparison.Ordinal) ? "" : $"if (n == 7) {{ {head} }} ") + "return n; }";
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        Assert.Equal(head.StartsWith("check", StringComparison.Ordinal)
                ? new[] { DiagnosticCodes.DeadContractMember }
                : new[] { DiagnosticCodes.DeadContractMember, DiagnosticCodes.IfRejectShouldBePrecondition },
            result.Diagnostics.Select(d => d.Code).Order(StringComparer.Ordinal));
    }

    public static IEnumerable<object[]> ForeignRows()
    {
        foreach (var record in new[] { false, true })
            foreach (var imported in new[] { false, true })
                foreach (var suffix in new[] { "", "(\"x\")", " { Foo: 1 }" })
                    yield return [record, imported, suffix];
    }

    [Fact]
    public void ForeignRowPopulation_IsTwelve() => Assert.Equal(12, ForeignRows().Count());

    [Theory]
    [MemberData(nameof(ForeignRows))]
    public void ForeignAliasRow_ReportsOwnerBeforePayload(bool record, bool imported, string suffix)
    {
        var declarations = record ? "shape Code { N: Integer\n check N > 0 rejects Worse }\n" : Alias;
        var expected = (imported ? "L." : "") + "Code.Worse" + suffix;
        var source = "module Test.Rows\n" + (imported ? "import Test.Lib as L\n" : declarations) + "error Fault { Bad }\n"
            + "pure F(n: Integer): Integer rejects Fault.Bad check n != 7 rejects Fault.Bad\n"
            + $"verify \"f\" {{ (1) == 1\n(7) rejects Fault.Bad\n(7) rejects {expected} }} {{ return n; }}";
        var modules = imported ? new[] { TrulicParser.Parse("module Test.Lib\n" + declarations), TrulicParser.Parse(source) } : new[] { TrulicParser.Parse(source) };
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        var diagnostic = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.ClosedRejectionSetViolation, diagnostic.Code);
        Assert.Equal($"Rejection '{(imported ? "L." : "")}Code.Worse' belongs to 'Code', not to 'Fault.Bad', in function 'F'.", diagnostic.Message);
        Assert.Equal(source[..source.LastIndexOf(expected, StringComparison.Ordinal)].Count(c => c == '\n') + 1, diagnostic.Location.Line);
        Assert.Equal(13, diagnostic.Location.Column);
    }

    [Theory]
    [InlineData("Worse(\"x\")")]
    [InlineData("Code.Worse(\"x\")")]
    public void FunctionCheck_CannotSupplyAnAliasMessage(string head)
    {
        var source = "module Test.Messages\n" + Alias
            + $"pure F(n: Integer): Integer rejects Code.Worse check n != 7 rejects {head}\n"
            + "verify \"f\" { (1) == 1\n(7) rejects Code.Worse } { return n; }";
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        var diagnostic = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.RejectionMessageAsPayload, diagnostic.Code);
        Assert.Equal("'Code.Worse' is named, not built: the text after it in the type's check is the check's message, not a payload.", diagnostic.Message);
        var at = source.IndexOf("rejects " + head, StringComparison.Ordinal) + "rejects ".Length;
        Assert.Equal(source[..at].Count(c => c == '\n') + 1, diagnostic.Location.Line);
        Assert.Equal(at - source.LastIndexOf('\n', at), diagnostic.Location.Column);
    }

    [Theory]
    [InlineData("Mk(n)")]
    [InlineData("n.Mk()")]
    public void ForeignErrorCall_CannotBypassTheClause(string head)
    {
        var source = "module Test.ForeignCall\nerror E { Bad }\nerror Other { Spare }\n"
            + "pure Mk(n: Integer): Other verify \"mk\" { (7) == Other.Spare } { return Other.Spare; }\n"
            + $"pure F(n: Integer): Integer rejects E check n != 7 rejects {head}\n"
            + "verify \"f\" { (1) == 1 } { return n; }";
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Equal(new[] { DiagnosticCodes.ClosedRejectionSetViolation }, errors.Select(d => d.Code));
    }

    [Theory]
    [InlineData("Mk(n)")]
    [InlineData("n.Mk()")]
    [InlineData("n")]
    public void NonErrorValue_CannotBypassTheClause(string head)
    {
        var source = "module Test.NonError\nerror E { Bad }\n"
            + "pure Mk(n: Integer): Integer verify \"mk\" { (7) == 7 } { return n; }\n"
            + "pure F(n: Integer): Integer rejects E\n"
            + (head == "n" ? "" : $"check n != 7 rejects {head}\n")
            + "verify \"f\" { (1) == 1 } { "
            + (head == "n" ? "if (n == 7) { reject n; } " : "") + "return n; }";
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Equal(new[] { DiagnosticCodes.ClosedRejectionSetViolation }, errors.Select(d => d.Code));
    }

    [Fact]
    public void RefusedBracedHead_HasNoPreconditionFinding()
    {
        var module = TrulicParser.Parse("module Test.Fix\n" + Alias
            + "pure F(n: Integer): Integer rejects Code.Worse verify \"f\" { (1) == 1\n(7) rejects Code.Worse } "
            + "{ if (n == 7) { reject Code.Worse {}; } return n; }");
        Assert.Empty(IfRejectPreconditionAnalyzer.Collect(module));
    }
}
