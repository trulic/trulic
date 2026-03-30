using System.Reflection;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Tests.Diagnostics;

public class DiagnosticTests
{
    [Fact]
    public void Diagnostic_ToString_FormatsCorrectly()
    {
        var diag = new Diagnostic(
            "TRULIC2001",
            "Undefined type 'Foo'",
            DiagnosticSeverity.Error,
            new SourceLocation(10, 5));

        Assert.Equal("Error TRULIC2001 (10,5): Undefined type 'Foo'", diag.ToString());
    }

    [Fact]
    public void Diagnostic_ToString_Warning()
    {
        var diag = new Diagnostic(
            "TRULIC2011",
            "Transition not exhaustive",
            DiagnosticSeverity.Warning,
            new SourceLocation(1, 1));

        Assert.Equal("Warning TRULIC2011 (1,1): Transition not exhaustive", diag.ToString());
    }

    [Fact]
    public void Diagnostic_ToString_Info()
    {
        var diag = new Diagnostic(
            "TRULIC0000",
            "Note",
            DiagnosticSeverity.Info,
            new SourceLocation(0, 0));

        Assert.StartsWith("Info", diag.ToString());
    }

    [Fact]
    public void DiagnosticCodes_AllUnique()
    {
        var fields = typeof(DiagnosticCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToList();

        var values = fields.Select(f => (string)f.GetRawConstantValue()!).ToList();

        Assert.Equal(values.Count, values.Distinct().Count());
        Assert.True(fields.Count > 0, "Expected at least one diagnostic code");
    }

    [Fact]
    public void DiagnosticCodes_AllFollowTrulicPrefix()
    {
        var fields = typeof(DiagnosticCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string));

        foreach (var field in fields)
        {
            var value = (string)field.GetRawConstantValue()!;
            Assert.StartsWith("TRULIC", value);
        }
    }

    [Fact]
    public void Diagnostic_RecordEquality()
    {
        var loc = new SourceLocation(1, 1);
        var a = new Diagnostic("TRULIC1001", "msg", DiagnosticSeverity.Error, loc);
        var b = new Diagnostic("TRULIC1001", "msg", DiagnosticSeverity.Error, loc);

        Assert.Equal(a, b);
    }
}
