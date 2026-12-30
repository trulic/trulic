using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Trulic.Cli.Commands;
using Trulic.Compiler.Docs;
using Trulic.Testing;
using Trulic.Verification;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary><c>trulic compare</c> (#1889): the evidence that a new build lost against an old one.</summary>
[Collection("CliConsole")]
public sealed partial class CompareCommandTests : IDisposable
{
    private const string Rates = """
        module Shipping.Rates

        const Limit: Integer = 20

        type Weight: Integer
          check value >= 0 rejects Negative

          verify "a weight" {
            (0) == 0
            (-1) rejects Weight.Negative
          }

        pure IsHeavy(kg: Weight): Boolean {
          return kg > Limit

          verify "the limit" {
            (20) == false
            (21) == true
          }
        }

        /// What a parcel costs.
        pure Fee(kg: Weight): Integer {
          return kg > 20 ? 12 : 5

          verify "rates" {
            (20) == 5
            (21) == 12
          }

          verify "price" forall (kg) {
            (kg) == (kg <= 20 ? 5 : 12)
          }

          verify "light parcels" forall (kg) where !IsHeavy(kg) {
            (kg) == 5
          }
        }

        """;

    private const string PriceLaw = """
          verify "price" forall (kg) {
            (kg) == (kg <= 20 ? 5 : 12)
          }


        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public CompareCommandTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Docs(string build) => Path.Combine(_root, build, "docs", "generated", "docs.json");

    private void Compile(string build, int exit, params (string Name, string Text)[] files)
    {
        var directory = Path.Combine(_root, build);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "trulic.json"), """{ "docs": { "formats": ["json", "markdown"] } }""");
        foreach (var (name, text) in files)
            File.WriteAllText(Path.Combine(directory, name), text);
        var (actual, output) = CliCommandHarness.RunIn<CompileCommand>(directory, "compile", "--no-explore");
        Assert.True(exit == actual, output);
    }

    private (int Exit, string Output) Compare(string old = "old", string now = "new")
    {
        var (exit, output) = CliCommandHarness.RunIn<CompareCommand>(_root, "compare",
            Path.GetRelativePath(_root, Docs(old)), Path.GetRelativePath(_root, Docs(now)));
        return (exit, Regex.Replace(output.ReplaceLineEndings("\n"), "source [0-9a-f]{12}", "source <digest>").Replace($"Trulic {TrulicVersion.Current}", "<this Trulic>", StringComparison.Ordinal));
    }

    /// <summary>The report without the two builds and without the links.</summary>
    private (int Exit, string Output) Findings(string old = "old", string now = "new")
    {
        var (exit, output) = Compare(old, now);
        return (exit, string.Join("\n", output.TrimEnd().Split('\n').Skip(2).Where(line => line.Trim().Length != 0 && !line.StartsWith("    old: ", StringComparison.Ordinal)
            && !line.StartsWith("    new: ", StringComparison.Ordinal))));
    }

    private static string Edited(string source, params (string Old, string New)[] edits)
    {
        foreach (var (old, now) in edits)
        {
            Assert.Contains(old, source, StringComparison.Ordinal);
            source = source.Replace(old, now, StringComparison.Ordinal);
        }
        return source;
    }

    private void Edit(string build, Action<JsonNode> edit)
    {
        var docs = JsonNode.Parse(File.ReadAllText(Docs(build)))!;
        edit(docs);
        File.WriteAllText(Docs(build), docs.ToJsonString());
    }

    /// <summary>The report of #1886: a threshold moves to an imported function, and Z3 cannot follow the call.</summary>
    [Fact]
    public void ALawThatIsNoLongerProven_IsShownWithBothResultsAndBothPlaces()
    {
        var threshold = ("return kg > 20 ?", "return kg > Standard() ?");
        Compile("old", 0, ("rates.trulic", Rates));
        Compile("new", 0, ("rates.trulic", Edited(Rates, ("module Shipping.Rates\n", "module Shipping.Rates\n\nimport Shipping.Limits\n"), threshold)),
            ("limits.trulic", """
                module Shipping.Limits

                pure Standard(): Integer {
                  return 20

                  verify "the standard" {
                    () == 20
                  }
                }

                """));

        var (exit, output) = Compare();

        Assert.Equal("""
            Old: old/docs/generated/docs.json, source <digest>, <this Trulic>
            New: new/docs/generated/docs.json, source <digest>, <this Trulic>

            Lost evidence (2)

              Shipping.Rates.Fee "price" forall (kg: Weight): (kg) == (kg <= 20 ? 5 : 12)
                Proven before, sampled on 200 inputs now. Held on 200 sampled case(s); Z3 refused to prove it: call to `Standard` reaches a function whose body is not visible in this module.
                The rule of Fee changed too.
                old: old/docs/generated/Shipping.Rates.md#/functions/Fee/forall/1  line 31
                new: new/docs/generated/Shipping.Rates.md#/functions/Fee/forall/1  line 33

              Shipping.Rates.Fee "light parcels" forall (kg: Weight) where !IsHeavy(kg): (kg) == 5
                Proven before, sampled on 27 inputs now. Held on 27 sampled case(s); Z3 refused to prove it: call to `Standard` reaches a function whose body is not visible in this module.
                The rule of Fee changed too.
                old: old/docs/generated/Shipping.Rates.md#/functions/Fee/forall/2  line 35
                new: new/docs/generated/Shipping.Rates.md#/functions/Fee/forall/2  line 37

            Rules that changed: Shipping.Rates.Fee
            2 lost, 0 changed, 0 unmatched. 6 claims kept their evidence, and 1 is new.

            """.ReplaceLineEndings("\n"), output);
        Assert.Equal(1, exit);
    }

    public static TheoryData<string, string, int, string> Changes => new()
    {
        { "the layout and the documentation", Edited(Rates, ("return kg > 20 ? 12 : 5", "  return   kg > 20 ? 12 : 5"), ("What a parcel costs.", "The price of a parcel.")), 0, """
            0 lost, 0 changed, 0 unmatched. 8 claims kept their evidence, and 0 are new.
            """ },
        { "the order and the labels", Edited(Rates, ("    (20) == 5\n    (21) == 12\n", "    (21) == 12\n    (20) == 5\n"), ("\"rates\"", "\"both rates\""), ("\"price\"", "\"the price\"")), 0, """
            0 lost, 0 changed, 0 unmatched. 8 claims kept their evidence, and 0 are new.
            """ },
        { "a law that is gone", Edited(Rates, (PriceLaw, "")), 1, """
            Lost evidence (1)
              Shipping.Rates.Fee
                1 law of the old build is not in the new one:
                  "price" forall (kg: Weight): (kg) == (kg <= 20 ? 5 : 12)   (proven)
            1 lost, 0 changed, 0 unmatched. 7 claims kept their evidence, and 0 are new.
            """ },
        { "a law with a new condition", Edited(Rates, ("forall (kg) {", "forall (kg) where kg < 1000 {")), 1, """
            Lost evidence (1)
              Shipping.Rates.Fee "price" forall (kg: Weight): (kg) == (kg <= 20 ? 5 : 12)
                The law is proven in both builds.
                Now limited to kg < 1000.
            1 lost, 0 changed, 0 unmatched. 7 claims kept their evidence, and 0 are new.
            """ },
        { "a type with a new check", Edited(Rates, ("  check value >= 0 rejects Negative\n", "  check value >= 0 rejects Negative\n  check value <= 1000 rejects TooMuch\n"),
            ("(-1) rejects Weight.Negative", "(-1) rejects Weight.Negative\n    (1000) == 1000\n    (1001) rejects Weight.TooMuch")), 1, """
            Lost evidence (1)
              Shipping.Rates.Weight accepts fewer values
                New check: value <= 1000
                These laws are about the remaining values only: Shipping.Rates.Fee "price", Shipping.Rates.Fee "light parcels".
            1 lost, 0 changed, 0 unmatched. 6 claims kept their evidence, and 2 are new.
            """ },
        { "a constant below a condition", Edited(Rates, ("Integer = 20", "Integer = 15"), ("(20) == false\n    (21) == true", "(15) == false\n    (16) == true\n    (20) == true")), 1, """
            Changed behavior (1)
              Shipping.Rates.IsHeavy "the limit": (20) == false
                Now: == true
            Unmatched claims (2)
              Shipping.Rates.IsHeavy
                1 example of the old build is not in the new one:
                  "the limit": (21) == true   (verified)
                The new build has 2 other examples:
                  "the limit": (15) == false   (verified)
                  "the limit": (16) == true   (verified)
              Shipping.Rates.Fee "light parcels" forall (kg: Weight) where !IsHeavy(kg): (kg) == 5
                The law is proven in both builds.
                The condition depends on Shipping.Rates.Limit, which changed.
            Values that changed: Shipping.Rates.Limit
            0 lost, 1 changed, 2 unmatched. 5 claims kept their evidence, and 2 are new.
            """ },
        { "another result", Edited(Rates, ("? 12 : 5", "? 14 : 5"), ("(21) == 12", "(21) == 14"), ("5 : 12", "5 : 14")), 0, """
            Changed behavior (2)
              Shipping.Rates.Fee "rates": (21) == 12
                Now: == 14
                The rule of Fee changed too.
              Shipping.Rates.Fee "price" forall (kg: Weight): (kg) == (kg <= 20 ? 5 : 12)
                Now: == (kg <= 20 ? 5 : 14)
                The rule of Fee changed too.
            Rules that changed: Shipping.Rates.Fee
            0 lost, 2 changed, 0 unmatched. 6 claims kept their evidence, and 0 are new.
            """ },
        { "a value that is no longer refused", Edited(Rates, ("  check value >= 0 rejects Negative\n", "  check value >= -1 rejects Negative\n"), ("(-1) rejects Weight.Negative", "(-1) == -1\n    (-2) rejects Weight.Negative")), 1, """
            Changed behavior (1)
              Shipping.Rates.Weight "a weight": -1 rejects Weight.Negative
                Now: == -1
            Unmatched claims (1)
              Shipping.Rates.Weight accepts other values
                New check: value >= -1
                Gone: check value >= 0
                These laws are about the values of the new build: Shipping.Rates.Fee "price", Shipping.Rates.Fee "light parcels".
            0 lost, 1 changed, 1 unmatched. 5 claims kept their evidence, and 1 is new.
            """ },
        { "an example that is gone", Edited(Rates, ("    (21) == 12\n", "")), 1, """
            Lost evidence (2)
              Shipping.Rates.Fee
                1 example of the old build is not in the new one:
                  "rates": (21) == 12   (verified)
              Shipping.Rates.Fee
                1 outcome of the rule has no example: line 24. Before, each outcome had one.
            2 lost, 0 changed, 0 unmatched. 7 claims kept their evidence, and 0 are new.
            """ },
        { "an example of another input", Edited(Rates, ("    (20) == 5\n", "    (3) == 5\n")), 1, """
            Unmatched claims (1)
              Shipping.Rates.Fee
                1 example of the old build is not in the new one:
                  "rates": (20) == 5   (verified)
                The new build has 1 other example:
                  "rates": (3) == 5   (verified)
            0 lost, 0 changed, 1 unmatched. 7 claims kept their evidence, and 1 is new.
            """ },
        { "a function with another name", Edited(Rates, ("pure Fee", "pure Price")), 1, """
            Unmatched claims (1)
              Shipping.Rates.Fee is not in the new build
                Shipping.Rates.Fee had 2 examples and 2 laws. Shipping.Rates.Price now makes the same claims.
            0 lost, 0 changed, 1 unmatched. 4 claims kept their evidence, and 4 are new.
            """ },
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public void AChangeOfTheSource_IsReportedInItsGroup(string change, string source, int exit, string expected)
    {
        Assert.NotEmpty(change);
        Compile("old", 0, ("rates.trulic", Rates));
        Compile("new", 0, ("rates.trulic", source));

        var (actual, output) = Findings();

        Assert.Equal(expected.ReplaceLineEndings("\n"), output);
        Assert.Equal(exit, actual);
    }

    [Fact]
    public void ARuleThatBeginsToUseHostCode_IsReported()
    {
        const string Rule = """
            module Shipping.Labels

            import Shipping.Carrier

            pure Label(kg: Integer): Integer rejects ExternFault {
              return Rounded(kg)

              verify "a label" {
                (1) == 1
              }
            }

            """;
        (string, string)[] carrier =
        [
            ("Carrier.cs", """
                namespace Shipping.Carrier;

                public static partial class CarrierFunctions
                {
                    private static partial long Rounded__Impl(long kg) => kg;
                }
                """),
            ("carrier.trulic", "extern module Shipping.Carrier impl \"Carrier.cs\"\n\npublic extern Rounded(kg: Integer): Integer\n  because \"the carrier rounds in the same way\"\n"),
        ];
        Compile("old", 0, [("labels.trulic", Edited(Rule, (" rejects ExternFault", ""), ("Rounded(kg)", "kg"))), .. carrier]);
        Compile("new", 0, [("labels.trulic", Rule), .. carrier]);

        var (exit, output) = Findings();

        Assert.Equal("""
            Lost evidence (1)
              Shipping.Labels.Label
                The evidence now relies on Shipping.Carrier.Rounded, which host code supplies.
                The carrier rounds in the same way.
            Rules that changed: Shipping.Labels.Label
            1 lost, 0 changed, 0 unmatched. 1 claim kept its evidence, and 0 are new.
            """.ReplaceLineEndings("\n"), output);
        Assert.Equal(1, exit);
    }

    [Theory]
    [InlineData("", "0 are")]
    [InlineData("verify \"home\" { Shut(Home { Door: Status.Open }, 1) is { Door: Status.Closed } }", "1 is")]
    public void SharedGraphStillReportsALostMutationWhenAnotherRecordUsesIt(string row, string added)
    {
        const string source = """
            module Doors
            union Status {
              Open
              Closed
              transitions {
                Shut(n: Integer) {
                  Open => Closed when n > 0
                  Open => unchanged
                }
                verify "close" {
                  Shut(Open, 1) == Closed
                  Shut(Open, 0) == Open
                }
              }
            }
            shape Office {
              Door: Status
              transitions on Door { }
            }
            """;
        Compile("old", 0, ("Door.trulic", source));
        Compile("new", 0, ("Door.trulic", source + $"\nshape Home {{\n Door: Status\n transitions on Door {{ {row} }}\n}}"));

        // The unresolved count stays at one, but the mutation that lost its verdict changes.
        Unresolved("old", "Open => Closed when n > 0 -> Open => Open when n > 0");
        Unresolved("new", "> -> >=");
        Assert.Equal((1, $"""
            Lost evidence (1)
              Doors.Status.Shut
                The mutation > -> >= was caught, and is now unresolved.
            1 lost, 0 changed, 0 unmatched. 2 claims kept their evidence, and {added} new.
            """.ReplaceLineEndings("\n")), Findings());

        void Unresolved(string build, string edit) => Edit(build, docs =>
            docs["modules"]![0]!["outcomeOwners"]!.AsArray().Single(owner => (string?)owner!["target"] == "Doors.Status.Shut")!
                ["evidence"]!["variants"]!.AsArray().Single(variant => (string?)variant!["edit"] == edit)!["verdict"] = "Indistinguishable");
    }

    [Fact]
    public void AMutationThatIsNoLongerDecided_IsReported()
    {
        Compile("old", 0, ("rates.trulic", Rates));
        Compile("new", 0, ("rates.trulic", Rates));
        Verdict("new", "Indistinguishable");

        Assert.Equal((1, """
            Lost evidence (1)
              Shipping.Rates.Fee
                The mutation > -> >= was caught, and is now unresolved.
            1 lost, 0 changed, 0 unmatched. 8 claims kept their evidence, and 0 are new.
            """.ReplaceLineEndings("\n")), Findings());

        // An earlier Trulic counted agreement on samples as equivalence. That decided nothing.
        Verdict("old", "EquivalentSampled");
        Assert.Equal((0, """
            Note: The old build counted 1 mutation as equivalent after samples agreed. That is not a proof, so nothing is lost where the new build leaves it unresolved.
            0 lost, 0 changed, 0 unmatched. 8 claims kept their evidence, and 0 are new.
            """.ReplaceLineEndings("\n")), Findings());

        void Verdict(string build, string verdict) => Edit(build, docs => docs["modules"]!.AsArray().SelectMany(module => module!["outcomeOwners"]!.AsArray())
            .Single(owner => (string?)owner!["target"] == "Shipping.Rates.Fee")!["evidence"]!["variants"]![0]!["verdict"] = verdict);
    }

    /// <summary>Trulic 0.4 wrote its assembly version, 1.0.0.0, and no settings.</summary>
    [Fact]
    public void AFileOfAnEarlierTrulic_IsComparedWithoutItsReleaseAndSettings()
    {
        Compile("old", 0, ("rates.trulic", Rates));
        Compile("new", 0, ("rates.trulic", Rates));
        Edit("old", docs =>
        {
            docs["version"] = "0.64";
            docs["revision"]!["toolchain"] = "1.0.0.0";
            docs["revision"]!.AsObject().Remove("settings");
        });

        Assert.Equal((0, """
            Old: old/docs/generated/docs.json, source <digest>, an earlier version of Trulic
            New: new/docs/generated/docs.json, source <digest>, <this Trulic>

            Note: The old file does not state the settings of its build.
            0 lost, 0 changed, 0 unmatched. 8 claims kept their evidence, and 0 are new.

            """.ReplaceLineEndings("\n")), Compare());
    }

    [Theory]
    [InlineData("later", "A later Trulic wrote the file: it has the format 9.0, and this Trulic reads formats up to <format>.")]
    [InlineData("failed", "The build that wrote the file failed: 1 module(s) failed to compile.")]
    [InlineData("unrun", "The file has no evidence, because the build that wrote it ran no claims.")]
    [InlineData("empty", "The file has no evidence, because the build that wrote it ran no claims.")]
    [InlineData("other", "The file is not a docs.json of Trulic.")]
    [InlineData("text", "The file is not JSON.")]
    public void AFileWithoutUsableEvidence_IsRefused(string kind, string reason)
    {
        Compile("old", 0, ("rates.trulic", Rates));
        Compile("new", kind == "failed" ? 1 : 0, ("rates.trulic", kind == "failed" ? Edited(Rates, ("kg: Weight): Boolean", "kg: Wieght): Boolean")) : Rates));
        switch (kind)
        {
            case "later": Edit("new", docs => docs["version"] = "9.0"); break;
            case "unrun": Edit("new", docs => docs["revision"]!.AsObject().Remove("evidenceRevision")); break;
            case "empty": Edit("new", docs => docs["modules"] = new JsonArray()); break;
            case "other": File.WriteAllText(Docs("new"), "{}"); break;
            case "text": File.WriteAllText(Docs("new"), "docs"); break;
        }

        var (exit, output) = CliCommandHarness.RunIn<CompareCommand>(_root, "compare", "old/docs/generated/docs.json", "new/docs/generated/docs.json");

        Assert.Equal($"Error: new/docs/generated/docs.json: {reason.Replace("<format>", DocSystem.ArtifactVersion, StringComparison.Ordinal)}", output.ReplaceLineEndings(" ").Trim());
        Assert.Equal(1, exit);
    }
}
