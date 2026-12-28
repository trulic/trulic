using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Docs;

/// <summary><c>code</c> tells <c>trulic compare</c> which code changed between two builds and what uses it, also where a page
/// leaves the code out (ADR-0111).</summary>
public sealed class DeclarationCodeTests
{
    private const string Rates = """
        module Probe.Rates

        const Limit: Integer = 1000

        type Weight: Integer
          check "limit" value <= Limit rejects TooMuch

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
            (Parcel.Light) == 12
          }
        }
        """;

    private const string Orders = """
        module Probe.Orders

        import Probe.Rates

        error OrderError {
          Unpaid
        }

        union Stage {
          Draft
          Paid(Day: Date)
          Sent
        }

        entity Order {
          Id: String
          Fee: Integer
          Status: Stage

          example Fresh {
            Id: "o-1"
            Fee: 5
            Status: Draft
          }

          transitions on Status {
            init Draft

            Pay(day: Date): Draft => Paid(day)
              check "covered" Fee >= Base("A") rejects OrderError.Unpaid

            Send: Paid => Sent

            verify "pay" {
              Pay(Order.Fresh, "2026-01-02") is { Fee: 5 }
              Pay(Order.Fresh with { Fee: 4 }, "2026-01-02") rejects Unpaid
              Send(Order.Fresh with { Status: Stage.Paid("2026-01-02") }) is { Status: Stage.Sent }
            }
          }
        }
        """;

    private static Dictionary<string, DocCode> Code(params string[] sources)
    {
        ParsedModule[] parsed = [.. sources.Select(source => TrulicParser.Parse(source))];
        Assert.DoesNotContain(SemanticAnalyzer.Analyze(parsed).Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        return DocSystemBuilder.Build(parsed).System.Code.ToDictionary(code => code.Name["Probe.".Length..]);
    }

    private static string[] Changed(string[] sources, params (string Old, string New)[] edits)
    {
        var edited = sources.ToArray();
        foreach (var (old, @new) in edits)
        {
            Assert.Contains(edited, text => text.Contains(old, StringComparison.Ordinal));
            edited = [.. edited.Select(text => text.Replace(old, @new, StringComparison.Ordinal))];
        }
        var (before, after) = (Code(sources), Code(edited));
        Assert.Equal(before.Keys, after.Keys);
        return [.. before.Where(each => after[each.Key].Digest != each.Value.Digest).Select(each => each.Key)];
    }

    [Fact]
    public void EachDeclaration_NamesWhatItsCodeUses() => Assert.Equal("""
        Orders.Order [entity] uses Orders.Stage
        Orders.Order.Fresh [example] uses Orders.Stage; signature Orders.Order
        Orders.Order.Pay [transition] uses Orders.Order.transitions, Orders.OrderError, Orders.Stage, Rates.Base; signature Orders.Order
        Orders.Order.Send [transition] uses Orders.Order.transitions, Orders.Stage; signature Orders.Order
        Orders.Order.transitions [transitions]; signature Orders.Order
        Orders.OrderError [error]
        Orders.Stage [union]
        Rates.Base [function]
        Rates.Fee [function] uses Rates.Base, Rates.Parcel, Rates.Weight; signature Rates.Parcel
        Rates.Limit [const]
        Rates.Parcel [shape] uses Rates.Weight
        Rates.Parcel.Light [example] uses Rates.Weight; signature Rates.Parcel
        Rates.Weight [alias] uses Rates.Limit
        """, string.Join("\n", Code(Rates, Orders).Select(each =>
            $"{each.Key} [{each.Value.Kind}]{Listed(" uses ", each.Value.Uses)}{Listed("; signature ", each.Value.Signature)}")));

    private static string Listed(string lead, IReadOnlyList<string> names) =>
        names.Count == 0 ? "" : lead + string.Join(", ", names.Select(name => name["Probe.".Length..]));

    [Fact]
    public void AChange_ChangesTheDigestOfItsOwnDeclarationOnly()
    {
        Assert.Equal(["Rates.Limit"], Changed([Rates], ("Integer = 1000", "Integer = 999"), ("(1000) == 1000", "(999) == 999"), ("(1001)", "(1000)")));
        Assert.Equal(["Rates.Base"], Changed([Rates], ("return 9", "return 8"), ("(\"C\") == 9", "(\"C\") == 8")));
        Assert.Equal(["Rates.Fee"], Changed([Rates], ("[1, 2]", "[1 - 2]"), ("== 12", "== 11")));
        Assert.Equal(["Rates.Parcel.Light"], Changed([Rates], ("    Weight: 1\n", "    Weight: 2\n")));
        Assert.Equal(["Orders.Order.Pay"], Changed([Rates, Orders], ("Fee >= Base", "Fee > Base"), ("Pay(Order.Fresh, \"2026-01-02\") is { Fee: 5 }", "Pay(Order.Fresh with { Fee: 6 }, \"2026-01-02\") is { Fee: 6 }")));
        Assert.Equal(["Orders.Order.transitions"], Changed([Rates, Orders], ("init Draft\n", "init Sent\n")));
    }

    [Fact]
    public void LayoutDocumentationLabelsTagsAndClaims_ChangeNoDigest() => Assert.Empty(Changed([Rates],
        ("module Probe.Rates\n", "module Probe.Rates\n\ntag Internal\n"),
        ("const Limit: Integer = 1000", "/// The heaviest parcel.\nconst Limit: Integer =\n  1_000"),
        ("\"limit\"", "\"heaviest\""),
        ("  Zone: String\n", "  @Internal\n  Zone: String\n"),
        ("Base(Parcel { Weight: 1, Zone: \"A\" }.Zone)", "Base(Parcel {\n    Weight: 1\n    Zone: \"A\"\n  }.Zone)"),
        ("pure Base", "// A comment.\nprivate pure Base"),
        ("    (\"A\") == 5\n", "    (\"A\") == 5\n    (\"D\") == 9\n"),
        ("verify \"zones\"", "verify \"each zone\"")));

    /// <summary>Two releases compare their digests, so the digest of the same code must stay the same.</summary>
    [Fact]
    public void AnotherRelease_GivesTheSameDigest() => Assert.Equal(new Dictionary<string, string?>
    {
        ["Orders.Order"] = "8a507e9c0ac0989d8f80576c7212300fbd6e58352d4708d93cd0918934f2c620",
        ["Orders.Order.Fresh"] = "d1da05c79a1189b09b8d711a25910195b63f775d5a4ffd347fbb36b0a1fddc15",
        ["Orders.Order.Pay"] = "edfd20e452d16fd6e76bd4432a62bdb0670be72e501c0d7e283ea7b2f8b312de",
        ["Orders.Order.Send"] = "ffaf5c85f32f0fb97ed1dcbf3c6f88e3a65569b767576d2cba248efb10e7ad39",
        ["Orders.Order.transitions"] = "9d9608d2c9b57928949b88d21ce2b3eb5be6631027c713d85feae8f464ddf148",
        ["Orders.OrderError"] = "bafee547fd8f483eaed87f1843198478a8175f62ce5bdf5c5d6bf058dfd08be9",
        ["Orders.Stage"] = "3af1d309bc8f161c7aa17aebd9a9d06632942c371199792561829c40d3b9d175",
        ["Rates.Base"] = "92d2a8ea2503129d85193f93a44120f3753738cd436b25e79ad191a4854c0d42",
        ["Rates.Fee"] = "52e854e701569a44f2f813fe161dc09cacbaf8c26e313b2bb472cee1414c9602",
        ["Rates.Limit"] = "e28dc7f3fcee3ce752fe4f2af06e0d57461f69816a013205992e4394b78dffd7",
        ["Rates.Parcel"] = "70baba33cba47ee1289b63e32d879d1cbead9c51f951620d724f296b27ad2501",
        ["Rates.Parcel.Light"] = "f5b4a61801d68e613ef488cc736ff1ae6035cfd25e16a6b67a1033bc2ae09442",
        ["Rates.Weight"] = "2c8cac14ecd9c3673097f5e8b4239e551b6a9ff9d1115ecda7f5ea192eface3c",
    }, Code(Rates, Orders).ToDictionary(each => each.Key, each => each.Value.Digest));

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

            pure Rank(n: Integer): Integer {
              return n > Pin ? 2 : 1

              verify "ranks" {
                (Pin) == 1
                (Pin + 1) == 2
              }
            }

            // A protected value decides the results, and the code names no such value.
            pure Fee(n: Integer): Integer {
              return Rank(n) == 2 ? 30 : 10

              verify "fees" {
                (0) == 10
                (10000) == 30
              }
            }
            """;
        Assert.Equal(["Keys.Pin", "Keys.Rank", "Keys.Score"], Code(Keys).Where(each => each.Value.Digest is null).Select(each => each.Key));
        Assert.Empty(Changed([Keys], ("9137", "9138"), ("4711", "4710"), ("4712", "4711")));
        Assert.Equal(["Keys.Fee"], Changed([Keys], ("? 30 : 10", "? 40 : 10"), ("== 30", "== 40")));
        Assert.Equal(["Keys.Limit"], Changed([Keys], ("= 5", "= 6"), ("== 7", "== 8"), ("== 6", "== 7")));
        Assert.Equal(["Probe.Keys.Limit", "Probe.Keys.Score"], Code(Keys)["Keys.Rating"].Uses);
    }
}
