namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The silence half of <c>TRULIC2130</c> (#1088): a call with one reading.
/// Each program is analysis-clean, and its emitted C# compiles and runs its
/// verify rows, so the reading analysis accepts is the one that runs.
/// <c>ColorColorCallTests</c> holds the fire half.
/// </summary>
public sealed class ColorColorCallE2ETests
{
    [Fact]
    public void ACallWithOneReading_RunsThatReading()
    {
        BuiltInHeadE2ETests.AssertEveryRowPasses(6, """
            module Test.Color

            union Tier {
              Basic
              Gold(N: Integer)
            }

            pure Gold(t: Tier, n: Integer): Integer
              verify "the function" {
                (Tier.Basic, 2) == 3
              }
            {
              return n + 1;
            }

            pure FromHex(b: Bytes, s: String): Integer
              verify "the function" {
                (Bytes.Empty, "a") == 7
              }
            {
              return 7;
            }

            pure Static(Bytes: Bytes): Integer
              verify "no function takes the value first: the constructor" {
                (Bytes.Empty) == 2
              }
            {
              return Bytes.FromString("ab").length;
            }

            pure NotColorColor(Blobby: Bytes): Integer
              verify "a value that is not Color Color: the function" {
                (Bytes.Empty) == 7
              }
            {
              return Blobby.FromHex("00ff");
            }

            pure Bare(Bytes: Bytes): Integer
              verify "the bare call: the function" {
                (Bytes.Empty) == 7
              }
            {
              return FromHex(Bytes, "00ff");
            }

            pure BareVariant(Tier: Tier): Integer
              verify "the bare call over a union: the function" {
                (Tier.Basic) == 5
              }
            {
              return Gold(Tier, 4);
            }
            """);
    }

    /// <summary>
    /// A function of the member's name whose first parameter takes another
    /// type does not answer the call, so the constructor does (D-B1: this was
    /// a false TRULIC2123).
    /// </summary>
    [Fact]
    public void AFunctionThatDoesNotTakeTheValue_LeavesTheConstructor()
    {
        BuiltInHeadE2ETests.AssertEveryRowPasses(2, """
            module Test.Color

            pure FromHex(s: String): Integer
              verify "the function" {
                ("a") == 1
              }
            {
              return 1;
            }

            pure Static(Bytes: Bytes): Integer
              verify "the constructor" {
                (Bytes.Empty) == 2
              }
            {
              return Bytes.FromHex("00ff").length;
            }
            """);
    }

    /// <summary>
    /// One member of each static kind (constructor, value, variant) beside a
    /// function of its name whose first parameter takes another type: the
    /// static reading runs. <c>ColorColorCallTests.OneReadingAcrossThePopulation_IsSilent</c>
    /// holds the whole population at analysis.
    /// </summary>
    [Fact]
    public void AFunctionOfAnotherFirstType_LeavesEachStaticKind()
    {
        BuiltInHeadE2ETests.AssertEveryRowPasses(8, """
            module Test.Color

            union Tier {
              Basic
              Gold(N: String)
            }

            pure Of(s: String): Integer
              verify "the function" { ("a") == 1 }
            {
              return 1;
            }

            pure Empty(s: String): Integer
              verify "the function" { ("a") == 2 }
            {
              return 2;
            }

            pure Gold(s: String): Integer
              verify "the function" { ("a") == 3 }
            {
              return 3;
            }

            pure Days(s: String): Integer
              verify "the function" { ("a") == 4 }
            {
              return 4;
            }

            pure UseOf(Zone: Zone): String
              verify "the constructor" { (Zone.Utc) == "UTC" }
            {
              return Zone.Of("UTC").text;
            }

            pure UseDays(CalendarDuration: CalendarDuration): CalendarDuration
              verify "the constructor" { (CalendarDuration.Days(1)) == CalendarDuration.Days(2) }
            {
              return CalendarDuration.Days(2);
            }

            pure UseEmpty(Bytes: Bytes): Bytes
              verify "the value" { (Bytes.FromHex("00ff")) == Bytes.FromHex("") }
            {
              return Bytes.Empty;
            }

            pure UseGold(Tier: Tier): Tier
              verify "the variant" { (Tier.Basic) == Tier.Gold("a") }
            {
              return Tier.Gold("a");
            }
            """);
    }

    /// <summary>
    /// A value that is not Color Color, of a type with a static member of the
    /// called name, beside a function that takes it first: UFCS runs.
    /// </summary>
    [Fact]
    public void AValueThatIsNotColorColor_CallsTheFunction()
    {
        BuiltInHeadE2ETests.AssertEveryRowPasses(4, """
            module Test.Color

            union Tier {
              Basic
              Gold(N: String)
            }

            pure Of(v: Zone, s: String): String
              verify "the function" { (Zone.Utc, "a") == "a" }
            {
              return s;
            }

            pure Gold(t: Tier, s: String): String
              verify "the function" { (Tier.Basic, "b") == "b" }
            {
              return s;
            }

            pure UseOf(Home: Zone): String
              verify "UFCS" { (Zone.Utc) == "x" }
            {
              return Home.Of("x");
            }

            pure UseGold(Rank: Tier): String
              verify "UFCS" { (Tier.Basic) == "y" }
            {
              return Rank.Gold("y");
            }
            """);
    }

    /// <summary>
    /// A value whose type wraps the union it is named like reads a variant of
    /// that union, as a value of the union's own type does (#1127): in a value,
    /// in a call to a variant with a payload, in a callback and in a pattern,
    /// and through an alias over the wrapper or in its type argument.
    /// C# reads the name as the value, so the union lowers to its global name.
    /// </summary>
    [Fact]
    public void AValueThatWrapsItsUnion_ReadsTheVariant()
    {
        BuiltInHeadE2ETests.AssertEveryRowPasses(10, """
            module Test.Wrap

            union Status {
              Draft
              Ready(Level: Integer)
            }

            type MaybeStatus: Option<Status>

            pure InAlias(Status: MaybeStatus): Status
              verify "an alias over a wrapper" {
                (MaybeStatus(None)) == Status.Ready(2)
              }
            {
              return Status.Ready(2);
            }

            pure InAliasArgument(Status: List<MaybeStatus>): Status
              verify "an alias in a type argument" {
                ([]) == Status.Draft
              }
            {
              return Status.Draft;
            }

            pure InOption(Status: Option<Status>): Boolean
              verify "a value" {
                (Some(Status.Draft)) == true
                (None) == false
              }
            {
              return Status == Some(Status.Draft);
            }

            pure InOptionCall(Status: Option<Status>): Boolean
              verify "a variant with a payload" {
                (Some(Status.Ready(2))) == true
                (Some(Status.Draft)) == false
              }
            {
              return Status == Some(Status.Ready(2));
            }

            pure InList(Status: List<Status>): Integer
              verify "a callback" {
                ([Status.Draft, Status.Ready(2)]) == 1
              }
            {
              return Status.count(s => s == Status.Ready(2));
            }

            pure InPattern(Status: Option<Status>): Integer
              verify "a pattern" {
                (Some(Status.Ready(3))) == 3
                (Some(Status.Draft)) == 0
                (None) == -1
              }
            {
              return match Status {
                Some(Status.Ready(n)) => n
                Some(Status.Draft) => 0
                _ => -1
              };
            }
            """);
    }
}
