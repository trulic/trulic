using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public class RejectionValueCompletenessTests
{
    [Theory]
    [InlineData("check")]
    [InlineData("body")]
    [InlineData("stored")]
    public void ValueKindsRequireAWitnessInsteadOfAFalseNoSiteVerdict(string form)
    {
        var source = "module Test.Values\nerror E { Bad, Worse }\nprivate pure Mk(n: Integer): E { return if (n == 7) { E.Bad } else { E.Worse }; }\n"
            + "private pure F(n: Integer): Integer rejects E\n"
            + (form == "check" ? "check n == 1 rejects Mk(n)\n{ return n; }" : "{ if (n != 1) { " + (form == "stored" ? "let e = Mk(n); reject e;" : "reject Mk(n);") + " } return n; }");
        var module = TrulicParser.Parse(source);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var result = ModuleVcGenerator.Run([module], ["values.trulic"]).Results
            .Where(r => r.Claim == ModuleVcClaim.RejectionCompleteness).ToList();
        Assert.Equal(new[] { "vc.reject.F.Bad", "vc.reject.F.Worse" }, result.Select(r => r.EntryName));
        Assert.All(result, r =>
        {
            Assert.Equal(VerificationState.Refused, r.State);
            Assert.Equal(VerificationFailureReason.RejectionProducibilityUnknown, r.Reason);
            var variant = r.EntryName.Split('.').Last();
            Assert.Equal($"producibility of rejection variant `{variant}` could not be decided by the solver", r.Message);
        });
    }
}
