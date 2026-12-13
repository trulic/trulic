using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A transition's host binds no <c>self</c>, so a written <c>self.Field</c> there reads the host's field, also under a
/// binder of its own named <c>self</c>. The analysis, the emitted code and every verification tier read it so.
/// </summary>
public sealed class TransitionSelfFieldReadTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-self-field-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private VerifyRun Run(string source)
    {
        var path = Path.Combine(_dir, "Reads.trulic");
        File.WriteAllText(path, source.ReplaceLineEndings("\n"));
        return VerifyRunner.RunFiles([path]);
    }

    private static string Program(string read, string claim, string binder = "h") => $$"""
        module Test.Reads
        shape Box { G: Integer }
        union State {
          Open
          Closed
        }
        shape Host {
          S: State
          Boxed: Box
          G: Integer
          N: Integer
          transitions on S {
            Go: Open => Closed with { N: {{read}} }
            verify "reads" forall ({{binder}}: Host) where {{binder}}.S == State.Open {
              {{claim}}
            }
          }
        }
        """;

    private static VerificationResult Claim(VerifyRun run) =>
        Assert.Single(run.Results, result => result.EntryName.Contains("reads", StringComparison.Ordinal));

    /// <summary>
    /// Leftover (n): under an arm named <c>self</c>, <c>self.G</c> is the host's <c>G</c>, as the emitted code reads
    /// it, so a claim that the update takes the box's <c>G</c> is not proved.
    /// </summary>
    [Fact]
    public void AClaimUnderAnArmNamedSelf_ReadsTheHostsField()
    {
        var run = Run(Program("match self.Boxed { self => self.G }", "Go(h) is { N: h.Boxed.G }"));
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Code != "TRULIC3005");
        Assert.NotEqual(VerificationState.Verified, Claim(run).State);
    }

    /// <summary>The claim that the update takes the host's <c>G</c> holds.</summary>
    [Fact]
    public void AClaimUnderAnArmNamedSelf_ProvesTheHostsField()
    {
        var run = Run(Program("match self.Boxed { self => self.G }", "Go(h) is { N: h.G }"));
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Code != "TRULIC3005");
        Assert.Equal(VerificationState.Verified, Claim(run).State);
    }

    /// <summary>A condition under the arm reads the host's <c>G</c> too.</summary>
    [Fact]
    public void AConditionUnderAnArmNamedSelf_ReadsTheHostsField()
    {
        var run = Run(Program("if ((match self.Boxed { self => self.G }) > 0) { 1 } else { 2 }",
            "Go(h) is { N: if (h.G > 0) { 1 } else { 2 } }"));
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Code != "TRULIC3005");
        Assert.Equal(VerificationState.Verified, Claim(run).State);
    }

    /// <summary>
    /// A claim's own <c>forall</c> binder named <c>self</c> is the value the claim passes, and the update reads that
    /// host's field.
    /// </summary>
    [Fact]
    public void AClaimWhoseForallBinderIsNamedSelf_ReadsItsBinder()
    {
        var run = Run(Program("self.G", "Go(self) is { N: self.G }", binder: "self"));
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Code != "TRULIC3005");
        Assert.Equal(VerificationState.Verified, Claim(run).State);
    }
}
