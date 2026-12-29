using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class MigrateCommandTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    private string Host => Path.Combine(_root, "Host.cs");
    private string Rules => Path.Combine(_root, "Rules.trulic");

    private const string Source = """
        module Shop.Refunds
        type Days: Integer
          check value >= 0 rejects Negative
          verify "bounds" {
            (-1) rejects Negative
            (0) == 0
          }
        shape Request {
          Count: Days
        }
        union Input(Request, Integer)
        """;
    private const string Caller = "using Shop.Refunds;\r\n_ = new global::Shop.Refunds.InputWireForm(); // InputWireForm\r\nDays limit = 30L;\r\n";
    private const string Header = """
        Trulic 0.4 to 0.5
        JSON converters for unions with type cases have new names. C# requires explicit conversion into an alias.
        """;
    private const string Footer = """
        Checks not run. Review the questions, update packages and run dotnet build and trulic compile.
        Compare evidence with trulic compare accepted/docs.json docs/generated/docs.json.
        """;

    public MigrateCommandTests()
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), "{}");
        File.WriteAllText(Rules, Source);
        File.WriteAllText(Host, Caller, Encoding.UTF8);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Run(int exit, params string[] args)
    {
        var result = CheckCommandTests.RunIn(_root, ["migrate", "--from", "0.4", "--to", "0.5", .. args]);
        Assert.True(result.Exit == exit, result.Output);
        return result.Output.ReplaceLineEndings("\n").TrimEnd();
    }

    private static string Token(string output) => Assert.Single(Regex.Matches(output, @"(?<=--apply )[0-9A-F]{64}")).Value;

    [Fact]
    public void PreviewApplyAndRepeatKeepTheQuestionAndEveryOtherByte()
    {
        var baseline = Path.Combine(_root, "mutation-baseline.json");
        File.WriteAllText(baseline, "accepted");
        var preview = Run(0);
        var token = Token(preview);
        const string rename = "Rename Host.cs:2:30: InputWireForm -> __Trulic5InputWireForm";
        const string question = """
            Review Host.cs:3:14: 0.4 implicitly converted this value to Shop.Refunds.Days. Handle rejection with Create or cast a trusted value.
            Related Rules.trulic:2:1: Shop.Refunds.Days
            Related Rules.trulic:9:10: Shop.Refunds.Days
            """;
        const string findings = $"{rename}\n{question}\nRelated Rules.trulic:11:1: Shop.Refunds.Input";
        Assert.Equal($"{Header}\n{findings}\nNo files changed. Repeat this command with --apply {token}\n{Footer}", preview);
        Assert.Equal(Caller, File.ReadAllText(Host));
        Assert.Equal($"{Header}\n{findings}\nApplied 1 safe edit(s).\n{Footer}", Run(0, "--apply", token));
        Assert.Equal($"{Header}\n{question}\nNo safe edits. No files changed.\n{Footer}", Run(0));
        Assert.Equal(Encoding.UTF8.GetBytes("\uFEFF" + Caller.Replace("Refunds.Input", "Refunds.__Trulic5Input")), File.ReadAllBytes(Host));
        Assert.Equal(Source, File.ReadAllText(Rules));
        Assert.Equal("accepted", File.ReadAllText(baseline));
        Assert.Equal(4, Directory.GetFileSystemEntries(_root).Length);
    }

    [Theory]
    [InlineData("Rules.trulic")]
    [InlineData("Host.cs")]
    [InlineData("Other.cs")]
    [InlineData("trulic.json")]
    public void AChangedInputStopsEveryEdit(string change)
    {
        var other = Path.Combine(_root, "Other.cs");
        File.WriteAllText(other, "class C { object Read() => new global::Shop.Refunds.InputWireForm(); }");
        var token = Token(Run(0));
        File.AppendAllText(Path.Combine(_root, change), " ");
        var before = Directory.GetFiles(_root).ToDictionary(p => p, File.ReadAllBytes);
        Assert.Equal("Migration stopped. Preview expired. Preview the upgrade again.", Run(1, "--apply", token));
        foreach (var pair in before) Assert.Equal(pair.Value, File.ReadAllBytes(pair.Key));
    }

    [Fact]
    public void NeitherAnUnrelatedTypeNorAnExplicitCastNeedsAnEdit()
    {
        File.WriteAllText(Host, """
            using Shop.Refunds;
            _ = new InputWireForm();
            Days days = (Days)30L;
            string literal = "new Shop.Refunds.InputWireForm()";
            class InputWireForm {}
            """);
        Assert.Equal($"{Header}\nNo safe edits. No files changed.\n{Footer}", Run(0));
    }

    [Fact]
    public void AConditionalTypeInAnotherFileCanShadowAnUnqualifiedName()
    {
        File.WriteAllText(Host, "using Shop.Refunds;\n_ = new InputWireForm();");
        File.WriteAllText(Path.Combine(_root, "Conditional.cs"), "#if CUSTOM\nclass InputWireForm {}\n#endif");
        Assert.Equal($"{Header}\nReview Host.cs:2:9: check the reference to InputWireForm manually.\nRelated Rules.trulic:11:1: Shop.Refunds.Input\nNo safe edits. No files changed.\n{Footer}", Run(0));
    }

    [Fact]
    public void UncheckedAliasHasNoRejectionToHandle()
    {
        File.WriteAllText(Rules, "module Shop.Refunds\ntype Id: Integer");
        File.WriteAllText(Host, "using Shop.Refunds;\nId id = 1L;");
        Assert.Equal($"{Header}\nReview Host.cs:2:9: 0.4 implicitly converted this value to Shop.Refunds.Id. Review the intended type and use an explicit conversion.\nRelated Rules.trulic:2:1: Shop.Refunds.Id\nNo safe edits. No files changed.\n{Footer}", Run(0));
    }

    [Fact]
    public void NoGuessAboutAnUnresolvedName()
    {
        File.WriteAllText(Host, "_ = new InputWireForm();");
        Assert.Equal($"{Header}\nReview Host.cs:1:9: check the reference to InputWireForm manually.\nNo safe edits. No files changed.\n{Footer}", Run(0));
    }

    [Fact]
    public void ShowComparisonsUpdatesAndChecksOnABaseAlias()
    {
        File.WriteAllText(Rules, Source + "\ntype Trial: Days");
        File.WriteAllText(Host, """
            using Shop.Refunds;
            class Caller {
                bool Eq(Days d) => d == -1L;
                Trial Raw() => -1L;
                void Update(Days d, (long, int) values) {
                    d += 15L;
                    d++;
                    (Days a, int b) = values;
                }
                async Task<Days> Load() { return 5L; }
            }
            """);
        const string report = """
            Review Host.cs:3:29: 0.4 implicitly converted this value to Shop.Refunds.Days. In 0.5 the comparison uses base values and skips this conversion. Check the intended behavior.
            Review Host.cs:4:20: 0.4 implicitly converted this value to Shop.Refunds.Trial. Check each alias in the chain. A cast can throw.
            Review Host.cs:6:9: 0.4 implicitly converted this value to Shop.Refunds.Days. Handle rejection with Create or cast a trusted value.
            Review Host.cs:7:9: 0.4 implicitly converted this value to Shop.Refunds.Days. Handle rejection with Create or cast a trusted value.
            Review Host.cs:8:10: 0.4 implicitly converted this value to Shop.Refunds.Days. Handle rejection with Create or cast a trusted value.
            Review Host.cs:10:11: unresolved C# names can hide calls. Check imports and dependencies in the host build.
            Related Rules.trulic:2:1: Shop.Refunds.Days
            Related Rules.trulic:9:10: Shop.Refunds.Days
            Related Rules.trulic:12:1: Shop.Refunds.Trial
            Related Rules.trulic:12:13: Shop.Refunds.Days
            """;
        Assert.Equal($"{Header}\n{report}\nNo safe edits. No files changed.\n{Footer}", Run(0));
    }

    [Fact]
    public void ReportTupleAndNullableEntriesAndDistinguishComparisons()
    {
        File.WriteAllText(Host, """
            using Shop.Refunds;
            class Caller {
                bool Eq(Days d) => d == (-1L);
                bool Pair(Days d) => (d, 1) == ((-1L, 1));
                (Days, Days) Convert((long, long) v) => v;
                void Update(Days? d) { d++; }
                (Days, Days)? N((long, long) v) => v;
                (Days, Days)? Lit() => (1L, 2L);
            }
            """);
        const string report = """
            Review Host.cs:3:29: 0.4 implicitly converted this value to Shop.Refunds.Days. In 0.5 the comparison uses base values and skips this conversion. Check the intended behavior.
            Review Host.cs:4:38: 0.4 implicitly converted this value to Shop.Refunds.Days. In 0.5 the comparison uses base values and skips this conversion. Check the intended behavior.
            Review Host.cs:5:45: 0.4 implicitly converted Item1 to Shop.Refunds.Days. Handle rejection with Create or cast a trusted value.
            Review Host.cs:5:45: 0.4 implicitly converted Item2 to Shop.Refunds.Days. Handle rejection with Create or cast a trusted value.
            Review Host.cs:6:28: 0.4 implicitly converted this value to Shop.Refunds.Days. Handle rejection with Create or cast a trusted value.
            Review Host.cs:7:40: 0.4 implicitly converted Item1 to Shop.Refunds.Days. Handle rejection with Create or cast a trusted value.
            Review Host.cs:7:40: 0.4 implicitly converted Item2 to Shop.Refunds.Days. Handle rejection with Create or cast a trusted value.
            Review Host.cs:8:29: 0.4 implicitly converted this value to Shop.Refunds.Days. Handle rejection with Create or cast a trusted value.
            Review Host.cs:8:33: 0.4 implicitly converted this value to Shop.Refunds.Days. Handle rejection with Create or cast a trusted value.
            Related Rules.trulic:2:1: Shop.Refunds.Days
            Related Rules.trulic:9:10: Shop.Refunds.Days
            """;
        Assert.Equal($"{Header}\n{report}\nNo safe edits. No files changed.\n{Footer}", Run(0));
    }

    [Fact]
    public void OnlyValidComparisonsCanSkipAliasEntry()
    {
        File.WriteAllText(Rules, Source + "\ntype Name: String");
        File.WriteAllText(Host, """
            using Shop.Refunds;
            class Caller {
                bool Less(Name n) => n < "M";
                bool Up(Days d) => (d += 1L) == 5L;
            }
            """);
        const string report = """
            Review Host.cs:3:30: 0.4 implicitly converted this value to Shop.Refunds.Name. Review the intended type and use an explicit conversion.
            Review Host.cs:4:25: 0.4 implicitly converted this value to Shop.Refunds.Days. Handle rejection with Create or cast a trusted value.
            Review Host.cs:4:37: 0.4 implicitly converted this value to Shop.Refunds.Days. Handle rejection with Create or cast a trusted value.
            Related Rules.trulic:2:1: Shop.Refunds.Days
            Related Rules.trulic:9:10: Shop.Refunds.Days
            Related Rules.trulic:12:1: Shop.Refunds.Name
            """;
        Assert.Equal($"{Header}\n{report}\nNo safe edits. No files changed.\n{Footer}", Run(0));
    }

    [Theory]
    [InlineData("bool Any(Days[] xs) => xs.Any(d => d == -1L);", 31)]
    [InlineData("int Many(IReadOnlyList<Days> xs) => xs.Count(d => d == -1L);", 44)]
    public void WarnWhenAnImplicitImportCanHideAnAliasComparison(string method, int column)
    {
        File.WriteAllText(Host, $$"""
            using Shop.Refunds;
            using System.Collections.Generic;
            class Caller {
                {{method}}
            }
            """);
        Assert.Equal($"{Header}\nReview Host.cs:4:{column}: unresolved C# names can hide calls. Check imports and dependencies in the host build.\nNo safe edits. No files changed.\n{Footer}", Run(0));
    }

    [Fact]
    public void NameAnUnreadableInput()
    {
        File.WriteAllBytes(Host, [0xff]);
        Assert.Equal("Migration stopped. Host.cs is not valid UTF-8.", Run(1));
    }

    [Theory]
    [InlineData("0.5", "0.4")]
    [InlineData("0.4", "0.6")]
    [InlineData("", "0.5")]
    public void OnlyTheSupportedStepCanIssueAPreview(string from, string to)
    {
        var result = CheckCommandTests.RunIn(_root, "migrate", "--from", from, "--to", to);
        Assert.Equal(1, result.Exit);
        Assert.Equal("Unsupported migration. Use --from 0.4 --to 0.5.", result.Output.TrimEnd());
        Assert.Equal(Caller, File.ReadAllText(Host));
    }
}
