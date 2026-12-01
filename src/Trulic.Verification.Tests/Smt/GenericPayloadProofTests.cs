using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public class GenericPayloadProofTests
{
    [Theory]
    [InlineData("Box<Prices>.Full(m)")]
    [InlineData("Box.Full(m)")]
    [InlineData("Box.Full { V: m }")]
    [InlineData("Holder<Prices> { V: m }")]
    public void CheckedPayload_NeedsProof_AndAcceptsARealProof(string expression)
    {
        foreach (var proven in new[] { false, true })
        {
            var holder = expression.StartsWith("Holder", StringComparison.Ordinal);
            var source = $$"""
                module Test.PayloadProof
                error E { Bad, Short }
                shape B { N: Integer }
                type BA: B
                type Prices: Map<String, BA>
                  check value.Length > 1 rejects E.Bad
                  verify "alias" { (Map { "a": B { N: 3 } }) rejects E.Bad }
                union Box<T> { Full(V: T) }
                shape Holder<T> { V: T }
                pure F(m: Map<String, B>): {{(holder ? "Holder" : "Box")}}<Prices>
                  {{(proven ? "rejects E.Short\n                  check m.Length > 1 rejects E.Short" : "")}}
                  verify "v" { (Map { "a": B { N: 3 }, "b": B { N: 7 } }) == {{(holder ? "Holder<Prices> { V: Map { \"a\": B { N: 3 }, \"b\": B { N: 7 } } }" : "Box.Full(Map { \"a\": B { N: 3 }, \"b\": B { N: 7 } })")}} }
                  {{(proven ? "verify \"short\" { (Map { \"a\": B { N: 3 } }) rejects E.Short }" : "")}}
                { return {{expression}}; }
                """;
            var dir = Path.Combine(Path.GetTempPath(), "trulic-payload-proof-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
                File.WriteAllText(Path.Combine(dir, "Proof.trulic"), source);
                var run = VerifyRunner.Run(dir);
                var errors = run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
                Assert.Equal(proven ? Array.Empty<string>() : new[] { "TRULIC3020" }, errors.Select(d => d.Code));
                if (!proven)
                {
                    var error = Assert.Single(errors);
                    var line = source.Split('\n').Last();
                    Assert.Equal(source.Split('\n').Length, error.Location.Line);
                    Assert.Equal(line.IndexOf('m', line.IndexOf("return", StringComparison.Ordinal)) + 1, error.Location.Column);
                }
                Assert.NotEmpty(run.Results);
                var landings = run.Results.Where(r => r.Claim == ModuleVcClaim.AliasLanding).ToArray();
                Assert.Equal(proven ? 0 : 1, landings.Count(r => r.State != VerificationState.Verified));
                if (!proven) Assert.Equal(VerificationState.Failed, Assert.Single(landings, r => r.State != VerificationState.Verified).State);
                Assert.All(run.Results.Where(r => r.Claim != ModuleVcClaim.AliasLanding || proven),
                    r => Assert.Equal(VerificationState.Verified, r.State));
            }
            finally { Directory.Delete(dir, recursive: true); }
        }
    }

    [Theory]
    [InlineData("generic-case", false)]
    [InlineData("generic-case", true)]
    [InlineData("generic-holder", false)]
    [InlineData("generic-holder", true)]
    [InlineData("let", true)]
    [InlineData("return", true)]
    [InlineData("argument", true)]
    [InlineData("concrete-field", true)]
    [InlineData("list-element", true)]
    [InlineData("map-value", true)]
    public void ConstructedSome_AtCheckedOptionAlias_OwesOuterProof_AcrossPositions(string position, bool passingRowOnly)
    {
        var (returnType, body, passingExpected, failingRow) = position switch
        {
            "generic-case" => ("Integer", "let h = Box<OptBA>.Full(Some(b)); return 1;", "1", "(B { N: 0 }) == 1"),
            "generic-holder" => ("Integer", "let h = Holder<OptBA> { V: Some(b) }; return 1;", "1", "(B { N: 0 }) == 1"),
            "let" => ("Integer", "let h: OptBA = Some(b); return 1;", "1", ""),
            "return" => ("OptBA", "return Some(b);", "Some(BA(B { N: 3 }))", ""),
            "argument" => ("Integer", "return Use(Some(b));", "1", ""),
            "concrete-field" => ("Integer", "let h = Wrap { V: Some(b) }; return 1;", "1", ""),
            "list-element" => ("Integer", "let xs: List<OptBA> = [Some(b)]; return 1;", "1", ""),
            "map-value" => ("Integer", "let m: Map<String, OptBA> = Map { \"k\": Some(b) }; return 1;", "1", ""),
            _ => throw new ArgumentOutOfRangeException(nameof(position)),
        };
        var extraRow = !passingRowOnly && failingRow.Length > 0 ? $"\n    {failingRow}" : "";
        var source = $$"""
            module Test.SomeOuterProof
            error E { Bad }
            shape B { N: Integer }
            type BA: B
            type OptBA: Option<BA>
              check match value { Some(x) => x.N > 0, None => false } rejects E.Bad
              verify "none" { (None) rejects E.Bad }
              verify "nonpos" { (Some(BA(B { N: 0 }))) rejects E.Bad }
            union Box<T> { Full(V: T) }
            shape Holder<T> { V: T }
            shape Wrap { V: OptBA }
            pure Use(o: OptBA): Integer
              verify "use" { (Some(BA(B { N: 3 }))) == 1 }
            { return 1; }
            pure F(b: B): {{returnType}}
              verify "ok" {
                (B { N: 3 }) == {{passingExpected}}{{extraRow}}
              }
            { {{body}} }
            """;

        var parsed = Trulic.Compiler.Syntax.TrulicParser.Parse(source);
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([parsed]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);

        var dir = Path.Combine(Path.GetTempPath(), "trulic-some-outer-proof-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
            File.WriteAllText(Path.Combine(dir, "SomeOuter.trulic"), source);
            var run = VerifyRunner.Run(dir);

            var errors = run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            var error = Assert.Single(errors);
            Assert.Equal("TRULIC3020", error.Code);
            Assert.Contains("OptBA", error.Message, StringComparison.Ordinal);
            Assert.Contains("Some(b)", error.Message, StringComparison.Ordinal);

            var lines = source.ReplaceLineEndings("\n").Split('\n');
            var expectedLine = lines.Length;
            var expectedColumn = lines[^1].IndexOf("Some(b)", StringComparison.Ordinal) + 1;
            Assert.Equal((expectedLine, expectedColumn), (error.Location.Line, error.Location.Column));

            var fLandings = run.Results
                .Where(r => r.TargetFunction == "Test.SomeOuterProof.F" && r.Claim == ModuleVcClaim.AliasLanding)
                .ToArray();
            var landingResult = Assert.Single(fLandings);
            Assert.Equal(VerificationState.Refused, landingResult.State);
            Assert.Equal((expectedLine, expectedColumn), (landingResult.Line, landingResult.Column));

            var rows = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToArray();
            if (passingRowOnly)
            {
                Assert.Equal(4, rows.Length);
                Assert.All(rows, r => Assert.Equal(VerificationState.Verified, r.State));
            }
            else
            {
                Assert.Equal(5, rows.Length);
                Assert.Equal(4, rows.Count(r => r.State == VerificationState.Verified));
                Assert.Equal(1, rows.Count(r => r.State == VerificationState.Unverified));
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConstructedSome_MainPathControlsAndCarriedClause_BuildCleanly(bool holder)
    {
        var boxOrHolder = holder ? "Holder" : "Box";
        var validExpr = holder ? "Holder<OptBA> { V: o }" : "Box<OptBA>.Full(o)";
        var plainExpr = holder ? "Holder<Option<BA>> { V: Some(b) }" : "Box<Option<BA>>.Full(Some(b))";
        var nonNoneExpr = holder ? "Holder<PresentBA> { V: Some(b) }" : "Box<PresentBA>.Full(Some(b))";
        var carriedExpr = holder ? "Holder<OptBA> { V: Some(b) }" : "Box<OptBA>.Full(Some(b))";
        var source = $$"""
            module Test.SomeOuterControls
            error E { Bad }
            shape B { N: Integer }
            type BA: B
            type OptBA: Option<BA>
              check match value { Some(x) => x.N > 0, None => false } rejects E.Bad
              verify "none" { (None) rejects E.Bad }
              verify "nonpos" { (Some(BA(B { N: 0 }))) rejects E.Bad }
            type PresentBA: Option<BA>
              check value != None rejects E.Bad
              verify "none" { (None) rejects E.Bad }
            union Box<T> { Full(V: T) }
            shape Holder<T> { V: T }
            pure ValidArg(o: OptBA): Integer
              verify "ok" { (Some(BA(B { N: 3 }))) == 1 }
            { let h = {{validExpr}}; return 1; }
            pure PlainOption(b: B): Integer
              verify "ok" { (B { N: 0 }) == 1 }
            { let h = {{plainExpr}}; return 1; }
            pure NonNoneCheck(b: B): Integer
              verify "ok" { (B { N: 0 }) == 1 }
            { let h = {{nonNoneExpr}}; return 1; }
            pure Carried(b: B): Integer
              rejects E.Bad
              verify "ok" {
                (B { N: 3 }) == 1
                (B { N: 0 }) rejects E.Bad
              }
            { let h = {{carriedExpr}}; return 1; }
            """;

        var parsed = Trulic.Compiler.Syntax.TrulicParser.Parse(source);
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([parsed]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error || d.Code == "TRULIC3003");

        var dir = Path.Combine(Path.GetTempPath(), $"trulic-some-outer-ctrl-{boxOrHolder}-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
            File.WriteAllText(Path.Combine(dir, "Controls.trulic"), source);
            var run = VerifyRunner.Run(dir);

            Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error || d.Code == "TRULIC3003");
            var landings = run.Results.Where(r => r.Claim == ModuleVcClaim.AliasLanding).ToArray();
            var carriedLanding = Assert.Single(landings);
            Assert.Equal("Test.SomeOuterControls.Carried", carriedLanding.TargetFunction);
            Assert.Equal(VerificationState.Verified, carriedLanding.State);

            var rows = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToArray();
            Assert.Equal(8, rows.Length);
            Assert.All(rows, r => Assert.Equal(VerificationState.Verified, r.State));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
