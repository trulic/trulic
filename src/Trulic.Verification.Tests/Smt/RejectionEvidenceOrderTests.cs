using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public class RejectionEvidenceOrderTests
{
    public static IEnumerable<object[]> Cells() => from position in new[] { "check", "body" }
        from sat in new[] { false, true } from value in new[] { false, true }
        from multi in new[] { false, true } from field in new[] { false, true }
        select new object[] { position, sat, value, multi, field };

    [Fact]
    public void Population() => Assert.Equal(32, Cells().Count());

    [Theory]
    [MemberData(nameof(Cells))]
    public void ExplicitSitesWinBeforeUnknownValues(string position, bool sat, bool value, bool multi, bool field)
    {
        var source = "module Test.Evidence\nerror E { Bad" + (multi ? ", Worse" : "") + " }\nshape Box { Err: E }\n"
            + "private pure F(n: Integer, e: E, b: Box): Integer rejects E\n"
            + (position == "check" ? "check " + (sat ? "n != 1" : "n == n") + " rejects E.Bad\n" : "")
            + "{ " + (position == "body" ? "if (" + (sat ? "n == 1" : "n < 0 && n > 0") + ") { reject E.Bad; } " : "")
            + (value ? "if (n == 3) { reject " + (field ? "b.Err" : "e") + "; } " : "") + "return n; }";
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code);
        Assert.Equal(multi && !value ? [DiagnosticCodes.DeadContractMember] : [], errors);
        var results = ModuleVcGenerator.Run([module], ["evidence.trulic"]).Results.Where(r => r.Claim == ModuleVcClaim.RejectionCompleteness).ToList();
        Assert.Equal(multi ? 2 : 1, results.Count);
        Assert.Equal(sat ? VerificationState.Verified : value ? VerificationState.Refused : VerificationState.Failed, results[0].State);
        if (multi) Assert.Equal(value ? VerificationState.Refused : VerificationState.Failed, results[1].State);
        Assert.Equal("vc.reject.F.Bad", results[0].EntryName);
        if (multi) Assert.Equal("vc.reject.F.Worse", results[1].EntryName);
    }
}
