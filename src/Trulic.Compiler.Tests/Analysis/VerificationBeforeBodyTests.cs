using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>A function's verification between its signature and its body is TRULIC2212, and its fix moves the
/// blocks last into the body (ADR-0073). An extern has no body, so its blocks follow the signature.</summary>
public sealed class VerificationBeforeBodyTests
{
    private static Diagnostic[] Analyze(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics];

    [Fact]
    public void VerificationBeforeTheBody_IsAnError_WhoseFixMovesItLastIntoTheBody()
    {
        const string source = """
            module Test.Layout

            pure Double(n: Integer): Integer
              // The rows a reader checks first.
              verify "doubles" { (2) == 4 }
              verify "keeps the sign" forall (n) where n > 0 && n < 1000 {
                (n) > 0
              }
            {
              return n * 2
            }
            """;

        var finding = Assert.Single(Analyze(source), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(
            (DiagnosticCodes.VerificationBeforeBody, 5, 3,
                "the verification of `Double` comes before its body; a function's verification belongs last inside its body"),
            (finding.Code, finding.Location.Line, finding.Location.Column, finding.Message));

        var moved = Apply(source, finding.Fix!);
        Assert.Equal("""
            module Test.Layout

            pure Double(n: Integer): Integer
            {
              return n * 2

              // The rows a reader checks first.
              verify "doubles" { (2) == 4 }
              verify "keeps the sign" forall (n) where n > 0 && n < 1000 {
                (n) > 0
              }
            }
            """, moved);
        Assert.DoesNotContain(Analyze(moved), d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("""
        module Test.Layout

        pure Double(n: Integer): Integer {
          return n * 2

          verify "doubles" { (2) == 4 }
        }
        """)]
    [InlineData("""
        extern module Test.Hashes impl "Hashes.impl.cs"

        public extern Hash(data: Bytes): Bytes
          verify "vector" { (Bytes.Empty) == Bytes.Empty }
        """)]
    public void VerificationInItsPlace_IsNoError(string source) =>
        Assert.DoesNotContain(Analyze(source), d => d.Code == DiagnosticCodes.VerificationBeforeBody);

    private static string Apply(string source, SourceFix fix)
    {
        var lines = source.Split('\n');
        int Offset(SourceLocation at) => lines.Take(at.Line - 1).Sum(line => line.Length + 1) + at.Column - 1;
        foreach (var change in fix.Changes.OrderByDescending(c => Offset(c.Start)))
            source = source[..Offset(change.Start)] + change.Replacement + source[Offset(change.End)..];
        return source;
    }
}
