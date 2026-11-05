using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A claim's proof assumes the checks of the aliases its inputs and their
/// fields are, each read as the declaration it binds where it is written
/// (nominal typing, #1241): an alias the claim's module declares under the
/// same name is never assumed in its place (#1276, the proof-side finding of
/// the review's pass 4). Each case runs the whole pipeline. The failing
/// claims hold only over the values the wrong alias admits, so assuming it
/// reads Verified; the holding claims need the right alias's check, so
/// dropping it reads Failed.
/// </summary>
public sealed class AliasResolutionProofTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-alias-scope-").FullName;

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    private VerifyRun Run(params string[] sources)
    {
        var paths = sources.Select((source, i) =>
        {
            var path = Path.Combine(_dir, $"M{i}.trulic");
            File.WriteAllText(path, source);
            return path;
        }).ToArray();
        return VerifyRunner.RunFiles(paths);
    }

    /// <summary>The claim's row and every error of the run, whole.</summary>
    private static string Answer(VerifyRun run, string claim) => string.Join("\n",
        run.Results.Where(r => r.EntryName == claim).Select(r => $"{r.EntryName} {r.State} {r.Message}")
            .Concat(run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Code} {d.Location.Line}: {d.Message}")));

    /// <summary>The TRULIC3005 a failed or refused claim leaves (#302): it
    /// credits no outcome, so the side no row takes is owed.</summary>
    private static string Owed(int line, string outcome) =>
        $"\nTRULIC3005 {line}: Level: {outcome} (line {line}) is reached by no verify row. "
        + "The verifier could not name inputs a row can write that reach it, so no row is suggested";

    private const string Library = """
        module Test.Lib

        error E {
          Bad
        }

        type Qty: Integer
          check value >= 0 rejects E.Bad
          verify "q" {
            (-1) rejects E.Bad
            (0) == 0
          }

        type Stock: Qty

        shape Bag {
          Quantity: Qty
        }
        """;

    private const string LocalQty = """
        error F {
          Small
        }

        type Qty: Integer
          check value >= 100 rejects F.Small
          verify "q" {
            (1) rejects F.Small
            (100) == 100
          }
        """;

    [Fact]
    public void RetypedClaimOverAnImportedRecord_DoesNotReencodeItsForeignCheck()
    {
        var run = Run("""
            module Test.Lib

            error E { Bad }

            pure IsSmall(n: Integer): Boolean
              verify "zero" {
                (0) == true
                (-1) == false
              }
            {
              return n >= 0;
            }

            shape Bag {
              Quantity: Integer

              check IsSmall(Quantity) rejects E.Bad
            }

            pure Construct(n: Integer): Integer
              rejects E.Bad
              verify "bag boundaries" {
                (-1) rejects E.Bad
                (0) == 0
              }
            {
              let bag = Bag { Quantity: n };
              return n;
            }
            """, """
            module Test.App

            import Test.Lib { Bag }

            pure One(q: Bag): Integer
              verify "concrete" {
                (Bag { Quantity: 1 }) == 1
              }
              verify "always one" forall (q) {
                (q) == 1
              }
            {
              return 1;
            }
            """);

        Assert.Equal("forall_One_always_one Verified ", Answer(run, "forall_One_always_one"));
    }

    private string StockClaim(string claim, string row, string body) => Answer(Run(Library, $$"""
        module Test.App

        import Test.Lib { Stock }

        {{LocalQty}}

        pure Level(s: Stock): Integer
          verify "row" {
            {{row}}
          }
          verify "{{claim}}" forall (s: Stock) {
            {{body}}
          }
        {
          if (s >= 100) {
            return 1;
          }
          return s;
        }
        """), "forall_Level_" + claim.Replace(' ', '_'));

    private string BagClaim(string claim, string row, string body) => Answer(Run(Library, $$"""
        module Test.App

        import Test.Lib { Bag }

        {{LocalQty}}

        pure Level(b: Bag): Integer
          verify "row" {
            {{row}}
          }
          verify "{{claim}}" forall (b: Bag) {
            {{body}}
          }
        {
          if (b.Quantity >= 100) {
            return 1;
          }
          return b.Quantity;
        }
        """), "forall_Level_" + claim.Replace(' ', '_'));

    [Fact]
    public void ClaimOverAnAliasWhoseBaseALocalAliasIsNamedLike_AssumesTheLibrarysCheck_AndFails()
    {
        Assert.Equal(
            "forall_Level_every_stock_is_a_hundred_or_more Failed assertion row 1 (line 21) is falsifiable — counter-example: s = 0\n"
            + "TRULIC3005 24: Level: the false side of `if (s >= 100)` (line 24) is reached by no verify row. "
            + "The inputs (s = 0) reach it: `trulic compile fix` adds the row `(0) == ___`, and the expected value is yours to state",
            StockClaim("every stock is a hundred or more", "(100) == 1", "(s) == 1"));
    }

    [Fact]
    public void ClaimOverAnAliasWhoseBaseALocalAliasIsNamedLike_HoldsWhereTheLibrarysCheckSuffices()
    {
        Assert.Equal(
            "forall_Level_every_stock_levels_at_zero_or_more Verified ",
            StockClaim("every stock levels at zero or more", "(100) == 1", "(s) >= 0"));
    }

    [Fact]
    public void ClaimOverAFieldWhoseAliasALocalAliasIsNamedLike_AssumesTheLibrarysCheck_AndFails()
    {
        Assert.Equal(
            "forall_Level_every_bag_holds_a_hundred_or_more Failed assertion row 1 (line 21) is falsifiable — counter-example: b = Bag { Quantity: 0 }"
            + Owed(24, "the false side of `if (b.Quantity >= 100)`"),
            BagClaim("every bag holds a hundred or more", "(Bag { Quantity: 100 }) == 1", "(b) == 1"));
    }

    [Fact]
    public void ClaimOverAFieldWhoseAliasALocalAliasIsNamedLike_HoldsWhereTheLibrarysCheckSuffices()
    {
        Assert.Equal(
            "forall_Level_every_bag_levels_at_zero_or_more Verified ",
            BagClaim("every bag levels at zero or more", "(Bag { Quantity: 100 }) == 1", "(b) >= 0"));
    }

    [Theory]
    [InlineData("s", "Stock", "s", "100", "Stock")]
    [InlineData("b", "Bag", "b.Quantity", "Bag { Quantity: 100 }", "Bag.Quantity")]
    public void ClaimOverAnAliasWhoseCheckCallsTheLibrarysFunction_DoesNotReadThisModulesFunction(
        string name, string type, string read, string hundred, string subject)
    {
        // Read here, the library's `Least` would be this module's `Least`.
        var answer = Answer(Run("""
            module Test.Lib

            error E {
              Bad
            }

            pure Least(n: Integer): Integer
              verify "zero" {
                (1) == 0
              }
            {
              return 0;
            }

            type Qty: Integer
              check value >= Least(0) rejects E.Bad
              verify "q" {
                (-1) rejects E.Bad
                (0) == 0
              }

            type Stock: Qty

            shape Bag {
              Quantity: Qty
            }
            """, $$"""
            module Test.App

            import Test.Lib { {{type}} }

            pure Least(n: Integer): Integer
              verify "hundred" {
                (1) == 100
              }
            {
              return 100;
            }

            pure Level({{name}}: {{type}}): Integer
              verify "hundred" {
                ({{hundred}}) == 1
              }
              verify "every input is a hundred or more" forall ({{name}}: {{type}}) {
                ({{name}}) == 1
              }
            {
              if ({{read}} >= 100) {
                return 1;
              }
              return 0;
            }
            """), "forall_Level_every_input_is_a_hundred_or_more");
        // The call is refused where it is encoded (main's #1286 reading of
        // a check another module makes), as no function of this module.
        _ = subject;
        var reason = "encoder could not translate construct: call to `Least` is not encoded by the SMT expression encoder: "
            + "a check of another module makes it, and this module's `Least` is not that function";
        Assert.Equal(
            $"forall_Level_every_input_is_a_hundred_or_more Unverified {reason}\n"
            + $"TRULIC3007 17: Forall claim 'every input is a hundred or more' on `Test.App.Level` undischarged: {reason}"
            + Owed(21, $"the false side of `if ({read} >= 100)`"),
            answer);
    }

    /// <summary>A claim over the library's <c>Box</c>, whose <c>Inner</c> is
    /// the library's <c>Bag</c>. With <paramref name="localBag"/> this module
    /// declares a <c>Bag</c> of its own, whose <c>Quantity</c> is a hundred or
    /// more; without, it imports the library's.</summary>
    private string BoxClaim(bool localBag, string claim, string body) => Answer(Run(Library + """


        shape Box {
          Inner: Bag
        }
        """, $$"""
        module Test.App

        import Test.Lib { {{(localBag ? "Box" : "Box, Bag")}} }

        {{LocalQty}}

        {{(localBag ? "shape Bag {\n  Quantity: Qty\n}" : "")}}

        pure Level(x: Box): Integer
          verify "hundred" {
            (Box { Inner: Test.Lib.Bag { Quantity: 100 } }) == 1
          }
          verify "{{claim}}" forall (x: Box) {
            {{body}}
          }
        {
          if (x.Inner.Quantity >= 100) {
            return 1;
          }
          return x.Inner.Quantity;
        }
        """), "forall_Level_" + claim.Replace(' ', '_'));

    [Fact]
    public void ClaimOverARecordWhoseFieldsRecordALocalRecordIsNamedLike_RefusesTheRead()
    {
        // Read by name, `x.Inner.Quantity` would be this module's `Bag`'s.
        // The read is the library's (the field index keyed by identity,
        // #1286), so the claim is answered, and false: the library's `Bag`
        // admits values below a hundred.
        Assert.Equal(
            "forall_Level_every_box_holds_a_hundred_or_more Failed counter-example at case 22: x = Box { Inner: Bag { Quantity: 30 } }"
            + Owed(28, "the false side of `if (x.Inner.Quantity >= 100)`"),
            BoxClaim(localBag: true, "every box holds a hundred or more", "(x) == 1"));
    }

    [Fact]
    public void ClaimOverARecordWhoseFieldsRecordThisModuleImports_AssumesTheLibrarysCheck()
    {
        Assert.Equal(
            "forall_Level_every_box_levels_at_zero_or_more Verified ",
            BoxClaim(localBag: false, "every box levels at zero or more", "(x) >= 0"));
        Assert.Equal(
            "forall_Level_every_box_holds_a_hundred_or_more Failed assertion row 1 (line 23) is falsifiable — counter-example: x = Box { Inner: Bag { Quantity: 0 } }"
            + Owed(26, "the false side of `if (x.Inner.Quantity >= 100)`"),
            BoxClaim(localBag: false, "every box holds a hundred or more", "(x) == 1"));
    }

    /// <summary>Review Q2b's system as a claim: the library's <c>Bag</c>
    /// checks its <c>Quantity</c> is zero or more, this module's own
    /// <c>Bag</c>, alike field for field, that it is a hundred or more.</summary>
    private string CheckedBoxClaim(string claim, string body) => Answer(Run("""
        module Test.Lib

        error E {
          Bad
        }

        shape Bag {
          Quantity: Integer

          check Quantity >= 0 rejects E.Bad
        }

        shape Box {
          Inner: Bag
        }
        pure Construct(n: Integer): Integer rejects E.Bad
          verify "library bag" {
            (-1) rejects E.Bad
            (0) == 0
          }
        { let bag = Bag { Quantity: n }; return n; }
        """, $$"""
        module Test.App

        import Test.Lib { Box }

        error F {
          Small
        }

        shape Bag {
          Quantity: Integer

          check Quantity >= 100 rejects F.Small
        }

        pure Level(x: Box): Integer
          verify "hundred" {
            (Box { Inner: Test.Lib.Bag { Quantity: 100 } }) == 1
          }
          verify "{{claim}}" forall (x: Box) {
            {{body}}
          }
        {
          if (x.Inner.Quantity >= 100) {
            return 1;
          }
          return x.Inner.Quantity;
        }
        pure Construct(n: Integer): Integer rejects F.Small
          verify "local bag" {
            (99) rejects F.Small
            (100) == 100
          }
        { let bag = Bag { Quantity: n }; return n; }
        """), "forall_Level_" + claim.Replace(' ', '_'));

    [Fact]
    public void ClaimOverARecordWhoseFieldsRecordALocalRecordAlikeIsNamedLike_DoesNotAssumeTheLocalRecordsCheck()
    {
        // The fields read alike, so the read is not refused; this module's
        // `Bag` check, assumed by name, would read Verified.
        Assert.Equal(
            "forall_Level_every_box_holds_a_hundred_or_more Failed assertion row 1 (line 20) is falsifiable — counter-example: x = Box { Inner: Test.Lib.Bag { Quantity: 0 } }"
            + Owed(23, "the false side of `if (x.Inner.Quantity >= 100)`"),
            CheckedBoxClaim("every box holds a hundred or more", "(x) == 1"));
    }

    // ----------------------------------------------------------------------
    // Review pass 6: an input over a library record (B9, C1, C1b), entity
    // identity (B10, B1), and a union payload's alias (B11, C3).
    // ----------------------------------------------------------------------

    /// <summary>Review C1's library: <c>Crate</c> is an alias over its
    /// <c>Box</c>, whose <c>Quantity</c> is the library's <c>Qty</c>, zero or
    /// more; <c>Ev</c>'s <c>Add</c> carries one too. <c>Zero</c> builds a
    /// crate holding <paramref name="held"/>.</summary>
    private static string CrateLibrary(int held) => $$"""
        module Test.Lib

        error E {
          Bad
        }

        type Qty: Integer
          check value >= 0 rejects E.Bad
          verify "q" {
            (-1) rejects E.Bad
            (0) == 0
          }

        shape Box {
          Quantity: Qty
        }

        type Crate: Box

        union Ev {
          Add(N: Qty)
          Clear
        }

        pure Zero(n: Integer): Crate
          verify "z" {
            (1) == Box { Quantity: {{held}} }
          }
        {
          return Box { Quantity: {{held}} };
        }
        """;

    private const string CrateReason =
        "encoder could not translate construct: `Crate` is `Test.Lib`'s `Box`, and `Box` here names `Test.App`'s";

    private const string CrateRefusal =
        "forall_Level_always_one Unverified " + CrateReason + "\n"
        + "TRULIC3007 24: Forall claim 'always one' on `Test.App.Level` undischarged: " + CrateReason;

    /// <summary>Review C1 and C1b: a claim over a <c>Crate</c>, beside this
    /// module's own <c>Box</c>, whose <c>Quantity</c> is a hundred or more.
    /// The row reads the library's crate holding <paramref name="held"/>;
    /// without <paramref name="localBox"/> this module declares no <c>Box</c>.</summary>
    private string CrateClaim(int held, int rowAnswer, bool localBox = true) => Answer(Run(CrateLibrary(held), $$"""
        module Test.App

        import Test.Lib { Crate, Zero }

        error F {
          Small
        }

        type Big: Integer
          check value >= 100 rejects F.Small
          verify "b" {
            (1) rejects F.Small
            (100) == 100
          }

        {{(localBox ? "shape Box {\n  Quantity: Big\n}" : "")}}

        pure Level(c: Crate): Integer
          verify "row" {
            (Zero(1)) == {{rowAnswer}}
          }
          verify "always one" forall (c: Crate) {
            (c) == 1
          }
        {
          if (c.Quantity >= 100) {
            return 1;
          }
          return 0;
        }
        """), "forall_Level_always_one");

    [Fact]
    public void ClaimOverAnAliasOverALibraryRecordALocalRecordIsNamedLike_Refuses()
    {
        // C1: read by name, `c.Quantity` would be this module's `Box`'s, a
        // hundred or more, and the false claim would read Verified.
        Assert.Equal(
            CrateRefusal + Owed(28, "then branch of `if (c.Quantity >= 100)`"),
            CrateClaim(held: 0, rowAnswer: 0));
    }

    [Fact]
    public void ClaimOverAnAliasOverALibraryRecordNoLocalRecordIsNamedLike_IsNotRefused()
    {
        Assert.Equal(
            "forall_Level_always_one Failed assertion row 1 (line 23) is falsifiable — counter-example: c = Box { Quantity: 0 }"
            + Owed(26, "then branch of `if (c.Quantity >= 100)`"),
            CrateClaim(held: 0, rowAnswer: 0, localBox: false));
    }

    [Fact]
    public void ClaimOverAnAliasOverALibraryRecordALocalRecordIsNamedLike_ReportsNoLiveCodeDead()
    {
        // C1b: no row takes the else side, and the library builds a crate
        // that does, so it is live.
        Assert.Equal(
            CrateRefusal + Owed(28, "the false side of `if (c.Quantity >= 100)`"),
            CrateClaim(held: 200, rowAnswer: 1));
    }

    /// <summary>Review B1: the library's <c>Bag</c> is identified by its
    /// <c>Id</c>; this module's <c>Bag</c>, alike field for field, by
    /// <paramref name="identity"/>.</summary>
    private string SameBagClaim(string identity) => Answer(Run("""
        module Test.Lib

        entity Bag(Id) {
          Id: Integer
          Code: Integer
        }

        shape Box {
          Inner: Bag
        }

        pure MakeBox(id: Integer, code: Integer): Box
          verify "m" {
            (1, 2) == Box { Inner: Bag { Id: 1, Code: 2 } }
          }
        {
          return Box { Inner: Bag { Id: id, Code: code } };
        }
        """, $$"""
        module Test.App

        import Test.Lib { Box, MakeBox }

        entity Bag({{identity}}) {
          Id: Integer
          Code: Integer
        }

        pure Same(x: Box, y: Box): Boolean
          verify "row" {
            (MakeBox(1, 2), MakeBox(1, 2)) == true
            (MakeBox(1, 2), MakeBox(3, 2)) == false
          }
          verify "same code is the same bag" forall (x: Box, y: Box) where x.Inner.Code == y.Inner.Code {
            (x, y) == true
          }
        {
          return x.Inner == y.Inner;
        }
        """), "forall_Same_same_code_is_the_same_bag");

    [Fact]
    public void ClaimOverARecordWhoseFieldsEntityALocalEntityOfAnotherIdentityIsNamedLike_Refuses()
    {
        // B1: read by name, `x.Inner == y.Inner` would compare `Code`, and
        // the claim would read Verified. It compares the library's `Id`.
        Assert.Equal(
            "forall_Same_same_code_is_the_same_bag Failed counter-example at case 71: "
            + "x = Box { Inner: Bag { Id: 931, Code: 1 } }, y = Box { Inner: Bag { Id: -117, Code: 1 } }",
            SameBagClaim("Code"));
    }

    [Fact]
    public void ClaimOverARecordWhoseFieldsEntityALocalEntityOfTheSameIdentityIsNamedLike_Fails()
    {
        // B1c: the same identity reads alike, and the claim is false.
        Assert.Equal(
            "forall_Same_same_code_is_the_same_bag Failed counter-example at case 71: "
            + "x = Box { Inner: Bag { Id: 931, Code: 1 } }, y = Box { Inner: Bag { Id: -117, Code: 1 } }",
            SameBagClaim("Id"));
    }

    /// <summary>Review C3: a claim over the library's <c>Ev</c>, whose
    /// <c>Add</c> carries the library's <c>Qty</c>, beside this module's own
    /// <c>Qty</c>, a hundred or more.</summary>
    private string EventClaim(string claim, string body, string added) => Answer(Run(CrateLibrary(0), $$"""
        module Test.App

        import Test.Lib { Ev }

        {{LocalQty}}

        pure Level(e: Ev): Integer
          verify "row" {
            (Ev.Clear) == 1
          }
          verify "{{claim}}" forall (e: Ev) {
            {{body}}
          }
        {
          return match e {
            Add(n) => {{added}}
            Clear => 1
          };
        }
        """), "forall_Level_" + claim.Replace(' ', '_'));

    [Fact]
    public void ClaimOverALibraryUnionWhosePayloadsAliasALocalAliasIsNamedLike_AssumesTheLibrarysCheck_AndFails()
    {
        // C3: read by name, `n` would be a hundred or more, the else side
        // dead and the false claim Verified.
        Assert.Equal(
            "forall_Level_always_one Failed assertion row 1 (line 21) is falsifiable — counter-example: e = Add { N: 0 }"
            + Owed(25, "arm `Add(n) => if (n >= 100) { 1 } else { 0 }`")
            + Owed(25, "else branch of `if (n >= 100)`")
            + Owed(25, "then branch of `if (n >= 100)`"),
            EventClaim("always one", "(e) == 1", "if (n >= 100) { 1 } else { 0 }"));
    }

    [Fact]
    public void ClaimOverALibraryUnionWhosePayloadsAliasALocalAliasIsNamedLike_HoldsWhereTheLibrarysCheckSuffices()
    {
        Assert.Equal("forall_Level_never_negative Verified ", EventClaim("never negative", "(e) >= 0", "n"));
    }
}
