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
}
