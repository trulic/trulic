namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The silence half of <c>TRULIC2129</c> (#1088): a call with one reading.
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
}
