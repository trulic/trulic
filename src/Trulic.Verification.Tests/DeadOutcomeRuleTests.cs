using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Testing;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The dead-outcome rule (#1276, TRULIC3022) through the whole pipeline: an
/// outcome Z3 proves no legal input reaches is reported once, at the
/// outermost dead outcome, with what made it dead; an outcome Z3 cannot
/// decide, or one some input reaches, is never reported. Each case pins the
/// whole diagnostic.
/// </summary>
public sealed class DeadOutcomeRuleTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-dead-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (DirectoryNotFoundException) { }
        GC.SuppressFinalize(this);
    }

    public static System.Collections.Generic.IEnumerable<object[]> ChainLocations() =>
        from shortForm in new[] { false, true }
        from links in new[] { 2, 3, 4 }
        from nested in new[] { false, true }
        select new object[] { shortForm, links, nested };

    [Theory]
    [MemberData(nameof(ChainLocations))]
    public void CodeAfterChain_AnchorsAtTheFirstDeadStatement(bool shortForm, int links, bool nested)
    {
        string Chain(int index, string indent)
        {
            var condition = index == links - 1 ? "n >= " + (links - 2) : "n < " + index;
            var head = indent + "if (" + condition + ") {\n" + indent + "  return " + index + ";\n" + indent + "}";
            return index == links - 1 ? head : shortForm
                ? head + " else " + Chain(index + 1, indent).TrimStart()
                : head + " else {\n" + Chain(index + 1, indent + "  ") + "\n" + indent + "}";
        }
        var indent = nested ? "    " : "  ";
        var body = Chain(0, indent) + "\n" + indent + "return 99;\n" + indent + "return 100;";
        var rows = string.Join("\n", Enumerable.Range(0, links).Select(i => $"    ({i - 1}, true) == {i}"));
        var source = "module Test.Location\npure Pick(n: Integer, flag: Boolean): Integer\n"
            + "  verify \"branches\" {\n" + rows + (nested ? "\n    (0, false) == 0" : "") + "\n  }\n{\n"
            + (nested ? "  if (flag) {\n" + body + "\n  } else {\n    return 0;\n  }" : body) + "\n}";
        var module = Compiler.Syntax.TrulicParser.Parse(source);
        Assert.DoesNotContain(Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        var output = DeadOutcomeRule.Run([module]);
        var finding = Assert.Single(output.Findings);
        var lines = source.Split('\n');
        var conditions = lines.Select((text, index) => (text, line: index + 1))
            .Where(x => x.text.Contains("if (n", StringComparison.Ordinal)).ToArray();
        var deadLine = Array.FindIndex(lines, l => l.Trim() == "return 99;") + 1;
        Assert.Equal((deadLine, indent.Length + 1), (finding.Diagnostic.Location.Line, finding.Diagnostic.Location.Column));
        Assert.Equal("TRULIC3022", finding.Diagnostic.Code);
        Assert.Equal($"Pick: code after the `if` on line {conditions[0].line} (line {deadLine}) is unreachable: "
            + $"the conditions on lines {conditions[^2].line} and {conditions[^1].line} leave no input for it. Make the last `if` unconditional, then remove the dead code.",
            finding.Diagnostic.Message);
        Assert.Equal("Z3 proves that no input of `Pick` reaches this code; a verify row cannot take it. Make the last `if` unconditional, then remove the dead code.", finding.Diagnostic.Help);
        Assert.Equal(DiagnosticSeverity.Error, finding.Diagnostic.Severity);
        Assert.Equal(finding.Key, Assert.Single(Assert.Single(output.Dead).Value));
        Assert.Equal((Compiler.Lowering.BranchSiteKind.If, 0, conditions[^1].line),
            (finding.Key.Kind, finding.Key.OutcomeId, finding.Key.Line));
        Assert.NotNull(finding.End);
        var end = finding.End!;
        var text = string.Join("\n", lines[(deadLine - 1)..end.Line].Select((line, index) =>
            index == end.Line - deadLine ? line[..(end.Column - 1)].Trim() : line.Trim())).Trim();
        Assert.Equal("return 99;\nreturn 100;", text);
        Assert.Null(DeadOutcomeRemoval.Plan(Trulic.Compiler.Syntax.Tree.SyntaxTree.Parse(source), finding));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CodeAfterIf_PreservesLocalFollowingAndLiveOuterFallThrough(bool liveOuterThen)
    {
        var source = "module Test.Dead\npure Pick(n: Integer): Integer\n"
            + "verify \"rows\" { (-1) == " + (liveOuterThen ? "2" : "0") + "\n (1) == 1 }\n{\n"
            + "  if (n < 0) {\n" + (liveOuterThen ? "" : "    return 0;\n") + "  } else {\n"
            + "    if (n >= 0) {\n      return 1;\n    }\n"
            + (liveOuterThen ? "" : "    return 99;\n") + "  }\n"
            + (liveOuterThen ? "  return 2;\n" : "") + "}";
        var run = Run(source);
        var lines = source.Split('\n');
        var outer = Array.FindIndex(lines, l => l.Contains("if (n < 0)", StringComparison.Ordinal)) + 1;
        var inner = Array.FindIndex(lines, l => l.Contains("if (n >= 0)", StringComparison.Ordinal)) + 1;
        var module = Assert.Single(run.Modules);
        var function = Assert.Single(module.Declarations.OfType<Compiler.Syntax.Views.FunctionDeclarationSyntax>());
        var hir = Trulic.Verification.Smt.EngineModules.Bind(module, run.Modules);
        var sites = Trulic.Verification.Coverage.BoundDecisionSites.Of(hir.BindFunction(function));
        var innerNode = Assert.Single(sites.Ifs.Values.OfType<Compiler.Hir.BoundIf>(), n => n.Location.Line == inner);
        Assert.Same(innerNode, sites.After(innerNode,
            block => Trulic.Verification.Coverage.EmittedArms.Exits((Compiler.Hir.BoundBlock)block, _ => null)).Owner);
        if (liveOuterThen)
        {
            var diagnostic = Assert.Single(run.Diagnostics);
            Assert.Equal("TRULIC3005", diagnostic.Code);
            Assert.Equal((inner, 5), (diagnostic.Location.Line, diagnostic.Location.Column));
            Assert.Equal($"Pick: the false side of `if (n >= 0)` (line {inner}) is reached by no verify row. "
                + "The verifier could not name inputs a row can write that reach it, so no row is suggested", diagnostic.Message);
            return;
        }
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == "TRULIC3005"
            || (d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.UnreachableOutcome));
        var at = Array.FindIndex(lines, l => l.Trim() == "return 99;") + 1;
        Assert.Equal($"Error {at}:5 Pick: code after the `if` on line {inner} (line {at}) is unreachable: "
            + $"the conditions on lines {outer} and {inner} leave no input for it. Make the last `if` unconditional, then remove the dead code."
            + " | Z3 proves that no input of `Pick` reaches this code; a verify row cannot take it. Make the last `if` unconditional, then remove the dead code.", Dead(run));
    }

    [Theory]
    [InlineData("emptyThen")]
    [InlineData("flag")]
    [InlineData("short")]
    [InlineData("nested")]
    [InlineData("sequential")]
    public void ReviewProbes_ExecuteFallbacksAndCompareConstructs(string shape)
    {
        var flag = shape == "flag";
        var rows = flag ? "(-1, true) == 1\n(1, true) == 2\n(-1, false) == 0\n(1, false) == 0"
            : shape == "emptyThen" ? "(-1) == 2\n(1) == 1" : "(-1) == 1\n(1) == 2";
        var body = shape switch
        {
            "emptyThen" => "if (n < 0) { } else { if (n >= 0) { return 1; } }\nreturn 2;",
            "flag" => "if (flag) { if (n < 0) { return 1; } else if (n >= 0) { return 2; } }\nreturn 0;",
            "short" => "if (n < 0) { return 1; } else if (n >= 0) { return 2; }\nreturn 99;",
            "nested" => "if (n < 0) { return 1; } else { if (n >= 0) { return 2; } }\nreturn 99;",
            _ => "if (n < 0) { return 1; }\nif (n >= 0) { return 2; }\nreturn 99;",
        };
        var source = "module Test.Probe\npure Pick(n: Integer" + (flag ? ", flag: Boolean" : "")
            + "): Integer\nverify \"rows\" { " + rows + " }\n{\n" + body + "\n}";
        var run = Run(source);
        Assert.Equal(flag ? 4 : 2, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
        Assert.Equal(shape == "emptyThen" ? "TRULIC3005" : "TRULIC3022", Assert.Single(run.Diagnostics).Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CodeAfterChain_AtTheEndOfAThenBlockNamesTheRedundantCondition(bool shortForm)
    {
        var source = "module Test.Terminal\npure Pick(n: Integer, flag: Boolean): Integer\n"
            + "verify \"rows\" { (-1, true) == 1\n(1, true) == 2\n(-1, false) == 0\n(1, false) == 0 }\n{\n"
            + "if (flag) { if (n < 0) { return 1; } else " + (shortForm ? "" : "{ ")
            + "if (n >= 0) { return 2; }" + (shortForm ? "" : " }") + " }\nreturn 0;\n}";
        var run = Run(source);
        Assert.Equal(4, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
        var finding = Assert.Single(DeadOutcomeRule.Run(run.Modules).Findings);
        var lines = source.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains("n >= 0", StringComparison.Ordinal)) + 1;
        var column = lines[line - 1].IndexOf("n >= 0", StringComparison.Ordinal) + 1;
        Assert.Equal((line, column), (finding.Diagnostic.Location.Line, finding.Diagnostic.Location.Column));
        Assert.Equal(new Compiler.Syntax.SourceLocation(line, column + 6), finding.End);
        Assert.Equal($"Pick: condition of the `if` on line {line} is always true here: "
            + $"the condition on line {line} leaves no input that makes it false. Make this `if` unconditional.", finding.Diagnostic.Message);
    }

    [Fact]
    public void TerminalFallibleCondition_HasNoDeadSpan()
    {
        var source = "module Test.Fallible\npure Pick(n: Integer, flag: Boolean): Integer\n"
            + "verify \"rows\" { (-1, true) == 1\n(1, true) == 2\n(0, false) == 0 }\n{\n"
            + "if (flag) { if (n < 0) { return 1; } else if (n + 1 > 0) { return 2; } }\nreturn 0;\n}";
        var run = Run(source);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
        var finding = Assert.Single(DeadOutcomeRule.Run(run.Modules).Findings);
        Assert.Null(finding.End);
        Assert.Equal("Pick: false outcome of the `if` on line 7 is unreachable: the condition on line 7 leaves no input that makes it false. Preserve evaluation of the condition when making this branch unconditional.", finding.Diagnostic.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CodeAfterChain_GuidanceMakesTheRemainingFunctionTotal(bool shortForm)
    {
        var source = "module Test.Guidance\npure Pick(n: Integer): Integer\n"
            + "verify \"rows\" { (-1) == 1\n(1) == 2 }\n{\n"
            + "if (n < 0) { return 1; } else " + (shortForm ? "" : "{ ")
            + "if (n >= 0) { return 2; }" + (shortForm ? "" : " }") + "\nreturn 99;\n}";
        var run = Run(source);
        var diagnostic = Assert.Single(run.Diagnostics);
        Assert.Equal("TRULIC3022", diagnostic.Code);
        var removed = source.Replace("return 99;", "", StringComparison.Ordinal);
        Assert.Contains(Run(removed).Diagnostics, d => d.Code == "TRULIC2185");
        var repaired = removed.Replace("if (n >= 0) { return 2; }", shortForm ? "{ return 2; }" : "return 2;", StringComparison.Ordinal);
        Assert.Empty(Run(repaired).Diagnostics);
        Assert.EndsWith("Make the last `if` unconditional, then remove the dead code.", diagnostic.Message);
        Assert.EndsWith("Make the last `if` unconditional, then remove the dead code.", diagnostic.Help);
    }

    /// <summary>
    /// A transition guard reads a host field bare, as <c>Cap</c>, or through
    /// <c>self</c>; either way it is the field, so the guard that compares
    /// the field with itself never fails, and the `otherwise` it guards is
    /// never taken.
    /// </summary>
    [Theory]
    [InlineData("Cap")]
    [InlineData("self.Cap")]
    public void TransitionGuard_ReadingAHostField_HasItsDeadOutcomeReported(string cap)
    {
        var source = $$"""
            module Test.Dead

            error E {
              Bad
            }

            union St {
              Open
              Closed
            }

            shape Acct {
              Cap: Integer
              Status: St

              transitions on Status {
                Close {
                  Open => Closed when {{cap}} == {{cap}}
                  otherwise rejects E.Bad
                }
              }
            }
            """.ReplaceLineEndings("\n");
        var module = Compiler.Syntax.TrulicParser.Parse(source);
        Assert.DoesNotContain(Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification);

        var findings = DeadOutcomeRule.Run([module]).Findings;

        Assert.All(findings, finding => Assert.True(finding.IsTransitionOwner));
        Assert.Equal("Guard0@18:27 Otherwise0@19:7",
            string.Join(" ", findings.Select(f => $"{f.Key.Kind}{f.Key.OutcomeId}@{f.Key.Line}:{f.Key.Column}")));
    }

    [Fact]
    public void Cleanup_AcceptsAnAlreadyRemovedDirectory()
    {
        Dispose();
        Assert.Null(Record.Exception(Dispose));
    }

    private VerifyRun Run(string source)
    {
        var path = Path.Combine(_dir, "Dead.trulic");
        File.WriteAllText(path, source);
        return VerifyRunner.RunFiles([path]);
    }

    /// <summary>Every TRULIC3022 diagnostic of the run, whole, one per line.</summary>
    private static string Dead(VerifyRun run) => string.Join("\n", run.Diagnostics
        .Where(d => d.Code == DiagnosticCodes.UnreachableOutcome)
        .Select(d => $"{d.Severity} {d.Location.Line}:{d.Location.Column} {d.Message} | {d.Help}"));

    private static string Lines(params string[] lines) => string.Join("\n", lines);

    internal const string DeadElseSource = """
        module Test.Dead

        pure Sign(n: Integer): Integer
          verify "signs" {
            (-3) == -1
            (4) == 1
          }
        {
          if (n < 0) {
            return -1;
          } else {
            if (n >= 0) {
              return 1;
            } else {
              return 0;
            }
          }
        }
        """;

    [Fact]
    public void ElseTheGuardsExclude_IsReported_WithTheConditionsThatExcludeIt()
    {
        Assert.Equal(
            Lines(
                "Error 14:12 Sign: else branch (line 14) is unreachable: the conditions on lines 9 and 12 leave no input for it. Remove it."
                + " | Z3 proves that no input of `Sign` reaches this code; a verify row cannot take it."
            ),
            Dead(Run(DeadElseSource)));
    }

    [Fact]
    public void TwoFunctionsOfOneName_AreLeftOut_AndTheRestAreAsked()
    {
        // A module mid-edit can declare a name twice. A finding names its
        // function by name, so neither `Sign` can be told apart: both are
        // left out, and `Other` is still asked.
        var sign = DeadElseSource.ReplaceLineEndings("\n")["module Test.Dead\n".Length..];
        var module = Compiler.Syntax.TrulicParser.Parse(
            "module Test.Dead\n" + sign + "\n" + sign + "\n" + sign.Replace("Sign", "Other", StringComparison.Ordinal));

        var output = DeadOutcomeRule.Run([module]);

        Assert.Equal(
            ["Other: else branch (line 48) is unreachable: the conditions on lines 43 and 46 leave no input for it. Remove it."],
            output.Findings.Select(f => f.Diagnostic.Message));
        Assert.Equal(["Test.Dead.Other"], output.Dead.Keys);
    }

    [Fact]
    public void ThenACalleesCheckExcludes_IsReported_NamingTheCalleesCheck()
    {
        // `Id` rejects a negative input through its own check, so where
        // `Id(n)` returns, `Id(n) < 0` is false: the condition and Id's check
        // together leave no input for the then side.
        var run = Run("""
            module Test.Dead

            error E {
              Negative
            }

            pure Id(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Negative
              verify "id" {
                (1) == 1
                (-1) rejects E.Negative
              }
            {
              return n;
            }

            pure F(n: Integer): Integer
              rejects E
              verify "f" {
                (1) == 2
                (-1) rejects E.Negative
              }
            {
              if (Id(n) < 0) {
                return 1;
              }
              return 2;
            }
            """);

        Assert.Equal(
            Lines(
                "Error 25:18 F: then branch (line 25) is unreachable: the condition on line 25 and the check of `Id` on line 9 leave no input for it. Remove it."
                + " | Z3 proves that no input of `F` reaches this code; a verify row cannot take it."
            ),
            Dead(run));
    }

    [Fact]
    public void ThenACalleesRejectionExcludes_IsReported_NamingTheRejection()
    {
        // `G` rejects a negative input in its body, so where `G(n)` returns,
        // `G(n) < 0` is false: the condition and the rejection in `G`
        // together leave no input for the then side.
        var run = Run("""
            module Test.Dead

            error E {
              Negative
            }

            pure G(n: Integer): Integer
              rejects E
              verify "g" {
                (1) == 1
                (-1) rejects E.Negative
              }
            {
              if (n < 0) {
                reject E.Negative;
              }
              return n;
            }

            pure H(n: Integer): Integer
              rejects E
              verify "h" {
                (1) == 2
                (-1) rejects E.Negative
              }
            {
              if (G(n) < 0) {
                return 1;
              }
              return 2;
            }
            """);

        Assert.Equal(
            Lines(
                "Error 27:17 H: then branch (line 27) is unreachable: the condition on line 27 and the rejection in `G` on line 15 leave no input for it. Remove it."
                + " | Z3 proves that no input of `H` reaches this code; a verify row cannot take it."
            ),
            Dead(run));
    }

    [Fact]
    public void ElseSomeInputReaches_IsNotReported()
    {
        // The rows take only the then side of the inner `if`; `n == 0` takes
        // the else, so it is an untaken outcome, not a dead one.
        Assert.Equal("", Dead(Run(DeadElseSource.Replace("if (n >= 0)", "if (n > 0)", StringComparison.Ordinal))));
    }

    [Fact]
    public void CodeInsideADeadBranch_IsReportedOnce_AtTheBranch()
    {
        var run = Run("""
            module Test.Dead

            pure Sign(n: Integer): Integer
              verify "signs" {
                (-3) == -1
                (4) == 1
              }
            {
              if (n < 0) {
                return -1;
              } else {
                if (n < 0) {
                  if (n > 5) {
                    return 7;
                  }
                  return 0;
                }
                return 1;
              }
            }
            """);

        Assert.Equal(
            Lines(
                "Error 12:16 Sign: then branch (line 12) is unreachable: the conditions on lines 9 and 12 leave no input for it. Remove it."
                + " | Z3 proves that no input of `Sign` reaches this code; a verify row cannot take it."
            ),
            Dead(run));
    }

    [Fact]
    public void ArmTheEarlierArmsCover_IsReported()
    {
        var run = Run("""
            module Test.Dead

            pure Size(n: Integer): Integer
              verify "sizes" {
                (12) == 2
                (3) == 1
              }
            {
              return match n {
                _ when n >= 10 => 2
                _ when n < 10 => 1
                _ => 0
              };
            }
            """);

        // The false side of the second guard is dead too: an input that
        // reaches it fails the first guard, so it is below 10.
        Assert.Equal(
            Lines(
                "Error 11:12 Size: guard condition (line 11) is always true: the conditions on lines 10 and 11 leave no input that makes it false. Remove it."
                + " | Z3 proves that no input of `Size` reaches this code; a verify row cannot take it.",
                "Error 12:5 Size: match arm 3 (line 12) is unreachable: the conditions on lines 10 and 11 leave no input for it. Remove it."
                + " | Z3 proves that no input of `Size` reaches this code; a verify row cannot take it."
            ),
            Dead(run));
    }

    /// <summary>
    /// An arm the emitter drops after a typed closer (a numeric cover, a
    /// Boolean pair, or a redundant numeric arm) is the pattern rules'
    /// (TRULIC2049), not this rule's: the proof tier encodes only the arms the
    /// emitter keeps, so no outcome of it is reported, and `compile fix` keeps
    /// it. The guarded `_` above is kept by the emitter, so its TRULIC3022
    /// stands.
    /// </summary>
    [Theory]
    [InlineData("n: Integer", "(3) == 1|(-3) == 2", ">= 0 => 1|< 0 => 2|_ => 99")]
    [InlineData("b: Boolean", "(true) == 1|(false) == 2", "true => 1|false => 2|_ => 99")]
    [InlineData("n: Integer", "(7) == 1|(0) == 0", "> 5 => 1|> 6 => 99|_ => 0")]
    public void ArmTheEmitterDrops_IsNotReported(string parameter, string rows, string arms)
    {
        var lines = (string text) => text.Replace("|", Environment.NewLine + "    ", StringComparison.Ordinal);
        var run = Run($$"""
            module Test.Dead

            pure Pick({{parameter}}): Integer
              verify "rows" {
                {{lines(rows)}}
              }
            {
              return match {{parameter.Split(':')[0]}} {
                {{lines(arms)}}
              };
            }
            """);

        Assert.Equal("", Dead(run));
        Assert.DoesNotContain(run.Results, r => r.State != VerificationState.Verified);
    }

    /// <summary>
    /// A guard the proof tier cannot state (an ordering over `Option`) on an
    /// arm the emitter drops refuses nothing: the arm never runs and the
    /// encoder never reads it. So the claim stays proved, and Z3 still names
    /// the live guarded arm no input reaches. The control has no dropped arm.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("|5 when Some(n) > None => 3")]
    public void DroppedArmGuard_DoesNotRefuseTheProof(string dropped)
    {
        var run = Run($$"""
            module Test.Dead

            pure Pick(n: Integer): Integer
              verify "rows" {
                (0) == 1
                (3) == 2
              }
              verify "small" forall (n: Integer) where n < 0 {
                (n) == 2
              }
            {
              return match n {
                {{("0 => 1|1 when n > 1 => 7|_ => 2" + dropped).Replace("|", Environment.NewLine + "    ", StringComparison.Ordinal)}}
              };
            }
            """);

        Assert.Equal(
            "Error 14:5 Pick: match arm 2 (line 14) is unreachable: the conditions on lines 13 and 14 leave no input for it. Remove it."
            + " | Z3 proves that no input of `Pick` reaches this code; a verify row cannot take it.",
            Dead(run));
        Assert.True(VerificationStatePolicy.IsProven(Assert.Single(run.Results, r => VerificationStatePolicy.IsForall(r))));
        Assert.Equal(dropped.Length == 0 ? 0 : 1, run.Diagnostics.Count(d => d.Code == DiagnosticCodes.UnreachableMatchArm));
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.ProofRefusedNonExactOperation);
    }

    /// <summary>The same after a Boolean pair, which only the typing of its
    /// subject closes: the claim over the dropped guard is proved, not sampled.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("|_ when Some(n) > None => 3")]
    public void DroppedArmGuard_AfterABooleanPair_DoesNotRefuseTheProof(string dropped)
    {
        var run = Run($$"""
            module Test.Dead

            pure Pick(b: Boolean, n: Integer): Integer
              verify "rows" {
                (true, 0) == 1
                (false, 0) == 2
              }
              verify "all" forall (b: Boolean, n: Integer) where b {
                (b, n) == 1
              }
            {
              return match b {
                {{("true => 1|false => 2" + dropped).Replace("|", Environment.NewLine + "    ", StringComparison.Ordinal)}}
              };
            }
            """);

        Assert.True(VerificationStatePolicy.IsProven(Assert.Single(run.Results, r => VerificationStatePolicy.IsForall(r))));
        Assert.Equal(dropped.Length == 0 ? 0 : 1, run.Diagnostics.Count(d => d.Code == DiagnosticCodes.UnreachableMatchArm));
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.ProofRefusedNonExactOperation);
        Assert.Equal("", Dead(run));
    }

    /// <summary>
    /// Whether a then-block exits is the emitter's answer: an arm it drops
    /// after a Boolean pair never runs, so a non-exiting one cannot stop the
    /// if chain's lift. With or without it, the code after the outer `if` is
    /// the dead code TRULIC3022 names.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("|_ => { let unused = 9; }")]
    public void DroppedArm_DoesNotDecideWhetherTheIfChainExits(string dropped)
    {
        var source = $$"""
            module Test.Dead

            pure Pick(n: Integer, b: Boolean): Integer
              verify "rows" {
                (-1, true) == 1
                (1, true) == 2
                (1, false) == 3
              }
            {
              if (n < 0) { return 1; } else {
                if (n >= 0) {
                  match b {
                    {{("true => return 2|false => return 3" + dropped).Replace("|", Environment.NewLine + "        ", StringComparison.Ordinal)}}
                  };
                }
              }
              return 99;
            }
            """;
        var run = Run(source);

        var at = Array.FindIndex(source.Split('\n'), l => l.Trim() == "return 99;") + 1;
        Assert.Equal(
            $"Error {at}:3 Pick: code after the `if` on line 10 (line {at}) is unreachable: "
            + "the conditions on lines 10 and 11 leave no input for it. Make the last `if` unconditional, then remove the dead code."
            + " | Z3 proves that no input of `Pick` reaches this code; a verify row cannot take it. Make the last `if` unconditional, then remove the dead code.",
            Dead(run));
        Assert.Equal(dropped.Length == 0 ? 0 : 1, run.Diagnostics.Count(d => d.Code == DiagnosticCodes.UnreachableMatchArm));
    }

    [Fact]
    public void OutcomeZ3CannotDecide_IsNotReported()
    {
        // Relational match patterns are outside the encoder: the last arm is
        // unreachable, but Z3 is never asked, so it stays an obligation.
        var run = Run("""
            module Test.Dead

            pure Size(n: Integer): String
              verify "sizes" {
                (12) == "big"
                (3) == "small"
              }
            {
              return match n {
                >= 10 => "big"
                < 10 => "small"
                _ => "never"
              };
            }
            """);

        Assert.Equal("", Dead(run));
    }

    [Fact]
    public void RenderedMessage_MatchesSnapshot()
    {
        var run = Run(DeadElseSource);
        var diagnostics = run.Diagnostics.Where(d => d.Code == DiagnosticCodes.UnreachableOutcome).ToList();
        Assert.Single(diagnostics);

        var rendered = DiagnosticRenderer.RenderAll(diagnostics, DeadElseSource, "verification-unreachable-outcome.trulic");

        const string expected = """
            error[TRULIC3022]: Sign: else branch (line 14) is unreachable: the conditions on lines 9 and 12 leave no input for it. Remove it.
              --> verification-unreachable-outcome.trulic:14:12
               |
            14 |     } else {
               |            ^
               |
            help: Z3 proves that no input of `Sign` reaches this code; a verify row cannot take it.
            """;
        Assert.Equal(expected.Replace("\r\n", "\n"), rendered.TrimEnd('\r', '\n').Replace("\r\n", "\n"));
    }

    /// <summary>Each finding's span, from its diagnostic's location to the
    /// end of the dead code, with the text it covers, one per line.</summary>
    private static string Spans(string source)
    {
        var module = Compiler.Syntax.TrulicParser.Parse(source);
        var lines = source.Replace("\r\n", "\n").Split('\n');
        string Text(Compiler.Syntax.SourceLocation from, Compiler.Syntax.SourceLocation? to)
        {
            if (to is null) return "(no end)";
            var covered = new System.Collections.Generic.List<string>();
            for (var line = from.Line; line <= to.Line; line++)
            {
                var text = lines[line - 1];
                var start = line == from.Line ? from.Column - 1 : 0;
                var end = line == to.Line ? to.Column - 1 : text.Length;
                covered.Add(text[start..end].Trim());
            }
            return string.Join(" ", covered.Where(c => c.Length > 0));
        }
        return string.Join("\n", DeadOutcomeRule.Run([module]).Findings.Select(f =>
            $"{f.Diagnostic.Location.Line}:{f.Diagnostic.Location.Column}-{f.End?.Line}:{f.End?.Column} "
            + Text(f.Diagnostic.Location, f.End)));
    }

    [Fact]
    public void AFindingSpansTheWholeDeadOutcome_ForEachKindOfOutcome()
    {
        // The editor greys this span (#1276): the else body, the then body,
        // the code after an `if` to the end of its block, the match arm, and
        // the guard condition.
        Assert.Equal(
            Lines(
                "14:12-16:6 { return 0; }",
                "12:16-17:6 { if (n > 5) { return 7; } return 0; }",
                "15:3-16:1 return 0;",
                "11:12-11:18 n < 10",
                "12:5-12:11 _ => 0"),
            string.Join("\n",
                Spans(DeadElseSource),
                Spans("""
                    module Test.Dead

                    pure Sign(n: Integer): Integer
                      verify "signs" {
                        (-3) == -1
                        (4) == 1
                      }
                    {
                      if (n < 0) {
                        return -1;
                      } else {
                        if (n < 0) {
                          if (n > 5) {
                            return 7;
                          }
                          return 0;
                        }
                        return 1;
                      }
                    }
                    """),
                Spans("""
                    module Test.Dead

                    pure Sign(n: Integer): Integer
                      verify "signs" {
                        (-3) == -1
                        (4) == 1
                      }
                    {
                      if (n < 0) {
                        return -1;
                      }
                      if (n >= 0) {
                        return 1;
                      }
                      return 0;
                    }
                    """),
                Spans("""
                    module Test.Dead

                    pure Size(n: Integer): Integer
                      verify "sizes" {
                        (12) == 2
                        (3) == 1
                      }
                    {
                      return match n {
                        _ when n >= 10 => 2
                        _ when n < 10 => 1
                        _ => 0
                      };
                    }
                    """)));
    }

    [Fact]
    public async System.Threading.Tasks.Task ACancelledRun_StopsTheQueryItHasInFlight()
    {
        // The worker outlives the test unless the cancelled run kills it, so a
        // run that does not kill it never returns; the bound turns that into a failure.
        var starts = 0;
        using var started = new System.Threading.ManualResetEventSlim();
        using var cancellation = new System.Threading.CancellationTokenSource();
        using var delay = Trulic.Verification.Smt.SolverBounds.UseWorkerDelayForTests(HangGuard.GateBound);
        using var observer = Trulic.Verification.Smt.SolverBounds.ObserveWorkerStartsForTests(() =>
        {
            System.Threading.Interlocked.Increment(ref starts);
            cancellation.Cancel();
            started.Set();
        });
        var module = Compiler.Syntax.TrulicParser.Parse(DeadElseSource);

        var run = System.Threading.Tasks.Task.Run(() => Assert.ThrowsAny<OperationCanceledException>(
            () => DeadOutcomeRule.Run([module], cancellationToken: cancellation.Token)));
        var signal = System.Threading.Tasks.Task.Factory.StartNew(() => started.Wait(HangGuard.Bound),
            System.Threading.CancellationToken.None, System.Threading.Tasks.TaskCreationOptions.LongRunning,
            System.Threading.Tasks.TaskScheduler.Default);
        // A run that fails before it rents a worker reports its own exception.
        if (await System.Threading.Tasks.Task.WhenAny(run, signal) == run) await run;
        Assert.True(await signal, "the run never started a worker");
        var finished = await System.Threading.Tasks.Task.WhenAny(run, System.Threading.Tasks.Task.Delay(HangGuard.Bound));
        Assert.True(finished == run, "the cancelled run did not stop its worker");
        await run;
        Assert.Equal(1, starts);
    }

    [Fact]
    public void ARecordsScopedRejection_AndItsCheck_RuleOutWhatTheyExclude()
    {
        // #1286's scoped error members (`Account.Negative`): a rejection of
        // one, and the check that declares it, each make an outcome dead, as
        // a module-level error's do.
        Assert.Equal(
            Lines(
                "Error 19:21 Open: then branch (line 19) is unreachable: the conditions on lines 16 and 19 leave no input for it. Remove it."
                + " | Z3 proves that no input of `Open` reaches this code; a verify row cannot take it.",
                "Error 30:22 Held: then branch (line 30) is unreachable: the condition on line 30 and the checks of `Account` leave no input for it. Remove it."
                + " | Z3 proves that no input of `Held` reaches this code; a verify row cannot take it."),
            Dead(Run("""
                module Test.Dead

                shape Account {
                  Balance: Integer

                  check Balance >= 0 rejects Negative("a balance is never negative")
                }

                pure Open(balance: Integer): Integer
                  rejects Account.Negative
                  verify "opens or rejects" {
                    (5) == 5
                    (-1) rejects Account.Negative
                  }
                {
                  if (balance < 0) {
                    reject Account.Negative;
                  }
                  if (balance < -5) {
                    return 0;
                  }
                  return balance;
                }

                pure Held(a: Account): Integer
                  verify "holds" {
                    (Account { Balance: 3 }) == 3
                  }
                {
                  if (a.Balance < 0) {
                    return 0;
                  }
                  return a.Balance;
                }
                """)));
    }
}
