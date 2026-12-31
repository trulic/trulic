using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Spectre.Console;
using Spectre.Console.Testing;
using Trulic.Cli.Build;
using Trulic.Cli.Commands;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Verification;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// The mutation step of <c>trulic compile</c> (ADR-0019) measures declarations
/// even without <c>mutation-baseline.json</c>. A declaration needs matching,
/// complete evidence from the current producer to reuse verdicts. A surviving
/// public variant reports TRULIC3017 and names a distinguishing row when one
/// can be written. The output pins cover the mutation step and verdict after
/// the build summary.
/// </summary>
public sealed class MutationGateTests : IDisposable
{
    [Fact]
    public void OutcomeResourceLoss_DoesNotSkipChangedCheckedDeclaration()
    {
        Write("trulic.json", """{ "verify": { "failOn": ["failed"] } }""");
        Write("Probe.trulic", """
            module Probe
            error NotFine { Coarse }
            type Fine: Rational
              check value rounded Floor to 2000 == value rejects NotFine.Coarse
              verify "fine" {
                (1) == 1
                (1 / 3) rejects NotFine.Coarse
              }
            """);
        var (exit, output) = Compile("--update-baseline");
        var reportPath = Path.Combine(_dir, ".trulic", "mutation-results.json");
        Assert.True(File.Exists(reportPath), output);
        using var report = System.Text.Json.JsonDocument.Parse(File.ReadAllText(reportPath));
        var declaration = report.RootElement.GetProperty("Declarations").GetProperty("Probe.Fine");
        Assert.Equal(5, declaration.GetProperty("Variants").GetInt32());
        Assert.Equal(5, declaration.GetProperty("Details").GetArrayLength());
        Assert.Equal(declaration.GetProperty("Survivors").GetArrayLength() > 0 ? 1 : 0, exit);
        Assert.DoesNotContain("skipped due to failed or unverified rows", output, StringComparison.Ordinal);
        Assert.DoesNotContain("verify row(s) failed or did not run", output, StringComparison.Ordinal);
    }

    private const string EmptyBaseline = """{ "SchemaVersion": "0.5", "Catalog": 13, "Declarations": { } }""";

    private readonly string _dir;

    public MutationGateTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "trulic-mutation-gate-" + Guid.NewGuid().ToString("N"));
        CliCommandHarness.MakeRoot(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private void Write(string relativePath, string content) =>
        File.WriteAllText(Path.Combine(_dir, relativePath), content);

    private string BaselinePath => Path.Combine(_dir, "mutation-baseline.json");

    private (int ExitCode, string Output) Compile(params string[] args) =>
        CliCommandHarness.RunIn<CompileCommand>(_dir, "compile", ["--no-explore", "--no-discover", .. args]);

    /// <summary>The plan line the mutation step prints before it measures,
    /// or nothing when it measures no variant.</summary>
    private static string Plan(int variants, int declarations = 1) =>
        variants == 0 ? "" : $"Mutation: measuring {variants} variant(s) in {declarations} declaration(s).\n";

    /// <summary>The lines after the build's summary table. By default, keep
    /// only the mutation step and the verdict.</summary>
    private string AfterSummary(string output, bool includeDocs = false)
    {
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var table = lines.FindLastIndex(l => l.StartsWith('╰'));
        Assert.True(table >= 0, $"no summary table in:\n{output}");
        if (includeDocs)
            return string.Join("\n", lines.Skip(table + 1));
        var docs = lines.FindIndex(table, l => l.StartsWith("Docs: ", StringComparison.Ordinal));
        Assert.True(docs >= 0, $"no docs line in:\n{output}");
        // A long temp path wraps the docs line at the console width; drop
        // its continuation lines too.
        var tail = Path.Combine(_dir, "docs", "generated") + ".";
        var end = docs;
        var joined = lines[docs];
        while (!joined.EndsWith(tail, StringComparison.Ordinal) && end + 1 < lines.Count)
            joined += lines[++end];
        Assert.True(joined.EndsWith(tail, StringComparison.Ordinal), $"the docs line does not name {tail} in:\n{output}");
        return string.Join("\n", lines.Skip(table + 1).Take(docs - table - 1).Concat(lines.Skip(end + 1)));
    }

    /// <summary>The trust section of a module's docs page, to the page's end.</summary>
    private string TrustSection(string module)
    {
        var page = File.ReadAllText(Path.Combine(_dir, "docs", "generated", module + ".md")).ReplaceLineEndings("\n");
        return page[page.IndexOf("## Trust\n", StringComparison.Ordinal)..];
    }

    /// <summary>
    /// <paramref name="text"/> with its line breaks removed. A pin that names
    /// the temp root compares this way: a long temp path (Windows) wraps at
    /// the console width, and the wrap keeps the space it breaks at.
    /// </summary>
    private static string Flat(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, @"[ \t]*\r?\n[ \t]*", " ");

    private string SurvivorDiagnostic(string output, string subject, string? mutation = null)
    {
        var flat = Flat(AfterSummary(output));
        var subjectAt = flat.IndexOf($"'{subject}'", StringComparison.Ordinal);
        Assert.True(subjectAt >= 0, $"no survivor for {subject} in:\n{output}");
        var anchor = mutation is null ? subjectAt : flat.IndexOf(mutation, subjectAt, StringComparison.Ordinal);
        Assert.True(anchor >= 0, $"no {mutation} survivor for {subject} in:\n{output}");
        var start = flat.LastIndexOf("ERR TRULIC3017 ", anchor, StringComparison.Ordinal);
        Assert.True(start >= 0, $"no TRULIC3017 before {subject} in:\n{output}");
        var nextDiagnostic = flat.IndexOf("ERR TRULIC", anchor + 1, StringComparison.Ordinal);
        var summary = flat.IndexOf("Mutation:", anchor, StringComparison.Ordinal);
        var end = nextDiagnostic >= 0 && nextDiagnostic < summary ? nextDiagnostic : summary;
        Assert.True(end > start, $"no end to the survivor for {subject} in:\n{output}");
        return flat[start..end].TrimEnd();
    }

    [Fact]
    public void TheCountIncludesOnlyExamplesThatReachEachChange()
    {
        Write("Weight.trulic", """
            module Probe
            error Fault {
                InvalidWeight
            }
            type Weight: Integer
                check value > 0 && value < 100 rejects Fault.InvalidWeight
                verify "w" {
                    (5) == 5
                    (-5) rejects Fault.InvalidWeight
                    (500) rejects Fault.InvalidWeight
                }
            """);

        var (exit, output) = Compile();
        Assert.Equal(1, exit);
        Assert.Equal("ERR TRULIC3017 Weight.trulic(6,11): The checks missed a change to 'Probe.Weight': `>` -> `>=` — "
            + "Examples that reached the change and passed: 3. The versions differ (value = 0): ask the policy owner for the expected result. "
            + "Add `(0) == ___` to a verify block of `Weight`.", SurvivorDiagnostic(output, "Probe.Weight", "`>` -> `>=`"));
        Assert.Equal("ERR TRULIC3017 Weight.trulic(6,24): The checks missed a change to 'Probe.Weight': `<` -> `<=` — "
            + "Examples that reached the change and passed: 2. The versions differ (value = 100): ask the policy owner for the expected result. "
            + "Add `(100) == ___` to a verify block of `Weight`.", SurvivorDiagnostic(output, "Probe.Weight", "`<` -> `<=`"));
    }

    private static string Spaceless(string text) => Flat(text).Replace(" ", "", StringComparison.Ordinal);

    private const string WeakSource = """
        module Examples.MutationUnderConstrained

        /// Flat shipping fee: parcels over 20 kg pay the bulk rate.
        pure ParcelFee(weightKg: Integer): Integer {
          return weightKg > 20 ? 12 : 5

          verify "Bulk and standard rates" {
            (30) == 12
            (10) == 5
          }
        }
        """;

    internal const string StrengthenedSource = """
        module Examples.MutationStrengthened

        /// Flat shipping fee: parcels over 20 kg pay the bulk rate.
        pure ParcelFee(weightKg: Integer): Integer {
          return weightKg > 20 ? 12 : 5

          verify "Bulk and standard rates" {
            (30) == 12
            (20) == 5
            (10) == 5
          }
        }
        """;

    // The mirroring tautology ADR-0019 names: the shape's check is judged only
    // by a row that constructs the shape, so entanglement disqualifies the one
    // candidate row and the variant reports no independent oracle.
    private const string NoOracleSource = """
        module Probe.Entangled

        shape Wallet {
          Balance: Decimal

          check Balance >= 0.00 rejects InvalidWallet("Balance cannot be negative")
        }

        pure BalanceOf(w: Wallet): Decimal
        {
          return w.Balance

          verify "reads the balance back" {
            (Wallet { Balance: 100.00 }) == 100.00
          }
        }
        """;

    // The weak declaration beside one whose own row fails: Q48 skips only the
    // failing declaration.
    private const string FailingRowSource = """
        module Examples.FailingRow

        pure Fee(weightKg: Integer): Integer
        {
          return weightKg > 20 ? 12 : 5

          verify "wrong expectation" {
            (30) == 13
          }
        }
        """;

    // A survivor the equivalence check refuses: the body reads the Text
    // projection of a list, which the Core-IR evaluator does not run, and no row probes n == 10.
    private const string RefusedSource = """
        module Examples.Refused

        error CapError {
          TooBig
        }

        pure Cap(n: Integer): Integer
          rejects CapError
        {
          let shown = [n].Text
          if (n > 10) {
            reject CapError.TooBig
          }
          return n

          verify "caps" {
            (5) == 5
            (20) rejects CapError.TooBig
          }
        }
        """;

    [Fact]
    public void ARefusedSurvivor_RemainsAnErrorOnAnUnchangedBuild()
    {
        Write("Refused.trulic", RefusedSource);
        var initial = Compile("--update-baseline");
        Assert.Equal(1, initial.ExitCode);
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(BaselinePath));
        var variants = json.RootElement.GetProperty("Declarations").GetProperty("Examples.Refused.Cap").GetProperty("Variants").EnumerateArray().ToArray();
        Assert.Equal(2, variants.Length);
        var removedGuard = Assert.Single(variants, variant => variant.GetProperty("Op").GetString() == "GuardDeletion");
        Assert.Equal("DistinguishedByAnalysis", removedGuard.GetProperty("Verdict").GetString());
        var survivor = Assert.Single(variants, variant => variant.GetProperty("Op").GetString() == "RelationalSwap");
        Assert.Equal("Indistinguishable", survivor.GetProperty("Verdict").GetString());
        Assert.Equal("Refused", survivor.GetProperty("Equivalence").GetString());
        var warm = Compile();
        Assert.Equal(1, warm.ExitCode);
        Assert.Equal(
            "ERR TRULIC3017 Refused.trulic(11,7): The checks missed a change to 'Examples.Refused.Cap': `>` -> `>=` — "
            + "Examples that reached the change and passed: 2. The equivalence check refused: TRULIC3006 — Z3 did not prove it: encoder could not "
            + "translate construct: expression `[n]` is not encoded; equivalence interpreter cannot "
            + "compare: the Text projection of a List at line 10, column 15. Add a verify row that pins the intended outcome.",
            SurvivorDiagnostic(warm.Output, "Examples.Refused.Cap"));
        Assert.Contains("Mutation: 0 variant(s) from 0 changed declaration(s)", warm.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("accept it", warm.Output, StringComparison.Ordinal);
    }

    // No proof reads the arms of a lambda, and the two guards exclude each other.
    [Fact]
    public void AnExchangeThatNoInputDecides_IsLeftOut_AndAVerboseBuildCountsIt()
    {
        Write("Rank.trulic", """
            module Probe.Rank

            pure Rank(xs: List<Integer>, m: Integer): List<String> {
              return xs.map(x => match x {
                k when k > m => "big"
                k when k == m => "mid"
                _ => "low"
              })

              verify "ranks" {
                ([11, 6, 1], 6) == ["big", "mid", "low"]
                ([7, 5], 6) == ["big", "low"]
              }
            }
            """);

        var quiet = Compile("--update-baseline");
        File.Delete(BaselinePath);
        Directory.Delete(Path.Combine(_dir, ".trulic"), recursive: true);
        var verbose = Compile("--update-baseline", "--verbose");

        const string note = "Mutation: 1 exchange(s) of two arms or checks not measured; no input was found that the order decides.";
        Assert.Equal((0, 0), (quiet.ExitCode, verbose.ExitCode));
        Assert.DoesNotContain(note, Flat(quiet.Output), StringComparison.Ordinal);
        Assert.Contains(note, Flat(verbose.Output), StringComparison.Ordinal);
        Assert.DoesNotContain("ArmReorder", File.ReadAllText(BaselinePath), StringComparison.Ordinal);
    }

    // The report asks about the nearest move that no row notices, so the build names no survivor for a farther one.
    [Fact]
    public void AVerboseBuild_NamesTheSurvivorsThatTheReportHolds()
    {
        Write("Pick.trulic", """
            module Probe.Pick

            pure Pick(a: Boolean, b: Boolean, c: Boolean): Integer {
              return match a {
                true => 1
                _ when b => 2
                _ when c => 3
                _ => 4
              }

              verify "picks" {
                (true, false, false) == 1
                (false, true, true) == 2
                (false, false, true) == 3
                (false, false, false) == 4
              }
            }
            """);

        var (_, output) = Compile("--verbose");

        Assert.Equal(["survived Probe.Pick.Pick: `true; _ when b` -> `_ when b; true` Pick.trulic(5,5)"],
            output.Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith("survived", StringComparison.Ordinal)));
        Assert.Contains("1 survivor(s).", Flat(output), StringComparison.Ordinal);
        Assert.Contains("Probe.Pick.Pick, 7 variant(s)", Flat(output), StringComparison.Ordinal);
    }

    // No run replays an arrow on its own, so the hint names the input and drafts no row.
    [Theory]
    [InlineData("", " An input decides the order (self = Vault { Code: 1 }, code = 0, on = false).")]
    [InlineData("@Secret ", " An input decides the order, but the hint leaves it out, because a protected value decides it.")]
    public void ChecksOfAnArrowInAnOrderThatNoRowStates_FailWithTheInput(string tag, string input)
    {
        Write("Vault.trulic", $$"""
            module Probe.Vault

            tag Secret redacts

            error E { Wrong, Off }

            shape Vault {
              {{tag}}Code: Integer

              transitions {
                init { Code: 1 }

                Open(code: Integer, on: Boolean) {
                  _ => with { Code: 5 } when Code == 1 && code >= 0 && code <= 1
                    check code == Code rejects E.Wrong
                    check on rejects E.Off
                  _ => unchanged
                }

                verify "opens" {
                  Open(Vault { Code: 1 }, 1, true) is { Code: 5 }
                  Open(Vault { Code: 1 }, 0, true) rejects E.Wrong
                  Open(Vault { Code: 1 }, 1, false) rejects E.Off
                  Open(Vault { Code: 2 }, 2, true) is { Code: 2 }
                }
              }
            }
            """);

        var (_, output) = Compile();

        Assert.Contains(input + " Add a verify row at such an input, and state the rejection that the rule requires.",
            Flat(output), StringComparison.Ordinal);
    }

    // The shape runs the guard of the union that it decorates.
    [Fact]
    public void ChecksOfADecoratingShape_HideAnInputThatTheUnionsProtectedGuardDecides()
    {
        Write("Hall.trulic", """
            module Probe.Hall

            tag Vault redacts

            @Vault
            const Key: Integer = 782342

            error E { Nope, Fails, Denied }

            union Entry {
              Outside
              Inside

              transitions {
                init Outside
                Enter(pin: Integer) {
                  Outside => Inside when pin == Key
                  otherwise rejects E.Denied
                }

                verify "enters" {
                  Enter(Entry.Outside, Key) == Entry.Inside
                  Enter(Entry.Outside, 0) rejects E.Denied
                }
              }
            }

            shape Hall {
              Status: Entry

              transitions on Status {
                Enter(a: Boolean, b: Boolean)
                  check a rejects E.Nope
                  check b rejects E.Fails

                verify "enters" {
                  Enter(Hall { Status: Entry.Outside }, Key, true, true) is { Status: Entry.Inside }
                  Enter(Hall { Status: Entry.Outside }, Key, true, false) rejects E.Fails
                  Enter(Hall { Status: Entry.Outside }, Key, false, true) rejects E.Nope
                }
              }
            }
            """);

        var (_, output) = Compile();

        Assert.Contains(" An input decides the order, but the hint leaves it out", Flat(output), StringComparison.Ordinal);
        Assert.DoesNotContain("782342", output, StringComparison.Ordinal);
        foreach (var page in Directory.GetFiles(Path.Combine(_dir, "docs", "generated")))
            Assert.DoesNotContain("782342", File.ReadAllText(page), StringComparison.Ordinal);
    }

    [Fact]
    public void NoBaseline_AnUnderConstrainedRuleFailsAndNamesTheRow()
    {
        Write("Fee.trulic", """
            module Probe.Fee

            pure ParcelFee(weightKg: Integer): Integer
            {
              if (weightKg > 20) {
                return 9
              }
              return 5

              verify "fees" {
                (10) == 5
                (30) == 9
              }
            }
            """);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "Mutation: measuring 2 variant(s) in 1 declaration(s). "
            + "ERR TRULIC3017 Fee.trulic(5,7): The checks missed a change to "
            + "'Probe.Fee.ParcelFee': `>` -> `>=` — Examples that reached the change and passed: 2. The versions differ "
            + "(weightKg = 20): ask the policy owner for the expected result. Add `(20) == ___` to a verify block of `ParcelFee`. "
            + "Mutation: 2 variant(s) from 1 changed declaration(s) with variants (use --update-baseline to record a baseline), 1 survivor(s). "
            + "Build failed. ",
            Flat(AfterSummary(output)));
        Assert.False(File.Exists(BaselinePath));
    }

    /// <summary>The source of #1934: <c>Check</c> compares with a protected value, so the input that tells
    /// apart the `+` -> `-` variant is that value minus 5. The value is a function's result or a constant.</summary>
    private static string KeysSource(string declaration, string tag, bool constant)
    {
        var pin = constant
            ? $"{tag.TrimEnd()}\nconst Pin: Integer = 917333".TrimStart('\n')
            : $$"""
                pure Pin(): {{tag}}Integer
                {
                  return 917333

                  verify "pin" {
                    () == 917333
                  }
                }
                """;
        return $$"""
            module Demo.Keys
            {{declaration}}
            {{pin}}

            pure Check(n: Integer): Boolean
            {
              return n == {{(constant ? "Pin" : "Pin()")}} + 5 || n == 3

              verify "c" {
                (1) == false
              }
            }
            """;
    }

    /// <summary>A rule that reads a protected value keeps the verdict and the location of each survivor, but its hint
    /// names no input, row or expected result, as the guide hides them. A public rule keeps its rows.</summary>
    [Theory]
    [InlineData("\ntag Credential redacts\n", "@Credential ", false)]
    [InlineData("\ntag Secret redacts\n", "@Secret ", false)]
    [InlineData("", "", false)]
    [InlineData("\ntag Credential redacts\n", "@Credential ", true)]
    [InlineData("\ntag Secret redacts\n", "@Secret ", true)]
    [InlineData("", "", true)]
    public void AProtectedValue_StaysOutOfTheHint_ColdAndCached(string declaration, string tag, bool constant)
    {
        Write("trulic.json", """{ "verify": { "failOn": [] } }""");
        var source = KeysSource(declaration, tag, constant);
        Write("Keys.trulic", source);
        var line = Array.FindIndex(source.ReplaceLineEndings("\n").Split('\n'), l => l.Contains("return n ==", StringComparison.Ordinal)) + 1;
        string Hint(string witness, string row) => tag.Length == 0
            ? $"The versions differ ({witness}): ask the policy owner for the expected result. Add `{row}` to a verify block of `Check`."
            : "The versions differ. Trulic hides the input to protect a value. "
                + "Add a verify row that pins the intended outcome.";
        var survivors =
            $"ERR TRULIC3017 Keys.trulic({line},10): The checks missed a change to 'Demo.Keys.Check': `||` -> `&&` — "
            + "Examples that reached the change and passed: 1. " + Hint("n = 3", "(3) == ___") + " "
            + $"ERR TRULIC3017 Keys.trulic({line},15): The checks missed a change to 'Demo.Keys.Check': `+` -> `-` — "
            + "Examples that reached the change and passed: 1. " + Hint("n = 917328", "(917328) == ___") + " ";

        // The second build reuses the evidence the first one recorded.
        foreach (var cold in new[] { true, false })
        {
            var (exit, output) = Compile(["--report", "junit=cases.xml", "--report", "trx=cases.trx", .. cold ? ["--update-baseline"] : Array.Empty<string>()]);

            Assert.Equal(1, exit);
            // The lines after the step name the temp root.
            var flat = Flat(AfterSummary(output));
            var step = flat.IndexOf(cold ? "Mutation baseline written to " : "Mutation: 0 variant(s)", StringComparison.Ordinal);
            Assert.True(step >= 0, output);
            Assert.Equal((cold ? Flat(Plan(4)) : "") + survivors, flat[..step].TrimStart());
            Assert.Contains(cold ? "Mutation: 4 variant(s) from 1 changed declaration(s) with variants, 2 survivor(s). "
                : "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 2 survivor(s). ",
                flat, StringComparison.Ordinal);
            Assert.EndsWith(" Build failed. ", flat, StringComparison.Ordinal);
            BuildReportTests.Check(_dir, [.. constant ? [] : new[] { ("Pin_pin", "Passed") }, ("Check_c", "Passed"),
                ($"TRULIC3017 Demo.Keys.Check ({line},10)", "Failed"), ($"TRULIC3017 Demo.Keys.Check ({line},15)", "Failed")]);
            foreach (var report in new[] { "cases.xml", "cases.trx" })
                Assert.Equal(tag.Length == 0, File.ReadAllText(Path.Combine(_dir, report)).Contains("917328", StringComparison.Ordinal));
            // The editor offers a row only where the build hint shows it.
            using var results = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(_dir, ".trulic", "mutation-results.json")));
            Assert.Equal(
                tag.Length == 0 ? ["(3) == true", "(917328) == false"] : [null, null],
                results.RootElement.GetProperty("Declarations").GetProperty("Demo.Keys.Check").GetProperty("Survivors")
                    .EnumerateArray().Select(survivor => survivor.GetProperty("Row").GetString()).Order().ToArray());
        }
    }

    /// <summary>The source of #1940: a decision of <c>Gate</c> compares its input with a value of the tag that
    /// <paramref name="declaration"/> declares, so an input that reaches the branch, or tells a variant apart, states
    /// that value. The value is a function's result or a constant.</summary>
    private static string GateSource(string form, string declaration, bool constant)
    {
        var pin = constant ? "Pin" : "Pin()";
        var body = form switch
        {
            "if" => $"if (n == {pin} + 5) {{\n        return n + 1\n    }}\n    return 0",
            "conditional" => $"return n == {pin} + 5 ? n + 1 : 0",
            "guard" => $"return match n {{\n        _ when n == {pin} + 5 => n + 1\n        _ => 0\n    }}",
            "table" => $"let k = n - {pin}\n    return match (k, k) {{\n        (5, _) => n + 1\n        (_, _) => 0\n    }}",
            "helper" => "if (IsPin(n - 5)) {\n        return n + 1\n    }\n    return 0",
            _ => throw new ArgumentOutOfRangeException(nameof(form)),
        };
        var tag = "@" + declaration.Split(' ')[1];
        var value = constant
            ? $"{tag}\nconst Pin: Integer = 917333"
            : $"pure Pin(): {tag} Integer {{\n    return 917333\n\n    verify \"pin\" {{ () == 917333 }}\n}}";
        // The helper decides with its own branch, so its result depends on the value through control flow only.
        var helper = form == "helper"
            ? $"pure IsPin(n: Integer): Boolean {{\n    if (n == {pin}) {{\n        return true\n    }}\n    return false\n\n    verify \"p\" {{ (1) == false }}\n}}\n\n"
            : "";
        return $"module Demo.Keys\n\n{declaration}\n\n{value}\n\n{helper}"
            + $"pure Gate(n: Integer): Integer {{\n    {body}\n\n    verify \"g\" {{ (1) == 0 }}\n}}\n";
    }

    /// <summary>A protected value that decides a branch keeps each failure and its location, but no hint, report, guide
    /// or <c>compile fix</c> names the input that reaches the branch. The same rule over a tag that does not redact
    /// keeps its rows.</summary>
    [Theory]
    [InlineData("if", false, "tag Credential redacts", "tag Credential")]
    [InlineData("if", false, "tag Secret redacts", "tag Public")]
    [InlineData("if", true, "tag Credential redacts", "tag Credential")]
    [InlineData("if", true, "tag Secret redacts", "tag Public")]
    [InlineData("conditional", false, "tag Credential redacts", "tag Credential")]
    [InlineData("guard", false, "tag Credential redacts", "tag Credential")]
    [InlineData("table", false, "tag Credential redacts", "tag Credential")]
    [InlineData("helper", false, "tag Credential redacts", "tag Credential")]
    public void AProtectedValueThatDecidesABranch_StaysOutOfTheHintsReportsAndFix(string form, bool constant, string protecting, string showing)
    {
        Write("trulic.json", """{ "verify": { "failOn": [] } }""");
        var withheld = Build(GateSource(form, protecting, constant), cold: true);
        // The second build reuses the outcomes the first one cached.
        var cached = Build(GateSource(form, protecting, constant), cold: false);
        var shown = Build(GateSource(form, showing, constant), cold: true);

        Assert.Equal(Withheld(shown.Output), withheld.Output);
        Assert.Equal(Withheld(shown.Output), cached.Output);
        Assert.Contains("ERR TRULIC3005", shown.Output, StringComparison.Ordinal);
        Assert.Contains("ERR TRULIC3017", shown.Output, StringComparison.Ordinal);
        Assert.NotEqual(shown.Output, Withheld(shown.Output));
        Assert.Equal([], withheld.Disclosing);
        Assert.Equal([], cached.Disclosing);
        Assert.Equal(["cases.trx", "cases.xml", "docs/generated/Demo.Keys.md", "docs/generated/README.md"], shown.Disclosing);
        // The editor offers a row only where the build hint shows it.
        Assert.All(withheld.Rows.Concat(cached.Rows), Assert.Null);
        Assert.Contains(shown.Rows, row => row is not null);
        // `compile fix` adds the suggested row only where the hint shows it.
        Assert.Equal(GateSource(form, protecting, constant), withheld.Fixed);
        Assert.Equal(GateSource(form, showing, constant)
            .Replace("verify \"g\" { (1) == 0 }", "verify \"g\" {\n        (1) == 0\n        (917338) == ___\n    }", StringComparison.Ordinal)
            .Replace("verify \"p\" { (1) == false }", "verify \"p\" {\n        (1) == false\n        (917333) == ___\n    }", StringComparison.Ordinal), shown.Fixed);

        // The hints of a public value, with each input, row and decision withheld as for a protected value.
        static string Withheld(string output)
        {
            output = System.Text.RegularExpressions.Regex.Replace(output, @"`if \(n == Pin(\(\))?( \+ 5)?\) \{ … \}` -> `\(removed\)`", "[redacted]");
            output = System.Text.RegularExpressions.Regex.Replace(output, @"n == Pin(\(\))?( \+ 5)?", "[redacted]")
                .Replace("table row `(5, _)", "table row `([redacted], _)", StringComparison.Ordinal);
            const string Untold = "The versions differ. Trulic hides the input to protect a value. "
                + "Add a verify row that pins the intended outcome.";
            output = System.Text.RegularExpressions.Regex.Replace(output,
                @"The inputs \([^)]*\) reach it: `trulic compile fix` adds the row `[^`]*`, and the expected value is yours to state",
                "An input reaches it, but the hint leaves it out, because a protected value decides it");
            output = System.Text.RegularExpressions.Regex.Replace(output,
                @"The versions differ \([^)]*\): ask the policy owner for the expected result\. Add `[^`]*` to a verify block of `[^`]*`\.",
                Untold);
            return System.Text.RegularExpressions.Regex.Replace(output,
                @"The versions differ \([^)]*\), but no row could be written at that input\. Add a verify row that pins the intended outcome\.",
                Untold);
        }
    }

    /// <summary>Builds <paramref name="source"/> with reports, then runs <c>compile fix</c> on it. Returns the output
    /// without the summary table and the lines that name the temp root, each report or page that names an input that
    /// reaches <c>Gate</c>'s branch or tells a variant apart, the row the editor offers for each survivor, and the
    /// source that <c>compile fix</c> leaves. The local mutation evidence under <c>.trulic</c> keeps its inputs, as the
    /// source holds the value.</summary>
    private (string Output, string[] Disclosing, string?[] Rows, string Fixed) Build(string source, bool cold)
    {
        foreach (var generated in new[] { "docs", ".trulic" })
            if (cold && Directory.Exists(Path.Combine(_dir, generated)))
                Directory.Delete(Path.Combine(_dir, generated), recursive: true);
        Write("Keys.trulic", source);
        var (exit, output) = Compile("--report", "junit=cases.xml", "--report", "trx=cases.trx");
        Assert.Equal(1, exit);
        var flat = Flat(output);
        var docs = flat.IndexOf("Docs: ", StringComparison.Ordinal);
        Assert.True(docs >= 0 && flat.EndsWith(" Build failed. ", StringComparison.Ordinal), output);
        var shown = System.Text.RegularExpressions.Regex.Replace(flat[..docs], "╭.*╯ ", "").Trim();
        var disclosing = Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)
            .Where(file => Path.GetFileName(file) != "Keys.trulic" && !file.Contains(".trulic" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Where(file => File.ReadAllText(file) is var text && (text.Contains("917338", StringComparison.Ordinal) || text.Contains("917328", StringComparison.Ordinal)))
            .Select(file => Path.GetRelativePath(_dir, file).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();
        using var results = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(_dir, ".trulic", "mutation-results.json")));
        string?[] rows = [.. results.RootElement.GetProperty("Declarations").GetProperty("Demo.Keys.Gate").GetProperty("Survivors")
            .EnumerateArray().Select(survivor => survivor.GetProperty("Row").GetString())];
        var (fixExit, fixOutput) = CliCommandHarness.RunIn<CompileFixCommand>(_dir, "fix");
        Assert.True(fixExit == 0, fixOutput);
        return (shown, disclosing, rows, File.ReadAllText(Path.Combine(_dir, "Keys.trulic")));
    }

    /// <summary>Cancels the build as the step starts to run the variants the evaluator did not run in their
    /// preparation, as Ctrl+C does, and records each Execute phase it sees.</summary>
    internal sealed class CancelAtFirstRun(CancellationTokenSource? cancellation) : IMutationProgress
    {
        public List<(int Items, int Cached)> Executes { get; } = [];

        public int Planned { get; private set; }

        void IMutationProgress.Planned(IReadOnlyList<MutationVariant> variants) => Planned = variants.Count;

        public void PhaseStarted(MutationPhase phase, int items, int cached)
        {
            if (phase != MutationPhase.Execute) return;
            lock (Executes) Executes.Add((items, cached));
            cancellation?.Cancel();
        }

        public void Advanced(MutationPhase phase) { }

        public void Assessed(MutationVariantResult result, TimeSpan spent) { }
    }

    [Fact]
    public void ABuildCancelledWhileItMeasures_KeepsItsResultsAndBaseline_AndTheNextBuildReusesTheFinishedRuns()
    {
        const string fee = """
            module Probe.CancelledFee

            pure Fee(weightKg: Integer, express: Boolean): Integer
            {
              let base = weightKg > 20 ? 12 : 5
              return express ? base + 3 : base

              verify "fees" {
                (30, false) == 12
                (10, false) == 5
                (10, true) == 8
              }
            }
            """;
        Write("Fee.trulic", fee);
        Compile("--update-baseline");
        // New logic, so the step measures the declaration again.
        Write("Fee.trulic", fee.Replace("base + 3", "base + 4", StringComparison.Ordinal).Replace("(10, true) == 8", "(10, true) == 9", StringComparison.Ordinal));
        var results = Path.Combine(_dir, ".trulic", "mutation-results.json");
        var resultsBefore = File.ReadAllBytes(results);
        var baselineBefore = File.ReadAllBytes(BaselinePath);

        using var cancellation = new CancellationTokenSource();
        var cancelled = new CancelAtFirstRun(cancellation);
        int exit;
        string output;
        using (MutationGate.Observe(cancelled))
            (exit, output, _) = CliCommandHarness.RunCapturingStreamsIn<CompileCommand>(_dir, "compile", ["--update-baseline"], cancellation.Token);
        var resultsAfter = File.ReadAllBytes(results);
        var baselineAfter = File.ReadAllBytes(BaselinePath);
        var snapshotLeft = File.Exists(Path.Combine(_dir, MutationProgressFile.RelativePath));
        var next = new CancelAtFirstRun(null);
        using (MutationGate.Observe(next))
            Compile("--update-baseline");

        Assert.Equal(CompileCommand.CancelledExitCode, exit);
        var lines = output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        Assert.Equal("Build cancelled.", lines[^1]);
        Assert.Matches(
            $@"^Mutation cancelled while (running|assessing) \d+/\d+ variant\(s\); \d+ of {cancelled.Planned} variant\(s\) assessed( \(.*\))?\. "
            + @"The outcome cache keeps the finished runs it can key for the next build\.$",
            lines[^2]);
        Assert.Equal(resultsBefore, resultsAfter);
        Assert.Equal(baselineBefore, baselineAfter);
        // The same build, not cancelled, does change both files.
        Assert.NotEqual(resultsBefore, File.ReadAllBytes(results));
        Assert.NotEqual(baselineBefore, File.ReadAllBytes(BaselinePath));
        Assert.False(snapshotLeft);
        var (items, cached) = Assert.Single(next.Executes);
        Assert.True(cached >= 1, $"the next build reran every variant: {items} run, {cached} cached");
        Assert.True(cancelled.Planned > 1, "the fixture needs more than one variant");
        Assert.Equal(cancelled.Planned, next.Planned);
        Assert.True(items + cached <= next.Planned);
    }

    [Fact]
    public void NoBaseline_AFullyConstrainedRulePassesAndRecordsEvidence()
    {
        Write("Strong.trulic", StrengthenedSource);

        var (exit, output) = Compile();

        Assert.Equal(0, exit);
        Assert.Equal(
            Plan(1)
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (use --update-baseline to record a baseline), 0 survivor(s).\n"
            + "Build passed.\n",
            AfterSummary(output));
        using var report = System.Text.Json.JsonDocument.Parse(
            File.ReadAllText(Path.Combine(_dir, ".trulic", "mutation-results.json")));
        var declaration = report.RootElement.GetProperty("Declarations").GetProperty("Examples.MutationStrengthened.ParcelFee");
        Assert.Equal(1, declaration.GetProperty("Variants").GetInt32());
        Assert.Equal(0, declaration.GetProperty("Survivors").GetArrayLength());
        Assert.False(File.Exists(BaselinePath));
    }

    [Fact]
    public void EmptyBaseline_ChangesOnlyTheSummaryHint()
    {
        Write("Weak.trulic", WeakSource);

        var missing = Compile();
        // The first build's local results are not evidence without a baseline.
        var again = Compile();
        Write("mutation-baseline.json", EmptyBaseline);
        var empty = Compile();

        Assert.Equal(empty.ExitCode, missing.ExitCode);
        var missingLines = AfterSummary(missing.Output, includeDocs: true).Split('\n');
        Assert.Equal(missingLines, AfterSummary(again.Output, includeDocs: true).Split('\n'));
        var emptyLines = AfterSummary(empty.Output, includeDocs: true).Split('\n');
        Assert.Equal(
            "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (use --update-baseline to record a baseline), 1 survivor(s).",
            Assert.Single(missingLines, IsSummary));
        Assert.Equal(
            "Mutation: 1 variant(s) from 1 changed declaration(s) with variants, 1 survivor(s).",
            Assert.Single(emptyLines, IsSummary));
        Assert.Equal(emptyLines.Where(line => !IsSummary(line)), missingLines.Where(line => !IsSummary(line)));
        Assert.Single(emptyLines, line => line + "\n" == Plan(1));

        static bool IsSummary(string line) => line.StartsWith("Mutation:", StringComparison.Ordinal)
            && line.Contains(" with variants", StringComparison.Ordinal);
    }

    [Fact]
    public void NoBaseline_AFailingBuild_OmitsTheUpdateBaselineHint()
    {
        // An untaken outcome fails the build, so --update-baseline would refuse.
        Write("a.trulic", Assert.IsType<string>(Trulic.Compiler.Formatting.Formatter.Format("""
            module M

            type Item: Integer
                check value > 0 rejects Bad("positive")
                verify "positive" {
                    (1) == 1
                }

            """).Output));

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC3005", output, StringComparison.Ordinal);
        var mutation = AfterSummary(output).Split('\n').Where(line => line.StartsWith("Mutation:", StringComparison.Ordinal));
        Assert.Equal(
            [Plan(2).TrimEnd('\n'), "Mutation: 2 variant(s) from 1 changed declaration(s) with variants, 2 survivor(s)."],
            mutation);
    }

    [Fact]
    public void AReplacementBaselineMustPassPreflightAfterExploration()
    {
        Write("Parcel.trulic", StrengthenedSource);
        Write("mutation-baseline.json", EmptyBaseline);
        var run = VerifyRunner.Run(_dir);
        Assert.False(run.HasFailures);
        var explored = MutationGateRunner.Snapshot.Read(_dir);
        Write("mutation-baseline.json", "{");

        var result = MutationGateRunner.Run(_dir, TrulicProjectConfig.Empty, run,
            updateBaseline: false, hasErrorDiagnostics: false, hasFailingStates: false, preloadedBaseline: explored);

        Assert.Equal(MutationGateStatus.FailedPreflight, result.Status);
        Assert.Equal(1, result.Errors);
        Assert.Null(result.Evidence);
        Assert.Equal($"{BaselinePath} is not a readable mutation baseline. `trulic compile --update-baseline` rewrites it.",
            result.PreflightError);
    }

    [Fact]
    public void ARunWithoutModules_FailsTheMutationGate()
    {
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", EmptyBaseline);
        var system = Assert.IsType<TrulicRoot>(TrulicRoot.Find(_dir));
        Assert.False(system.HasErrors);
        var console = new TestConsole();
        using (CliCommandHarness.UseConsole(console))
        {
            var result = MutationGate.Run(system, new VerifyRun([], []), updateBaseline: false,
                hasErrorDiagnostics: false, hasFailingStates: false, default);
            Assert.Equal(1, result.Errors);
            Assert.Null(result.Evidence);
            Assert.Equal("Error: mutation analysis could not run: baseline run carries no modules.\n",
                console.Output.ReplaceLineEndings("\n"));
        }
    }

    [Fact]
    public void MissingSuccessRow_ReplacesPriorMeasurementsWhenMutationCannotRun()
    {
        Write("Weak.trulic", WeakSource);
        Assert.Equal(1, Compile().ExitCode);
        Assert.Single(MutationResults.Read(_dir));
        Write("Other.trulic", "module Other\npure Same(n: Integer): Integer { return n }\n");
        Write("trulic.json", """{ "diagnostics": { "TRULIC3001": "none" } }""");

        Assert.Equal(1, Compile().ExitCode);
        Assert.Empty(MutationResults.Read(_dir));
    }

    [Fact]
    public void ADisprovedSurvivor_FailsTheBuild_AndNamesTheRowThatKillsIt()
    {
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        // The console profile is 200 columns wide (CliCommandHarness), so the
        // diagnostic line wraps; the wrap is part of the pin.
        Assert.Equal(
            Plan(1)
            + "  ERR TRULIC3017 Weak.trulic(5,10): The checks missed a change to "
            + "'Examples.MutationUnderConstrained.ParcelFee': `>` -> `>=` — Examples that reached the change and passed: 2. The versions differ \n"
            + "(weightKg = 20): ask the policy owner for the expected result. Add `(20) == ___` to a verify block of `ParcelFee`.\n"
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants, 1 survivor(s).\n"
            + "Build failed.\n",
            AfterSummary(output));
    }

    /// <summary>The survivor's draft leaves the result to the author (#1880): the blank keeps the build red, a wrong
    /// answer fails its row, and the answer the rule requires kills the variant.</summary>
    [Fact]
    public void TheSurvivorsDraft_EarnsNoCredit_UntilTheAuthorStatesTheResultTheRuleRequires()
    {
        Write("mutation-baseline.json", EmptyBaseline);
        string With(string row) => WeakSource.Replace("    (10) == 5", $"    {row}\n    (10) == 5", StringComparison.Ordinal);

        Write("Weak.trulic", With("(20) == ___"));
        var (blankExit, blank) = Compile();
        Assert.Equal(1, blankExit);
        Assert.Equal(
            "  ERR TRULIC2002 Weak.trulic(9,13): '___' is a blank that a draft left: state the value the rule requires\n"
            + "       a row that should fail takes `rejects` and the error in place of `== ___`; "
            + "`trulic compile fix` and the editor never read the value from the code\n",
            string.Concat(blank.Split('\n').TakeWhile(line => !line.StartsWith("Docs: ", StringComparison.Ordinal)).Select(line => line + "\n")));
        using (var skipped = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(_dir, ".trulic", "mutation-results.json"))))
            Assert.Empty(skipped.RootElement.GetProperty("Declarations").EnumerateObject());

        Write("Weak.trulic", With("(20) == 12"));
        var (wrongExit, wrong) = Compile();
        Assert.Equal(1, wrongExit);
        Assert.Contains(
            "  FAIL Weak.trulic(9,5) ParcelFee \"Bulk and standard rates\" row 2 (weightKg = 20)\n"
            + "       expected 12\n"
            + "       actual   5\n"
            + "       ParcelFee selected else branch of `weightKg > 20 ? …` at 5:31\n",
            wrong.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        // The console wraps the long line, so the pin compares the text with its line breaks as spaces.
        Assert.Equal(
            Flat("Mutation: 0 variant(s) from 0 changed declaration(s) with variants, 0 survivor(s); 1 declaration(s) skipped due to "
            + "failed or unverified rows: Examples.MutationUnderConstrained.ParcelFee.\n"
            + "Build failed.\n"),
            Flat(AfterSummary(wrong)));

        Write("Weak.trulic", With("(20) == 5"));
        var (rightExit, right) = Compile();
        Assert.Equal(0, rightExit);
        Assert.Equal(
            Plan(1)
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants, 0 survivor(s).\n"
            + "Build passed.\n",
            AfterSummary(right));
        using var report = System.Text.Json.JsonDocument.Parse(
            File.ReadAllText(Path.Combine(_dir, ".trulic", "mutation-results.json")));
        var declaration = report.RootElement.GetProperty("Declarations").GetProperty("Examples.MutationUnderConstrained.ParcelFee");
        Assert.Equal(1, declaration.GetProperty("Variants").GetInt32());
        Assert.Equal(0, declaration.GetProperty("Survivors").GetArrayLength());
    }

    /// <summary>A private helper rejects with a protected constant. Its survivor keeps the safe input, the case of the
    /// rejection and the blank draft, and the guide shows its row as it shows the same row written in a verify block.
    /// A tag that a warm build adds or removes changes each copy, and the row that the author adds passes.</summary>
    [Fact]
    public void AProtectedRejectionPayload_StaysOutOfTheSuggestedRow_AcrossTagEdits()
    {
        Write("trulic.json", """{ "docs": { "formats": ["markdown", "json", "html"] } }""");
        static string Source(string tag, string repair = "") => $$"""
            module Probe.Mutant

            tag Secret redacts

            error E { Leak(Code: String) }

            {{tag}}
            const Key: String = "KEY5550001"

            private pure Direct(n: Integer): Integer
              rejects E
              check n > 0 rejects E.Leak(Key)
            {
              return n
            }

            pure Outer(n: Integer): Integer
              rejects E
            {
              return Direct(n) + 1

              verify "outer" {
                (1) == 2{{repair}}
                (-1) rejects E.Leak("KEY5550001")
              }
            }
            """;
        string[] Copies(string output) =>
        [
            .. Directory.EnumerateFiles(Path.Combine(_dir, "docs", "generated")).Append(Path.Combine(_dir, "cases.xml"))
                .Append(Path.Combine(_dir, "cases.trx"))
                .Where(file => File.ReadAllText(file).Contains("KEY5550001", StringComparison.Ordinal))
                .Select(file => Path.GetFileName(file)).Order(StringComparer.Ordinal),
            .. output.Contains("KEY5550001", StringComparison.Ordinal) ? ["console"] : Array.Empty<string>(),
        ];

        foreach (var tag in new[] { "@Secret", "", "@Secret" })
        {
            Write("Probe.trulic", Source(tag));
            var (exit, output) = Compile("--report", "junit=cases.xml", "--report", "trx=cases.trx");
            Assert.Equal(1, exit);
            Assert.Equal("ERR TRULIC3017 Probe.trulic(12,9): The checks missed a change to 'Probe.Mutant.Direct': "
                + "`>` -> `>=` — Examples that reached the change and passed: 2. The versions differ (n = 0): ask the policy owner for the expected result. Add `(0) == ___` "
                + "to a verify block of `Direct`.",
                SurvivorDiagnostic(output, "Probe.Mutant.Direct"));
            // The constant is public documentation once its tag is gone, so only the guide shows it then.
            Assert.Equal(tag.Length > 0 ? [] : ["Probe.Mutant.md", "docs.json", "index.html"], Copies(output));
            var rows = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(_dir, "docs", "generated", "docs.json")))!["evidence"]!["variants"]!
                .AsArray().Select(variant => variant!["row"]?.GetValue<string>()).OfType<string>();
            Assert.Equal([tag.Length > 0 ? "(0) rejects E.Leak([redacted])" : "(0) rejects E.Leak(\"KEY5550001\")"], rows);
            // The editor drafts `(0) == ___` from the row the run recorded, so the constant stays out of the edit.
            using var results = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(_dir, ".trulic", "mutation-results.json")));
            Assert.Equal([tag.Length > 0 ? "(0) rejects E.Leak([redacted])" : "(0) rejects E.Leak(\"KEY5550001\")"], results.RootElement.GetProperty("Declarations")
                .GetProperty("Probe.Mutant.Direct").GetProperty("Survivors").EnumerateArray()
                .Select(survivor => survivor.GetProperty("Row").GetString()));
        }

        Write("Probe.trulic", Source("@Secret", "\n    (0) rejects E.Leak(\"KEY5550001\")"));
        var (repaired, repairedOutput) = Compile("--report", "junit=cases.xml", "--report", "trx=cases.trx");
        Assert.True(repaired == 0, repairedOutput);
        Assert.Equal([], Copies(repairedOutput));
    }

    /// <summary>The rejection that a variant raises hides each payload field the guide hides in a rejection of its
    /// function, in the build output, the reports and the guide. The case stays.</summary>
    [Theory]
    [InlineData("@Secret")]
    [InlineData("")]
    public void TheRejectionOfAVariant_HidesAProtectedPayload(string tag)
    {
        Write("trulic.json", """{ "docs": { "formats": ["markdown", "json", "html"] } }""");
        Write("Probe.trulic", $$"""
            module Probe.Mutant

            tag Secret redacts

            error E { Leak(Code: String) }

            {{tag}}
            const Key: String = "KEY5550001"

            private pure Direct(n: Integer): Integer
              rejects E
              check n > 0 || n == -5 rejects E.Leak(Key)
            {
              return n
            }

            pure Outer(n: Integer): Integer
              rejects E
            {
              return Direct(n) + 1

              verify "outer" {
                (1) == 2
                (-1) rejects E.Leak("KEY5550001")
              }
            }
            """);
        var (exit, output) = Compile("--report", "junit=cases.xml", "--report", "trx=cases.trx");
        Assert.Equal(1, exit);
        var shown = tag.Length > 0 ? "E.Leak([redacted])" : "E.Leak(\"KEY5550001\")";
        Assert.Equal("ERR TRULIC3017 Probe.trulic(12,9): The checks missed a change to 'Probe.Mutant.Direct': "
            + "drop `|| n == -5` from its check — Examples that reached the change and passed: 2. The versions differ (n = -5): ask the policy owner for the expected result. Add "
            + "`(-5) == ___` to a verify block of `Direct`. "
            + $"If the rule should reject that input with {shown}, delete the alternative instead.",
            SurvivorDiagnostic(output, "Probe.Mutant.Direct", "drop `|| n == -5`"));
        var displays = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(_dir, "docs", "generated", "docs.json")))!["evidence"]!["variants"]!
            .AsArray().Select(variant => variant!["variantRejectionDisplay"]?.GetValue<string>()).OfType<string>();
        Assert.Equal([shown], displays);
        string[] copies =
        [
            .. Directory.EnumerateFiles(Path.Combine(_dir, "docs", "generated")).Append(Path.Combine(_dir, "cases.xml"))
                .Append(Path.Combine(_dir, "cases.trx"))
                .Where(file => File.ReadAllText(file).Contains("KEY5550001", StringComparison.Ordinal))
                .Select(file => Path.GetFileName(file)).Order(StringComparer.Ordinal),
            .. output.Contains("KEY5550001", StringComparison.Ordinal) ? ["console"] : Array.Empty<string>(),
        ];
        // A public constant is public documentation, so the hint and every copy name it.
        Assert.Equal(tag.Length > 0 ? [] : ["Probe.Mutant.md", "README.md", "cases.trx", "cases.xml", "docs.json", "index.html", "console"], copies);
    }

    [Fact]
    public void ACheckOperandDrop_RendersTheRemovalAndItsAliasRow()
    {
        Write("Percentage.trulic", """
            module Probe.PercentageDrop

            type Percentage: Decimal
              check value >= 0.0 && value <= 1.0 rejects InvalidPercentage
              verify "range" {
                (-0.1) rejects InvalidPercentage
                (0.0) == 0.0
                (1.0) == 1.0
              }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            Flat(Plan(5) + "  ERR TRULIC3017 Percentage.trulic(4,9): The checks missed a change to 'Probe.PercentageDrop.Percentage': "
                + "drop `&& value <= 1.0` from its check — Examples that reached the change and passed: 3. The versions differ "
                + "(value = 1.1): ask the policy owner for the expected result. Add `(1.1) == ___` to a verify block of `Percentage`. If the rule should accept that input, delete the operand instead.\n"
                + "Mutation: 5 variant(s) from 1 changed declaration(s) with variants, 1 survivor(s).\n"
                + "Build failed.\n"),
            Flat(AfterSummary(output)));
    }

    [Fact]
    public void CheckOperandDrop_GuidanceNamesAlternativesAndParenthesizesNestedOperands()
    {
        Write("trulic.json", """{ "diagnostics": { "TRULIC3022": "warning" } }""");
        const string source = """
            module Probe.OperandGuidance

            type Big: Integer
              check value > 0 || value > 10 rejects InvalidBig
              verify "big" {
                (11) == 11
                (0) rejects InvalidBig
              }

            type Choice: Integer
              check (value == 1 || value == 2) && value < 3 rejects InvalidChoice
              verify "choice" {
                (1) == 1
                (2) == 2
                (3) rejects InvalidChoice
              }

            type Small: Integer
              check !(value > 10 && value > 0) rejects InvalidSmall
              verify "small" {
                (0) == 0
                (11) rejects InvalidSmall
              }
            """;
        Write("Guidance.trulic", source);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Contains("If the rule should reject that input with InvalidBig, delete the alternative instead.", Flat(output),
            StringComparison.Ordinal);
        Assert.Contains("drop `(value == 1 || value == 2) &&` from its check", Flat(output), StringComparison.Ordinal);
        Assert.Matches("drop `value > 10 &&` from its check.*"
            + "If the rule should reject that input with InvalidSmall, delete the operand instead\\.", Flat(output));
        var smallDiag = SurvivorDiagnostic(output, "Probe.OperandGuidance.Small", "drop `value > 10 &&`");
        var smallMatch = System.Text.RegularExpressions.Regex.Match(
            smallDiag,
            @"^ERR TRULIC3017 Guidance\.trulic\(19,11\): The checks missed a change to 'Probe\.OperandGuidance\.Small': drop `value > 10 &&` from its check — Examples that reached the change and passed: 2\. The versions differ \(value = (-?\d+)\): ask the policy owner for the expected result\. Add `\(\1\) == ___` to a verify block of `Small`\. If the rule should reject that input with InvalidSmall, delete the operand instead\.$");
        Assert.True(smallMatch.Success, $"Unexpected diagnostic:\n{smallDiag}");
        var smallWitness = long.Parse(smallMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(smallWitness >= 0 && smallWitness <= 10, $"Expected 0 <= witness <= 10, got {smallWitness}");

        Write("Guidance.trulic", source.Replace("(11) rejects InvalidSmall",
            $"({smallWitness}) == {smallWitness}\n    (11) rejects InvalidSmall", StringComparison.Ordinal));
        var killed = Compile();
        Assert.DoesNotContain("skipped due to failed or unverified rows", killed.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("'Probe.OperandGuidance.Small': drop `value > 10 &&`", Flat(killed.Output), StringComparison.Ordinal);
    }

    [Fact]
    public void ACheckOperandDrop_MaskedByACalleeDoesNotSuggestThePassingRow()
    {
        Write("Masked.trulic", """
            module Probe.MaskedOperand

            error BoundsError { Crossed }

            pure Clamp(value: Integer, lo: Integer, hi: Integer): Integer
              rejects BoundsError
              check lo <= hi rejects BoundsError.Crossed
            {
              return value

              verify "bounds" {
                (0, 1, 0) rejects BoundsError.Crossed
                (0, 0, 1) == 0
              }
            }

            pure Bounded(raw: Integer, lo: Integer, hi: Integer): Integer
              rejects BoundsError
              check lo <= hi rejects BoundsError.Crossed
            {
              return Clamp(raw, lo, hi)

              verify "bounds" {
                (0, 1, 0) rejects BoundsError.Crossed
                (0, 0, 1) == 0
              }
            }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Contains("Whole-subject sampling compared 1000 input(s) and found no outcome difference", Flat(output), StringComparison.Ordinal);
        Assert.DoesNotContain("ask the policy owner for the expected result. Add `(0, 1, 0) == ___`", output, StringComparison.Ordinal);
    }

    [Fact]
    public void ACheckOperandDrop_PartiallyMaskedByACalleeSuggestsTheKillingBoundaryRow()
    {
        const string source = """
            module Probe.Cap

            error CapError { TooBig }

            pure Inner(n: Integer): Integer
              rejects CapError
              check n <= 101 rejects CapError.TooBig
            {
              return n

              verify "cap" {
                (101) == 101
                (102) rejects CapError.TooBig
              }
            }

            pure Outer(n: Integer): Integer
              rejects CapError
              check n <= 100 rejects CapError.TooBig
            {
              return Inner(n)

              verify "cap" {
                (100) == 100
                (1000) rejects CapError.TooBig
              }
            }
            """;
        Write("Cap.trulic", source);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Contains("ask the policy owner for the expected result. Add `(101) == ___`", Flat(output), StringComparison.Ordinal);
        Assert.DoesNotContain("repeats a rejection that a later step makes the same way", output, StringComparison.Ordinal);
        Assert.Matches(
            @"^ERR TRULIC3017 Cap\.trulic\(19,9\): The checks missed a change to 'Probe\.Cap\.Outer': "
            + @"drop `n <= 100` from its check — Examples that reached the change and passed: 2\. (The versions differ|Sampling found a difference) "
            + @"\(n = 101\): ask the policy owner for the expected result\. Add `\(101\) == ___` to a verify block of `Outer`\. If the rule should accept that input, delete the check instead\.$",
            SurvivorDiagnostic(output, "Probe.Cap.Outer"));

        Write("Cap.trulic", source.Replace("(1000) rejects CapError.TooBig",
            "(101) rejects CapError.TooBig\n    (1000) rejects CapError.TooBig", StringComparison.Ordinal));
        var killed = Compile();
        Assert.DoesNotContain("skipped due to failed or unverified rows", killed.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("'Probe.Cap.Outer': drop `n <= 100`", Flat(killed.Output), StringComparison.Ordinal);
    }

    [Fact]
    public void ACheckOperandDrop_PartiallyMaskedByALaterBoundSuggestsTheKillingBoundaryRow()
    {
        const string source = """
            module Probe.Partial

            error E { Bad }

            pure Bar(n: Integer): Integer
              rejects E
              check n <= 1000 rejects E.Bad
            {
              return n

              verify "bar" {
                (0) == 0
                (1001) rejects E.Bad
              }
            }

            pure Foo(n: Integer): Integer
              rejects E
              check n >= 0 && n <= 100 rejects E.Bad
            {
              return Bar(n)

              verify "foo" {
                (-1) rejects E.Bad
                (0) == 0
                (5) == 5
                (100) == 100
              }
            }
            """;
        Write("Partial.trulic", source);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.DoesNotContain("repeats a rejection that a later step makes the same way", output, StringComparison.Ordinal);
        var partialDiag = SurvivorDiagnostic(output, "Probe.Partial.Foo", "drop `&& n <= 100`");
        var partialMatch = System.Text.RegularExpressions.Regex.Match(
            partialDiag,
            @"^ERR TRULIC3017 Partial\.trulic\(19,9\): The checks missed a change to 'Probe\.Partial\.Foo': "
            + @"drop `&& n <= 100` from its check — Examples that reached the change and passed: 4\. (The versions differ|Sampling found a difference) "
            + @"\(n = (-?\d+)\): ask the policy owner for the expected result\. Add `\(\2\) == ___` to a verify block of `Foo`\. If the rule should accept that input, delete the operand instead\.$");
        Assert.True(partialMatch.Success, $"Unexpected diagnostic:\n{partialDiag}");
        var partialWitness = long.Parse(partialMatch.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(partialWitness > 100 && partialWitness <= 1000, $"Expected 100 < witness <= 1000, got {partialWitness}");

        Write("Partial.trulic", source.Replace("(100) == 100",
            $"(100) == 100\n    ({partialWitness}) rejects E.Bad", StringComparison.Ordinal));
        var killed = Compile();
        Assert.DoesNotContain("skipped due to failed or unverified rows", killed.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("'Probe.Partial.Foo': drop `&& n <= 100`", Flat(killed.Output), StringComparison.Ordinal);
    }

    [Fact]
    public void ACheckOperandDrop_NamesTheCandidatesDifferentRejectionPayload()
    {
        Write("Payload.trulic", """
            module Probe.Payload

            error CapError { TooBig(Limit: Integer) }

            private pure Inner(n: Integer): Integer
              rejects CapError
              check n <= 100 rejects CapError.TooBig(200)
            {
              return n

              verify "inner" {
                (100) == 100
                (101) rejects CapError.TooBig(200)
              }
            }

            pure Outer(n: Integer): Integer
              rejects CapError
              check n >= 0 && n <= 100 rejects CapError.TooBig(100)
            {
              return Inner(n)

              verify "outer" {
                (-1) rejects CapError.TooBig(100)
                (0) == 0
                (100) == 100
              }
            }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        var payloadDiag = SurvivorDiagnostic(output, "Probe.Payload.Outer", "drop `&& n <= 100`");
        var payloadMatch = System.Text.RegularExpressions.Regex.Match(
            payloadDiag,
            @"^ERR TRULIC3017 Payload\.trulic\(19,9\): The checks missed a change to 'Probe\.Payload\.Outer': "
            + @"drop `&& n <= 100` from its check — Examples that reached the change and passed: 3\. The versions differ "
            + @"\(n = (-?\d+)\): ask the policy owner for the expected result\. Add `\(\1\) == ___` to a verify block of `Outer`\. If the rule should reject that input with CapError\.TooBig\(200\), "
            + @"delete the operand instead\.$");
        Assert.True(payloadMatch.Success, $"Unexpected diagnostic:\n{payloadDiag}");
        Assert.True(long.Parse(payloadMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) > 100);
    }

    [Fact]
    public void ACheckOperandDrop_DisplaysTheCandidatesMultiFieldRejection()
    {
        Write("Wide.trulic", """
            module Probe.OutcomeSpelling

            error CapError { TooBig(Limit: Integer, Seen: Integer) }

            private pure InnerWide(n: Integer): Integer
              rejects CapError
              check n <= 100 rejects CapError.TooBig { Limit: 200, Seen: 1 }
            {
              return n

              verify "inner" {
                (100) == 100
                (101) rejects CapError.TooBig { Limit: 200, Seen: 1 }
              }
            }

            pure OuterWide(n: Integer): Integer
              rejects CapError
              check n >= 0 && n <= 100 rejects CapError.TooBig { Limit: 100, Seen: 1 }
            {
              return InnerWide(n)

              verify "wide" {
                (-1) rejects CapError.TooBig { Limit: 100, Seen: 1 }
                (0) == 0
                (100) == 100
              }
            }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        var wideDiag = SurvivorDiagnostic(output, "Probe.OutcomeSpelling.OuterWide", "drop `&& n <= 100`");
        var wideMatch = System.Text.RegularExpressions.Regex.Match(
            wideDiag,
            @"^ERR TRULIC3017 Wide\.trulic\(19,9\): The checks missed a change to 'Probe\.OutcomeSpelling\.OuterWide': "
            + @"drop `&& n <= 100` from its check — Examples that reached the change and passed: 3\. The versions differ "
            + @"\(n = (-?\d+)\): ask the policy owner for the expected result\. Add `\(\1\) == ___` "
            + @"to a verify block of `OuterWide`\. "
            + @"If the rule should reject that input with CapError\.TooBig \{ Limit: 200, Seen: 1 \}, delete the operand instead\.$");
        Assert.True(wideMatch.Success, $"Unexpected diagnostic:\n{wideDiag}");
        Assert.True(long.Parse(wideMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) > 100);
    }

    [Fact]
    public void ACheckOperandDrop_DisplaysTheCandidatesShapePayload()
    {
        Write("Place.trulic", """
            module Probe.OutcomeSpelling

            shape Point { X: Integer, Y: Integer }
            error PlaceError { Off(Place: Point) }

            private pure InnerPlace(n: Integer): Integer
              rejects PlaceError
              check n <= 100 rejects PlaceError.Off(Point { X: 200, Y: 1 })
            {
              return n

              verify "inner" {
                (100) == 100
                (101) rejects PlaceError.Off(Point { X: 200, Y: 1 })
              }
            }

            pure OuterPlace(n: Integer): Integer
              rejects PlaceError
              check n >= 0 && n <= 100 rejects PlaceError.Off(Point { X: 100, Y: 1 })
            {
              return InnerPlace(n)

              verify "place" {
                (-1) rejects PlaceError.Off(Point { X: 100, Y: 1 })
                (0) == 0
                (100) == 100
              }
            }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        var placeDiag = SurvivorDiagnostic(output, "Probe.OutcomeSpelling.OuterPlace", "drop `&& n <= 100`");
        var placeMatch = System.Text.RegularExpressions.Regex.Match(
            placeDiag,
            @"^ERR TRULIC3017 Place\.trulic\(20,9\): The checks missed a change to 'Probe\.OutcomeSpelling\.OuterPlace': "
            + @"drop `&& n <= 100` from its check — Examples that reached the change and passed: 3\. The versions differ "
            + @"\(n = (-?\d+)\): ask the policy owner for the expected result\. Add `\(\1\) == ___` "
            + @"to a verify block of `OuterPlace`\. "
            + @"If the rule should reject that input with PlaceError\.Off\(Point \{ X: 200, Y: 1 \}\), delete the operand instead\.$");
        Assert.True(placeMatch.Success, $"Unexpected diagnostic:\n{placeDiag}");
        Assert.True(long.Parse(placeMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) > 100);
    }

    [Theory]
    [InlineData(false, 7)]
    [InlineData(true, 9)]
    public void ACheckOperandDrop_DisplaysAHiddenCandidateShapeWithoutClaimingSource(
        bool localShapeWithTheSameName,
        int diagnosticLine)
    {
        Write("Lib.trulic", """
            module Probe.Lib

            shape Point { X: Integer }
            error E { Blocked, Bad(Place: Point) }

            pure Inner(n: Integer): Integer
              rejects E
              check n > -1000 rejects E.Blocked
              check n <= 100 rejects E.Bad(Point { X: 200 })
            {
              return n

              verify "inner" {
                (-1000) rejects E.Blocked
                (100) == 100
                (101) rejects E.Bad(Point { X: 200 })
              }
            }
            """);
        Write("Use.trulic", $$"""
            module Probe.Use

            import Probe.Lib { E, Inner }
            {{(localShapeWithTheSameName ? "\nshape Point { X: Integer }\n" : "")}}
            pure Outer(n: Integer): Integer
              rejects E
              check n >= 0 && n <= 100 rejects E.Blocked
            {
              return Inner(n)

              verify "outer" {
                (-1) rejects E.Blocked
                (0) == 0
                (100) == 100
              }
            }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        var hiddenDiag = SurvivorDiagnostic(output, "Probe.Use.Outer", "drop `&& n <= 100`");
        var hiddenMatch = System.Text.RegularExpressions.Regex.Match(
            hiddenDiag,
            $@"^ERR TRULIC3017 Use\.trulic\({diagnosticLine},9\): The checks missed a change to 'Probe\.Use\.Outer': "
            + @"drop `&& n <= 100` from its check — Examples that reached the change and passed: 3\. The versions differ "
            + @"\(n = (-?\d+)\): ask the policy owner for the expected result\. Add `\(\1\) == ___` "
            + @"to a verify block of `Outer`\. "
            + @"If the rule should reject that input with E\.Bad\(Point \{ X: 200 \}\), delete the operand instead\.$");
        Assert.True(hiddenMatch.Success, $"Unexpected diagnostic:\n{hiddenDiag}");
        Assert.True(long.Parse(hiddenMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) > 100);
    }

    [Fact]
    public void AGenericShapeWitness_OffersAValidatedEqualityRow()
    {
        Write("GenericReturn.trulic", """
            module Probe.GenericReturn

            shape Box<T> { Value: T }

            pure F(b: Box<Integer>): Integer
            {
              return b.Value > 0 ? 1 : 0

              verify "f" {
                (Box { Value: 5 }) == 1
                (Box { Value: -5 }) == 0
              }
            }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "ERR TRULIC3017 GenericReturn.trulic(7,10): The checks missed a change to 'Probe.GenericReturn.F': "
            + "`>` -> `>=` — Examples that reached the change and passed: 2. Sampling found a difference "
            + "(b = Box { Value: 0 }): ask the policy owner for the expected result. Add `(Box { Value: 0 }) == ___` to a verify block of `F`.",
            SurvivorDiagnostic(output, "Probe.GenericReturn.F", "`>` -> `>=`"));
    }

    [Fact]
    public void ACheckOperandDrop_WithAGenericShapePayload_OffersAValidatedRejectionRow()
    {
        Write("GenericPayload.trulic", """
            module Probe.GenericPayload

            shape Page<T> { Item: T }
            error E { Bad(Item: Page<Integer>) }

            pure Direct(n: Integer): Integer
              rejects E
              check n >= 0 && n <= 100 rejects E.Bad(Page { Item: 200 })
            {
              return n

              verify "direct" {
                (-1) rejects E.Bad(Page { Item: 200 })
                (0) == 0
                (100) == 100
              }
            }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        var genericDiag = SurvivorDiagnostic(output, "Probe.GenericPayload.Direct", "drop `&& n <= 100`");
        var genericMatch = System.Text.RegularExpressions.Regex.Match(
            genericDiag,
            @"^ERR TRULIC3017 GenericPayload\.trulic\(8,9\): The checks missed a change to 'Probe\.GenericPayload\.Direct': "
            + @"drop `&& n <= 100` from its check — Examples that reached the change and passed: 3\. The versions differ "
            + @"\(n = (-?\d+)\): ask the policy owner for the expected result\. Add `\(\1\) == ___` "
            + @"to a verify block of `Direct`\. "
            + @"If the rule should accept that input, delete the operand instead\.$");
        Assert.True(genericMatch.Success, $"Unexpected diagnostic:\n{genericDiag}");
        Assert.True(long.Parse(genericMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) > 100);
    }

    [Fact]
    public void ACheckOperandDrop_SpellsAnAliasRejectionAsItsMember()
    {
        Write("Alias.trulic", """
            module Probe.OutcomeSpelling

            type Level: Integer
              check value >= 0 || value == -1 rejects InvalidLevel
              verify "level" {
                (0) == 0
                (-2) rejects InvalidLevel
              }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "ERR TRULIC3017 Alias.trulic(4,9): The checks missed a change to 'Probe.OutcomeSpelling.Level': "
            + "drop `|| value == -1` from its check — Examples that reached the change and passed: 2. The versions differ (value = -1): "
            + "ask the policy owner for the expected result. Add `(-1) == ___` to a verify block of `Level`. "
            + "If the rule should reject that input with InvalidLevel, delete the alternative instead.",
            SurvivorDiagnostic(output, "Probe.OutcomeSpelling.Level", "drop `|| value == -1`"));
    }

    [Fact]
    public void ACheckOperandDrop_SpellsADecimalRejectionFieldAsDecimalSource()
    {
        Write("Decimal.trulic", """
            module Probe.OutcomeSpelling

            error RateError { Off(Value: Decimal) }

            private pure InnerRate(n: Integer): Integer
              rejects RateError
              check n <= 100 rejects RateError.Off(n)
            {
              return n

              verify "inner" {
                (100) == 100
                (101) rejects RateError.Off(101.0)
              }
            }

            pure OuterRate(n: Integer): Integer
              rejects RateError
              check n >= 0 && n <= 100 rejects RateError.Off(1)
            {
              return InnerRate(n)

              verify "rate" {
                (-1) rejects RateError.Off(1.0)
                (0) == 0
                (100) == 100
              }
            }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        var decimalDiag = SurvivorDiagnostic(output, "Probe.OutcomeSpelling.OuterRate", "drop `&& n <= 100`");
        var decimalMatch = System.Text.RegularExpressions.Regex.Match(
            decimalDiag,
            @"^ERR TRULIC3017 Decimal\.trulic\(19,9\): The checks missed a change to 'Probe\.OutcomeSpelling\.OuterRate': "
            + @"drop `&& n <= 100` from its check — Examples that reached the change and passed: 3\. The versions differ "
            + @"\(n = (-?\d+)\): ask the policy owner for the expected result\. Add `\(\1\) == ___` "
            + @"to a verify block of `OuterRate`\. "
            + @"If the rule should reject that input with RateError\.Off\(\1(?:\.0)?\), delete the operand instead\.$");
        Assert.True(decimalMatch.Success, $"Unexpected diagnostic:\n{decimalDiag}");
        Assert.True(long.Parse(decimalMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) > 100);
    }

    [Theory]
    [InlineData("Faulted")]
    [InlineData("Unknown")]
    public void AComparedFaultedOrUnknownCandidate_WithARowOffersNoDeletionSentence(string candidateOutcome)
    {
        Write("Cap.trulic", """
            module Probe.Cap
            error CapError { TooBig }
            pure Inner(n: Integer): Integer
              rejects CapError
              check n <= 101 rejects CapError.TooBig
            {
              return n

              verify "inner" { (101) == 101
                (102) rejects CapError.TooBig }
            }
            pure Outer(n: Integer): Integer
              rejects CapError
              check n <= 100 rejects CapError.TooBig
            {
              return Inner(n)

              verify "outer" { (100) == 100
                (1000) rejects CapError.TooBig }
            }
            """);
        Write("mutation-baseline.json", EmptyBaseline);
        Assert.Equal(1, Compile("--update-baseline").ExitCode);
        Write("trulic.json", "{}");
        var measuredPath = Path.Combine(_dir, ".trulic", "mutation-results.json");
        var measured = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(measuredPath))!;
        var survivor = measured["Declarations"]!["Probe.Cap.Outer"]!["Details"]!.AsArray()
            .Single(variant => (string?)variant!["Op"] == "CheckOperandDrop" && (string?)variant["Verdict"] == "Indistinguishable")!;
        survivor["Comparison"] = "DistinguishedAtInput";
        survivor["OriginalOutcome"] = "Rejected";
        survivor["VariantOutcome"] = candidateOutcome;
        survivor["ComparedInput"] = new System.Text.Json.Nodes.JsonArray(
            new System.Text.Json.Nodes.JsonObject { ["Name"] = "n", ["Display"] = "101" });
        File.WriteAllText(measuredPath, measured.ToJsonString());

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Matches(
            @"^ERR TRULIC3017 Cap\.trulic\(14,9\): The checks missed a change to 'Probe\.Cap\.Outer': "
            + @"drop `n <= 100` from its check — Examples that reached the change and passed: 2\. (The versions differ|Sampling found a difference) \(n = 101\): "
            + @"ask the policy owner for the expected result\. Add `\(101\) == ___` to a verify block of `Outer`\.$",
            SurvivorDiagnostic(output, "Probe.Cap.Outer", "drop `n <= 100`"));
    }

    [Fact]
    public void AnOperationalLossReachedThroughComparison_KeepsTheRefusalAndNeutralActions()
    {
        Write("Cap.trulic", """
            module Probe.Cap
            error CapError { TooBig }
            pure Inner(n: Integer): Integer
              rejects CapError
              check n <= 101 rejects CapError.TooBig
            {
              return n

              verify "inner" { (101) == 101
                (102) rejects CapError.TooBig }
            }
            pure Outer(n: Integer): Integer
              rejects CapError
              check n <= 100 rejects CapError.TooBig
            {
              return Inner(n)

              verify "outer" { (100) == 100
                (1000) rejects CapError.TooBig }
            }
            """);
        Write("mutation-baseline.json", EmptyBaseline);
        Assert.Equal(1, Compile("--update-baseline").ExitCode);
        Write("trulic.json", "{}");
        var measuredPath = Path.Combine(_dir, ".trulic", "mutation-results.json");
        var measured = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(measuredPath))!;
        var survivor = measured["Declarations"]!["Probe.Cap.Outer"]!["Details"]!.AsArray()
            .Single(variant => (string?)variant!["Op"] == "CheckOperandDrop" && (string?)variant["Verdict"] == "Indistinguishable")!;
        survivor["Equivalence"] = "Refused";
        survivor["DiagnosticCode"] = "TRULIC3006";
        survivor["Cause"] = "seeded operational loss";
        survivor["Comparison"] = "OperationalLoss";
        survivor["OriginalOutcome"] = "Rejected";
        survivor["VariantOutcome"] = "Unknown";
        survivor["ComparedInput"] = new System.Text.Json.Nodes.JsonArray(
            new System.Text.Json.Nodes.JsonObject { ["Name"] = "n", ["Display"] = "101" });
        File.WriteAllText(measuredPath, measured.ToJsonString());

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "ERR TRULIC3017 Cap.trulic(14,9): The checks missed a change to 'Probe.Cap.Outer': "
            + "drop `n <= 100` from its check — Examples that reached the change and passed: 2. The equivalence check refused: TRULIC3006 — seeded operational loss. "
            + "The compared input was n = 101. Add a verify row that pins the intended outcome. Delete the check if the rule does not need it.",
            SurvivorDiagnostic(output, "Probe.Cap.Outer", "drop `n <= 100`"));
    }

    [Fact]
    public void ACheckOperandDrop_MaskedByALaterAliasCheckDoesNotSuggestThePassingRow()
    {
        Write("Ratio.trulic", """
            module Probe.Ratio

            type Ratio: Decimal
              check value >= 0.0 && value <= 1.0 rejects InvalidRatio("first")
              check value >= 0.0 rejects InvalidRatio("second")
              verify "ratio" {
                (-0.1) rejects InvalidRatio
                (0.0) == 0.0
                (1.0) == 1.0
                (1.1) rejects InvalidRatio
              }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Contains("Whole-subject sampling compared 1000 input(s) and found no outcome difference", Flat(output), StringComparison.Ordinal);
        Assert.DoesNotContain("ask the policy owner for the expected result. Add `(-0.1) == ___`", output, StringComparison.Ordinal);
        Assert.Equal(
            "ERR TRULIC3017 Ratio.trulic(4,9): The checks missed a change to 'Probe.Ratio.Ratio': "
            + "drop `value >= 0.0 &&` from its check — Examples that reached the change and passed: 4. Whole-subject sampling compared 1000 input(s) "
            + "and found no outcome difference. Delete the operand if the rule does not need it.",
            SurvivorDiagnostic(output, "Probe.Ratio.Ratio"));
    }

    // The message names a long text by its length, and the row holds it.
    [Theory]
    [InlineData(5, "\"AAAAA\"")]
    [InlineData(100, "String { Length: 100 }")]
    public void AStringLengthCheckEdit_NamesATextOfTheLengthThatDecides(int limit, string shown)
    {
        Write("StringCheck.trulic", $$"""
            module Probe.StringCheck

            error NameError { Invalid }

            pure Use(name: String): Integer
              rejects NameError
              check name.Length > 0 && name.Length < {{limit}} rejects NameError.Invalid
            {
              return 1

              verify "name" {
                ("a") == 1
                ("") rejects NameError.Invalid
              }
            }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        var text = new string('A', limit);
        Assert.Equal(1, exit);
        Assert.Equal(
            "ERR TRULIC3017 StringCheck.trulic(7,9): The checks missed a change to 'Probe.StringCheck.Use': "
            + $"drop `&& name.Length < {limit}` from its check — Examples that reached the change and passed: 2. The versions differ "
            + $"(name = {shown}): ask the policy owner for the expected result. Add `(\"{text}\") == ___` to a verify block of `Use`. If the rule should accept that input, "
            + "delete the operand instead.",
            SurvivorDiagnostic(output, "Probe.StringCheck.Use", $"drop `&& name.Length < {limit}`"));
        using var evidence = System.Text.Json.JsonDocument.Parse(
            File.ReadAllText(Path.Combine(_dir, ".trulic", "mutation-results.json")));
        var persisted = Assert.Single(evidence.RootElement.GetProperty("Declarations").GetProperty("Probe.StringCheck.Use")
            .GetProperty("Details").EnumerateArray(), variant =>
                variant.TryGetProperty("Row", out var row)
                && row.GetString() == $"(\"{text}\") rejects NameError.Invalid"
                && variant.GetProperty("Op").GetString() == "CheckOperandDrop");
        Assert.Equal("Disproved", persisted.GetProperty("Equivalence").GetString());
        Assert.Equal("DistinguishedAtInput", persisted.GetProperty("Comparison").GetString());
    }

    // The variant ran as a patch of the original's tree, and the proof read the original's case back from its syntax.
    [Fact]
    public void AnotherCaseInAPayload_IsNotEquivalent()
    {
        Write("Payload.trulic", """
            module Probe.Payload

            enum Two { A, B }
            union Pick { Nil, Has(T: Two) }

            pure Differs(a: Pick): Boolean {
              return a != Pick.Has(Two.B)

              verify "row" {
                (Pick.Nil) == true
              }
            }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "ERR TRULIC3017 Payload.trulic(7,24): The checks missed a change to 'Probe.Payload.Differs': "
            + "`Two.B` -> `Two.A` — Examples that reached the change and passed: 1. Sampling found a difference (a = Has(A)): "
            + "ask the policy owner for the expected result. Add `(Pick.Has(Two.A)) == ___` to a verify block of `Differs`.",
            SurvivorDiagnostic(output, "Probe.Payload.Differs", "`Two.B` -> `Two.A`"));
    }

    [Fact]
    public void AnUnconfirmedSolverDisproof_CannotBecomeSampledEquivalence()
    {
        Write("LongText.trulic", """
            module Probe.LongText

            error NameError { Invalid }

            pure Use(name: String): String
              rejects NameError
              check name.Length < 5 || name.Length > 5000 rejects NameError.Invalid
            {
              return name

              verify "name" {
                ("a") == "a"
                ("aaaaa") rejects NameError.Invalid
              }
            }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "ERR TRULIC3017 LongText.trulic(7,9): The checks missed a change to 'Probe.LongText.Use': "
            + "drop `|| name.Length > 5000` from its check — Examples that reached the change and passed: 2. The equivalence check refused: TRULIC3006 — "
            + "Z3's input holds a value the interpreter cannot build; no difference found on 1000 of 1000 sampled inputs (seed 1285); "
            + "equivalence remains unresolved. Add a verify row that pins the intended outcome. Delete the alternative if the rule "
            + "does not need it.",
            SurvivorDiagnostic(output, "Probe.LongText.Use", "drop `|| name.Length > 5000`"));
        using var evidence = System.Text.Json.JsonDocument.Parse(
            File.ReadAllText(Path.Combine(_dir, ".trulic", "mutation-results.json")));
        var variant = Assert.Single(evidence.RootElement.GetProperty("Declarations").GetProperty("Probe.LongText.Use")
            .GetProperty("Details").EnumerateArray(), item =>
                item.GetProperty("Edit").GetString() == "name.Length < 5 || name.Length > 5000 -> name.Length < 5");
        Assert.Equal("Refused", variant.GetProperty("Equivalence").GetString());
        Assert.Equal("Z3's input holds a value the interpreter cannot build",
            variant.GetProperty("Sampling").GetProperty("ProverCause").GetString());
    }

    [Theory]
    [InlineData(" rejects ")]
    [InlineData("Malmö")]
    [InlineData("plain")]
    public void AStringOperandDrop_UsesTheObservedOutcome_NotTheRenderedRow(string admitted)
    {
        Write("StringRow.trulic", $$"""
            module Probe.StringRow

            error E { Bad }

            pure Echo(value: String): String
              rejects E
              check value == "{{admitted}}" || value == "other" rejects E.Bad
            {
              return value

              verify "echo" {
                ("other") == "other"
                ("outside") rejects E.Bad
              }
            }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            $"ERR TRULIC3017 StringRow.trulic(7,9): The checks missed a change to 'Probe.StringRow.Echo': "
            + $"drop `value == \"{admitted}\" ||` from its check — Examples that reached the change and passed: 2. Sampling found a difference "
            + $"(value = \"{admitted}\"): ask the policy owner for the expected result. Add `(\"{admitted}\") == ___` to a verify block of `Echo`. If the rule should reject that input with E.Bad, delete the alternative instead.",
            SurvivorDiagnostic(output, "Probe.StringRow.Echo", $"drop `value == \"{admitted}\" ||`"));
    }

    [Fact]
    public void AComparedButUndecidedEdit_GivesOneNormalizedInconclusiveAction()
    {
        Write("Inconclusive.trulic", """
            module Probe.Inconclusive

            type Code: Integer
              check value == 1 || value == 2 rejects InvalidCode
              check value == 1 rejects InvalidCode
              verify "code" {
                (1) == 1
                (3) rejects InvalidCode
              }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        var inconclusiveDiag = SurvivorDiagnostic(output, "Probe.Inconclusive.Code", "`==` -> `!=`");
        var inconclusiveMatch = System.Text.RegularExpressions.Regex.Match(
            inconclusiveDiag,
            @"^ERR TRULIC3017 Inconclusive\.trulic\(4,23\): The checks missed a change to 'Probe\.Inconclusive\.Code': "
            + @"`==` -> `!=` — Examples that reached the change and passed: 1\. The whole-subject comparison was inconclusive: the edited "
            + @"predicates differ, and whole-subject sampling found no distinguishing input\. The compared input was value = (-?\d+)\. "
            + @"Add a verify row that pins the intended outcome\.$");
        Assert.True(inconclusiveMatch.Success, $"Unexpected diagnostic:\n{inconclusiveDiag}");
        var comparedVal = long.Parse(inconclusiveMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(comparedVal != 1 && comparedVal != 2);
    }

    [Fact]
    public void AHiddenOrAlternative_AdvisesDeletionWithoutCallingItARepeatedRejection()
    {
        Write("HiddenAlternative.trulic", """
            module Probe.HiddenAlternative

            type Level: Integer
              check value >= 0 || value == -1 rejects InvalidLevel
              check value >= 0 rejects InvalidLevel
              verify "level" {
                (-1) rejects InvalidLevel
                (0) == 0
              }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "ERR TRULIC3017 HiddenAlternative.trulic(4,9): The checks missed a change to "
            + "'Probe.HiddenAlternative.Level': drop `|| value == -1` from its check — Examples that reached the change and passed: 2. "
            + "Whole-subject sampling compared 1000 input(s) and found no outcome difference. Delete the alternative if the rule does not need it.",
            SurvivorDiagnostic(output, "Probe.HiddenAlternative.Level", "drop `|| value == -1`"));
    }

    [Fact]
    public void AHiddenNegatedOrAlternative_AccountsForTheEnclosingNegation()
    {
        Write("HiddenNegatedAlternative.trulic", """
            module Probe.HiddenNegatedAlternative

            type Level: Integer
              check !(value > 10 || value < 0) rejects InvalidLevel
              check value <= 10 rejects InvalidLevel
              verify "level" {
                (0) == 0
                (11) rejects InvalidLevel
              }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "ERR TRULIC3017 HiddenNegatedAlternative.trulic(4,11): The checks missed a change to "
            + "'Probe.HiddenNegatedAlternative.Level': drop `value > 10 ||` from its check — Examples that reached the change and passed: 2. "
            + "Whole-subject sampling compared 1000 input(s) and found no outcome difference. Delete the alternative if the rule does not need it.",
            SurvivorDiagnostic(output, "Probe.HiddenNegatedAlternative.Level", "drop `value > 10 ||`"));
    }

    [Fact]
    public void AHiddenNegatedAndOperand_AccountsForTheEnclosingNegation()
    {
        Write("HiddenNegatedOperand.trulic", """
            module Probe.HiddenNegatedOperand

            type Level: Integer
              check !(value > 10 && value > 0) rejects InvalidLevel
              check value <= 0 rejects InvalidLevel
              verify "level" {
                (0) == 0
                (1) rejects InvalidLevel
                (11) rejects InvalidLevel
              }
            """);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            "ERR TRULIC3017 HiddenNegatedOperand.trulic(4,11): The checks missed a change to "
            + "'Probe.HiddenNegatedOperand.Level': drop `value > 10 &&` from its check — Examples that reached the change and passed: 3. "
            + "Whole-subject sampling compared 1000 input(s) and found no outcome difference. Delete the operand if the rule does not need it.",
            SurvivorDiagnostic(output, "Probe.HiddenNegatedOperand.Level", "drop `value > 10 &&`"));
    }

    [Fact]
    public void UpdateBaseline_NeverAcceptsADisprovedSurvivor()
    {
        Write("Weak.trulic", WeakSource);

        var (exit, output) = Compile("--update-baseline");

        Assert.Equal(1, exit);
        Assert.Equal(
            Flat(Plan(1) + "  ERR TRULIC3017 Weak.trulic(5,10): The checks missed a change to "
            + "'Examples.MutationUnderConstrained.ParcelFee': `>` -> `>=` — Examples that reached the change and passed: 2. The versions differ \n"
            + "(weightKg = 20): ask the policy owner for the expected result. Add `(20) == ___` to a verify block of `ParcelFee`.\n"
            + $"Mutation baseline written to {BaselinePath}.\n"
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants, 1 survivor(s).\n"
            + "Build failed.\n"),
            Flat(AfterSummary(output)));
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(BaselinePath));
        var persisted = json.RootElement.GetProperty("Declarations").GetProperty("Examples.MutationUnderConstrained.ParcelFee");
        Assert.Equal(1, persisted.GetProperty("Verdicts").GetProperty("Survivors").GetInt32());
        Assert.Equal("Disproved", Assert.Single(persisted.GetProperty("Variants").EnumerateArray()).GetProperty("Equivalence").GetString());
        Assert.DoesNotContain("Accepted", File.ReadAllText(BaselinePath), StringComparison.Ordinal);
        var replay = Compile();
        Assert.Equal(1, replay.ExitCode);
        Assert.Contains("Mutation: 0 variant(s)", replay.Output, StringComparison.Ordinal);
        Assert.Contains("TRULIC3017", replay.Output, StringComparison.Ordinal);

    }

    [Theory]
    [InlineData("missing")]
    [InlineData("Toolchain")]
    [InlineData("Catalog")]
    [InlineData("SchemaVersion")]
    public void CommittedEvidence_RequiresCurrentRuntimeMeasurement(string invalidated)
    {
        Write("Strong.trulic", StrengthenedSource);
        Assert.Equal(0, Compile("--update-baseline").ExitCode);
        var livePath = Path.Combine(_dir, ".trulic", "mutation-results.json");
        Assert.True(File.Exists(livePath));
        if (invalidated == "missing") File.Delete(livePath);
        else
        {
            var live = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(livePath))!;
            live[invalidated] = invalidated == "Catalog"
                ? System.Text.Json.Nodes.JsonValue.Create(-1)
                : System.Text.Json.Nodes.JsonValue.Create("retired-producer");
            File.WriteAllText(livePath, live.ToJsonString());
        }
        var (exit, output) = Compile();
        Assert.Equal(0, exit);
        Assert.Equal(
            Plan(1)
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s).\n"
            + "Build passed.\n", AfterSummary(output));
        var warm = Compile();
        Assert.Equal(0, warm.ExitCode);
        Assert.Equal(
            "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s).\n"
            + "Build passed.\n", AfterSummary(warm.Output));
    }

    [Fact]
    public void UpdateBaseline_StoresBothHashes_AndAnUnchangedBuildMutatesNothing()
    {
        Write("Strong.trulic", StrengthenedSource);

        var (writeExit, writeOutput) = Compile("--update-baseline");
        Assert.Equal(0, writeExit);
        Assert.Equal(
            Flat(Plan(1) + $"Mutation baseline written to {BaselinePath}.\n"
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants, 0 survivor(s).\n"
            + "Build passed.\n"),
            Flat(AfterSummary(writeOutput)));
        using (var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(BaselinePath)))
        {
            var entry = json.RootElement.GetProperty("Declarations").GetProperty("Examples.MutationStrengthened.ParcelFee");
            Assert.Equal(StrengthenedLogic, entry.GetProperty("Logic").GetString());
            Assert.Equal(StrengthenedRows, entry.GetProperty("Rows").GetString());
            Assert.Equal("{\"Variants\":1,\"ByRow\":1,\"ByDefect\":0,\"ByAnalysis\":0,\"ByProof\":0,\"EquivalentZ3\":0,\"EquivalentExhaustive\":0,\"Survivors\":0,\"NoIndependentOracle\":0,\"Unassessed\":0}",
                System.Text.Json.JsonSerializer.Serialize(entry.GetProperty("Verdicts")));
            Assert.Single(entry.GetProperty("Variants").EnumerateArray());
        }

        const string replaySummary =
            "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s).\n"
            + "Build passed.\n";
        var (exit, output) = Compile();
        Assert.Equal(0, exit);
        Assert.Equal(replaySummary, AfterSummary(output));

        var (rewriteExit, rewriteOutput) = Compile("--update-baseline");
        Assert.Equal(0, rewriteExit);
        Assert.Equal(
            Flat($"Mutation baseline written to {BaselinePath}.\n" + replaySummary),
            Flat(AfterSummary(rewriteOutput)));
    }

    private static readonly string UntakenArmSource = """
        module Examples.MutationUntakenArm

        pure Step(n: Integer, up: Boolean): Integer
        {
          if (up) {
            return n + 1
          } else {
            return n - 1
          }

          verify "step" {
            (1, true) == 2
          }
        }
        """.ReplaceLineEndings("\n");

    [Theory]
    [InlineData("module Examples.MutationUntakenArm", "module Examples.MutationUntakenArm\n// A note.")]
    [InlineData("if (up)", "// A note.\n  if (up)")]
    [InlineData("(1, true) == 2", "// A note.\n    (1, true) == 2")]
    public void AnUntakenArm_StaysOutOfMutationAcrossCommentsAndIgnoredOverrides(string at, string with)
    {
        const string target = "Examples.MutationUntakenArm.Step";
        MutationResults.Declaration Measure(string source, string severity)
        {
            Write("Untaken.trulic", source);
            Write("trulic.json", $$"""{ "diagnostics": { "TRULIC3005": "{{severity}}" } }""");
            var (exit, output) = Compile();
            Assert.Equal(1, exit);
            Assert.Equal(["TRULIC4006", "TRULIC3005"], CliCommandHarness.DiagnosticsAndVerdict(output)
                .Where(line => line.Contains("TRULIC", StringComparison.Ordinal) && !line.Contains("TRULIC9001", StringComparison.Ordinal))
                .Select(line => line.Trim().Split(' ')[1].TrimEnd(':')));
            return MutationResults.Read(_dir)[target];
        }

        var first = Measure(UntakenArmSource, "warning");
        var next = Measure(UntakenArmSource.Replace(at, with, StringComparison.Ordinal), "none");
        Assert.Equal((first.Logic, first.Rows), (next.Logic, next.Rows));
        Assert.NotNull(next.SourceRows);
        Assert.NotEqual(next.SourceRows, next.Rows);
        Assert.Equal(["if (up) -> if (!up)", "+ -> -"], next.Details!.Select(v => v.Edit));
        Assert.Equal(2, next.Verdicts!.ByRow);
        Assert.False(File.Exists(BaselinePath));
    }

    // The two hashes of StrengthenedSource's ParcelFee, as the baseline stores them.
    private const string StrengthenedLogic = "c4346c39cd7d0bcb";
    private const string StrengthenedRows = "0bec7547803c5501";

    [Fact]
    public void ANewRow_MutatesTheDeclarationAgain_ThoughItsLogicIsUnchanged()
    {
        Write("Strong.trulic", StrengthenedSource);
        Assert.Equal(0, Compile("--update-baseline").ExitCode);

        // Only the rows move: the Logic Hash is the same, the rows hash is not.
        Write("Strong.trulic", StrengthenedSource.Replace("(10) == 5", "(10) == 5\n    (21) == 12", StringComparison.Ordinal));
        var (exit, output) = Compile();

        Assert.Equal(0, exit);
        Assert.Equal(
            Plan(1)
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants (against mutation-baseline.json), 0 survivor(s).\n"
            + "Build passed.\n",
            AfterSummary(output));
    }

    [Fact]
    public void SameNamedOwners_CountBothDeclarationsWithVariants()
    {
        const string source = "module Examples.OwnerCount\nerror Fault { Bad }\n"
            + "type Item: Integer check value > 0 rejects Fault.Bad verify \"alias\" { (1) == 1\n (0) rejects Fault.Bad }\n"
            + "pure Item(n: Integer): Integer {\n  return n + 1\n\n  verify \"function\" { (1) == 2 }\n}\n";
        Write("Count.trulic", Assert.IsType<string>(Trulic.Compiler.Formatting.Formatter.Format(source).Output));
        Write("mutation-baseline.json", EmptyBaseline);
        var (exit, output) = Compile("--update-baseline");
        Assert.Equal(0, exit);
        Assert.Equal(Flat(Plan(3, 2) + $"Mutation baseline written to {BaselinePath}.\n"
            + "Mutation: 3 variant(s) from 2 changed declaration(s) with variants, 0 survivor(s).\nBuild passed.\n"), Flat(AfterSummary(output)));
    }

    [Theory]
    [InlineData("alias", false)]
    [InlineData("alias", true)]
    [InlineData("shape", false)]
    [InlineData("entity", false)]
    public void SameNamedOwner_FailedRowsSkipOnlyTheirDeclaration(string kind, bool failedAlias)
    {
        var type = kind == "alias"
            ? "type Item: Integer check value > 0 rejects Fault.Bad\n verify \"alias\" { (1) == " + (failedAlias ? "2" : "1") + "\n (0) rejects Fault.Bad }\n"
            : kind + " Item { Id: Integer\n check Id > 0 rejects Fault.Bad }\n"
                + "pure Build(n: Integer): Integer rejects Fault {\n  let item = Item { Id: n }; return n\n\n  verify \"record\" { (1) == 1\n   (0) rejects Fault.Bad }\n}\n";
        var source = "module Examples.SkipOwner\nerror Fault { Bad }\n" + type
            + "pure Item(flag: Boolean): Integer { return 0;\n verify \"function\" { (false) == " + (failedAlias ? "0" : "1") + " } }\n";
        Write("Skip.trulic", Assert.IsType<string>(Trulic.Compiler.Formatting.Formatter.Format(source).Output));
        Write("mutation-baseline.json", EmptyBaseline);
        var (exit, output) = Compile();
        Assert.Equal(1, exit);
        var variants = failedAlias ? 0 : 2;
        var declarations = failedAlias ? 0 : 1;
        Assert.Equal(Flat(Plan(variants, declarations) + $"Mutation: {variants} variant(s) from {declarations} changed declaration(s) with variants, "
            + $"0 survivor(s); 1 declaration(s) skipped due to failed or unverified rows: {(failedAlias ? "check:" : "")}Examples.SkipOwner.Item.\nBuild failed.\n"), Flat(AfterSummary(output)));
        Assert.Equal(EmptyBaseline, File.ReadAllText(BaselinePath));
    }

    [Fact]
    public void AFailedAliasRow_CannotHideTheSameNamedFunctionsSurvivor()
    {
        const string broken = """
            module Examples.SkipOwner
            error Fault { Bad }
            type Item: Integer check value > 0 rejects Fault.Bad
             verify "alias" { (1) == 1
             (2) == 3
             (0) rejects Fault.Bad }
            pure Item(n: Integer): Integer
            {
              return n > 20 ? 12 : 5

              verify "function" { (30) == 12
                (10) == 5 }
            }
            """;
        var aliasFixed = broken.Replace("(2) == 3", "(2) == 2", StringComparison.Ordinal);
        var bothFixed = aliasFixed.Replace("(10) == 5", "(10) == 5\n    (20) == 5", StringComparison.Ordinal);
        Write("trulic.json", """{ "verify": { "failOn": [] }, "diagnostics": { "TRULIC3017": "none" } }""");
        foreach (var source in new[] { broken, aliasFixed, bothFixed })
        {
            Write("Item.trulic", source);
            for (var build = 0; build < 2; build++)
            {
                var (exit, output) = Compile();
                Assert.Equal(source == bothFixed ? 0 : 1, exit);
                var errors = CliCommandHarness.DiagnosticsAndVerdict(output).Where(line => line.Contains("ERR ", StringComparison.Ordinal));
                Assert.Equal(source == bothFixed ? [] : new[]
                {
                    "  ERR TRULIC3017 Item.trulic(9,10): The checks missed a change to 'Examples.SkipOwner.Item': `>` -> `>=` — "
                    + "Examples that reached the change and passed: 2. The versions differ (n = 20): ask the policy owner for the expected result. Add `(20) == ___` to a verify block of `Item`.",
                }, errors);
            }
        }
    }

    [Fact]
    public void TheBuildRecordsItsResults_ForTheEditor()
    {
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", EmptyBaseline);

        Compile();

        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(_dir, ".trulic", "mutation-results.json")));
        Assert.Equal("4", json.RootElement.GetProperty("SchemaVersion").GetString());
        var entry = json.RootElement.GetProperty("Declarations").GetProperty("Examples.MutationUnderConstrained.ParcelFee");
        Assert.Equal(1, entry.GetProperty("Variants").GetInt32());
        Assert.Equal(1, entry.GetProperty("Verdicts").GetProperty("Survivors").GetInt32());
        var survivor = Assert.Single(entry.GetProperty("Survivors").EnumerateArray());
        Assert.Equal("Disproved", survivor.GetProperty("Verdict").GetString());
        Assert.Equal("weightKg = 20", survivor.GetProperty("Witness").GetString());
        Assert.Equal("(20) == 5", survivor.GetProperty("Row").GetString());
        Assert.False(survivor.TryGetProperty("Accepted", out _));
        var detail = Assert.Single(entry.GetProperty("Details").EnumerateArray());
        Assert.Equal("Indistinguishable", detail.GetProperty("Verdict").GetString());
    }

    // ParcelFee's logic is StrengthenedSource's; only the rows differ.
    private const string WeakLogic = StrengthenedLogic;
    private const string WeakRows = "4a844555bda3830c";

    [Theory]
    [InlineData("warning")]
    [InlineData("info")]
    [InlineData("none")]
    public void ADisprovedSurvivor_FailsColdAndCachedBuildsDespiteOverride(string severity)
    {
        Write("Weak.trulic", WeakSource);
        Write("trulic.json", $$"""{ "diagnostics": { "TRULIC3017": "{{severity}}" } }""");
        var (updateExit, cold) = Compile("--update-baseline");
        Assert.Contains("  WRN TRULIC4006: Diagnostic 'TRULIC3017'", cold, StringComparison.Ordinal);
        Assert.Contains("  ERR TRULIC3017 Weak.trulic(5,10)", cold, StringComparison.Ordinal);
        var written = File.ReadAllText(BaselinePath);

        var (exit, output) = Compile();

        Assert.Equal(1, updateExit);
        using var json = System.Text.Json.JsonDocument.Parse(written);
        Assert.Equal(1, json.RootElement.GetProperty("Declarations").GetProperty("Examples.MutationUnderConstrained.ParcelFee").GetProperty("Verdicts").GetProperty("Survivors").GetInt32());
        Assert.Equal(1, exit);
        Assert.Equal(
            "  ERR TRULIC3017 Weak.trulic(5,10): The checks missed a change to "
            + "'Examples.MutationUnderConstrained.ParcelFee': `>` -> `>=` — Examples that reached the change and passed: 2. The versions differ \n"
            + "(weightKg = 20): ask the policy owner for the expected result. Add `(20) == ___` to a verify block of `ParcelFee`.\n"
            + "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s).\n"
            + "Build failed.\n",
            AfterSummary(output));
    }

    [Fact]
    public void ADisputedVariant_FailsTheBuild_WithTrulic3024()
    {
        // #1049: a variant whose Z3 verdict the run contradicts carries
        // TRULIC3024 in its current-producer measurement. The gate must report
        // it as a locked error the survivor's own code cannot hide.
        Write("Weak.trulic", WeakSource);
        Assert.Equal(1, Compile("--update-baseline").ExitCode);
        var measuredPath = Path.Combine(_dir, ".trulic", "mutation-results.json");
        var baseline = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(measuredPath))!;
        var survivor = baseline["Declarations"]!["Examples.MutationUnderConstrained.ParcelFee"]!["Details"]!.AsArray()
            .Single(variant => (string?)variant!["Verdict"] == "Indistinguishable")!;
        survivor["Equivalence"] = "Refused";
        survivor["Row"] = null;
        survivor["DiagnosticCode"] = "TRULIC3024";
        survivor["Cause"] = "Z3 found an input that tells the variant apart, and the run gives the same result for both there: "
            + "weightKg = 20: the original returns 5, the variant returns 5";
        var projection = baseline["Declarations"]!["Examples.MutationUnderConstrained.ParcelFee"]!["Survivors"]!.AsArray().Single()!;
        projection["Verdict"] = survivor["Equivalence"]!.DeepClone();
        projection["Witness"] = survivor["Witness"]?.DeepClone();
        projection["Row"] = survivor["Row"]?.DeepClone();
        File.WriteAllText(measuredPath, baseline.ToJsonString());

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            Flat("  ERR TRULIC3024 Weak.trulic(5,10): Mutation equivalence of 'Examples.MutationUnderConstrained.ParcelFee' (`>` -> `>=`): Z3 found an "
            + "input that tells the variant apart, and the run gives the same result for both there: weightKg = 20: the original returns 5, the variant "
            + "returns 5. Z3 and the run disagree, so the toolchain is wrong here. Report it with this variant; trulic.json cannot lower it.\n"
            + "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s).\n"
            + "Build failed.\n"),
            Flat(AfterSummary(output)));
    }

    [Fact]
    public void AVariantTheRunTellsApartAfterZ3ProvedIt_FailsWithTrulic3024_AndKeepsTheRowThatKillsIt()
    {
        // #1049: Z3 proved the variant equivalent and a sample told it apart.
        // The variant is a survivor at that input, so beside the locked
        // TRULIC3024 it keeps the guidance to add the killing row.
        Write("Weak.trulic", WeakSource);
        Assert.Equal(1, Compile("--update-baseline").ExitCode);
        var measuredPath = Path.Combine(_dir, ".trulic", "mutation-results.json");
        var baseline = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(measuredPath))!;
        var survivor = baseline["Declarations"]!["Examples.MutationUnderConstrained.ParcelFee"]!["Details"]!.AsArray()
            .Single(variant => (string?)variant!["Verdict"] == "Indistinguishable")!;
        survivor["Equivalence"] = "Disproved";
        survivor["DiagnosticCode"] = "TRULIC3024";
        survivor["Cause"] = "Z3 proved the variant equivalent, and the run tells it apart at weightKg = 20";
        survivor["Witness"] = "weightKg = 20";
        survivor["Row"] = "(20) == 5";
        survivor["Sampling"] = System.Text.Json.Nodes.JsonNode.Parse("""
            { "Seed": 1, "Requested": 10, "Attempted": 10, "Compared": 10, "Excluded": 0, "Lost": 0,
              "RequiredBoundaryCases": 0, "BoundariesComplete": false, "BoundaryInputs": [], "InputDigest": "0000000000000000000000000000000000000000000000000000000000000000",
              "ParameterDomains": [], "Limitation": null, "ProverDiagnosticCode": null, "ProverCause": null }
            """);
        var projection = baseline["Declarations"]!["Examples.MutationUnderConstrained.ParcelFee"]!["Survivors"]!.AsArray().Single()!;
        projection["Verdict"] = survivor["Equivalence"]!.DeepClone();
        projection["Witness"] = survivor["Witness"]?.DeepClone();
        projection["Row"] = survivor["Row"]?.DeepClone();
        File.WriteAllText(measuredPath, baseline.ToJsonString());

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            Flat("  ERR TRULIC3024 Weak.trulic(5,10): Mutation equivalence of 'Examples.MutationUnderConstrained.ParcelFee' (`>` -> `>=`): Z3 proved "
            + "the variant equivalent, and the run tells it apart at weightKg = 20. Z3 and the run disagree, so the toolchain is wrong here. Report it "
            + "with this variant; trulic.json cannot lower it. Sampling found a difference (weightKg = 20): ask the policy owner for the expected result. Add `(20) == ___` "
            + "to a verify block of `ParcelFee`.\n"
            + "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s).\n"
            + "Build failed.\n"),
            Flat(AfterSummary(output)));
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    [InlineData(4, 1)]
    [InlineData(5, 1)]
    [InlineData(6, 1)]
    [InlineData(7, 1)]
    [InlineData(8, 1)]
    [InlineData(9, 1)]
    [InlineData(10, 1)]
    [InlineData(11, 1)]
    [InlineData(12, 1)]
    [InlineData(13, 0)]
    public void ACommittedDisagreement_IsNotCurrentProducerEvidence(int catalog, int measured)
    {
        Write("Weak.trulic", WeakSource);
        Assert.Equal(1, Compile("--update-baseline").ExitCode);
        var baseline = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(BaselinePath))!;
        baseline["Catalog"] = catalog;
        var survivor = baseline["Declarations"]!["Examples.MutationUnderConstrained.ParcelFee"]!["Variants"]!.AsArray()
            .Single(variant => (string?)variant!["Verdict"] == "Indistinguishable")!;
        survivor["Equivalence"] = "Refused";
        survivor["DiagnosticCode"] = "TRULIC3024";
        survivor["Cause"] = "stored before the cross-check";
        File.WriteAllText(BaselinePath, baseline.ToJsonString());

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            Plan(measured)
            + "  ERR TRULIC3017 Weak.trulic(5,10): The checks missed a change to "
            + "'Examples.MutationUnderConstrained.ParcelFee': `>` -> `>=` — Examples that reached the change and passed: 2. The versions differ \n"
            + "(weightKg = 20): ask the policy owner for the expected result. Add `(20) == ___` to a verify block of `ParcelFee`.\n"
            + $"Mutation: {measured} variant(s) from {measured} changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s).\n"
            + "Build failed.\n",
            AfterSummary(output));
    }

    [Fact]
    public void MalformedBaseline_FailsTheBuild()
    {
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", "not a baseline");

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            Flat($"Error: {BaselinePath} is not a readable mutation baseline. "
            + "`trulic compile --update-baseline` rewrites it.\n"
            + "Build failed.\n"),
            Flat(AfterSummary(output)));
    }

    [Fact]
    public void ASchema01Baseline_FailsTheBuild_AndSaysWhy()
    {
        // The B2 file stored Logic Hashes only, and took every survivor of an
        // unchanged declaration as settled without a reason.
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", """{ "SchemaVersion": "0.1", "Declarations": { } }""");

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            Flat($"Error: {BaselinePath} uses retired mutation evidence (#1285). `trulic compile "
            + "\n--update-baseline` rewrites it.\n"
            + "Build failed.\n"),
            Flat(AfterSummary(output)));
    }

    [Fact]
    public void BaselineWithAMalformedHash_IsAMalformedBaseline()
    {
        // Valid JSON and schema version, but not a 16-hex hash: gating
        // against it would misread the declaration as changed.
        Write("Weak.trulic", WeakSource);
        Write("mutation-baseline.json", """
            { "SchemaVersion": "0.5", "Catalog": 3, "Declarations": { "Examples.MutationUnderConstrained.ParcelFee": { "Logic": "not-a-hash", "Rows": "0000000000000000" } } }
            """);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Contains("is not a readable mutation baseline", output, StringComparison.Ordinal);
        Assert.DoesNotContain("TRULIC3017", output, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryChangedVariantWithoutAnOracle_FailsAsAssessedNothing()
    {
        Write("Entangled.trulic", NoOracleSource);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        // Entanglement emptied every candidate row, so a green step would be
        // the tautology passing itself.
        Assert.Equal(1, exit);
        Assert.Equal(
            Plan(2)
            + "Mutation analysis assessed nothing: 2 of 2 variant(s) report no independent oracle "
            + "and none entered the denominator.\n"
            + "Mutation: 2 variant(s) from 1 changed declaration(s) with variants, 0 survivor(s).\n"
            + "Build failed.\n",
            AfterSummary(output));
    }

    [Fact]
    public void AFailedRow_SkipsOnlyItsOwnDeclaration()
    {
        // Q48: the failing declaration is not mutated, and the weak one beside
        // it still is, so its survivor is reported.
        Write("Weak.trulic", WeakSource);
        Write("Failing.trulic", FailingRowSource);
        Write("mutation-baseline.json", EmptyBaseline);

        var (exit, output) = Compile();

        Assert.Equal(1, exit);
        Assert.Equal(
            Plan(1)
            + "  ERR TRULIC3017 Weak.trulic(5,10): The checks missed a change to "
            + "'Examples.MutationUnderConstrained.ParcelFee': `>` -> `>=` — Examples that reached the change and passed: 2. The versions differ \n"
            + "(weightKg = 20): ask the policy owner for the expected result. Add `(20) == ___` to a verify block of `ParcelFee`.\n"
            + "Mutation: 1 variant(s) from 1 changed declaration(s) with variants, 1 survivor(s); "
            + "1 declaration(s) skipped due to failed or unverified rows: Examples.FailingRow.Fee.\n"
            + "Build failed.\n",
            AfterSummary(output));
    }

    [Fact]
    public void UpdateBaseline_IsRefusedWhenARowFails()
    {
        Write("Failing.trulic", FailingRowSource);

        var (exit, output) = Compile("--update-baseline");

        Assert.Equal(1, exit);
        Assert.Equal(
            "Error: mutation-baseline.json not written: the build fails, so its hashes would record "
            + "logic no passing row measured.\n"
            + "Build failed.\n",
            AfterSummary(output));
        Assert.False(File.Exists(BaselinePath));
    }

    [Fact]
    public void UpdateBaseline_IsRefusedWhenARowFails_EvenOutsideFailOn()
    {
        Write("trulic.json", """{ "verify": { "failOn": [] } }""");
        Write("Failing.trulic", FailingRowSource.Replace("weightKg > 20 ? 12 : 5", "weightKg", StringComparison.Ordinal));

        var (exit, output) = Compile("--update-baseline");

        Assert.Equal(1, exit);
        Assert.Equal(
            "Error: mutation-baseline.json not written: 1 verify row(s) failed or did not run, so its hashes "
            + "would record logic no passing row measured, whatever verify.failOn says.\n"
            + "Build failed (verify.failOn cannot waive skipped mutation analysis).\n",
            AfterSummary(output));
        Assert.False(File.Exists(BaselinePath));
    }

    [Theory]
    [InlineData("warning")]
    [InlineData("info")]
    [InlineData("none")]
    public void SampleAgreementReportsASurvivorOnEveryBuild(string severity)
    {
        Write("trulic.json", $$"""{ "diagnostics": { "TRULIC3017": "{{severity}}" } }""");
        Write("Floors.trulic", """
            module Probe.Floors
            pure Floor(n: Integer): Integer
            {
              return n

              verify "floor" { (3) == 3 }
            }
            """);
        Write("Sample.trulic", """
            module Probe.SampledGate
            import Probe.Floors
            pure Payout(n: Integer): Integer
            {
              return Floor(n) > 0 ? Floor(n) : 0

              verify "payout" {
                (5) == 5
                (-5) == 0
              }
            }
            """);
        var result = Compile("--update-baseline");
        Assert.Equal(1, result.ExitCode);
        const string diagnostic = "  ERR TRULIC3017 Sample.trulic(5,10): The checks missed a change to 'Probe.SampledGate.Payout': `>` -> `>=` — Examples that reached the change and passed: 2. The equivalence check refused: TRULIC3006 — Z3 did not prove it: call to `Floor` reaches a function whose body is not visible in this module; no difference found on 1000 of 1000 sampled inputs (seed 1285); equivalence remains unresolved. Add a verify row that pins the intended outcome.\n";
        var measured = "changed declaration(s)";
        const string verdict = "Build failed.\n";
        var summary = $"Mutation: 1 variant(s) from 1 {measured} with variants, 1 survivor(s).\n";
        Assert.Equal(Flat(Plan(1) + diagnostic + $"Mutation baseline written to {Path.Combine("ROOT", "mutation-baseline.json")}.\n" + summary + verdict),
            Flat(AfterSummary(result.Output).Replace(_dir, "ROOT", StringComparison.Ordinal)));
        var unchanged = Compile();
        Assert.Equal(1, unchanged.ExitCode);
        Assert.Equal(Flat(diagnostic + "Mutation: 0 variant(s) from 0 changed declaration(s) with variants (against mutation-baseline.json), 1 survivor(s).\n" + verdict), Flat(AfterSummary(unchanged.Output)));
    }

    [Fact]
    public void SampledCounterexample_OffersTheExecutedOriginalRowInTRULIC3017()
    {
        Write("Sample.trulic", """
            module Probe.SampledWitness
            shape Box<T> { Value: T }
            pure Grade(b: Box<Decimal>): Rational
            {
              return b.Value < 10.0 ? b.Value / 3.0 : b.Value / 4.0

              verify "sides" {
                (Box { Value: 3.0 }) == 1.0
                (Box { Value: 20.0 }) == 5.0
              }
            }
            """);
        Write("mutation-baseline.json", EmptyBaseline);
        var result = Compile();
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            Plan(3)
            + "  ERR TRULIC3017 Sample.trulic(5,10): The checks missed a change to 'Probe.SampledWitness.Grade': `<` -> `<=` \u2014 Examples that reached the change and passed: 2. Sampling found a difference (b = Box { \n"
            + "Value: 10 }): ask the policy owner for the expected result. Add `(Box { Value: 10.0 }) == ___` to a verify block of `Grade`.\n"
            + "Mutation: 3 variant(s) from 1 changed declaration(s) with variants, 1 survivor(s).\nBuild failed.\n",
            AfterSummary(result.Output));
    }
}
