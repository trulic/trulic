using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// <c>.Value</c> off an alias reads the value the alias wraps, so the facts
/// its checks state hold for the read. The encoder read it as a free field,
/// and a claim the checks make true failed on a value no alias holds.
/// </summary>
public class AliasValueProjectionTests
{
    private static ProofDischargeEngine.Result Discharge(string source)
    {
        var module = TrulicParser.Parse(source);
        // A claim is only worth discharging over a program a build admits.
        // The fixture states the claim under test and no example row, so the
        // missing happy-path row (TRULIC3001) is the one error it may carry.
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, module);
    }

    private static string Reading(string aliasChecks, string read) => $@"
module T

type WireId: Integer
{aliasChecks}

shape Frame {{
  Id: WireId
}}

pure ViaParam(w: WireId, f: Frame): Integer
  verify ""never negative"" forall (w, f) {{
    (w, f) >= 0
  }}
{{
  return {read};
}}
";

    private const string Checked = "  check value >= 0 && value <= 2147483647 rejects OutOfRange(\"a wire id is 32 bits\")";

    [Theory]
    [InlineData("w.Value")]
    [InlineData("(w).Value")]
    [InlineData("f.Id.Value")]
    public void ValueOffACheckedAlias_CarriesTheCheck_Verifies(string read)
    {
        var r = Discharge(Reading(Checked, read));
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Theory]
    [InlineData("w.Value")]
    [InlineData("f.Id.Value")]
    public void ValueOffAnUncheckedAlias_StillFails(string read)
    {
        // Control: with no check, a negative wire id is a real counter-example,
        // so the read must carry the alias's checks and not pass every claim.
        var r = Discharge(Reading("", read));
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
    }
}
