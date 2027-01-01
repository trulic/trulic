using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Trulic.Testing;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class CompareChangeTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-change-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private const string Discount = """
        module Shop
        error Refusal { Expired(Days: Integer) }
        pure Discount(premium: Boolean, suspended: Boolean, expired: Boolean): Integer rejects Refusal
            check !expired rejects Refusal.Expired(30)
        {
            return premium && !suspended ? 10 : 0
            verify "rates" {
                (premium: true, suspended: false, expired: false) == 10
                (premium: true, suspended: true, expired: false) == 0
                (premium: false, suspended: false, expired: false) == 0
                (premium: true, suspended: false, expired: true) rejects Refusal.Expired(30)
            }
        }
        """;
    private const string Policy = """
        module Request
        pure Required(expired: Boolean, premium: Boolean, suspended: Boolean): Boolean {
            return premium && !expired && !suspended
            verify "who qualifies" {
                (premium: true, suspended: false, expired: false) == true
                (premium: true, suspended: true, expired: false) == false
                (premium: true, suspended: false, expired: true) == false
                (premium: false, suspended: false, expired: false) == false
            }
        }
        pure Expected(suspended: Boolean, premium: Boolean, expired: Boolean): Integer {
            return 15
            verify "the requested rate" { (premium: true, suspended: false, expired: false) == 15 }
        }
        """;
    private const string Allow = """

        pure Permitted(premium: Boolean, suspended: Boolean, expired: Boolean): Boolean {
            return !suspended
            verify "promotion" {
                (premium: false, suspended: false, expired: false) == true
                (premium: false, suspended: true, expired: false) == false
            }
        }
        """;
    private const string Parcel = "Examples.MutationStrengthened.ParcelFee";

    private string Write(string name, string source)
    {
        var path = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        File.WriteAllText(Path.Combine(path, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(path, "Rule.trulic"), source);
        return path;
    }

    private string Run(int exit, params string[] args)
    {
        var result = CheckCommandTests.RunIn(_root, args);
        Assert.True(exit == result.Exit, result.Output);
        return result.Output.ReplaceLineEndings("\n").TrimEnd();
    }

    private JsonNode Report(int exit, string command, string rule, params string[] options)
    {
        var report = JsonNode.Parse(Run(exit, ["compare", command, "old", "new", rule, .. options, "--json"]))!;
        Assert.Equal(1, (int)report["version"]!);
        Assert.Equal(new[] { "satisfied", "violated", "unresolved" }[exit], (string?)report["verdict"]);
        return report;
    }

    [Theory]
    [InlineData("policy")]
    [InlineData("limits")]
    public void UnexpectedArgumentsPointToTheActiveCommand(string command)
    {
        var result = Report(2, command, "Shop.Discount", "--extra");
        Assert.Equal($"Invalid arguments. See trulic compare {command} --help.", (string?)result["error"]);
    }

    [Theory]
    [InlineData("intended", 0, 0, 1)]
    [InlineData("missing", 1, 1, 0)]
    [InlineData("standard", 1, 2, 3)]
    [InlineData("suspended", 1, 1, 2)]
    [InlineData("rejection", 1, 4, 5)]
    [InlineData("allowed", 0, 0, 2)]
    public void ThePolicyChecksBothChangedAndMatchingAnswers(string edit, int exit, int violations, int changed)
    {
        Write("old", Discount);
        const string standard = "(premium: false, suspended: false, expired: false) == ";
        var intended = Discount.Replace("10", "15");
        Write("new", edit switch
        {
            "missing" => Discount,
            "standard" => intended.Replace("15 : 0", "15 : (premium ? 0 : 5)").Replace(standard + "0", standard + "5"),
            "allowed" => intended.Replace("15 : 0", "15 : (suspended ? 0 : 5)").Replace(standard + "0", standard + "5"),
            "suspended" => intended.Replace(" && !suspended", "").Replace("suspended: true, expired: false) == 0", "suspended: true, expired: false) == 15"),
            "rejection" => intended.Replace("Expired(30)", "Expired(29)"),
            _ => intended,
        });
        Write("request", Policy + (edit is "allowed" or "rejection" ? Allow : ""));
        var report = Report(exit, "policy", "Shop.Discount", "--policy", "request");
        var cases = report["cases"]!.AsArray();
        Assert.Equal(8, cases.Count);
        Assert.Equal(8, (int)report["completed"]!);
        Assert.Equal(changed, (int)report["changed"]!);
        Assert.Equal(violations, cases.Count(c => (string?)c!["finding"] == "violation"));
        Assert.Equal(1, (int)report["required"]!);
        var required = Assert.Single(cases, c => (string?)c!["condition"] == "required")!;
        Assert.Equal("15", (string?)required["expected"]!["value"]);
        Assert.Equal("10", (string?)required["replay"]!["baseline"]!["value"]);
        Assert.Equal(edit == "missing" ? "10" : "15", (string?)required["replay"]!["candidate"]!["value"]);
        Assert.Equal(edit is "allowed" or "rejection" ? 3 : 0, (int)report["permitted"]!);
        Assert.Empty(report["gaps"]!.AsArray());
        Assert.Empty(report["skipped"]!.AsArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CompareTheOriginalCeilingEvenIfTheNewSourceHasNoSuchLimit(bool broken)
    {
        var fee = File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "examples", "MutationStrengthened.trulic"));
        Write("old", fee);
        Write("new", broken ? fee.Replace("12", "15") : fee.Replace("> 20 ? 12 : 5", "<= 20 ? 5 : 12"));
        var result = Report(broken ? 1 : 0, "limits", Parcel);
        Assert.Equal("Discovered limits on successful returns. These describe the current code. They are not requirements. This check excludes author claims.",
            (string?)result["scope"]);
        var limits = result["limits"]!.AsArray();
        Assert.Equal(2, limits.Count);
        Assert.Equal(["at most 12", "at least 5"], limits.Select(l => (string?)l!["condition"]));
        Assert.Equal([broken ? "violation" : "holds", "holds"], limits.Select(l => (string?)l!["finding"]));
        if (broken)
        {
            var replay = limits[0]!["replay"]!;
            Assert.True(int.Parse(((string)replay["input"]!).Split(" = ")[1]) > 20);
            Assert.Equal("12", (string?)replay["baseline"]!["value"]);
            Assert.Equal("15", (string?)replay["candidate"]!["value"]);
        }
    }

    [Fact]
    public void NeitherAnEmptyRequirementNorAnOverlappingPermissionCountsAsEvidence()
    {
        Write("old", Discount);
        Write("new", Discount.Replace("10", "15"));
        Write("request", Policy + Allow.Replace("return !suspended", "return premium && !expired && !suspended"));
        var result = Report(2, "policy", "Shop.Discount", "--policy", "request");
        Assert.Equal("No common input reached Permitted outside Required.", (string?)Assert.Single(result["gaps"]!.AsArray()));
        Write("new", Discount);
        Write("request", Policy.Replace("return premium && !expired && !suspended", "return false"));
        result = Report(2, "policy", "Shop.Discount", "--policy", "request");
        Assert.Equal("No common input reached Required.", (string?)Assert.Single(result["gaps"]!.AsArray()));
    }

    [Fact]
    public void TheBudgetCannotProveSuccessEvenWhenTheExamplesFillTheGap()
    {
        Write("old", Discount);
        var candidate = Write("new", Discount.Replace("10", "15"));
        Write("request", Policy);
        File.WriteAllText(Path.Combine(candidate, "trulic.json"), """{"verify":{"explore":{"budget":4}}}""");
        var report = Report(2, "policy", "Shop.Discount", "--policy", "request");
        Assert.Equal("The search for candidate did not cover every input.", (string?)Assert.Single(report["gaps"]!.AsArray()));
        Assert.Equal(8, (int)report["completed"]!);
        Assert.Equal([true, false, true], report["coverage"]!.AsArray().Select(c => (bool)c!["exhaustive"]!));
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    public void ARequiredAnswerStillAppliesWhenAnInputIsLost(bool corrected, int exit)
    {
        const string age = """
            module Shop
            type Age: Integer
                check value >= 0 && value <= 3 rejects Outside
                verify "valid" {
                    (0) == 0
                    (4) rejects Age.Outside
                }

            """;
        const string rule = """
            pure Discount(age: Age): Integer {
                return age <= 0 ? 10 : 0
                verify "rates" {
                    (0) == 10
                    (1) == 0
                }
            }
            """;
        Write("old", age + rule);
        Write("new", age.Replace("<= 3", "<= 2") + (corrected ? rule.Replace("10", "15") : rule));
        Write("request", age + """
            pure Required(age: Age): Boolean {
                return age <= 0
                verify "only zero" { (0) == true }
            }
            pure Expected(age: Age): Integer {
                return 15
                verify "change" { (0) == 15 }
            }
            """);
        var result = Report(exit, "policy", "Shop.Discount", "--policy", "request");
        Assert.Equal("age = 3", (string?)Assert.Single(result["skipped"]!.AsArray())!["input"]);
        Assert.Equal(3, (int)result["completed"]!);
        Assert.Equal(corrected ? 0 : 1, result["cases"]!.AsArray().Count(c => (string?)c!["finding"] == "violation"));
    }

    [Fact]
    public void APolicyCannotReadTheCandidateOrPrintProtectedAnswers()
    {
        Write("old", Discount);
        Write("new", Discount);
        var overlap = Report(2, "policy", "Shop.Discount", "--policy", "new");
        Assert.Equal("Use a separate policy project that shares no source files with either revision.", (string?)overlap["error"]);
        Write("request", Policy.Replace("pure Expected", "tag Secret redacts\n@Secret\npure Expected"));
        Assert.Equal("The comparison would disclose protected evidence.",
            (string?)Report(2, "policy", "Shop.Discount", "--policy", "request")["error"]);
        Assert.Equal("Comparison unresolved. Specify --policy with the directory of the independent policy project.",
            Run(2, "compare", "policy", "old", "new", "Shop.Discount"));
    }

    [Fact]
    public void TheMissingChangeShowsTheIndependentRateBesideBothResults()
    {
        const string rule = """
            module Shop
            pure Rate(member: Boolean): Integer {
                return member ? 10 : 0 [#Rates]
                verify "rates" { (true) == 10 }
            }
            [#Rates]: "Which discount?"
            """;
        Write("old", rule);
        Write("new", rule);
        Write("request", """
            module Ask
            pure Required(member: Boolean): Boolean {
                return member
                verify "yes" { (true) == true }
            }
            pure Expected(member: Boolean): Integer {
                return 15
                verify "rate" { (true) == 15 }
            }
            """);
        var report = Report(1, "policy", "Shop.Rate", "--policy", "request");
        var source = (string)report["baseline"]!["source"]!;
        Assert.Equal(source, (string?)report["candidate"]!["source"]);
        Assert.Equal(["Shop.Rates"], report["baseline"]!["decisions"]!.AsArray().Select(id => (string?)id));
        Assert.Equal($"""
            Shop.Rate — Violated
            Baseline {source}
            Candidate {source}
            Business decision: Shop.Rates
            Policy {report["policy"]!["source"]}  Ask.Required, Ask.Expected
            0 of 2 completed replays changed. 0 skipped.
            Required: 1. Permitted outside Required: 0.
            baseline: 2 tried, 0 excluded, population 2, budget 128, seed 42.
            candidate: 2 tried, 0 excluded, population 2, budget 128, seed 42.
            Required: 2 tried, 0 excluded, population 2, budget 128, seed 42.
            Required, expected 15 — violation
              member = true
              Baseline returns 10
              Candidate returns 10
            Preserve the baseline — holds
              member = false
              Baseline returns 0
              Candidate returns 0
            """.ReplaceLineEndings("\n"), Run(1, "compare", "policy", "old", "new", "Shop.Rate", "--policy", "request"));
    }

    [Fact]
    public void ARejectedExpectedCallLeavesTheObservationsUnresolved()
    {
        Write("old", Discount);
        Write("new", Discount.Replace("10", "15"));
        Write("request", Policy.Replace("pure Expected", "error Missing { Rate }\npure Expected")
            .Replace("): Integer {", "): Integer rejects Missing\n    check !premium rejects Missing.Rate\n{")
            .Replace("the requested rate\" { (premium: true, suspended: false, expired: false) == 15 }", """
                the requested rate" {
                    (premium: false, suspended: false, expired: false) == 15
                    (premium: true, suspended: false, expired: false) rejects Missing.Rate
                }
                """));
        var result = Report(2, "policy", "Shop.Discount", "--policy", "request");
        var open = Assert.Single(result["cases"]!.AsArray(), c => (string?)c!["finding"] == "unresolved")!;
        Assert.Equal("required", (string?)open["condition"]);
        Assert.Null(open["expected"]);
        Assert.Equal("Request.Expected could not give a result on this input.", (string?)open["reason"]);
    }

    [Fact]
    public void AProtectedInputFieldDoesNotReachALimitWitness()
    {
        const string fee = """
            module Pay
            tag Secret redacts
            shape Card {
                @Secret
                Code: Integer
                Uses: Integer
                example Worn { Code: 4711, Uses: 6 }
                example Unused { Code: 4711, Uses: 5 }
            }
            pure Fee(card: Card): Integer {
                return card.Uses > 5 ? 12 : 1
                verify "fee" {
                    (Card.Worn) == 12
                    (Card.Unused) == 1
                }
            }
            """;
        Write("old", fee);
        Write("new", fee.Replace("12", "15"));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""
            {"version":1,"verdict":"unresolved","error":"The comparison would disclose protected evidence."}
            """), Report(2, "limits", "Pay.Fee")));
    }

    [Fact]
    public void CompareNamedInputsEvenWhenTheCandidateReordersThem()
    {
        const string lower = """
            module Price
            pure Fee(x: Integer, y: Integer): Integer {
                return x < y ? x : y
                verify "lower" {
                    (x: 1, y: 2) == 1
                    (x: 2, y: 1) == 1
                }
            }
            """;
        Write("old", lower);
        Write("new", lower.Replace("x: Integer, y: Integer", "y: Integer, x: Integer").Replace("return x < y ? x : y", "return y"));
        var limits = Report(1, "limits", "Price.Fee")["limits"]!.AsArray();
        Assert.Equal(["at most x", "at most y"], limits.Select(l => (string?)l!["condition"]));
        Assert.Equal(["violation", "holds"], limits.Select(l => (string?)l!["finding"]));
        var witness = limits[0]!["replay"]!;
        Assert.Equal($"x = {witness["baseline"]!["value"]}, y = {witness["candidate"]!["value"]}", (string?)witness["input"]);
        Assert.True((bool)witness["changed"]!);
    }

    [Fact]
    public void TheLimitKeepsItsOldValueWhenAConstantChanges()
    {
        const string fee = """
            module Price
            const Max: Decimal = 12.50
            pure Fee(kg: Integer): Decimal {
                return kg > 20 ? Max : 5.00
                verify "rates" {
                    (10) == 5.00
                    (40) == 12.50
                }
            }
            """;
        var old = Write("old", fee);
        Write("new", fee.Replace("12.50", "15.75"));
        var report = Report(1, "limits", "Price.Fee");
        var witness = report["limits"]![0]!["replay"]!;
        var input = (string)witness["input"]!;
        Assert.True(int.Parse(input.Split(" = ")[1]) > 20);
        Assert.Equal($"""
            Price.Fee — Violated
            Baseline {report["baseline"]!["source"]}
            Candidate {report["candidate"]!["source"]}
            Discovered limits on successful returns. These describe the current code. They are not requirements. This check excludes author claims.
            at most Max (12.50) — violation
              Baseline proven and checked on 200 inputs.
              {input}
              Baseline returns 12.5
              Candidate returns 15.75
            at least 5.00 — holds
              Baseline proven and checked on 200 inputs.
              Candidate proven and checked on 200 inputs.
            """.ReplaceLineEndings("\n"), Run(1, "compare", "limits", "old", "new", "Price.Fee"));
        var folder = Directory.CreateDirectory(Path.Combine(old, "docs", "generated")).FullName;
        File.WriteAllText(Path.Combine(folder, "docs.json"), "invalid");
        Assert.True(JsonNode.DeepEquals(report, Report(1, "limits", "Price.Fee")));
    }

    [Fact]
    public void TheOldCeilingStillAppliesWhenTheResultTypeChanges()
    {
        const string rule = """
            module Price
            type Fee: Integer
                check value >= 0 && value <= 12 rejects Bad
                verify "valid" {
                    (0) == 0
                    (-1) rejects Fee.Bad
                    (12) == 12
                    (13) rejects Fee.Bad
                }
            pure Charge(kg: Integer): Fee {
                return kg > 20 ? 12 : 5
                verify "fees" {
                    (20) == 5
                    (21) == 12
                }
            }
            """;
        Write("old", rule);
        Write("new", rule.Replace("12", "15").Replace("13", "16"));
        var result = Report(1, "limits", "Price.Charge");
        var limits = result["limits"]!.AsArray();
        Assert.Equal(["at most 12", "at least 5"], limits.Select(l => (string?)l!["condition"]));
        Assert.Equal(["violation", "holds"], limits.Select(l => (string?)l!["finding"]));
        Assert.Equal([true, false], limits.Select(l => (bool)l!["impliedByResultType"]!));
        var witness = limits[0]!["replay"]!;
        Assert.Equal("12", (string?)witness["baseline"]!["value"]);
        Assert.Equal("15", (string?)witness["candidate"]!["value"]);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void ACommonInputCanBreakALimitDespiteANewlyAcceptedCaseOrAnOpenProof(bool newCase, bool imported)
    {
        Write("old", newCase ? """
            module Price
            error Refusal { Closed }
            pure Fee(open: Boolean): Integer rejects Refusal
                check open rejects Refusal.Closed
            {
                return 12
                verify "fees" {
                    (true) == 12
                    (false) rejects Refusal.Closed
                }
            }
            """ : """
            module Price
            pure Fee(open: Boolean): Integer {
                return 12
                verify "fee" { (true) == 12 }
            }
            """);
        var project = Write("new", imported ? """
            module Price
            import Rates
            pure Fee(open: Boolean): Integer {
                return Amount(open)
                verify "fee" { (true) == 15 }
            }
            """ : """
            module Price
            pure Fee(open: Boolean): Integer {
                return 15
                verify "fee" { (true) == 15 }
            }
            """);
        if (imported)
            File.WriteAllText(Path.Combine(project, "Rates.trulic"), """
                module Rates
                pure Amount(open: Boolean): Integer {
                    return open ? 15 : 10
                    verify "rates" {
                        (true) == 15
                        (false) == 10
                    }
                }
                """);
        var result = Report(1, "limits", "Price.Fee");
        if (newCase)
            Assert.Equal("The revisions admit different inputs or return on different inputs.", (string?)Assert.Single(result["gaps"]!.AsArray()));
        else
            Assert.Empty(result["gaps"]!.AsArray());
        var limits = result["limits"]!.AsArray();
        Assert.Equal(["violation", newCase ? "unresolved" : "violation"], limits.Select(l => (string?)l!["finding"]));
        var witness = limits[0]!["replay"]!;
        Assert.Equal("open = true", (string?)witness["input"]);
        Assert.Equal("12", (string?)witness["baseline"]!["value"]);
        Assert.Equal("15", (string?)witness["candidate"]!["value"]);
        if (imported) Assert.Equal("the proof or independent run was inconclusive", (string?)limits[0]!["reason"]);
    }

    [Fact]
    public void APolicyCanHaveItsOwnCopyOfTheTypes()
    {
        var old = Write("old", Discount);
        var candidate = Write("new", Discount.Replace("10", "15"));
        var policy = Write("request", Policy);
        foreach (var project in new[] { old, candidate, policy })
            File.WriteAllText(Path.Combine(project, "Types.trulic"), """
                module Types
                enum Membership {
                    Premium
                    Standard
                }
                """);
        var result = Report(0, "policy", "Shop.Discount", "--policy", "request");
        Assert.Equal(8, (int)result["completed"]!);
    }

    [Fact]
    public void AHardLinkCannotMakeTheCandidateItsOwnPolicy()
    {
        const string rule = """
            module Price
            pure Fee(open: Boolean): Integer {
                return open ? 15 : 0
                verify "fee" {
                    (true) == 15
                    (false) == 0
                }
            }
            """;
        var path = Write("old", rule.Replace("15", "10"));
        var candidate = Write("new", rule + """

            pure Required(open: Boolean): Boolean {
                return open
                verify "open" { (true) == true }
            }
            pure Expected(open: Boolean): Integer {
                return Fee(open)
                verify "rate" { (true) == 15 }
            }
            """);
        var project = Directory.CreateDirectory(Path.Combine(_root, "request")).FullName;
        File.Copy(Path.Combine(path, "trulic.json"), Path.Combine(project, "trulic.json"));
        var source = Path.Combine(candidate, "Rule.trulic");
        var alias = Path.Combine(project, "Request.trulic");
        if (OperatingSystem.IsWindows())
            Assert.True(CreateHardLinkW(alias, source, IntPtr.Zero));
        else
            Assert.Equal(0, link(source, alias));
        var report = Report(2, "policy", "Price.Fee", "--policy", "request");
        Assert.Equal("Use a separate policy project that shares no source files with either revision.", (string?)report["error"]);
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string name, string existing, IntPtr attributes);

    [DllImport("libc")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int link([MarshalAs(UnmanagedType.LPUTF8Str)] string existing, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [Fact]
    public void RenamingAParameterLosingScopeAndExhaustingTheSolverGiveDifferentReasons()
    {
        var fee = File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "examples", "MutationStrengthened.trulic"));
        Write("old", fee);
        Write("new", fee.Replace("weightKg", "mass"));
        Assert.Equal("Incompatible inputs. Match parameter names and declared types.", (string?)Report(2, "limits", Parcel)["error"]);
        Write("new", fee.Replace("pure ParcelFee", "error Refusal { Heavy }\npure ParcelFee")
            .Replace("): Integer {", "): Integer rejects Refusal\n  check weightKg <= 20 rejects Refusal.Heavy\n{")
            .Replace("(30) == 12", "(30) rejects Refusal.Heavy"));
        var narrower = Report(2, "limits", Parcel);
        Assert.Equal("The revisions admit different inputs or return on different inputs.", (string?)Assert.Single(narrower["gaps"]!.AsArray()));
        Assert.Equal(["unresolved", "unresolved"], narrower["limits"]!.AsArray().Select(l => (string?)l!["finding"]));
        Write("new", fee);
        using var solver = SolverBounds.UseInternalSolverDisabledForTests();
        using var steps = SolverBounds.UseRlimitCeiling(1);
        var stopped = Report(2, "limits", Parcel);
        Assert.Empty(stopped["limits"]!.AsArray());
        Assert.Equal("No baseline limit was confirmed.", (string?)stopped["gaps"]!.AsArray().Last());
    }
}
