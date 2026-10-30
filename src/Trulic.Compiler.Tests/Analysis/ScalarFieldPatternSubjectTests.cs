using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A field pattern closes a <c>match</c> as a scalar pattern only over a
/// built-in scalar (#1249). A union may name a case like a scalar, and
/// <c>Date { At: _ }</c> over that union is the case, which leaves the other
/// cases open: the subject decides, not the pattern's head.
/// </summary>
public sealed class ScalarFieldPatternSubjectTests
{
    public static TheoryData<string> Scalars()
    {
        var data = new TheoryData<string>();
        foreach (var scalar in ScalarMemberPatterns.Scalars.Order(StringComparer.Ordinal))
            data.Add(scalar);
        return data;
    }

    private static List<Diagnostic> Diagnostics(string scalar, string arms) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Probe.CaseNamed

            union Stamp {
              {{scalar}}(At: Integer)
              Other(At: Integer)
            }

            pure Read(s: Stamp): Integer
              verify "rows" {
                (Stamp.{{scalar}}(1)) == 1
              }
            {
              return match s {
            {{arms}}
              };
            }
            """)]).Diagnostics
            .Where(d => d.Severity != DiagnosticSeverity.Info && d.Code != "TRULIC9001")];

    [Theory]
    [MemberData(nameof(Scalars))]
    public void ACaseNamedLikeAScalar_LeavesTheOtherCasesOpen(string scalar)
    {
        var diagnostics = Diagnostics(scalar, $"    {scalar} {{ At: _ }} => 1");

        var open = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.NonExhaustiveVariantMatch, open.Code);
        Assert.Contains("'Other'", open.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Scalars))]
    public void ACaseNamedLikeAScalar_LeavesTheNextArmReachable(string scalar)
    {
        var diagnostics = Diagnostics(scalar, $"    {scalar} {{ At: a }} => a\n    Other {{ At: a }} => a * 10");

        Assert.Empty(diagnostics);
    }
}
