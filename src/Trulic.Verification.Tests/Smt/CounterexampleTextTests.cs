using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Z3's counterexample shows each input as an author writes the value
/// (<c>Z3Values.Render</c>): a fraction with a finite decimal form as that
/// decimal, and any other fraction as Z3 wrote it, because no Trulic literal
/// spells it.
/// </summary>
public sealed class CounterexampleTextTests : IDisposable
{
    private readonly List<string> _dirs = [];

    [Theory]
    [InlineData("Decimal", "x != 0.035", "0.035")]
    [InlineData("Decimal", "x != -0.035", "-0.035")]
    [InlineData("Rational", "x * 3 != 1.0", "1/3")]
    [InlineData("Rational", "x * 3 != -1.0", "-1/3")]
    public void AFractionalCounterexample_IsShownAsItsLiteral(string type, string body, string shown)
    {
        var result = RunLaw($$"""
            module Test.CounterexampleText
            pure F(x: {{type}}): Boolean
              verify "zero" { (0.0) == true }
              verify "law" forall (x) { (x) == true }
            { return {{body}}; }
            """);

        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Equal($"assertion row 1 (line 4) is falsifiable — counter-example: x = {shown}", result.Message);
        Assert.Equal(new WitnessModel(WitnessKind.Primitive, PrimitiveValue: shown), result.Witness!.Fields!["x"]);
        Assert.Equal(CrossCheckKind.Confirmed, result.CrossCheck!.Kind);
    }

    [Fact]
    public void ADecimalFieldOfARecordInput_IsShownAsItsLiteral()
    {
        var result = RunLaw("""
            module Test.CounterexampleField
            shape Box { V: Decimal }
            pure F(b: Box): Boolean
              verify "zero" { (Box { V: 0.0 }) == true }
              verify "law" forall (b) { (b) == true }
            { return b.V != 0.035; }
            """);

        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Equal("assertion row 1 (line 5) is falsifiable — counter-example: b = Box { V: 0.035 }", result.Message);
    }

    private VerificationResult RunLaw(string source)
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-counterexample-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        File.WriteAllText(Path.Combine(dir, "module.trulic"), source);
        return Assert.Single(VerifyRunner.Run(dir).Results, r => r.EntryName.EndsWith("_law", StringComparison.Ordinal));
    }

    public void Dispose()
    {
        foreach (var dir in _dirs)
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }
}
