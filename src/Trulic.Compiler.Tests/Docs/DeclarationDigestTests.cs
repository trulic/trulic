using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Docs;

/// <summary><c>codeDigest</c> tells <c>trulic compare</c> which code changed between two builds, also where a page leaves the
/// code out (ADR-0111).</summary>
public sealed class DeclarationDigestTests
{
    private const string Rates = """
        module Probe.Rates

        const Limit: Integer = 1000

        type Weight: Integer
          check value <= Limit rejects TooMuch

          verify "weights" {
            (1000) == 1000
            (1001) rejects Weight.TooMuch
          }

        shape Parcel {
          Weight: Weight
          Zone: String

          example Light {
            Weight: 1
            Zone: "A"
          }
        }

        pure Base(zone: String): Integer {
          if (zone == "A") {
            return 5
          }
          if (zone == "B") {
            return 7
          }
          return 9

          verify "zones" {
            ("A") == 5
            ("B") == 7
            ("C") == 9
          }
        }

        pure Fee(parcel: Parcel): Integer {
          return Base(parcel.Zone) + Base(Parcel { Weight: 1, Zone: "A" }.Zone) + [1, 2].Length

          verify "a fee" {
            (Parcel { Weight: 1, Zone: "A" }) == 12
          }
        }
        """;

    private static Dictionary<string, string?> Digests(string source)
    {
        var parsed = TrulicParser.Parse(source);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([parsed]).Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        return DocSystemBuilder.Build([parsed]).System.Modules.Single().DeclarationLinks.ToDictionary(link => link.Target.Name, link => link.CodeDigest);
    }

    private static string[] Changed(string source, params (string Old, string New)[] edits)
    {
        var edited = edits.Aggregate(source, (text, edit) =>
        {
            Assert.Contains(edit.Old, text, StringComparison.Ordinal);
            return text.Replace(edit.Old, edit.New, StringComparison.Ordinal);
        });
        var (before, after) = (Digests(source), Digests(edited));
        Assert.Equal(before.Keys, after.Keys);
        return [.. before.Where(each => after[each.Key] != each.Value).Select(each => each.Key).Order()];
    }

    [Fact]
    public void AChange_ReachesEachDeclarationThatUsesIt()
    {
        Assert.Equal(["Fee", "Limit", "Parcel", "Weight"], Changed(Rates, ("Integer = 1000", "Integer = 999"), ("(1000) == 1000", "(999) == 999"), ("(1001)", "(1000)")));
        Assert.Equal(["Base", "Fee"], Changed(Rates, ("return 9", "return 8"), ("(\"C\") == 9", "(\"C\") == 8")));
        Assert.Equal(["Fee"], Changed(Rates, ("[1, 2]", "[1 - 2]"), ("== 12", "== 11")));
    }

    [Fact]
    public void LayoutDocumentationAndClaims_ChangeNoDigest() => Assert.Empty(Changed(Rates,
        ("    Weight: 1\n    Zone", "    Weight: 2\n    Zone"),
        ("const Limit: Integer = 1000", "/// The heaviest parcel.\nconst Limit: Integer =\n  1_000"),
        ("Base(Parcel { Weight: 1, Zone: \"A\" }.Zone)", "Base(Parcel {\n    Weight: 1\n    Zone: \"A\"\n  }.Zone)"),
        ("pure Base", "// A comment.\nprivate pure Base"),
        ("    (\"A\") == 5\n", "    (\"A\") == 5\n    (\"D\") == 9\n"),
        ("verify \"zones\"", "verify \"each zone\"")));

    /// <summary>Two releases compare their digests, so the digest of the same code must stay the same.</summary>
    [Fact]
    public void AnotherRelease_GivesTheSameDigest() => Assert.Equal(new Dictionary<string, string?>
    {
        ["Limit"] = "c30d5284a0f1709bc9baf92b6031e4adc02f2be31666cefeeb987f4ec134dcdf",
        ["Weight"] = "8b4a5bf4d23c5d4e90186bbf4026e5add2f53680d38612c198743b42496c1da2",
        ["Parcel"] = "790eb25a9bdf3a22081896c15aa600151c516688e8a4a707556ce64290fdc67d",
        ["Base"] = "75803e45ff8cd6735c90bd106dd11e54cc302e205ab43a8f08d8eab0c6a6ec28",
        ["Fee"] = "053ea9d3d4726acd555bb21f65a8647bcd39b98d1e5d0e8df9279fccf9218c2b",
    }, Digests(Rates));

    /// <summary>A reader could try values against the digest of code whose other parts the page shows.</summary>
    [Fact]
    public void CodeWithAProtectedValue_HasNoDigest_AndAChangeToItDoesNotShow()
    {
        const string Keys = """
            module Probe.Keys

            tag Secret redacts

            @Secret
            const Pin: Integer = 9137

            const Limit: Integer = 5

            @Secret
            pure Score(n: Integer): Integer {
              return n > 4711 ? 2 : 1

              verify "scores" {
                (4712) == 2
                (4711) == 1
              }
            }

            pure Rating(n: Integer): Integer {
              return Score(n) + Limit

              verify "ratings" {
                (4712) == 7
                (4711) == 6
              }
            }
            """;
        Assert.Equal(["Pin", "Score"], Digests(Keys).Where(each => each.Value is null).Select(each => each.Key).Order());
        Assert.Empty(Changed(Keys, ("9137", "9138"), ("4711", "4710"), ("4712", "4711")));
        Assert.Equal(["Limit", "Rating"], Changed(Keys, ("= 5", "= 6"), ("== 7", "== 8"), ("== 6", "== 7")));
    }
}
