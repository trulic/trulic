using System;
using System.IO;
using System.Linq;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Tests for <c>trulic compile fix</c> (#209, #217): <c>--check</c> reports
/// without writing and fails when a fix or the formatter would change a file,
/// the default rewrites in place and is idempotent, a parse error bails, and
/// a system with nothing to fix exits zero.
/// </summary>
public sealed class CompileFixCommandTests : IDisposable
{
    private readonly string _dir;

    public CompileFixCommandTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "trulic-fix-" + Guid.NewGuid().ToString("N"));
        CliCommandHarness.MakeRoot(_dir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    private string Write(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    private (int ExitCode, string Output) RunFix(params string[] args) =>
        CliCommandHarness.RunIn<CompileFixCommand>(_dir, "fix", args);

    [Theory]
    [InlineData("match n", "> 5", "> 3", "_")]
    [InlineData("match (n, n)", "(> 5, _)", "(> 3, _)", "(_, _)")]
    public void DeadArmFix_PreservesTheProofAndPassesTheBuild(string decision, string first, string middle, string fallback)
    {
        Write("trulic.json", "{}");
        var source = $$"""
            module Example.Size

            error E {
                Small
            }

            pure Size(n: Integer): Integer
                rejects E
                check n > 10 rejects E.Small
            {
                return {{decision}} {
                    {{first}} => 2
                    {{middle}} => 1
                    {{fallback}} => 0
                }

                verify "sizes" {
                    (12) == 2
                    (10) rejects E.Small
                }
                verify "always two" forall (n) where n > 10 {
                    (n) == 2
                }
            }

            """.ReplaceLineEndings("\n");
        var path = Write("Size.trulic", source);
        Assert.Equal(0, RunFix().ExitCode);
        var fixedSource = File.ReadAllText(path);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile", "-v");
        Assert.True(exit == 0, output);
        Assert.Equal(["Build passed."], CliCommandHarness.DiagnosticsAndVerdict(output));
        var lines = output.ReplaceLineEndings("\n").Split('\n');
        Assert.Equal("  PASS Size.trulic(21,5) forall_Size_always_two",
            Assert.Single(lines, line => line.Contains("forall_Size_", StringComparison.Ordinal)));
        Assert.Equal("       No admitted input selects this arm. The decision needs it to cover the full input domain.",
            Assert.Single(lines, line => line.Contains("No admitted input", StringComparison.Ordinal)));
        using var report = System.Text.Json.JsonDocument.Parse(
            File.ReadAllText(Path.Combine(_dir, ".trulic", "mutation-results.json")));
        var measured = report.RootElement.GetProperty("Declarations").GetProperty("Example.Size.Size");
        Assert.Equal(3, measured.GetProperty("Variants").GetInt32());
        Assert.Equal(new[] { "DistinguishedByRowFailure", "DistinguishedByRowFailure", "EquivalentProved" },
            measured.GetProperty("Details").EnumerateArray().Select(detail => detail.GetProperty("Verdict").GetString()));
        Assert.Empty(measured.GetProperty("Survivors").EnumerateArray());
        Assert.Equal(source.Replace($"        {middle} => 1", "", StringComparison.Ordinal), fixedSource);
        Assert.Equal(0, RunFix().ExitCode);
        Assert.Equal(fixedSource, File.ReadAllText(path));
        Assert.Equal(0, RunFix("--check").ExitCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ForallBindingFix_WorksUnderFolderModuleNames(bool check)
    {
        Write("trulic.json", """{ "module_names": { "mode": "folders", "prefix": "Acme" } }""");
        Directory.CreateDirectory(Path.Combine(_dir, "Billing"));
        var source = """
            module Rules

            pure Sum(a: Integer, b: Integer): Integer
            {
                return a + b

                verify "sum" forall (a) {
                    (a, b) == a + b
                }
            }
            """.ReplaceLineEndings("\n") + "\n";
        var path = Write(Path.Combine("Billing", "Rules.trulic"), source);

        var (exit, output) = check ? RunFix("--check") : RunFix();

        if (check)
        {
            Assert.Equal(1, exit);
            Assert.Contains("1 fix(es)", output, StringComparison.Ordinal);
            Assert.Equal(source, File.ReadAllText(path));
        }
        else
        {
            Assert.True(exit == 0, output);
            Assert.Contains("forall (a, b)", File.ReadAllText(path), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ForallBindingFix_WorksWhenTwoFilesDeclareTheSameModuleName()
    {
        Write("trulic.json", "{}");
        var aSource = """
            module Dup

            pure Sum(a: Integer, b: Integer): Integer
            {
                return a + b

                verify "sum" forall (a) {
                    (a, b) == a + b
                }
            }
            """.ReplaceLineEndings("\n") + "\n";
        var bSource = """
            module Dup

            pure Other(x: Integer): Integer
            {
                return x
            }
            """.ReplaceLineEndings("\n") + "\n";
        var aPath = Write("A.trulic", aSource);
        Write("B.trulic", bSource);

        var (checkExit, checkOutput) = RunFix("--check");
        Assert.Equal(1, checkExit);
        Assert.Contains("1 fix(es)", checkOutput, StringComparison.Ordinal);

        var (fixExit, fixOutput) = RunFix();
        Assert.True(fixExit == 0, fixOutput);
        Assert.Contains("forall (a, b)", File.ReadAllText(aPath), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void GuardConversionsFollowResolvedSourceIdentity(bool reverse, bool folders)
    {
        const string first = """
            module Dup
            error E { Bad }
            pure F(n: Integer): Integer rejects E
            {
              if (n == 2) { reject E.Bad }
              return n

              verify "f" { (1) == 1
                (2) rejects E.Bad }
            }
            """;
        const string second = """
            module Dup
            error W { Worse }
            pure G(n: Integer, k: Integer): Integer rejects W
            {
              let m = k
              if (m == 9) { reject W.Worse }
              return n

              verify "g" { (n: 1, k: 1) == 1
                (n: 1, k: 9) rejects W.Worse }
            }
            """;
        var unique = first.Replace("module Dup", "module Unique", StringComparison.Ordinal);
        var firstDir = reverse ? "q" : "p";
        var secondDir = reverse ? "p" : "q";
        if (folders)
            Write("trulic.json", """{ "module_names": { "mode": "folders", "root": "." } }""");
        Directory.CreateDirectory(Path.Combine(_dir, firstDir));
        Directory.CreateDirectory(Path.Combine(_dir, secondDir));
        var p = Write(Path.Combine(firstDir, "Dup.trulic"), first);
        var q = Write(Path.Combine(secondDir, "Dup.trulic"), second);
        var r = Write("Unique.trulic", unique);

        Assert.Equal(0, RunFix().ExitCode);
        AssertSource(p, folders ? ConvertedFirst(first) : first);
        AssertSource(q, folders ? second.ReplaceLineEndings("\n").Replace("Integer rejects W", "Integer rejects W\ncheck k != 9 rejects W.Worse", StringComparison.Ordinal)
            .Replace("  let m = k\n  if (m == 9) { reject W.Worse }\n", "", StringComparison.Ordinal) : second);
        AssertSource(r, ConvertedFirst(unique));
        Assert.Equal(0, RunFix("--check").ExitCode);

        static string ConvertedFirst(string source) =>
            source.ReplaceLineEndings("\n").Replace("Integer rejects E", "Integer rejects E\ncheck n != 2 rejects E.Bad", StringComparison.Ordinal)
                .Replace("  if (n == 2) { reject E.Bad }\n", "", StringComparison.Ordinal);

        static void AssertSource(string path, string expected) =>
            Assert.Equal(Trulic.Compiler.Formatting.Formatter.Format(expected).Output!.ReplaceLineEndings("\n"),
                File.ReadAllText(path).ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData(true, false, "let hit = n == 2; if (hit) { reject E.A; } if (n > 1) { reject E.B; }",
        "n != 2", "n <= 1", 2, 3, false)]
    [InlineData(false, false, "if (n > 10) { reject E.A; } let m = n; if (m > 4) { reject E.B; }",
        "n <= 10", "n <= 4", 11, 7, false)]
    [InlineData(false, false, "if (n == 2) { reject E.A; } let m = n; if (m == 3) { reject E.B; }",
        "n != 2", "n != 3", 2, 3, false)]
    [InlineData(false, true, "if (n == 2) { reject E.A; } let m = n; if (m == 3) { reject E.B; }",
        "n != 2", "n != 3", 2, 3, false)]
    [InlineData(false, false, "if (n == 2) { reject E.A; } let m = n; if (m > 1) { reject E.B; }",
        "n != 2", "n <= 1", 2, 3, true)]
    [InlineData(true, false, "let k = n; if (k == 2) { reject E.A; } if (n > 1) { reject E.B; }",
        "n != 2", "n <= 1", 2, 3, true)]
    public void SilencedAdviceKeepsGuardConversionOrder(bool silenceLet, bool silenceBoth,
        string guards, string firstCondition, string secondCondition, int firstRejection, int secondRejection, bool includeZero)
    {
        Write("trulic.json", silenceBoth ? """{"diagnostics":{"TRULIC6001":"none","TRULIC6002":"none"}}"""
            : silenceLet ? """{"diagnostics":{"TRULIC6002":"none"}}""" : """{"diagnostics":{"TRULIC6001":"none"}}""");
        var header = "module Test.AdviceOrder\nerror E { A, B }\npure F(n: Integer): Integer rejects E\n";
        var zero = includeZero ? "(0) == 0\n" : "";
        var rows = $"verify \"f\" {{ {zero}(1) == 1\n({firstRejection}) rejects E.A\n({secondRejection}) rejects E.B }}\n";
        var path = Write("p.trulic", header + $"{{ {guards} return n;\n" + rows + "}");
        var expected = header + $"check {firstCondition} rejects E.A\ncheck {secondCondition} rejects E.B\n"
            + "{ return n;\n" + rows + "}";
        Assert.Equal(0, RunFix().ExitCode);
        Assert.Equal(Trulic.Compiler.Formatting.Formatter.Format(expected).Output, File.ReadAllText(path));
        Assert.Equal(0, RunFix("--check").ExitCode);
        var run = Trulic.Verification.VerifyRunner.RunFiles([path]);
        Assert.Empty(run.Diagnostics);
        var executed = run.Results.Where(Trulic.Verification.Coverage.RowOutcomes.Ran).ToArray();
        Assert.Equal(includeZero ? 4 : 3, executed.Length);
        Assert.All(executed, row => Assert.Equal(Trulic.Verification.VerificationState.Verified, row.State));
    }

    [Fact]
    public void FixLeavesTheGuardAfterAnInitializerThatCannotMove()
    {
        const string source = """
            module P.Body
            error E { A, B }
            pure F(n: Integer): Integer rejects E
            {
              if (n == 2) { reject E.A }
              let m = n + 1
              if (m == 4) { reject E.B }
              return n

              verify "f" { (1) == 1
                (2) rejects E.A
                (3) rejects E.B }
            }
            """;
        var path = Write("p.trulic", source);
        var expected = source.ReplaceLineEndings("\n").Replace("Integer rejects E", "Integer rejects E\ncheck n != 2 rejects E.A", StringComparison.Ordinal)
            .Replace("  if (n == 2) { reject E.A }\n", "", StringComparison.Ordinal);
        Assert.Equal(0, RunFix().ExitCode);
        Assert.Equal(Trulic.Compiler.Formatting.Formatter.Format(expected).Output!.ReplaceLineEndings("\n"),
            File.ReadAllText(path).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void FixRepairsSpellingAndConvertsTheGuardInOneRun()
    {
        const string source = """
            module P.Spell
            error E { Bad }
            pure F(s: String): String
              rejects E
            {
              if (s.Length() == 0) { reject E.Bad }
              return s

              verify "f" { ("b") == "b"
                ("") rejects E.Bad }
            }
            """;
        const string expected = """
            module P.Spell
            error E { Bad }
            pure F(s: String): String
              rejects E
              check s.Length != 0 rejects E.Bad
            {
              return s

              verify "f" { ("b") == "b"
                ("") rejects E.Bad }
            }
            """;
        var path = Write("p.trulic", source);
        Assert.Equal(0, RunFix().ExitCode);
        Assert.Equal(Trulic.Compiler.Formatting.Formatter.Format(expected).Output, File.ReadAllText(path));
        Assert.Equal(0, RunFix("--check").ExitCode);
    }

    [Theory]
    [MemberData(nameof(PreconditionRefusalCases.Cases), MemberType = typeof(PreconditionRefusalCases))]
    public void RefusedGuardKeepsTheBody(string source, string expectedErrors, string oldSpelling, string newSpelling)
    {
        _ = expectedErrors;
        var path = Write("p.trulic", source);
        var expected = oldSpelling.Length == 0 ? source : source.Replace(oldSpelling, newSpelling, StringComparison.Ordinal);
        Assert.Equal(0, RunFix().ExitCode);
        Assert.Equal(Trulic.Compiler.Formatting.Formatter.Format(expected).Output, File.ReadAllText(path));
    }

    private const string InvalidComputedRejection = """
        module P.IntrinsicValid
        error E { Bad }
        pure F(s: String): String
          rejects E
          check s != "" rejects s.contains("a")
        {
          if (s == "x") { reject s.startsWith("x") }
          return s

          verify "f" {
            ("b") == "b"
          }
        }
        """;

    [Fact]
    public void InvalidComputedGuardStaysInTheBody()
    {
        var formatted = Trulic.Compiler.Formatting.Formatter.Format(InvalidComputedRejection).Output!;
        var path = Write("p.trulic", formatted);
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix());
        Assert.Equal(formatted, File.ReadAllText(path));
    }

    [Fact]
    public void FixConvertsOnlyTheQualifiedGuardWithAChannel()
    {
        const string library = """
            module Test.Library
            error E { Bad }
            pure Copy(e: E): E
            {
              return e

              verify "copy" { (E.Bad) == E.Bad }
            }
            """;
        const string guarded = """
            module Test.Guard
            import Test.Library as L
            pure Free(n: Integer): Integer
            {
              if (n == 7) { reject L.Copy(L.E.Bad) }
              return n

              verify "free" { (1) == 1 }
            }
            pure Claused(n: Integer): Integer
              rejects L.E
            {
              if (n == 7) { reject L.Copy(L.E.Bad) }
              return n

              verify "ok" {
                (1) == 1
                (7) rejects L.E.Bad
              }
            }
            """;
        const string rewritten = """
            pure Claused(n: Integer): Integer
              rejects L.E
              check n != 7 rejects L.Copy(L.E.Bad)
            {
              return n

              verify "ok" {
                (1) == 1
                (7) rejects L.E.Bad
              }
            }
            """;
        Write("Lib.trulic", library);
        var path = Write("Guard.trulic", guarded);

        Assert.Equal(0, RunFix().ExitCode);

        var expected = guarded[..guarded.IndexOf("pure Claused", StringComparison.Ordinal)] + rewritten;
        Assert.Equal(Trulic.Compiler.Formatting.Formatter.Format(expected).Output, File.ReadAllText(path));
    }

    [Fact]
    public void ComputedRejectionTypeErrorsStopCompilationBeforeEmission()
    {
        Write("p.trulic", InvalidComputedRejection);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.Equal(1, exit);
        const string message = "Rejection value of 'Boolean' is not carried by 'rejects E' in function 'F'";
        Assert.Equal(new[]
        {
            "  ERR TRULIC3004 p.trulic(5,25): " + message,
            "  ERR TRULIC3004 p.trulic(7,26): " + message,
            "  ERR TRULIC3003 p.trulic(3,1): Rejection variant 'Bad' is declared in 'E' but never used in function 'F'",
            "Build aborted due to compilation errors.",
        }, CliCommandHarness.DiagnosticsAndVerdict(output));
    }

    [Theory]
    [InlineData("Worse")]
    [InlineData("Code.Worse")]
    public void BodyMessageErrorsStopCompilationBeforeEmission(string member)
    {
        const string source = """
            module Probe.Msg

            type Code: Integer
              check value > 0 rejects Worse
              verify "code" {
                (1) == 1
                (0) rejects Worse
              }


            pure F(n: Integer): Integer
              rejects Code.Worse
            {
              if (n == 7) {
                reject Worse("x")
              }
              return n

              verify "f" {
                (1) == 1
                (7) rejects Code.Worse
              }
            }
            """;
        Write("p.trulic", source.Replace("reject Worse(", $"reject {member}(", StringComparison.Ordinal));
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.Equal(1, exit);
        Assert.Equal(new[]
        {
            "  ERR TRULIC2172 p.trulic(15,12): 'Code.Worse' gets its message from the check that declares it. Write the member alone, without arguments.",
            "Build aborted due to compilation errors.",
        }, CliCommandHarness.DiagnosticsAndVerdict(output));
    }

    [Theory]
    [InlineData("b.Err", false)]
    [InlineData("b.Err", true)]
    [InlineData("b.Inner.Err", false)]
    [InlineData("b.Inner.Err", true)]
    [InlineData("GetBox(n).Err", false)]
    [InlineData("GetBox(n).Err", true)]
    public void MemberClauseFieldFixProducesALegalCheck(string value, bool substituted)
    {
        var declarations = "module Test.Guard\nerror E { Bad }\nshape Inner { Err: E }\nshape Box { Err: E, Inner: Inner }\n"
            + "pure GetBox(n: Integer): Box {\n  return Box { Err: E.Bad, Inner: Inner { Err: E.Bad } }\n\n  verify \"box\" { (7) == Box { Err: E.Bad, Inner: Inner { Err: E.Bad } } }\n}\n";
        var signature = "pure F(n: Integer, b: Box): Integer rejects E.Bad\n";
        var rows = "verify \"f\" { (1, Box { Err: E.Bad, Inner: Inner { Err: E.Bad } }) == 1\n(7, Box { Err: E.Bad, Inner: Inner { Err: E.Bad } }) rejects E.Bad }\n";
        var path = Write("Guard.trulic", declarations + signature + "{\n" + (substituted ? "let local = " + value + ";\n" : "")
            + "if (n == 7) { reject " + (substituted ? "local" : value) + "; }\nreturn n;\n" + rows + "}");
        var expected = Trulic.Compiler.Formatting.Formatter.Format(declarations + signature + "check n != 7 rejects " + value + "\n{ return n;\n" + rows + "}").Output;
        var first = RunFix();
        Assert.True(first.ExitCode == 0, first.Output);
        Assert.Equal(expected, File.ReadAllText(path));
        Assert.Empty(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([Trulic.Compiler.Syntax.TrulicParser.Parse(File.ReadAllText(path))]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error));
        var second = RunFix();
        Assert.True(second.ExitCode == 0, second.Output);
        Assert.Equal(expected, File.ReadAllText(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ParameterReject_PreservesTheGuard(bool substituted)
    {
        var source = "module Test.Guard\nerror E { Bad }\npure F(n: Integer, e: E): Integer rejects E\n{\n"
            + (substituted ? "let local = e;\n" : "") + "if (n == 7) { reject " + (substituted ? "local" : "e") + "; }\nreturn n;\nverify \"f\" { (1, E.Bad) == 1\n(7, E.Bad) rejects E.Bad }\n}";
        var path = Write("Guard.trulic", source);
        var expected = Trulic.Compiler.Formatting.Formatter.Format(source).Output;
        var first = RunFix();
        Assert.True(first.ExitCode == 0, first.Output);
        Assert.Equal(expected, File.ReadAllText(path));
        var second = RunFix();
        Assert.True(second.ExitCode == 0, second.Output);
        Assert.Equal(expected, File.ReadAllText(path));
    }

    [Theory]
    [InlineData(false, " {}")]
    [InlineData(true, " {}")]
    [InlineData(false, "(\"x\")")]
    [InlineData(true, "(\"x\")")]
    public void RefusedAliasApplications_ArePreservedByFix(bool imported, string application)
    {
        const string source = "module Test.Fix\ntype Code: Integer check value > 0 rejects Worse verify \"c\" { (1) == 1\n(0) rejects Worse }\n"
            + "pure F(n: Integer): Integer rejects Code.Worse "
            + "{ if (n == 7) { reject Code.Worse {}; } return n;\nverify \"f\" { (1) == 1\n(7) rejects Code.Worse } }";
        var input = source;
        if (imported)
        {
            Write("Library.trulic", "module Test.Library\ntype Code: Integer check value > 0 rejects Worse verify \"c\" { (1) == 1\n(0) rejects Worse }");
            input = "module Test.Fix\nimport Test.Library\n" + source[source.IndexOf("pure F", StringComparison.Ordinal)..];
        }
        input = input.Replace("Code.Worse {}", "Code.Worse" + application, StringComparison.Ordinal);
        var path = Write("Module.trulic", input);
        var expected = Trulic.Compiler.Formatting.Formatter.Format(input).Output;
        RunFix();
        Assert.Equal(expected, File.ReadAllText(path));
        RunFix();
        Assert.Equal(expected, File.ReadAllText(path));
    }

    [Fact]
    public void EncodingBudget_AddsNoRowAndRemovesNoOutcome()
    {
        const string source = """
            module FixBudget
            pure F(x: Rational, flag: Boolean): Rational
            {
              if (flag) { return x rounded Floor to 2000 } return 0

              verify "zero" { (1, false) == 0 }
            }
            """;
        var path = Write("Budget.trulic", source);
        var expected = Trulic.Compiler.Formatting.Formatter.Format(source).Output;
        var (exit, output) = RunFix();
        Assert.True(exit == 0, output);
        var actual = File.ReadAllText(path);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AliasCheck_CompileAndFix_KeepTheSuggestedExpectedSideBlank(bool collision)
    {
        var source = """
            module M

            type Item: Integer
                check value > 0 rejects Bad("positive")
                verify "positive" {
                    (1) == 1
                }

            """;
        if (collision) source += "\npure Item(_flag: Boolean): Integer\n{\n    return 0\n\n    verify \"function\" {\n        (false) == 0\n    }\n}\n";
        source = Assert.IsType<string>(Trulic.Compiler.Formatting.Formatter.Format(source).Output);
        var path = Write("a.trulic", source);
        Write("trulic.json", "{}");
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.Equal(1, exit);
        var lines = CliCommandHarness.DiagnosticsAndVerdict(output).ToArray();
        Assert.Equal(4, lines.Length);
        var untakenMatch = System.Text.RegularExpressions.Regex.Match(
            lines[0],
            @"^  ERR TRULIC3005 a\.trulic\(4,11\): Item: the false side of check `value > 0` \(line 4\) is reached by no verify row\. The inputs \(value = (-?\d+)\) reach it: `trulic compile fix` adds the row `\(\1\) == ___`, and the expected value is yours to state$");
        Assert.True(untakenMatch.Success, $"Unexpected diagnostic:\n{lines[0]}");
        var untakenWitness = long.Parse(untakenMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(untakenWitness <= 0);
        var dropMatch = System.Text.RegularExpressions.Regex.Match(
            lines[1],
            @"^  ERR TRULIC3017 a\.trulic\(4,11\): The checks missed a change to 'M\.Item': drop `value > 0` from its check — Examples that reached the change and passed: 1\. The versions differ \(value = (-?\d+)\): ask the policy owner for the expected result\. Add `\(\1\)\s*== ___` to a verify block of `Item`\. If the rule should accept that input, delete the check instead\.$");
        Assert.True(dropMatch.Success, $"Unexpected diagnostic:\n{lines[1]}");
        Assert.True(long.Parse(dropMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) <= 0);
        // The console wraps the line, and the harness joins its parts without the space at the wrap.
        Assert.Equal(
            "  ERR TRULIC3017 a.trulic(4,11): The checks missed a change to 'M.Item': `>` -> `>=` — Examples that reached the change and passed: 1. "
                + "The versions differ (value = 0): ask the policy owner for the expected result. Add `(0) == ___` to a verify block of `Item`.",
            System.Text.RegularExpressions.Regex.Replace(lines[2], "verifyblock", "verify block"));
        Assert.Equal("Build failed.", lines[3]);
        Assert.Equal((0, "  fixed a.trulic (1 fix(es))\nFixed 1 of 1 file(s).\n"), RunFix());
        var expectedRow = $"({untakenMatch.Groups[1].Value}) == ___";
        Assert.Equal(source.Replace("    verify \"positive\" { (1) == 1 }", $"    verify \"positive\" {{\n        (1) == 1\n        {expectedRow}\n    }}", StringComparison.Ordinal).ReplaceLineEndings("\n"), File.ReadAllText(path).ReplaceLineEndings("\n"));
        var blankCol = "        ".Length + expectedRow.IndexOf("___", StringComparison.Ordinal) + 1;
        var (after, afterOutput) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.Equal(1, after);
        Assert.Equal(new[] {
            $"  ERR TRULIC2002 a.trulic(7,{blankCol}): '___' is a blank that a draft left: state the value the rule requires",
            "Build aborted due to compilation errors.",
        }, CliCommandHarness.DiagnosticsAndVerdict(afterOutput));
    }

    [Fact]
    public void AliasCheck_WithoutABlock_FixCreatesTheAliasVerifyBlock()
    {
        const string source = """
            module M

            type Item: Integer
                check value > 0 rejects Bad("positive")

            """;
        var path = Write("a.trulic", source);
        Write("trulic.json", "{}");
        Assert.Equal((0, "  fixed a.trulic (1 fix(es))\nFixed 1 of 1 file(s).\n"), RunFix());
        var fixedText = File.ReadAllText(path).ReplaceLineEndings("\n");
        var blockMatch = System.Text.RegularExpressions.Regex.Match(
            fixedText,
            "^module M\n\ntype Item: Integer\n    check value > 0 rejects Bad\\(\"positive\"\\)\n    verify \"Item\" \\{\n        \\((-?\\d+)\\) == ___\n        \\((-?\\d+)\\) == ___\n    \\}\n$");
        Assert.True(blockMatch.Success, $"Unexpected fixed text:\n{fixedText}");
        var falseWitness = long.Parse(blockMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var trueWitness = long.Parse(blockMatch.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(falseWitness <= 0);
        Assert.True(trueWitness > 0);
        var falseBlankCol = "        ".Length + $"({falseWitness}) == ___".IndexOf("___", StringComparison.Ordinal) + 1;
        var trueBlankCol = "        ".Length + $"({trueWitness}) == ___".IndexOf("___", StringComparison.Ordinal) + 1;
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.Equal(1, exit);
        Assert.Equal(new[] {
            $"  ERR TRULIC2002 a.trulic(6,{falseBlankCol}): '___' is a blank that a draft left: state the value the rule requires",
            $"  ERR TRULIC2002 a.trulic(7,{trueBlankCol}): '___' is a blank that a draft left: state the value the rule requires",
            "Build aborted due to compilation errors.",
        }, CliCommandHarness.DiagnosticsAndVerdict(output));
    }

    private const string Guarded = """
        module M

        pure Add(a: MoneyValue, b: MoneyValue): MoneyValue
            rejects MoneyError
        {
            if (a.Currency != b.Currency) {
                reject MoneyError.CurrencyMismatch { Left: a.Currency, Right: b.Currency }
            }
            return a
        }
        shape MoneyValue { Currency: String }
        error MoneyError { CurrencyMismatch(Left: String, Right: String) }
        """;

    private const string ConvertedGuard = """
        module M

        pure Add(a: MoneyValue, b: MoneyValue): MoneyValue
            rejects MoneyError
            check a.Currency == b.Currency rejects MoneyError.CurrencyMismatch { Left: a.Currency, Right: b.Currency }
        {
            return a
        }
        shape MoneyValue { Currency: String }
        error MoneyError { CurrencyMismatch(Left: String, Right: String) }
        """;

    [Theory]
    [InlineData(null, true)]
    [InlineData("info", true)]
    [InlineData("error", true)]
    [InlineData("none", false)]
    public void RowLabelFix_LabelsTheFirstAmbiguousInputAndSuffix(
        string? severity, bool changes)
    {
        var path = Write("labels.trulic", """
            module M

            pure Margin(revenue: Decimal, n: Integer, cost: Decimal): Decimal
            {
              return revenue - cost

              verify "row" {
                (1000.0, 3, 600.0) == 400.0
              }
            }
            """);
        if (severity is not null)
            Write("trulic.json", $$"""{ "diagnostics": { "TRULIC6006": "{{severity}}" } }""");

        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        var output = File.ReadAllText(path);
        Assert.Equal(changes, output.Contains("revenue: 1000.0", StringComparison.Ordinal));
        Assert.Equal(changes, output.Contains("n: 3", StringComparison.Ordinal));
        Assert.Equal(changes, output.Contains("cost: 600.0", StringComparison.Ordinal));
    }

    /// <summary><c>is v</c> is a retired spelling of <c>== v</c>, which the fix writes (#1673). A tag claim stays as
    /// written: removing it changes what the row states, so only the editor offers that, one row at a time.</summary>
    [Fact]
    public void RetiredIsSpelling_IsRewritten_AndATagClaimIsLeftForTheAuthor()
    {
        var path = Write("rows.trulic", """
            module M

            tag Sensitive propagates

            pure Echo(x: @Sensitive String): String
            {
              return x

              verify "row" {
                ("yes") is "yes"
                ("yes") is not "no"
                ("yes") is "yes" not tagged [@Sensitive]
              }
            }
            """);

        var (exitCode, output) = RunFix();
        Assert.Equal((0, "  fixed rows.trulic (2 fix(es))\nFixed 1 of 1 file(s).\n"), (exitCode, output.ReplaceLineEndings("\n")));
        Assert.Equal("""
            module M

            tag Sensitive propagates

            pure Echo(x: @Sensitive String): String {
                return x

                verify "row" {
                    ("yes") == "yes"
                    ("yes") != "no"
                    ("yes") is "yes" not tagged [@Sensitive]
                }
            }

            """.ReplaceLineEndings("\n"), File.ReadAllText(path).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void RowLabelFix_LabelsTheCapabilityTail_WithExactCleanIdempotentOutput()
    {
        var path = Write("capability-tail.trulic", """
            module M

            contextual Sum(a: Integer, b: Integer): Integer using [Moment]
            {
              return a + b

              verify "row" { (1, 2, "2026-01-01T00:00:00Z") == 3 }
            }
            """);

        Assert.Equal(
            (0, "  fixed capability-tail.trulic (3 fix(es))\nFixed 1 of 1 file(s).\n"),
            RunFix());
        Assert.Equal("""
            module M

            contextual Sum(a: Integer, b: Integer): Integer
                using [Moment]
            {
                return a + b

                verify "row" { (a: 1, b: 2, Moment: "2026-01-01T00:00:00Z") == 3 }
            }

            """.ReplaceLineEndings("\n"), File.ReadAllText(path).ReplaceLineEndings("\n"));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix("--check"));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix());
    }

    [Fact]
    public void RowLabelFix_PreservesPositionalParametersAndNamesEachOldCapability()
    {
        var path = Write("clock.trulic", """
            module M

            contextual Due(fixedDate: Boolean): Instant
                using [Moment]
            {
                return Moment

                verify "row" {
                    (true, "2026-02-01T00:00:00Z") != it(false, "2026-03-01T00:00:00Z")
                }
            }
            """);
        var before = File.ReadAllText(path);
        Assert.Equal(0, RunFix().Item1);
        Assert.Equal(before.Replace(", \"2026", ", Moment: \"2026", StringComparison.Ordinal).TrimEnd(),
            File.ReadAllText(path).TrimEnd());
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix("--check"));
    }

    [Fact]
    public void RowLabelFix_LabelsBeforeGroupedArguments_AndIsCleanAndIdempotent()
    {
        var path = Write("grouped.trulic", """
            module M

            pure Add(left: Integer, right: Integer): Integer
            {
              return left + right

              verify "row" {
                (((1 + /* keep this comment */ 2)), ((3))) == 6
              }
            }
            """);

        Assert.Equal((0, "  fixed grouped.trulic (2 fix(es))\nFixed 1 of 1 file(s).\n"), RunFix());
        Assert.Equal("""
            module M

            pure Add(left: Integer, right: Integer): Integer {
                return left + right

                verify "row" {
                    (left: 1 + 2, right: 3) == 6  /* keep this comment */
                }
            }

            """.ReplaceLineEndings("\n"), File.ReadAllText(path).ReplaceLineEndings("\n"));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix("--check"));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix());
    }

    [Theory]
    [InlineData("Status", "Draft", "Paid")]
    [InlineData("Integer", "Double(1)", "Double(2)")]
    public void RowLabelFix_PreservesGroupedReplacementInputs_AndIsIdempotent(string type, string left, string right)
    {
        var source = $$"""
            module M
            union Status {
              Draft
              Paid
            }
            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "row" { (1) == 2 }
            }
            pure Pick(left: {{type}}, right: {{type}}): {{type}}
            {
              return left

              verify "row" { ((({{left}})), (({{right}}))) == {{left}} }
            }
            """;
        var intended = source.Replace($"((({left})), (({right})))",
            $"(left: (({left})), right: (({right})))", StringComparison.Ordinal);
        var expected = Trulic.Compiler.Formatting.Formatter.Format(intended);
        Assert.Empty(expected.Diagnostics);
        Assert.NotNull(expected.Output);
        var path = Write("grouped.trulic", source);

        Assert.Equal((0, "  fixed grouped.trulic (2 fix(es))\nFixed 1 of 1 file(s).\n"), RunFix());
        Assert.Equal(expected.Output.ReplaceLineEndings("\n"), File.ReadAllText(path).ReplaceLineEndings("\n"));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix("--check"));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix());
    }

    [Fact]
    public void CapabilityCaseFix_UsesTheDeclaredSpelling()
    {
        var path = Write("case.trulic", """
            module M

            contextual At(n: Integer): Instant using [Moment]
            {
              return Moment

              verify "row" { (n: 1, moment: "2026-01-01T00:00:00Z") == "2026-01-01T00:00:00Z" }
            }
            """);

        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        Assert.Contains("Moment: \"2026-01-01T00:00:00Z\"", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void TransitionCapabilityCaseFix_UsesTheDeclaredSpelling()
    {
        var path = Write("transition-case.trulic", """
            module M

            union Status {
              Draft
              Active
            }

            entity Job {
              Id: Integer
              Status: Status
              transitions on Status {
                using [Moment]
                Activate: Draft => Active
                verify "row" {
                  Activate(Job.Fresh, moment: "2026-01-01T00:00:00Z") is { Status: Status.Active }
                }
              }
              example Fresh { Id: 1, Status: Status.Draft }
            }
            """);

        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        Assert.Contains("Moment: \"2026-01-01T00:00:00Z\"", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Check_OnGuardedSource_ExitsOne_AndDoesNotWrite()
    {
        var path = Write("a.trulic", Guarded);
        var (exit, output) = RunFix("--check");

        Assert.Equal(1, exit);
        Assert.Contains("would fix", output);
        Assert.Equal(Guarded, File.ReadAllText(path)); // untouched
    }

    // The sources below are edited with `\n` spellings, so they are read with
    // `\n` line endings whatever the checkout wrote (a Windows checkout
    // writes CRLF). A CRLF source has its own case, below.
    private static readonly string ReadModel = """
        module M

        union CounterEvent {
          Visited
        }

        shape Counter {
          Visits: Integer
        }

        projection Counter handles CounterEvent {
          init {
            Visits: 0,
          }

          when Visited(evt) {
            return state with { Visits: state.Visits + 1 }
          }

          verify "visits" {
            [CounterEvent.Visited] is { Visits: 1 }
          }
        }
        """.ReplaceLineEndings("\n");

    // The inner else is dead (#1276, TRULIC3022): n < 0 is excluded on the
    // outer else and n >= 0 covers the rest. Canonically formatted, so the
    // only change a fix makes is the removal.
    private const string DeadElse = """
        module M

        pure Sign(n: Integer): Integer {
            if (n < 0) {
                return -1
            } else {
                if (n >= 0) {
                    return 1
                } else {
                    return 0
                }
            }

            verify "signs" {
                (-3) == -1
                (4) == 1
            }
        }

        """;

    [Fact]
    public void Check_OnADeadOutcome_ExitsOne_AndDoesNotWrite()
    {
        var path = Write("a.trulic", DeadElse);
        var (exit, output) = RunFix("--check");

        Assert.Equal(1, exit);
        Assert.Contains("would fix a.trulic (1 fix(es))", output, StringComparison.Ordinal);
        Assert.Equal(DeadElse, File.ReadAllText(path));
    }

    [Fact]
    public void Check_OnADeadOutcomeTheProjectLowered_ExitsZero_AndDoesNotWrite()
    {
        // A lowered TRULIC3022 keeps the outcome: `compile` passes on it, so
        // `compile fix --check`, the CI step after it, passes too.
        Write("trulic.json", """{ "diagnostics": { "TRULIC3022": "warning" } }""");
        var path = Write("a.trulic", DeadElse);

        var (exit, output) = RunFix("--check");

        Assert.Equal(0, exit);
        Assert.Equal("Nothing to fix across 1 file(s).\n", output);
        Assert.Equal(DeadElse, File.ReadAllText(path));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix());
        Assert.Equal(DeadElse, File.ReadAllText(path));
    }

    // A second module whose function is verified only by a claim: TRULIC3001.
    // Canonically formatted, its final newline inside the literal as
    // DeadElse's is, so every line ends the way the checkout ends them: an
    // appended "\n" after a CRLF checkout mixes the endings, and the
    // formatter rewrites the file (Windows CI).
    private const string ClaimOnly = """
        module N

        pure Same(n: Integer): Integer {
            return n

            verify "is itself" forall (n: Integer) {
                (n) == n
            }
        }

        """;

    private const string OmittedClaimBindings = """
        module N

        pure Same(z: Integer, b: Integer, a: Integer): Integer
        {
            return b

            verify "scope" fulfills("REQ-1310") forall (b) where a >= 0 {
                (z, b, a) == b
            }
        }

        """;

    [Fact]
    public void Default_AppendsMissingClaimBindingsInParameterOrder()
    {
        var path = Write("a.trulic", OmittedClaimBindings);

        var (exit, output) = RunFix();

        Assert.Equal(0, exit);
        Assert.Contains("fixed a.trulic (1 fix(es))", output, StringComparison.Ordinal);
        Assert.Contains("forall (b, z, a) where", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Equal(0, RunFix("--check").ExitCode);
    }

    [Fact]
    public void Check_ReportsMissingClaimBindingsWithoutWriting()
    {
        var path = Write("a.trulic", OmittedClaimBindings);

        var (exit, output) = RunFix("--check");

        Assert.Equal(1, exit);
        Assert.Contains("would fix a.trulic (1 fix(es))", output, StringComparison.Ordinal);
        Assert.Equal(OmittedClaimBindings, File.ReadAllText(path));
    }

    [Fact]
    public void Default_UsesImportedPredicateFieldsWhenPlanningClaimBindings()
    {
        Write("lib.trulic", """
            module Lib
            shape Holder { V: Integer }
            """);
        var path = Write("app.trulic", """
            module App
            import Lib { Holder }
            pure Keep(V: Integer, omitted: Integer, h: Holder): Holder
            {
              return h

              verify "scope" forall (h) {
                (V: 0, omitted: 0, h: h) is { V >= omitted }
              }
            }
            """);

        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        var output = File.ReadAllText(path);
        Assert.Contains("forall (h, omitted)", output, StringComparison.Ordinal);
        Assert.DoesNotContain("forall (h, V", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Default_AppendsAParameterReadAsAMapKey()
    {
        var path = Write("a.trulic", """
            module N
            pure Use(omitted: Integer, listed: Integer): Boolean
            {
              return true

              verify "scope" forall (listed) {
                (omitted: 0, listed: listed) == Map<Integer, Integer> { omitted: listed }
              }
            }
            """);

        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        Assert.Contains("forall (listed, omitted)", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Check_OnADeadOutcome_BesideAMissingSuccessRow_LeavesTheSystemAsWritten()
    {
        Write("trulic.json", """{ "diagnostics": { "TRULIC3001": "warning" } }""");
        var path = Write("a.trulic", DeadElse);
        Write("b.trulic", ClaimOnly);

        var (exit, output) = RunFix("--check");

        Assert.Equal(0, exit);
        Assert.DoesNotContain("would fix", output, StringComparison.Ordinal);
        Assert.Equal(DeadElse, File.ReadAllText(path));
    }

    [Fact]
    public void Check_OnADeadOutcome_BesideAnErrorNotLowered_LeavesTheSystemAsWritten()
    {
        // The twin: TRULIC3001 at its default severity is an analysis error,
        // and a system with one is not rewritten, as before.
        var path = Write("a.trulic", DeadElse);
        Write("b.trulic", ClaimOnly);

        var (exit, output) = RunFix("--check");

        Assert.Equal((0, "Nothing to fix across 2 file(s).\n"), (exit, output));
        Assert.Equal(DeadElse, File.ReadAllText(path));
    }

    [Fact]
    public void Default_RemovesADeadOutcome_AndTheLastElseIfBecomesElse()
    {
        var path = Write("a.trulic", DeadElse);
        var (exit, output) = RunFix();

        Assert.Equal(0, exit);
        Assert.Contains("fixed a.trulic (1 fix(es))", output, StringComparison.Ordinal);
        Assert.Equal("""
            module M

            pure Sign(n: Integer): Integer {
                if (n < 0) {
                    return -1
                } else {
                    return 1
                }

                verify "signs" {
                    (-3) == -1
                    (4) == 1
                }
            }

            """.ReplaceLineEndings("\n"), File.ReadAllText(path).ReplaceLineEndings("\n"));
        Assert.Equal(0, RunFix("--check").ExitCode);
    }

    // The then branch is an outcome no row takes (TRULIC3005).
    private static readonly string UntakenThen = """
        module M

        pure Sign(n: Integer): Integer {
            if (n < 0) {
                return -1
            } else {
                return 1
            }

            verify "sign" { (0) == 1 }
        }

        """.ReplaceLineEndings("\n");

    /// <summary>
    /// An untaken outcome gets the row TRULIC3005 names (#1276 Q2): the
    /// inputs Z3 finds and `___` for the expected value, which the author
    /// states. After the write the build is red (TRULIC2002) until the blank
    /// is filled.
    /// <para>`--check` does not run the rows (#1276 Q2, review B3): a pending
    /// row is an untaken outcome, which `trulic compile` fails on and names
    /// the row for, so `--check` passes while `compile` fails, and CI's
    /// cold `compile` that follows is the one run of the rows.</para>
    /// </summary>
    [Fact]
    public void Default_AddsTheSuggestedRow_WhoseBlankKeepsTheBuildRed()
    {
        var path = Write("a.trulic", UntakenThen);
        Write("trulic.json", "{}");

        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix("--check"));
        Assert.Equal(UntakenThen.ReplaceLineEndings("\n"), File.ReadAllText(path).ReplaceLineEndings("\n"));
        var (red, redOutput) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.Equal(1, red);
        var redLines = CliCommandHarness.DiagnosticsAndVerdict(redOutput).ToArray();
        Assert.Equal(2, redLines.Length);
        var redMatch = System.Text.RegularExpressions.Regex.Match(
            redLines[0],
            @"^  ERR TRULIC3005 a\.trulic\(4,16\): Sign: then branch of `if \(n < 0\)` \(line 4\) is reached by no verify row\. The inputs \(n = (-?\d+)\) reach it: `trulic compile fix` adds the row `\(\1\) == ___`, and the expected\s*value is yours to state$");
        Assert.True(redMatch.Success, $"Unexpected diagnostic:\n{redLines[0]}");
        var witness = long.Parse(redMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(witness < 0);
        Assert.Equal("Build failed.", redLines[1]);

        Assert.Equal((0, "  fixed a.trulic (1 fix(es))\nFixed 1 of 1 file(s).\n"), RunFix());
        Assert.Equal($$"""
            module M

            pure Sign(n: Integer): Integer {
                if (n < 0) {
                    return -1
                } else {
                    return 1
                }

                verify "sign" {
                    (0) == 1
                    ({{redMatch.Groups[1].Value}}) == ___
                }
            }

            """.ReplaceLineEndings("\n"), File.ReadAllText(path).ReplaceLineEndings("\n"));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix("--check"));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix());
        var blankCol = "        ".Length + $"({redMatch.Groups[1].Value}) == ___".IndexOf("___", StringComparison.Ordinal) + 1;
        var (compiled, compileOutput) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.Equal(1, compiled);
        Assert.Equal(
            [
                $"  ERR TRULIC2002 a.trulic(12,{blankCol}): '___' is a blank that a draft left: state the value the rule requires",
                "Build aborted due to compilation errors.",
            ],
            CliCommandHarness.DiagnosticsAndVerdict(compileOutput));
    }


    /// <summary>
    /// A one-line verify block gets its row in the same run (review N1):
    /// the plan cannot insert before a closing brace that shares its line,
    /// so it plans on the formatted text `fix` writes anyway. A second run
    /// changes nothing. The first run only formatted the block, and the row
    /// came on the second.
    /// </summary>
    [Fact]
    public void Default_AddsTheRow_ToAOneLineBlock_InOneRun()
    {
        var path = Write("a.trulic", """
            module M

            pure Sign(n: Integer): Integer
            {
                if (n < 0) {
                    return -1
                } else {
                    return 1
                }

                verify "sign" { (0) == 1 }
            }

            """);
        Write("trulic.json", "{}");

        Assert.Equal((0, "  fixed a.trulic (1 fix(es))\nFixed 1 of 1 file(s).\n"), RunFix());
        var fixedText = File.ReadAllText(path).ReplaceLineEndings("\n");
        var rowMatch = System.Text.RegularExpressions.Regex.Match(fixedText, @"        \((-?\d+)\) == ___");
        Assert.True(rowMatch.Success, $"Expected a suggested row in:\n{fixedText}");
        var witness = long.Parse(rowMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(witness < 0);
        Assert.Equal(UntakenThen.Replace("    verify \"sign\" { (0) == 1 }\n",
                $"    verify \"sign\" {{\n        (0) == 1\n        ({rowMatch.Groups[1].Value}) == ___\n    }}\n", StringComparison.Ordinal),
            fixedText);
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix());
    }

    [Fact]
    public void Fix_AddsTheMissingRowDespiteAnIgnoredOverride()
    {
        var path = Write("a.trulic", UntakenThen);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3005": "warning" } }""");

        Assert.Equal(0, RunFix().ExitCode);
        var text = File.ReadAllText(path).ReplaceLineEndings("\n");
        var expected = UntakenThen.Replace("    verify \"sign\" { (0) == 1 }\n", "    verify \"sign\" {\n        (0) == 1\n    }\n", StringComparison.Ordinal);
        Assert.Equal(expected, System.Text.RegularExpressions.Regex.Replace(text, @"        \(-[0-9]+\) == ___\n", ""));
        Assert.NotEqual(expected, text);
    }

    [Fact]
    public void Default_RewritesInPlace_AndIsIdempotent()
    {
        var path = Write("a.trulic", Guarded);
        var (exit, output) = RunFix();

        Assert.Equal(0, exit);
        Assert.Contains("fixed", output);
        var written = File.ReadAllText(path);
        Assert.Equal(Trulic.Compiler.Formatting.Formatter.Format(ConvertedGuard).Output, written);

        // Re-running finds nothing to fix and leaves the file byte-identical.
        var (exit2, _) = RunFix();
        Assert.Equal(0, exit2);
        Assert.Equal(written, File.ReadAllText(path));
    }

    [Fact]
    public void RetiredTables_BecomeMatches_ThatCompile_AndAreIdempotent()
    {
        const string retired = """
            module Fees
            pure Fee(kg: Integer, express: Boolean): Integer
            {
                // the band before the surcharge
                let band = table (kg) {
                    (< -1) => 0 // a refund
                    (_) => 5
                }
                return table (kg, express) {
                    (_, true) => band + 10
                    (_, _) => band
                }

                verify "fees" {
                    (-2, false) == 0
                    (-1, false) == 5
                    (3, true) == 15
                    (3, false) == 5
                }
            }
            """;
        var path = Write("fees.trulic", retired);
        Assert.Equal(1, CliCommandHarness.RunIn<CompileCommand>(_dir, "compile").ExitCode);

        Assert.Equal(0, RunFix().ExitCode);
        var written = File.ReadAllText(path);
        var expected = retired
            .Replace("table (kg) {", "match kg {", StringComparison.Ordinal)
            .Replace("(< -1) => 0", "< -1 => 0", StringComparison.Ordinal)
            .Replace("(_) => 5", "_ => 5", StringComparison.Ordinal)
            .Replace("table (kg, express)", "match (kg, express)", StringComparison.Ordinal);
        Assert.Equal(Trulic.Compiler.Formatting.Formatter.Format(expected).Output, written);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.True(exit == 0, output);
        Assert.Equal(0, RunFix().ExitCode);
        Assert.Equal(written, File.ReadAllText(path));
    }

    [Fact]
    public void NoGuards_ExitsZero_AndDoesNotWrite()
    {
        // Formatted first, so the formatter half has nothing to do either.
        var formatted = Trulic.Compiler.Formatting.Formatter.Format(
            ConvertedGuard, Trulic.Compiler.Formatting.FormattingOptions.Default).Output!;
        var path = Write("a.trulic", formatted);
        var (exit, output) = RunFix();

        Assert.Equal(0, exit);
        Assert.Equal("Nothing to fix across 1 file(s).\n", output);
        Assert.Equal(formatted, File.ReadAllText(path)); // untouched
    }

    [Fact]
    public void ParseError_ExitsOne_AndDoesNotWrite()
    {
        var path = Write("bad.trulic", "module M\ntrait {{{ broken");
        var (exit, _) = RunFix();

        Assert.Equal(1, exit);
        Assert.Equal("module M\ntrait {{{ broken", File.ReadAllText(path)); // untouched
    }

    [Fact]
    public void EmptyRoot_ExitsOne_WithTrulic4014()
    {
        var (exit, output) = RunFix();
        Assert.Equal(1, exit);
        Assert.Contains("ERR TRULIC4014", output, StringComparison.Ordinal);
        Assert.Contains("Error: no .trulic file under the root; not fixing.", output, StringComparison.Ordinal);
    }

    // The formatter half (#217): an unformatted but valid source, with extra
    // blank lines and tight braces.
    private const string Unformatted = "module M\n\n\n\ntrait A { X: Integer }\n";
    private const string Formatted = "module M\n\ntrait A {\n    X: Integer\n}\n";

    [Fact]
    public void Check_OnUnformattedSource_ExitsOne_AndDoesNotWrite()
    {
        var path = Write("a.trulic", Unformatted);
        var (exit, output) = RunFix("--check");

        Assert.Equal(1, exit);
        Assert.Equal(
            "  would fix a.trulic (formatting)\n1 of 1 file(s) would change. Run trulic compile fix.\n",
            output);
        Assert.Equal(Unformatted, File.ReadAllText(path)); // untouched
    }

    // A comment inside a call chain that joins onto one line has no place in
    // the printed form, so the formatter refuses the file.
    private const string FormatterMustSkip = """
        module M

        pure First(xs: List<Integer>): Integer {
          return xs
            .take(1) // only the first
            .sum(x => x)
        }
        """;

    [Fact]
    public void Default_OnAFileTheFormatterMustSkip_SaysItSkipped_NotNothingToFix()
    {
        var path = Write("a.trulic", FormatterMustSkip);
        var (exit, output) = RunFix();

        Assert.Equal(0, exit);
        Assert.Equal(
            "  skipped a.trulic (formatting would drop or move a comment)\n"
            + "Fixed 0 of 1 file(s); 1 skipped: move the comment the formatter would drop or move, then run trulic compile fix again.\n",
            output);
        Assert.Equal(FormatterMustSkip, File.ReadAllText(path)); // untouched
    }

    [Fact]
    public void Check_OnAFileTheFormatterMustSkip_ExitsOne_AndDoesNotWrite()
    {
        var path = Write("a.trulic", FormatterMustSkip);
        var (exit, output) = RunFix("--check");

        Assert.Equal(1, exit);
        Assert.Equal(
            "  skipped a.trulic (formatting would drop or move a comment)\n"
            + "1 of 1 file(s) skipped: move the comment the formatter would drop or move, then run trulic compile fix.\n",
            output);
        Assert.Equal(FormatterMustSkip, File.ReadAllText(path)); // untouched
    }

    [Fact]
    public void Default_ARewriteSafetySkip_DoesNotShiftLaterSystemSources()
    {
        const string skipped = """
            module A

            pure First(xs: List<Integer>): Integer {
                return xs
                    .take(1) // Keep this note.
                    .sum(x => x)
            }

            pure KeepNonnegative(value: Integer): Integer
                rejects E
            {
                if (value < 0) {
                    // Keep this explanation with the guard.
                    reject E.Bad
                }
                return value
            }

            error E { Bad }
            """;
        var skippedPath = Write("a.trulic", skipped);
        var keepPath = Write("b.trulic", """
            module B

            shape Keep { Value: Integer }
            """);
        var lastPath = Write("c.trulic", """
            module C

            shape Last { Value: Integer }
            """);

        var (exit, output) = RunFix();

        Assert.Equal(0, exit);
        Assert.Contains("skipped a.trulic (rewrite would drop or move a comment)", output, StringComparison.Ordinal);
        Assert.Equal(skipped, File.ReadAllText(skippedPath));
        Assert.Equal("""
            module B

            shape Keep {
                Value: Integer
            }

            """.ReplaceLineEndings("\n"), File.ReadAllText(keepPath).ReplaceLineEndings("\n"));
        Assert.Equal("""
            module C

            shape Last {
                Value: Integer
            }

            """.ReplaceLineEndings("\n"), File.ReadAllText(lastPath).ReplaceLineEndings("\n"));
    }

    // #744: a comment after a `never` claim stays on its line, so the file
    // is formatted rather than skipped.
    private const string NeverWithComment = """
        module M

        union Status {
            Draft
            Shipped

            transitions {
                Ship: Draft => Shipped
                never Shipped => Draft because "audit"  // after the claim
            }
        }

        """;

    [Fact]
    public void Check_OnANeverClaimWithATrailingComment_ExitsZero()
    {
        Write("a.trulic", NeverWithComment);
        var (exit, output) = RunFix("--check");

        Assert.Equal(0, exit);
        Assert.Equal("Nothing to fix across 1 file(s).\n", output);
    }

    [Fact]
    public void Check_OnFormattedSource_ExitsZero()
    {
        Write("a.trulic", Formatted);
        var (exit, output) = RunFix("--check");

        Assert.Equal(0, exit);
        Assert.Equal("Nothing to fix across 1 file(s).\n", output);
    }

    [Fact]
    public void Default_Formats_InPlace_AndIsIdempotent()
    {
        var path = Write("a.trulic", Unformatted);
        var (exit, output) = RunFix();

        Assert.Equal(0, exit);
        Assert.Equal("  fixed a.trulic (formatting)\nFixed 1 of 1 file(s).\n", output);
        Assert.Equal(Formatted, File.ReadAllText(path));

        var (exit2, _) = RunFix();
        Assert.Equal(0, exit2);
        Assert.Equal(Formatted, File.ReadAllText(path));
    }

    [Fact]
    public void InvalidConfig_ExitsOne_AndDoesNotWrite()
    {
        var path = Write("a.trulic", Unformatted);
        Write("trulic.json", "{ \"formatting\": { \"indentStyle\": \"Spaces3\" } }");
        var (exit, output) = RunFix();

        Assert.Equal(1, exit);
        Assert.Contains("indentStyle", output, StringComparison.Ordinal);
        Assert.Contains("Error: invalid trulic.json; not fixing.", output, StringComparison.Ordinal);
        Assert.Equal(Unformatted, File.ReadAllText(path)); // untouched
    }

    [Fact]
    public void RemovedNamespaceClause_ReportsTheParseErrorAndLeavesSourceUnchanged()
    {
        const string original = "module M\nnamespace Acme\n\nshape S { Id: String }\n";
        var path = Write("m.trulic", original);

        var (exit, output) = RunFix();

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC1010", output, StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public void Fix_AddsTheImportOfTheOneModuleThatDeclaresTheName()
    {
        Write("trulic.json", "{}");
        Write("c.trulic", """
            module R.C

            shape Line {
              Price: Decimal
            }

            """);
        var path = Write("e.trulic", """
            module R.E

            pure Uses(l: Line): Decimal
            {
              return l.Price

              verify "uses" {
                (Line { Price: 1.0 }) == 1.0
              }
            }

            """);

        var (red, redOutput) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.Equal(1, red);
        Assert.Contains(
            "  ERR TRULIC2001 e.trulic(3,14): Type 'Line' is not defined in this module; `R.C` declares it: add `import R.C { Line }`",
            CliCommandHarness.DiagnosticsAndVerdict(redOutput));

        var (exit, _) = RunFix();
        Assert.Equal(0, exit);
        Assert.Contains("import R.C { Line }", File.ReadAllText(path), StringComparison.Ordinal);
        var (green, greenOutput) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.True(green == 0, greenOutput);
    }

    public static TheoryData<string, string> OwnedSpellings() => new()
    {
        {
            "a union variant, bare and qualified",
            """
            module M

            union ColumnType {
              Text
              DateTime
              Number
            }

            pure Kind(c: ColumnType): String
            {
              return match c {
                DateTime => "dt"
                _ => "other"
              }

              verify "names" { (ColumnType.DateTime) == "dt" }
              verify "others" { (ColumnType.Text) == "other" }
            }
            """
        },
        {
            "an enum member",
            """
            module M

            enum Precision {
              Date
              DateTime
            }

            pure Name(p: Precision): String
            {
              return match p {
                DateTime => "dt"
                Date => "d"
              }

              verify "names" { (Precision.DateTime) == "dt" }
              verify "others" { (Precision.Date) == "d" }
            }
            """
        },
    };

    [Theory]
    [MemberData(nameof(OwnedSpellings))]
    public void Fix_LeavesADateTimeTheSystemOwns(string owner, string source)
    {
        var path = Write("a.trulic", source);
        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        var written = File.ReadAllText(path);
        Assert.True(!written.Contains("LocalDateTime", StringComparison.Ordinal),
            $"{owner}: the fix renamed a name the system owns:\n{written}");
        Assert.Equal(Occurrences(source, "DateTime"), Occurrences(written, "DateTime"));
    }

    /// <summary>A binding that shares the old spelling does not stop the type
    /// references beside it, which still name the built-in.</summary>
    // A value name starts lowercase (#1241, D16, TRULIC2165), and the fix
    // renames a PascalCase one and every read of it to its value spelling.
    // A binding spelled `DateTime` is a value like any other: it becomes
    // `dateTime`, never `LocalDateTime`.

    public static TheoryData<string, string> ValuesSpelledDateTime() => new()
    {
        {
            "a parameter",
            """
            module M

            pure Echo(DateTime: String): String
            {
              return DateTime

              verify "echo" { ("x") == "x" }
            }
            """
        },
        {
            "a lambda parameter",
            """
            module M

            pure Echo(xs: List<String>): List<String>
            {
              return xs.map(DateTime => DateTime)

              verify "echo" { (["x"]) == ["x"] }
            }
            """
        },
    };

    [Theory]
    [MemberData(nameof(ValuesSpelledDateTime))]
    public void Fix_GivesAValueSpelledDateTime_ItsValueSpelling(string owner, string source)
    {
        var path = Write("a.trulic", source);
        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        var written = File.ReadAllText(path);
        Assert.True(!written.Contains("LocalDateTime", StringComparison.Ordinal),
            $"{owner}: the fix took a value for the built-in's old spelling:\n{written}");
        Assert.Equal(0, Occurrences(written, "DateTime"));
        Assert.Equal(Occurrences(source, "DateTime"), Occurrences(written, "dateTime"));
        var (again, _) = RunFix("--check");
        Assert.Equal(0, again);
    }

    [Fact]
    public void Fix_RenamesAPascalCaseValueName_AndEveryReadOfIt()
    {
        var path = Write("a.trulic", """
            module M

            union Status {
              Draft
              Ready(N: Integer)
            }

            pure Make(Status: Status, Count: Integer): Status
            {
              return match Status {
                Draft => Status.Ready(Count)
                _ => Status
              }

              verify "ready" { (Status.Draft, 2) == Status.Ready(2) }
            }
            """);

        var (check, checkOutput) = RunFix("--check");
        Assert.Equal(1, check);
        Assert.Contains("would fix", checkOutput, StringComparison.Ordinal);

        var (exit, output) = RunFix();
        Assert.Equal(0, exit);
        Assert.Contains("fixed", output, StringComparison.Ordinal);
        var written = File.ReadAllText(path);
        Assert.Contains("pure Make(status: Status, count: Integer): Status", written, StringComparison.Ordinal);
        // The type and its cases keep their spelling; the fix also formats.
        Assert.Contains("(Status.Draft, 2) == Status.Ready(2)", written, StringComparison.Ordinal);
        Assert.Contains("return match status {", written, StringComparison.Ordinal);
        Assert.Contains("Draft => Status.Ready(count)", written, StringComparison.Ordinal);
        Assert.Contains("_ => status", written, StringComparison.Ordinal);

        var (again, _) = RunFix("--check");
        Assert.Equal(0, again);
    }

    /// <summary>The error path: a rename that would capture a name already in
    /// the declaration is declined, so the source keeps its spelling and the
    /// author keeps the diagnostic.</summary>
    [Fact]
    public void Fix_DeclinesAValueNameRename_ThatWouldCaptureAName()
    {
        const string source = """
            module M

            pure Add(Amount: Integer, amount: Integer): Integer {
              return Amount + amount
            }
            """;
        var path = Write("a.trulic", source);
        RunFix();

        var written = File.ReadAllText(path);
        Assert.Contains("pure Add(Amount: Integer, amount: Integer)", written, StringComparison.Ordinal);
        Assert.Contains("return Amount + amount\n", written, StringComparison.Ordinal);
    }

    /// <summary>A union's own transitions block (#744) declares value names
    /// too: the rename reaches its parameter and every read of it in the
    /// block.</summary>
    [Fact]
    public void Fix_RenamesAUnionTransitionsParameter_AndItsReads()
    {
        var path = Write("a.trulic", """
            module M

            error DoorError {
              Weak
            }

            union Door {
              Open
              Shut

              transitions {
                Close(Force: Integer): Open => Shut
                  check Force > 0 rejects DoorError.Weak
              }
            }
            """);
        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        var written = File.ReadAllText(path);
        Assert.Contains("Close(force: Integer): Open => Shut", written, StringComparison.Ordinal);
        Assert.Contains("check force > 0 rejects DoorError.Weak", written, StringComparison.Ordinal);
        var (again, _) = RunFix("--check");
        Assert.Equal(0, again);
    }

    /// <summary>A claim about a transition binds a value name (#744's
    /// claims, merged into D16): the fix renames the binding and its reads in
    /// the <c>where</c> clause and the rows. (A binding spelled like a
    /// parameter of the block once lowercased is declined, as every rename
    /// that could capture a value name of its declaration is.)</summary>
    [Fact]
    public void Fix_RenamesATransitionClaimsBinding_AndItsReads()
    {
        var path = Write("a.trulic", """
            module M

            union Job {
              Candidate
              Failed

              transitions {
                Fail(n: Integer): Candidate => Failed

                verify "fails" forall (state, Tries: Integer) where Tries > 0 {
                  Fail(state, Tries) == Failed
                }
              }
            }
            """);
        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        var written = File.ReadAllText(path);
        Assert.Contains("forall (state, tries: Integer) where tries > 0 {", written, StringComparison.Ordinal);
        Assert.Contains("Fail(state, tries) == Failed", written, StringComparison.Ordinal);
        var (again, _) = RunFix("--check");
        Assert.Equal(0, again);
    }

    /// <summary>A clauses-only transition of a shape's block over a union
    /// that declares its own graph (#744's decorated unions): its parameter
    /// and the reads in its clauses are renamed, once, though the clauses
    /// are copied into the union's transition.</summary>
    [Fact]
    public void Fix_RenamesADecoratingTransitionParameter_AndItsReads()
    {
        var path = Write("a.trulic", """
            module M

            error OrderError {
              WrongAmount
            }

            union OrderStatus {
              Draft
              Paid

              transitions {
                Pay: Draft => Paid
              }
            }

            shape Order {
              Status: OrderStatus
              Total: Integer
              PaidAmount: Integer

              transitions on Status {
                Pay(Amount: Integer)
                  check Amount == Total rejects OrderError.WrongAmount
                  with { PaidAmount: Amount }
              }
            }
            """);
        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        var written = File.ReadAllText(path);
        Assert.Contains("Pay(amount: Integer)", written, StringComparison.Ordinal);
        Assert.Contains("check amount == Total rejects OrderError.WrongAmount", written, StringComparison.Ordinal);
        Assert.Contains("with { PaidAmount: amount }", written, StringComparison.Ordinal);
        var (again, _) = RunFix("--check");
        Assert.Equal(0, again);
    }

    /// <summary>The error path of two names with one value spelling (#1241,
    /// review S2): <c>ID</c> and <c>Id</c> both suggest <c>id</c>, so the
    /// first takes it and the second keeps its spelling and its diagnostic,
    /// rather than both landing on one name.</summary>
    [Fact]
    public void Fix_GivesAValueSpelling_ToOnlyOneOfTwoNamesThatShareIt()
    {
        var path = Write("a.trulic", """
            module M

            pure Add(ID: Integer, Id: Integer): Integer {
              return ID + Id
            }
            """);
        RunFix();

        var written = File.ReadAllText(path);
        Assert.Contains("pure Add(id: Integer, Id: Integer)", written, StringComparison.Ordinal);
        Assert.Contains("return id + Id\n", written, StringComparison.Ordinal);
    }

    [Fact]
    public void Fix_RenamesTheReceiverAndLeavesTheMissingElementDecisionToTheAuthor()
    {
        const string source = """
            module M

            pure Pick(xs: List<Integer>, i: Integer): Integer {
                return xs.reverse()[i]
            }
            """;
        var path = Write("a.trulic", source);
        Assert.Equal(0, RunFix().ExitCode);
        Assert.Equal(source.Replace("reverse()", "Reverse") + "\n", File.ReadAllText(path));
    }

    [Fact]
    public void Fix_RewritesAMembersOldSpelling_AndAValueWrittenAsACall()
    {
        var path = Write("a.trulic", """
            module M

            pure Sizes(names: List<String>): Integer
            {
              if (names.reverse.head() == None) {
                return 0
              }
              return names.length() + names.reverse.head().Value.length

              verify "sizes" {
                (["ab", "c"]) == 3
                ([]) == 0
              }
            }
            """);
        var (check, checkOutput) = RunFix("--check");
        Assert.Equal(1, check);
        Assert.Contains("would fix", checkOutput, StringComparison.Ordinal);

        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        var written = File.ReadAllText(path);
        Assert.Contains("return names.Length + names.Reverse.FirstOrNone.Value.Length\n", written, StringComparison.Ordinal);
        Assert.Equal(0, RunFix("--check").ExitCode);
    }

    [Fact]
    public void Fix_InlinesSingleUseRejectingLetIntoAdjacentMatch()
    {
        var path = Write("a.trulic", """
            module M

            error E {
              Neg
            }

            pure Risky(n: Integer): Integer
              rejects E
            {
              if (n < 0) {
                reject E.Neg
              }
              return n

              verify "risky" {
                (1) == 1
                (-1) rejects E.Neg
              }
            }

            pure Host(n: Integer): Integer
            {
              let r = Risky(n)
              return match r {
                Neg => 0
                v => v + 1
              }

              verify "host" {
                (1) == 2
                (-1) == 0
              }
            }
            """);

        var (check, checkOutput) = RunFix("--check");
        Assert.Equal(1, check);
        Assert.Contains("would fix", checkOutput, StringComparison.Ordinal);

        var (exit, _) = RunFix();
        Assert.Equal(0, exit);

        var written = File.ReadAllText(path);
        Assert.DoesNotContain("let r = Risky(n)", written, StringComparison.Ordinal);
        Assert.Contains("return match Risky(n) {", written, StringComparison.Ordinal);
        Assert.Equal(0, RunFix("--check").ExitCode);

        var run = Trulic.Verification.VerifyRunner.RunFiles([path]);
        Assert.Empty(run.Diagnostics);
    }

    private static int Occurrences(string text, string word) =>
        System.Text.RegularExpressions.Regex.Count(text, $@"(?<![\w]){word}(?!\w)");
}
