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
[Collection("CliConsole")]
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
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void GuardConversionsFollowResolvedSourceIdentity(bool reverse, bool folders)
    {
        const string first = """
            module Dup
            error E { Bad }
            pure F(n: Integer): Integer rejects E
              verify "f" { (1) == 1
                (2) rejects E.Bad }
            {
              if (n == 2) { reject E.Bad; }
              return n;
            }
            """;
        const string second = """
            module Dup
            error W { Worse }
            pure G(n: Integer, k: Integer): Integer rejects W
              verify "g" { (n: 1, k: 1) == 1
                (n: 1, k: 9) rejects W.Worse }
            {
              let m = k;
              if (m == 9) { reject W.Worse; }
              return n;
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
            .Replace("  let m = k;\n  if (m == 9) { reject W.Worse; }\n", "", StringComparison.Ordinal) : second);
        AssertSource(r, ConvertedFirst(unique));
        Assert.Equal(0, RunFix("--check").ExitCode);

        static string ConvertedFirst(string source) =>
            source.ReplaceLineEndings("\n").Replace("Integer rejects E", "Integer rejects E\ncheck n != 2 rejects E.Bad", StringComparison.Ordinal)
                .Replace("  if (n == 2) { reject E.Bad; }\n", "", StringComparison.Ordinal);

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
        var path = Write("p.trulic", header + rows + $"{{ {guards} return n; }}");
        var expected = header + $"check {firstCondition} rejects E.A\ncheck {secondCondition} rejects E.B\n"
            + rows + "{ return n; }";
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
              verify "f" { (1) == 1
                (2) rejects E.A
                (3) rejects E.B }
            {
              if (n == 2) { reject E.A; }
              let m = n + 1;
              if (m == 4) { reject E.B; }
              return n;
            }
            """;
        var path = Write("p.trulic", source);
        var expected = source.ReplaceLineEndings("\n").Replace("Integer rejects E", "Integer rejects E\ncheck n != 2 rejects E.A", StringComparison.Ordinal)
            .Replace("  if (n == 2) { reject E.A; }\n", "", StringComparison.Ordinal);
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
              verify "f" { ("b") == "b"
                ("") rejects E.Bad }
            {
              if (s.Length() == 0) { reject E.Bad; }
              return s;
            }
            """;
        const string expected = """
            module P.Spell
            error E { Bad }
            pure F(s: String): String
              rejects E
              check s.Length != 0 rejects E.Bad
              verify "f" { ("b") == "b"
                ("") rejects E.Bad }
            { return s; }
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
          verify "f" {
            ("b") == "b"
          }
        {
          if (s == "x") { reject s.startsWith("x"); }
          return s;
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
              verify "copy" { (E.Bad) == E.Bad }
            { return e; }
            """;
        const string guarded = """
            module Test.Guard
            import Test.Library as L
            pure Free(n: Integer): Integer
              verify "free" { (1) == 1 }
            {
              if (n == 7) { reject L.Copy(L.E.Bad); }
              return n;
            }
            pure Claused(n: Integer): Integer
              rejects L.E
              verify "ok" {
                (1) == 1
                (7) rejects L.E.Bad
              }
            {
              if (n == 7) { reject L.Copy(L.E.Bad); }
              return n;
            }
            """;
        const string rewritten = """
            pure Claused(n: Integer): Integer
              rejects L.E
              check n != 7 rejects L.Copy(L.E.Bad)
              verify "ok" {
                (1) == 1
                (7) rejects L.E.Bad
              }
            {
              return n;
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
            "  ERR TRULIC3004 p.trulic(10,26): " + message,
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
              verify "f" {
                (1) == 1
                (7) rejects Code.Worse
              }
            {
              if (n == 7) {
                reject Worse("x");
              }
              return n;
            }
            """;
        Write("p.trulic", source.Replace("reject Worse(", $"reject {member}(", StringComparison.Ordinal));
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.Equal(1, exit);
        Assert.Equal(new[]
        {
            "  ERR TRULIC2172 p.trulic(19,12): 'Code.Worse' gets its message from the check that declares it. Write the member alone, without arguments.",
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
            + "pure GetBox(n: Integer): Box verify \"box\" { (7) == Box { Err: E.Bad, Inner: Inner { Err: E.Bad } } } { return Box { Err: E.Bad, Inner: Inner { Err: E.Bad } }; }\n";
        var signature = "pure F(n: Integer, b: Box): Integer rejects E.Bad\n";
        var rows = "verify \"f\" { (1, Box { Err: E.Bad, Inner: Inner { Err: E.Bad } }) == 1\n(7, Box { Err: E.Bad, Inner: Inner { Err: E.Bad } }) rejects E.Bad }\n";
        var path = Write("Guard.trulic", declarations + signature + rows + "{\n" + (substituted ? "let local = " + value + ";\n" : "")
            + "if (n == 7) { reject " + (substituted ? "local" : value) + "; }\nreturn n; }");
        var expected = Trulic.Compiler.Formatting.Formatter.Format(declarations + signature + "check n != 7 rejects " + value + "\n" + rows + "{ return n; }").Output;
        var first = RunFix();
        Assert.True(first.ExitCode == 0, first.Output);
        Assert.Equal(expected, File.ReadAllText(path));
        Assert.Empty(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([Trulic.Compiler.Syntax.TrulicParser.Parse(File.ReadAllText(path))]).Diagnostics);
        var second = RunFix();
        Assert.True(second.ExitCode == 0, second.Output);
        Assert.Equal(expected, File.ReadAllText(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ParameterReject_PreservesTheGuard(bool substituted)
    {
        var source = "module Test.Guard\nerror E { Bad }\npure F(n: Integer, e: E): Integer rejects E\nverify \"f\" { (1, E.Bad) == 1\n(7, E.Bad) rejects E.Bad }\n{\n"
            + (substituted ? "let local = e;\n" : "") + "if (n == 7) { reject " + (substituted ? "local" : "e") + "; }\nreturn n; }";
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
            + "pure F(n: Integer): Integer rejects Code.Worse verify \"f\" { (1) == 1\n(7) rejects Code.Worse } "
            + "{ if (n == 7) { reject Code.Worse {}; } return n; }";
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
              verify "zero" { (1, false) == 0 }
            { if (flag) { return x rounded Floor to 2000; } return 0; }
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
        if (collision) source += "\npure Item(flag: Boolean): Integer\n    verify \"function\" {\n        (false) == 0\n    }\n{\n    return 0;\n}\n";
        source = Assert.IsType<string>(Trulic.Compiler.Formatting.Formatter.Format(source).Output);
        var path = Write("a.trulic", source);
        Write("trulic.json", "{}");
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.Equal(1, exit);
        Assert.Equal(new[] {
            "  ERR TRULIC3005 a.trulic(4,11): Item: the false side of check `value > 0` (line 4) is reached by no verify row. The inputs (value = -992) reach it: `trulic compile fix` adds the row `(-992) == ___`, and the expected value is yours to state",
            "  ERR TRULIC3017 a.trulic(4,11): Indistinguishable mutation variant of 'M.Item': drop `value > 0` from its check — 1 oracle row(s) ran and passed. "
                + "An input tells it apart (value = -6882980853002207233): add the row `(-6882980853002207233) rejects Bad` to a verify block of `Item`. "
                + "Its expected side is read from the code, so check it against the rule first. If the rule should accept that input, delete the check instead.",
            "  ERR TRULIC3017 a.trulic(4,11): Indistinguishable mutation variant of 'M.Item': `>` -> `>=` — 1 oracle row(s) ran and passed. "
                + "An input tells it apart (value = 0): add the row `(0) rejects Bad` to a verify block of `Item`. "
                + "Its expected side is read from the code, so check it against the rule first.",
            "Build failed.",
        }, CliCommandHarness.DiagnosticsAndVerdict(output));
        Assert.Equal((0, "  fixed a.trulic (1 fix(es))\nFixed 1 of 1 file(s).\n"), RunFix());
        Assert.Equal(source.Replace("        (1) == 1", "        (1) == 1\n        (-992) == ___", StringComparison.Ordinal).ReplaceLineEndings("\n"), File.ReadAllText(path).ReplaceLineEndings("\n"));
        var (after, afterOutput) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.Equal(1, after);
        Assert.Equal(new[] {
            "  ERR TRULIC2002 a.trulic(7,19): '___' is the blank of a suggested row: state the value this row expects",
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
        Assert.Equal("""
            module M

            type Item: Integer
                check value > 0 rejects Bad("positive")
                verify "Item" {
                    (-992) == ___
                    (1) == ___
                }

            """.ReplaceLineEndings("\n"), File.ReadAllText(path).ReplaceLineEndings("\n"));
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.Equal(1, exit);
        Assert.Equal(new[] {
            "  ERR TRULIC2002 a.trulic(6,19): '___' is the blank of a suggested row: state the value this row expects",
            "  ERR TRULIC2002 a.trulic(7,16): '___' is the blank of a suggested row: state the value this row expects",
            "Build aborted due to compilation errors.",
        }, CliCommandHarness.DiagnosticsAndVerdict(output));
    }

    private const string Guarded = """
        module M

        pure Add(a: MoneyValue, b: MoneyValue): MoneyValue
            rejects MoneyError
        {
            if (a.Currency != b.Currency) {
                reject MoneyError.CurrencyMismatch { Left: a.Currency, Right: b.Currency };
            }
            return a;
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
            return a;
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
              verify "row" {
                (1000.0, 3, 600.0) == 400.0
              }
            {
              return revenue - cost;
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

    [Fact]
    public void RowLabelFix_LabelsTheCapabilityTail_WithExactCleanIdempotentOutput()
    {
        var path = Write("capability-tail.trulic", """
            module M

            contextual Sum(a: Integer, b: Integer): Integer using [Moment]
              verify "row" { (1, 2, "2026-01-01T00:00:00Z") == 3 }
            {
              return a + b;
            }
            """);

        Assert.Equal(
            (0, "  fixed capability-tail.trulic (3 fix(es))\nFixed 1 of 1 file(s).\n"),
            RunFix());
        Assert.Equal("""
            module M

            contextual Sum(a: Integer, b: Integer): Integer
                using [Moment]
                verify "row" {
                    (a: 1, b: 2, Moment: "2026-01-01T00:00:00Z") == 3
                }
            {
                return a + b;
            }

            """.ReplaceLineEndings("\n"), File.ReadAllText(path).ReplaceLineEndings("\n"));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix("--check"));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix());
    }

    [Fact]
    public void RowLabelFix_LabelsBeforeGroupedArguments_AndIsCleanAndIdempotent()
    {
        var path = Write("grouped.trulic", """
            module M

            pure Add(left: Integer, right: Integer): Integer
              verify "row" {
                (((1 + /* keep this comment */ 2)), ((3))) == 6
              }
            { return left + right; }
            """);

        Assert.Equal((0, "  fixed grouped.trulic (2 fix(es))\nFixed 1 of 1 file(s).\n"), RunFix());
        Assert.Equal("""
            module M

            pure Add(left: Integer, right: Integer): Integer
                verify "row" {
                    (left: 1 + 2, right: 3) == 6  /* keep this comment */
                }
            {
                return left + right;
            }

            """.ReplaceLineEndings("\n"), File.ReadAllText(path).ReplaceLineEndings("\n"));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix("--check"));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix());
    }

    [Theory]
    [InlineData("Status", "Draft", "Paid")]
    [InlineData("Integer", "1.Double()", "2.Double()")]
    public void RowLabelFix_PreservesGroupedReplacementInputs_AndIsIdempotent(string type, string left, string right)
    {
        var source = $$"""
            module M
            union Status {
              Draft
              Paid
            }
            pure Double(n: Integer): Integer
              verify "row" { (1) == 2 }
            { return n * 2; }
            pure Pick(left: {{type}}, right: {{type}}): {{type}}
              verify "row" { ((({{left}})), (({{right}}))) == {{left}} }
            { return left; }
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
              verify "row" { (n: 1, moment: "2026-01-01T00:00:00Z") == "2026-01-01T00:00:00Z" }
            {
              return Moment;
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
            return state with { Visits: state.Visits + 1 };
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

        pure Same(n: Integer): Integer
            verify "is itself" forall (n: Integer) {
                (n) == n
            }
        {
            return n;
        }

        """;

    private const string OmittedClaimBindings = """
        module N

        pure Same(z: Integer, b: Integer, a: Integer): Integer
            verify "scope" fulfills("REQ-1310") forall (b) where a >= 0 {
                (z, b, a) == b
            }
        {
            return b;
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
              verify "scope" forall (h) {
                (V: 0, omitted: 0, h: h) is { V >= omitted }
              }
            { return h; }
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
              verify "scope" forall (listed) {
                (omitted: 0, listed: listed) == Map<Integer, Integer> { omitted: listed }
              }
            { return true; }
            """);

        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        Assert.Contains("forall (listed, omitted)", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Check_OnADeadOutcome_BesideAnErrorTheProjectLowered_ExitsOne()
    {
        // #1276 sweep: the rewrite left a system with an analysis error as
        // written, and counted the errors raw, so a lowered TRULIC3001 in
        // another module kept the dead outcome: `compile` failed on it while
        // `compile fix --check` passed. The errors are counted at the
        // configured severities, as the build counts them.
        Write("trulic.json", """{ "diagnostics": { "TRULIC3001": "warning" } }""");
        var path = Write("a.trulic", DeadElse);
        Write("b.trulic", ClaimOnly);

        var (exit, output) = RunFix("--check");

        Assert.Equal(1, exit);
        Assert.Contains("would fix a.trulic (1 fix(es))", output, StringComparison.Ordinal);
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

            pure Sign(n: Integer): Integer
                verify "signs" {
                    (-3) == -1
                    (4) == 1
                }
            {
                if (n < 0) {
                    return -1;
                } else {
                    return 1;
                }
            }

            """.ReplaceLineEndings("\n"), File.ReadAllText(path).ReplaceLineEndings("\n"));
        Assert.Equal(0, RunFix("--check").ExitCode);
    }

    // The then branch is an outcome no row takes (TRULIC3005).
    private static readonly string UntakenThen = """
        module M

        pure Sign(n: Integer): Integer
            verify "sign" {
                (0) == 1
            }
        {
            if (n < 0) {
                return -1;
            } else {
                return 1;
            }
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
        Assert.Equal(
            [
                "  ERR TRULIC3005 a.trulic(8,16): Sign: then branch of `if (n < 0)` (line 8) is reached by no verify row. "
                    + "The inputs (n = -1000) reach it: `trulic compile fix` adds the row `(-1000) == ___`, "
                    + "and the expected value is yours to state",
                "Build failed.",
            ],
            CliCommandHarness.DiagnosticsAndVerdict(redOutput));

        Assert.Equal((0, "  fixed a.trulic (1 fix(es))\nFixed 1 of 1 file(s).\n"), RunFix());
        Assert.Equal("""
            module M

            pure Sign(n: Integer): Integer
                verify "sign" {
                    (0) == 1
                    (-1000) == ___
                }
            {
                if (n < 0) {
                    return -1;
                } else {
                    return 1;
                }
            }

            """.ReplaceLineEndings("\n"), File.ReadAllText(path).ReplaceLineEndings("\n"));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix("--check"));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix());
        var (compiled, compileOutput) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.Equal(1, compiled);
        Assert.Equal(
            [
                "  ERR TRULIC2002 a.trulic(6,20): '___' is the blank of a suggested row: state the value this row expects",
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
                verify "sign" { (0) == 1 }
            {
                if (n < 0) {
                    return -1;
                } else {
                    return 1;
                }
            }

            """);
        Write("trulic.json", "{}");

        Assert.Equal((0, "  fixed a.trulic (1 fix(es))\nFixed 1 of 1 file(s).\n"), RunFix());
        Assert.Equal(UntakenThen.Replace("        (0) == 1\n", "        (0) == 1\n        (-1000) == ___\n", StringComparison.Ordinal)
                .ReplaceLineEndings("\n"),
            File.ReadAllText(path).ReplaceLineEndings("\n"));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), RunFix());
    }

    /// <summary>A project that lowers TRULIC3005 gets no row: `compile`
    /// passes, so `fix --check` does too.</summary>
    [Fact]
    public void Check_OnAnUntakenOutcomeTheProjectLowered_ExitsZero_AndDoesNotWrite()
    {
        var path = Write("a.trulic", UntakenThen);
        Write("trulic.json", """{ "diagnostics": { "TRULIC3005": "warning" } }""");

        var (exit, output) = RunFix("--check");

        Assert.True(exit == 0, output);
        Assert.Equal(UntakenThen.ReplaceLineEndings("\n"), File.ReadAllText(path).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Default_MergesAProjection_IntoItsShape()
    {
        var path = Write("a.trulic", ReadModel);
        var (exit, output) = RunFix();

        Assert.Equal(0, exit);
        Assert.Contains("fixed", output);
        var written = File.ReadAllText(path);
        Assert.DoesNotContain("projection", written);
        Assert.Contains("Visited: _ => with { Visits: Visits + 1 }", written);
        Assert.Equal(0, RunFix().ExitCode);
        Assert.Equal(written, File.ReadAllText(path));
    }

    [Fact]
    public void AProjectionWithNoShape_IsReported_AndLeftAsWritten()
    {
        var source = ReadModel.Replace("shape Counter {\n  Visits: Integer\n}\n\n", "", StringComparison.Ordinal);
        var path = Write("a.trulic", source);
        var (exit, output) = RunFix("--check");

        Assert.Contains("projection 'Counter': this module declares no `shape Counter` to merge it into", output);
        Assert.Contains("projection", File.ReadAllText(path));
        Assert.Equal(1, exit);
    }

    // A projection over an alias of a union (#744): `handles` names the union
    // itself (TRULIC2004 on an alias), so the merge writes the union the alias
    // renames. The merge checks the resulting module's analysis.
    private static readonly string Tally = """
        module App

        union Ev {
          Bump
          Reset
        }

        type Feed: Ev

        shape Tally {
          Count: Integer
        }

        projection Tally handles Feed {
          init {
            Count: 0,
          }

          when Bump(e) {
            return state with { Count: state.Count + 1 };
          }

          when Reset(e) {
            return state with { Count: 0 };
          }

          verify "counts bumps and resets" {
            [Ev.Bump, Ev.Bump] is { Count: 2 }
            [Ev.Bump, Ev.Reset] is { Count: 0 }
          }
        }
        """.ReplaceLineEndings("\n");

    /// <summary>
    /// A source with CRLF line endings, as a Windows editor writes it, merges
    /// as an LF one does: the merged file has no projection, keeps CRLF on
    /// every line, compiles clean and has nothing left to fix.
    /// </summary>
    [Fact]
    public void ACrlfSource_Merges_CompilesClean_AndKeepsItsLineEndings()
    {
        var path = Write("a.trulic", Tally.Replace("\n", "\r\n", StringComparison.Ordinal));
        AssertMergedAndCompilesClean(path, "\n        Ev {");
        var written = File.ReadAllText(path);
        Assert.Equal(written.Count(c => c == '\n'), written.Split("\r\n").Length - 1);
    }

    // The union and its alias in another module, the import naming only the
    // alias: the union's own name is not in scope until the import lists it.
    private const string Lib = """
        module Lib

        union Ev {
          Bump
          Reset
        }

        type Feed: Ev
        """;

    private static string AppOver(string imports) =>
        Tally.Replace("union Ev {\n  Bump\n  Reset\n}\n\ntype Feed: Ev\n\n", "", StringComparison.Ordinal)
            .Replace("module App\n", "module App\n\n" + imports + "\n", StringComparison.Ordinal)
            .Replace("Ev.Bump", "Lib.Ev.Bump", StringComparison.Ordinal)
            .Replace("Ev.Reset", "Lib.Ev.Reset", StringComparison.Ordinal)
            .Replace("Lib.Lib.", "Lib.", StringComparison.Ordinal);

    private void AssertMergedAndCompilesClean(string path, string expectedHandles)
    {
        var (exit, output) = RunFix();
        Assert.True(exit == 0, output);
        var written = File.ReadAllText(path);
        Assert.DoesNotContain("projection", written, StringComparison.Ordinal);
        Assert.Contains(expectedHandles, written, StringComparison.Ordinal);
        Assert.DoesNotContain("        Feed {", written, StringComparison.Ordinal);

        var (compiled, compileOutput) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.DoesNotContain("TRULIC2004", compileOutput, StringComparison.Ordinal);
        Assert.True(compiled == 0, compileOutput);

        // `--check` round-trips: the merged system has nothing left to fix.
        var (checkExit, checkOutput) = RunFix("--check");
        Assert.True(checkExit == 0, checkOutput);
        Assert.Equal(written, File.ReadAllText(path));
    }

    [Fact]
    public void AProjectionOverAnAliasOfAUnion_MergesToTheUnion_AndCompilesClean()
    {
        var path = Write("a.trulic", Tally);
        AssertMergedAndCompilesClean(path, "\n        Ev {");
    }

    [Fact]
    public void AProjectionOverAnImportedAlias_MergesToTheUnion_ListingItInTheImport()
    {
        Write("lib.trulic", Lib);
        var path = Write("app.trulic", AppOver("import Lib { Feed }"));
        AssertMergedAndCompilesClean(path, "\n        Ev {");
        Assert.Contains("import Lib { Ev, Feed }", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void AProjectionOverAnAliasOfAUnionTwoModulesAway_MergesToTheUnion_ImportingIt()
    {
        Write("base.trulic", "module Base\n\nunion Ev {\n  Bump\n  Reset\n}\n");
        Write("lib.trulic", "module Lib\n\nimport Base { Ev }\n\ntype Feed: Ev\n");
        var path = Write("app.trulic", AppOver("import Lib { Feed }").Replace("Lib.Ev.", "Base.Ev.", StringComparison.Ordinal));
        AssertMergedAndCompilesClean(path, "\n        Ev {");
        Assert.Contains("import Base { Ev }", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void AProjectionOverAnAliasWhoseUnionsNameIsTakenHere_IsLeftAsWritten_WithTheReason()
    {
        Write("lib.trulic", Lib);
        var source = AppOver("import Lib { Feed }").Replace(
            "shape Tally {", "shape Ev {\n  N: Integer\n}\n\nshape Tally {", StringComparison.Ordinal);
        var path = Write("app.trulic", source);
        var (exit, output) = RunFix("--check");

        Assert.Equal(1, exit);
        Assert.Contains(
            "projection 'Tally': its events are union 'Lib.Ev', which `Ev` here does not name; "
                + "rename what this module calls `Ev`, then run `compile fix` again",
            output.Replace("\n", " ", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(source, File.ReadAllText(path));
    }

    [Fact]
    public void AMigratedProjection_ReportsTheFactOutcomeItsRowsDoNotTake()
    {
        var source = Tally.Replace("    [Ev.Bump, Ev.Reset] is { Count: 0 }\n", "", StringComparison.Ordinal);
        Assert.NotEqual(Tally, source);
        var path = Write("a.trulic", source);
        Assert.Equal((0, "  fixed a.trulic (1 fix(es))\nFixed 1 of 1 file(s).\n"), RunFix());
        var run = Trulic.Verification.VerifyRunner.RunFiles([path]);
        Assert.Equal(Trulic.Verification.VerificationState.Verified,
            Assert.Single(run.Results, Trulic.Verification.Coverage.RowOutcomes.Ran).State);
        var owner = Assert.Single(Trulic.Verification.Coverage.TrulicCoverage.Compute(run));
        Assert.Equal("App.Tally.handles:Ev", owner.Target);
        Assert.Equal(new[] { true, false }, owner.Outcomes.Select(outcome => outcome.MeetsObligation));
        Assert.Equal(new[] { "TRULIC3005: App.Tally.handles:Ev: Arrow outcome 0 is reached by no verify row. "
            + "The verifier could not name inputs a row can write that reach it, so no row is suggested" },
            run.Diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
                .Select(d => d.Code + ": " + d.Message));
    }

    // A projection's handler could call a function that rejects into its
    // contract (#370); a fact's `with` is a value, so the same call there is
    // TRULIC2141. The merge is checked by analysing the merged module, so it
    // leaves the projection as written and names the first new error.
    [Fact]
    public void AProjectionWhoseHandlerCallsARejectingFunction_IsLeftAsWritten_WithTheFirstNewError()
    {
        const string source = """
            module Exp.Ledger

            union LedgerEvent {
              Paid(Amount: Integer)
            }

            error LedgerError {
              Negative
            }

            pure Checked(n: Integer): Integer
              rejects LedgerError
              check n >= 0 rejects LedgerError.Negative
            {
              return n;
            }

            shape Ledger {
              Total: Integer
            }

            projection Ledger handles LedgerEvent rejects LedgerError {
              init { Total: 0, }
              when Paid(evt) { return state with { Total: state.Total + Checked(evt.Amount) }; }

              verify "adds" {
                [LedgerEvent.Paid { Amount: 2 }] is { Total: 2 }
                [LedgerEvent.Paid { Amount: -1 }] rejects LedgerError.Negative
              }
            }
            """;
        var path = Write("a.trulic", source);
        var (exit, output) = RunFix();

        // Left as written is not a failure without `--check`.
        Assert.Equal(0, exit);
        Assert.Contains(
            "projection 'Ledger': merged, the next compile would refuse it: TRULIC2141 Fact 'Paid' of shape 'Ledger' calls 'Checked' (which rejects 'LedgerError')",
            output.ReplaceLineEndings(" "), StringComparison.Ordinal);
        Assert.Contains("projection Ledger handles LedgerEvent rejects LedgerError {", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.DoesNotContain("transitions", File.ReadAllText(path), StringComparison.Ordinal);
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

    // A comment between a check's condition and `rejects` has no place in
    // the printed form, so the formatter refuses the file.
    private const string FormatterMustSkip = """
        module M

        type Age: Integer
          check value >= 0 /* nonneg */ rejects E.Bad

        error E {
          Bad
        }
        """;

    [Fact]
    public void Default_OnAFileTheFormatterMustSkip_SaysItSkipped_NotNothingToFix()
    {
        var path = Write("a.trulic", FormatterMustSkip);
        var (exit, output) = RunFix();

        Assert.Equal(0, exit);
        Assert.Equal(
            "  skipped a.trulic (formatting would drop a comment)\n"
            + "Fixed 0 of 1 file(s); 1 skipped: move the comment the formatter would drop, then run trulic compile fix again.\n",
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
            "  skipped a.trulic (formatting would drop a comment)\n"
            + "1 of 1 file(s) skipped: move the comment the formatter would drop, then run trulic compile fix.\n",
            output);
        Assert.Equal(FormatterMustSkip, File.ReadAllText(path)); // untouched
    }

    [Fact]
    public void Default_ARewriteSafetySkip_DoesNotShiftLaterSystemSources()
    {
        const string skipped = """
            module A

            type Age: Integer
                check value >= 0 /* Keep this condition note. */ rejects E.Bad

            pure KeepNonnegative(value: Integer): Integer
                rejects E
            {
                if (value < 0) {
                    // Keep this explanation with the guard.
                    reject E.Bad;
                }
                return value;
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
        Assert.Contains("skipped a.trulic (rewrite would drop a comment)", output, StringComparison.Ordinal);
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

    // ADR-0014: `compile fix` strips a removed `namespace` clause, which is
    // otherwise a fatal parse error the parse-dependent rewriters can't touch.

    [Fact]
    public void StripsRemovedNamespaceClause_InPlace()
    {
        var path = Write("m.trulic", "module M\nnamespace Acme.Billing\n\nshape S {\n  Id: String\n}\n");
        var (exit, output) = RunFix();

        Assert.Equal(0, exit);
        Assert.Contains("fixed", output);
        var result = File.ReadAllText(path);
        Assert.DoesNotContain("namespace Acme.Billing", result);
        Assert.Contains("module M", result);
        Assert.Contains("shape S", result);
    }

    [Fact]
    public void StripsNamespaceClause_Check_ExitsOne_AndDoesNotWrite()
    {
        var original = "module M\nnamespace Acme\n\nshape S {\n  Id: String\n}\n";
        var path = Write("m.trulic", original);
        var (exit, output) = RunFix("--check");

        Assert.Equal(1, exit);
        Assert.Contains("would fix", output);
        Assert.Equal(original, File.ReadAllText(path)); // untouched
    }

    [Fact]
    public void StripsNamespaceClause_ThenAppliesIfRejectRewrite()
    {
        // Both fixes apply in one pass: the clause is removed and the guard
        // below it becomes a precondition check.
        var path = Write("m.trulic", """
            module M
            namespace Acme

            pure Add(a: MoneyValue, b: MoneyValue): MoneyValue
                rejects MoneyError
            {
                if (a.Currency != b.Currency) {
                    reject MoneyError.CurrencyMismatch { Left: a.Currency, Right: b.Currency };
                }
                return a;
            }
            shape MoneyValue { Currency: String }
            error MoneyError { CurrencyMismatch(Left: String, Right: String) }
            """);
        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        var result = File.ReadAllText(path);
        Assert.DoesNotContain("namespace Acme", result);
        Assert.Contains("check", result);
    }

    // #542: the strip loop re-parses and deletes the flagged clause line each
    // pass. If `RemoveLine` cannot modify the source — an out-of-bounds line
    // number or a line-ending the textual split does not recognize — it returns
    // the input unchanged, and the loop must stop instead of spinning to its
    // 64-iteration cap doing no useful work.

    [Fact]
    public void StripNamespaceClauses_OnRemovableClause_RemovesLineAndCountsOnce()
    {
        var (output, applied) = CompileFixCommand.StripNamespaceClauses(
            "module M\nnamespace Acme.Billing\n\nshape S {\n  Id: String\n}\n");

        Assert.Equal(1, applied);
        Assert.DoesNotContain("namespace Acme.Billing", output);
        Assert.Contains("module M", output);
        Assert.Contains("shape S", output);
    }

    /// <summary>An operand spelled decomposed (NFD) is wider in the source
    /// than the name it reads as, and the clause is deleted whole.</summary>
    [Theory]
    [InlineData(System.Text.NormalizationForm.FormC)]
    [InlineData(System.Text.NormalizationForm.FormD)]
    public void StripNamespaceClauses_OnAnOperandSpelledDecomposed_RemovesTheWholeClause(System.Text.NormalizationForm form)
    {
        var operand = "Acme.Bïllïng".Normalize(form);

        var (output, applied) = CompileFixCommand.StripNamespaceClauses(
            $"module M\nnamespace {operand}\n\nshape S {{\n  Id: String\n}}\n");

        Assert.Equal(1, applied);
        Assert.Equal("module M\n\nshape S {\n  Id: String\n}\n", output);
    }

    [Fact]
    public void StripNamespaceClauses_MisplacedAndDuplicate_RemovesAll()
    {
        // The parser flags the removed clause wherever it sits (#400), so the
        // strip loop also removes clauses that drifted below declarations and
        // duplicated clauses — one line per pass.
        var (output, applied) = CompileFixCommand.StripNamespaceClauses(
            "module M\nnamespace Acme.Billing\n\nshape S {\n  Id: String\n}\n\nnamespace Acme.Sales\n");

        Assert.Equal(2, applied);
        Assert.DoesNotContain("namespace", output);
        Assert.Contains("module M", output);
        Assert.Contains("shape S", output);
    }

    [Fact]
    public void StripNamespaceClauses_ClauseSharingLineWithDeclaration_PreservesDeclaration()
    {
        // The strip removes exactly the clause's span, never the whole line: a
        // declaration sharing the clause's line must survive (data-loss guard).
        var (output, applied) = CompileFixCommand.StripNamespaceClauses(
            "module M\nnamespace Acme shape S { Sku: String }\n");

        Assert.Equal(1, applied);
        Assert.Equal("module M\nshape S { Sku: String }\n", output);
        var (module, diagnostics) = Trulic.Compiler.Syntax.TrulicParser.TryParse(output);
        Assert.NotNull(module);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void StripNamespaceClauses_DocCommentedClause_StripsClauseAndKeepsDocComment()
    {
        // A doc comment in front of the clause must not defeat the fix; the
        // clause line goes, the comment line stays (it re-attaches to the next
        // declaration), and the result parses clean.
        var (output, applied) = CompileFixCommand.StripNamespaceClauses(
            "module M\n\n/// order doc\nnamespace Acme.Billing\n\nshape S {\n  Sku: String\n}\n");

        Assert.Equal(1, applied);
        Assert.DoesNotContain("namespace", output);
        Assert.Contains("/// order doc", output);
        Assert.Contains("shape S", output);
        var (module, diagnostics) = Trulic.Compiler.Syntax.TrulicParser.TryParse(output);
        Assert.NotNull(module);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void StripNamespaceClauses_WhenLineUnremovable_BreaksInsteadOfSpinning()
    {
        // A `\r`-only source: the lexer counts a bare CR as a line break, so the
        // clause is flagged on line 2, but `RemoveLine` splits on `\n` and sees a
        // single line — line 2 is out of bounds, so removal is a no-op. Before the
        // fix the loop re-parsed this unchanged source until the 64-cap; now it
        // stops immediately, applying nothing and returning the source verbatim.
        const string source = "module M\rnamespace Acme\r\rshape S {\r  Id: String\r}\r";

        var (output, applied) = CompileFixCommand.StripNamespaceClauses(source);

        Assert.Equal(0, applied);
        Assert.Equal(source, output); // returned verbatim — no spinning, no partial edit
    }

    [Fact]
    public void RemoveLine_OutOfBoundsLine_ReturnsSourceUnchanged()
    {
        const string source = "a\nb\nc";
        Assert.Equal(source, CompileFixCommand.RemoveLine(source, 0));
        Assert.Equal(source, CompileFixCommand.RemoveLine(source, 99));
    }

    // -------------------------------------------------------------------------
    // The one foreign-spelling rename (#1246, ADR-0038): `DateTime` was a
    // Trulic name and `LocalDateTime` means what it meant. The width
    // spellings get no fix, because the bound is the author's to state.
    // -------------------------------------------------------------------------

    private const string Zoneless = """
        module M

        shape Booking {
          Local: DateTime
          Days: List<DateTime>
        }

        pure Start(): DateTime {
          return DateTime("2026-01-01T09:30");
        }
        """;

    [Fact]
    public void Fix_RenamesDateTime_InTypePositionsAndAtTheLiteralHead()
    {
        var path = Write("a.trulic", Zoneless);
        var (exit, output) = RunFix();

        Assert.Equal(0, exit);
        Assert.Contains("fixed", output);
        var written = File.ReadAllText(path);
        Assert.Contains("Local: LocalDateTime", written, StringComparison.Ordinal);
        Assert.Contains("Days: List<LocalDateTime>", written, StringComparison.Ordinal);
        Assert.Contains("pure Start(): LocalDateTime", written, StringComparison.Ordinal);
        Assert.Contains("return LocalDateTime(\"2026-01-01T09:30\");", written, StringComparison.Ordinal);

        var (again, _) = RunFix("--check");
        Assert.Equal(0, again);
    }

    /// <summary>
    /// A type one other module declares and this module does not import
    /// (#1365): the build names that module, and the fix writes the import,
    /// after which the system builds.
    /// </summary>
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
              verify "uses" {
                (Line { Price: 1.0 }) == 1.0
              }
            {
              return l.Price;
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

    [Fact]
    public void Fix_LeavesTheWidthSpellingsForTheAuthor()
    {
        const string source = """
            module M

            pure Count(n: Int32): Integer {
              return 1;
            }
            """;
        var path = Write("a.trulic", source);
        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        Assert.Contains("n: Int32", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Fix_DeclinesTheRename_WhenTheSystemDeclaresTheName()
    {
        Write("a.trulic", """
            module A

            shape DateTime {
              Ticks: Integer
            }
            """);
        var path = Write("b.trulic", """
            module B

            import A

            pure Read(d: DateTime): Integer {
              return d.Ticks;
            }
            """);
        RunFix();

        Assert.Contains("d: DateTime", File.ReadAllText(path), StringComparison.Ordinal);
    }

    // A name the system owns is not the built-in's old spelling: the rename
    // edits only the type references and literal heads analysis reports as
    // TRULIC2159, and declines where a declaration owns the name. Each source
    // below compiles as written, and the fix leaves it alone. A binding owns
    // no PascalCase spelling any more (#1241, D16); see ValuesSpelledDateTime.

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
              verify "names" { (ColumnType.DateTime) == "dt" }
              verify "others" { (ColumnType.Text) == "other" }
            {
              return match c {
                DateTime => "dt"
                _ => "other"
              };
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
              verify "names" { (Precision.DateTime) == "dt" }
              verify "others" { (Precision.Date) == "d" }
            {
              return match p {
                DateTime => "dt"
                Date => "d"
              };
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
              verify "echo" { ("x") == "x" }
            {
              return DateTime;
            }
            """
        },
        {
            "a lambda parameter",
            """
            module M

            pure Echo(xs: List<String>): List<String>
              verify "echo" { (["x"]) == ["x"] }
            {
              return xs.map(DateTime => DateTime);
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
              verify "ready" { (Status.Draft, 2) == Status.Ready(2) }
            {
              return match Status {
                Draft => Status.Ready(Count)
                _ => Status
              };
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
              return Amount + amount;
            }
            """;
        var path = Write("a.trulic", source);
        RunFix();

        var written = File.ReadAllText(path);
        Assert.Contains("pure Add(Amount: Integer, amount: Integer)", written, StringComparison.Ordinal);
        Assert.Contains("return Amount + amount;", written, StringComparison.Ordinal);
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
              return ID + Id;
            }
            """);
        RunFix();

        var written = File.ReadAllText(path);
        Assert.Contains("pure Add(id: Integer, Id: Integer)", written, StringComparison.Ordinal);
        Assert.Contains("return id + Id;", written, StringComparison.Ordinal);
    }

    [Fact]
    public void Fix_RenamesTheTypeReferences_BesideABindingOfTheSameName()
    {
        var path = Write("a.trulic", """
            module M

            pure Echo(DateTime: String, at: DateTime): String
              verify "echo" { ("x", DateTime("2026-01-01T09:30")) == "x" }
            {
              return DateTime;
            }
            """);
        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        var written = File.ReadAllText(path);
        Assert.Contains("Echo(dateTime: String, at: LocalDateTime)", written, StringComparison.Ordinal);
        Assert.Contains("(\"x\", LocalDateTime(\"2026-01-01T09:30\"))", written, StringComparison.Ordinal);
        Assert.Contains("return dateTime;", written, StringComparison.Ordinal);
    }

    /// <summary>A member's old spelling and a value written as a call are
    /// rewritten to the value spelling (#1249), across files, and the system
    /// then builds with nothing left to fix.</summary>
    [Fact]
    public void Fix_RewritesAMembersOldSpelling_AndAValueWrittenAsACall()
    {
        var path = Write("a.trulic", """
            module M

            pure Sizes(names: List<String>): Integer
              verify "sizes" {
                (["ab", "c"]) == 3
                ([]) == 0
              }
            {
              if (names.reverse.head() == None) {
                return 0;
              }
              return names.length() + names.reverse.head().Value.length;
            }
            """);
        var (check, checkOutput) = RunFix("--check");
        Assert.Equal(1, check);
        Assert.Contains("would fix", checkOutput, StringComparison.Ordinal);

        var (exit, _) = RunFix();

        Assert.Equal(0, exit);
        var written = File.ReadAllText(path);
        Assert.Contains("return names.Length + names.Reverse.Head.Value.Length;", written, StringComparison.Ordinal);
        Assert.Equal(0, RunFix("--check").ExitCode);
    }

    private static int Occurrences(string text, string word) =>
        System.Text.RegularExpressions.Regex.Count(text, $@"(?<![\w]){word}(?!\w)");
}
