using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// <c>self</c> names the host, and no binder takes the name, so a written <c>self.Field</c> reads the host's field
/// wherever it is written. A binder named <c>self</c> is TRULIC2197 at the binder, in a transition and in a function
/// alike, and the run stops at the analysis instead of reaching the emitter.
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

    private static string Transition(string read, string claim = "Go(h) is { N: h.G }", string binder = "h") => $$"""
        module Test.Reads
        shape Box { G: Integer }
        union State {
          Open
          Closed
        }
        shape Host {
          S: State
          Boxed: Box
          Boxes: List<Box>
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

    private static string Function(string signature, string body) => $$"""
        module Test.Reads
        shape Box { G: Integer }
        pure F({{signature}}): Integer
        {
          {{body}}

          verify "reads" {
            ({{(signature.Contains("List", StringComparison.Ordinal) ? "[Box { G: 1 }]" : "Box { G: 1 }")}}) == 1
          }
        }
        """;

    /// <summary>A transition's <c>self.G</c> reads the host's <c>G</c>, so the claim that the update takes it
    /// proves.</summary>
    [Fact]
    public void AClaimOverAHostField_Proves()
    {
        var run = Run(Transition("self.G"));
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Code != "TRULIC3005");
        Assert.Equal(VerificationState.Verified,
            Assert.Single(run.Results, result => result.EntryName.Contains("reads", StringComparison.Ordinal)).State);
    }

    public static TheoryData<string, string, string, int, int> SelfBinders => new()
    {
        { "arm binding", Transition("match self.Boxed { self => self.G }"), "arm binding", 14, 53 },
        { "lambda parameter", Transition("self.Boxes.count(self => self.G > 0)"), "lambda parameter", 14, 51 },
        { "forall binding", Transition("self.G", "Go(self) is { N: self.G }", binder: "self"), "forall binding", 15, 28 },
        { "function parameter", Function("self: Box", "return self.G;"), "parameter", 3, 8 },
        { "let binding", Function("b: Box", "let self = b;\n  return self.G;"), "let binding", 5, 3 },
        { "function lambda parameter", Function("bs: List<Box>", "return bs.count(self => self.G > 0);"), "lambda parameter", 5, 19 },
        { "function arm binding", Function("b: Box", "return match b { self => self.G };"), "arm binding", 5, 20 },
    };

    /// <summary>
    /// A binder named <c>self</c> is refused at the binder: TRULIC2197, once. In a function the run used to reach the
    /// emitter and stop there, as the binder read <c>self.G</c> as a field of a declaration the function does not
    /// have.
    /// </summary>
    [Theory]
    [MemberData(nameof(SelfBinders))]
    public void ABinderNamedSelf_IsRefusedAtTheBinder(string label, string source, string kind, int line, int column)
    {
        var run = Run(source);
        var refusal = Assert.Single(run.Diagnostics, d => d.Code == DiagnosticCodes.ReservedSelfBinder);
        Assert.Equal(
            (DiagnosticSeverity.Error, $"{(kind.StartsWith('a') ? "An" : "A")} {kind} cannot be named `self`: `self` names the host, and `self.Field` reads the host's field wherever it is written", line, column),
            (refusal.Severity, refusal.Message, refusal.Location.Line, refusal.Location.Column));
        Assert.True(label.Length > 0);
    }
}
