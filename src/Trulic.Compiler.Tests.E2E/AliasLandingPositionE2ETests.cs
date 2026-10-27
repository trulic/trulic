using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Runtime;
using Xunit;
using static Trulic.Compiler.Tests.E2E.AliasLandingE2ETests;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The landing position is a discriminator of the emitted code (#751): each
/// position the emitter lands a value at (a <c>let</c>, a <c>return</c>, an
/// argument, a record field, a <c>with</c>, a variant payload, a list element
/// and an explicit <c>WireId(i)</c> call) is crossed with a clause that
/// carries the rejection, no clause, and a lambda, whose landing keeps its
/// throw. A lambda body is an expression, so <c>let</c> and <c>return</c>
/// have no lambda cell. A landing in a function's own <c>check</c> rejects on
/// the clause as one in the body does. The handling form over an alias whose
/// checks name several owners answers each owner's kind.
/// </summary>
public class AliasLandingPositionE2ETests
{
    private const string PositionSource = """
        module Al.Positions

        type WireId: Integer
          check value >= 0 rejects OutOfRange("a wire id is not negative")

        shape Cable {
          Id: WireId
        }

        union Slot {
          Empty
          Held(Id: WireId)
        }

        pure Use(w: WireId): Integer
          verify "use" {
            (WireId(1)) == 1
          }
        {
          return w.Value;
        }

        pure UseAll(ws: List<WireId>): Integer
          verify "use all" {
            ([WireId(1)]) == 1
          }
        {
          return ws.count(w => w.Value > 0);
        }

        pure LetCarried(i: Integer): Integer
          rejects WireId.OutOfRange
          verify "carried" {
            (1) == 1
            (-1) rejects WireId.OutOfRange
          }
        {
          let w: WireId = i;
          return w.Value;
        }

        pure LetThrown(i: Integer): Integer
          verify "thrown" {
            (1) == 1
          }
        {
          let w: WireId = i;
          return w.Value;
        }

        pure ReturnCarried(i: Integer): WireId
          rejects WireId.OutOfRange
          verify "carried" {
            (1) == 1
            (-1) rejects WireId.OutOfRange
          }
        {
          return i;
        }

        pure ReturnThrown(i: Integer): WireId
          verify "thrown" {
            (1) == 1
          }
        {
          return i;
        }

        pure ArgumentCarried(i: Integer): Integer
          rejects WireId.OutOfRange
          verify "carried" {
            (1) == 1
            (-1) rejects WireId.OutOfRange
          }
        {
          return Use(i);
        }

        pure ArgumentThrown(i: Integer): Integer
          verify "thrown" {
            (1) == 1
          }
        {
          return Use(i);
        }

        pure FieldCarried(i: Integer): Cable
          rejects WireId.OutOfRange
          verify "carried" {
            (1) == Cable { Id: WireId(1) }
            (-1) rejects WireId.OutOfRange
          }
        {
          return Cable { Id: i };
        }

        pure FieldThrown(i: Integer): Cable
          verify "thrown" {
            (1) == Cable { Id: WireId(1) }
          }
        {
          return Cable { Id: i };
        }

        pure WithCarried(i: Integer): Cable
          rejects WireId.OutOfRange
          verify "carried" {
            (1) == Cable { Id: WireId(1) }
            (-1) rejects WireId.OutOfRange
          }
        {
          return Cable { Id: WireId(0) } with { Id: i };
        }

        pure WithThrown(i: Integer): Cable
          verify "thrown" {
            (1) == Cable { Id: WireId(1) }
          }
        {
          return Cable { Id: WireId(0) } with { Id: i };
        }

        pure PayloadCarried(i: Integer): Slot
          rejects WireId.OutOfRange
          verify "carried" {
            (1) == Slot.Held(WireId(1))
            (-1) rejects WireId.OutOfRange
          }
        {
          return Slot.Held(i);
        }

        pure PayloadThrown(i: Integer): Slot
          verify "thrown" {
            (1) == Slot.Held(WireId(1))
          }
        {
          return Slot.Held(i);
        }

        pure ListCarried(i: Integer): List<WireId>
          rejects WireId.OutOfRange
          verify "carried" {
            (1) == [WireId(1)]
            (-1) rejects WireId.OutOfRange
          }
        {
          return [i];
        }

        pure ListThrown(i: Integer): List<WireId>
          verify "thrown" {
            (1) == [WireId(1)]
          }
        {
          return [i];
        }

        pure CallCarried(i: Integer): Integer
          rejects WireId.OutOfRange
          verify "carried" {
            (1) == 1
            (-1) rejects WireId.OutOfRange
          }
        {
          return WireId(i).Value;
        }

        pure CallThrown(i: Integer): Integer
          verify "thrown" {
            (1) == 1
          }
        {
          return WireId(i).Value;
        }

        pure ArgumentInLambda(i: Integer): List<Integer>
          rejects WireId.OutOfRange
          verify "in a lambda" {
            (1) == [1]
            (7) rejects WireId.OutOfRange
          }
        {
          if (i == 7) {
            reject WireId.OutOfRange;
          }
          return [i].map(x => Use(x));
        }

        pure FieldInLambda(i: Integer): List<Cable>
          rejects WireId.OutOfRange
          verify "in a lambda" {
            (1) == [Cable { Id: WireId(1) }]
            (7) rejects WireId.OutOfRange
          }
        {
          if (i == 7) {
            reject WireId.OutOfRange;
          }
          return [i].map(x => Cable { Id: x });
        }

        pure WithInLambda(i: Integer): List<Cable>
          rejects WireId.OutOfRange
          verify "in a lambda" {
            (1) == [Cable { Id: WireId(1) }]
            (7) rejects WireId.OutOfRange
          }
        {
          if (i == 7) {
            reject WireId.OutOfRange;
          }
          return [i].map(x => Cable { Id: WireId(0) } with { Id: x });
        }

        pure PayloadInLambda(i: Integer): List<Slot>
          rejects WireId.OutOfRange
          verify "in a lambda" {
            (1) == [Slot.Held(WireId(1))]
            (7) rejects WireId.OutOfRange
          }
        {
          if (i == 7) {
            reject WireId.OutOfRange;
          }
          return [i].map(x => Slot.Held(x));
        }

        pure ListInLambda(i: Integer): List<Integer>
          rejects WireId.OutOfRange
          verify "in a lambda" {
            (1) == [1]
            (7) rejects WireId.OutOfRange
          }
        {
          if (i == 7) {
            reject WireId.OutOfRange;
          }
          return [i].map(x => UseAll([x]));
        }

        pure CallInLambda(i: Integer): List<Integer>
          rejects WireId.OutOfRange
          verify "in a lambda" {
            (1) == [1]
            (7) rejects WireId.OutOfRange
          }
        {
          if (i == 7) {
            reject WireId.OutOfRange;
          }
          return [i].map(x => WireId(x).Value);
        }
        """;

    private const string CheckSource = """
        module Al.CheckLanding

        type WireId: Integer
          check value >= 0 rejects OutOfRange("a wire id is not negative")
          check value < 1000 rejects TooBig("a wire id is under a thousand")

        pure Use(w: WireId): Integer
          verify "use" {
            (WireId(1)) == 1
          }
        {
          return w.Value;
        }

        pure P(i: Integer): Integer
          rejects WireId.OutOfRange | WireId.TooBig
          check Use(i) < 100 rejects WireId.TooBig
          verify "p" {
            (1) == 1
            (500) rejects WireId.TooBig
            (-1) rejects WireId.OutOfRange
          }
        {
          let w: WireId = i;
          return w.Value;
        }

        pure Unclaimed(i: Integer): Integer
          rejects WireId.TooBig
          check Use(i) < 100 rejects WireId.TooBig
          verify "unclaimed" {
            (1) == 1
            (500) rejects WireId.TooBig
          }
        {
          return i;
        }
        """;

    private const string MixedSource = """
        module Al.MixedHandling

        error MathError {
          Overflow
          DivideByZero
        }

        type WireId: Integer
          check value >= 0 rejects OutOfRange("a wire id is not negative")
          check value < 10 rejects MathError.Overflow

        pure Qualified(i: Integer): Integer
          verify "qualified" {
            (5) == 5
            (-1) == -100
            (20) == -200
          }
        {
          return match WireId(i) {
            WireId.OutOfRange => -100
            MathError.Overflow => -200
            w => w.Value
          };
        }

        pure Bare(i: Integer): Integer
          verify "bare" {
            (5) == 5
            (-1) == -100
            (20) == -200
          }
        {
          return match WireId(i) {
            OutOfRange => -100
            Overflow => -200
            w => w.Value
          };
        }

        pure Wildcard(i: Integer): Integer
          verify "wildcard" {
            (5) == 5
            (-1) == 0
            (20) == -200
          }
        {
          return match WireId(i) {
            MathError.Overflow => -200
            w => w.Value
            _ => 0
          };
        }

        pure InLambda(xs: List<Integer>): List<Integer>
          verify "lambda" {
            ([1, -2, 20]) == [1, 0, 99]
          }
        {
          return xs.map(x => match WireId(x) {
            WireId.OutOfRange => 0
            MathError.Overflow => 99
            w => w.Value
          });
        }
        """;

    /// <summary>Two owners declare a member of one name (#751): a
    /// qualified arm names one of them, here and in a lambda.</summary>
    private const string SharedNameSource = """
        module Al.SharedName

        error Low {
          Bad
        }

        error High {
          Bad
        }

        type Band: Integer
          check value >= 0 rejects Low.Bad
          check value < 10 rejects High.Bad

        pure Qualified(i: Integer): Integer
          verify "qualified" {
            (5) == 5
            (-1) == -100
            (20) == -200
          }
        {
          return match Band(i) {
            Low.Bad => -100
            High.Bad => -200
            b => b.Value
          };
        }

        pure InLambda(xs: List<Integer>): List<Integer>
          verify "lambda" {
            ([1, -2, 20]) == [1, 0, 99]
          }
        {
          return xs.map(x => match Band(x) {
            High.Bad => 99
            Low.Bad => 0
            b => b.Value
          });
        }
        """;

    private static readonly Lazy<System.Reflection.Assembly> Positions = new(() => CompileAndLoad(PositionSource));
    private static readonly Lazy<System.Reflection.Assembly> Shared = new(() => CompileAndLoad(SharedNameSource));
    private static readonly Lazy<System.Reflection.Assembly> Checks = new(() => CompileAndLoad(CheckSource));
    private static readonly Lazy<System.Reflection.Assembly> Mixed = new(() => CompileAndLoad(MixedSource));

    public static TheoryData<string> BodyPositions =>
        ["Let", "Return", "Argument", "Field", "With", "Payload", "List", "Call"];

    public static TheoryData<string> LambdaPositions =>
        ["Argument", "Field", "With", "Payload", "List", "Call"];

    [Theory]
    [MemberData(nameof(BodyPositions))]
    public void ALanding_UnderACarryingClause_ReturnsItsRejection(string position)
    {
        Assert.True(Outcome(CallIn(Positions.Value, position + "Carried", 1L)).IsOk);

        var rejected = Outcome(CallIn(Positions.Value, position + "Carried", -1L));
        Assert.False(rejected.IsOk);
        Assert.Equal("OutOfRange", rejected.Payload!.GetType().Name);
    }

    [Theory]
    [MemberData(nameof(BodyPositions))]
    public void ALanding_WithoutAClause_Throws(string position)
    {
        Assert.NotNull(CallIn(Positions.Value, position + "Thrown", 1L));

        var thrown = Assert.Throws<AliasValidationException>(() => CallIn(Positions.Value, position + "Thrown", -1L));
        Assert.Equal("OutOfRange", thrown.Rejection!.GetType().Name);
    }

    [Theory]
    [MemberData(nameof(LambdaPositions))]
    public void ALanding_InALambda_KeepsItsThrow_UnderACarryingClause(string position)
    {
        Assert.True(Outcome(CallIn(Positions.Value, position + "InLambda", 1L)).IsOk);
        Assert.False(Outcome(CallIn(Positions.Value, position + "InLambda", 7L)).IsOk);

        var thrown = Assert.Throws<AliasValidationException>(() => CallIn(Positions.Value, position + "InLambda", -1L));
        Assert.Equal("OutOfRange", thrown.Rejection!.GetType().Name);
    }

    [Fact]
    public void ALanding_InTheFunctionsOwnCheck_RejectsOnTheClause()
    {
        Assert.Equal(1L, Outcome(CallIn(Checks.Value, "P", 1L)).Payload);

        var negative = Outcome(CallIn(Checks.Value, "P", -1L));
        Assert.False(negative.IsOk);
        Assert.Contains("OutOfRange", negative.Payload!.ToString(), StringComparison.Ordinal);

        var tooBig = Outcome(CallIn(Checks.Value, "P", 500L));
        Assert.False(tooBig.IsOk);
        Assert.Contains("TooBig", tooBig.Payload!.ToString(), StringComparison.Ordinal);

        // OutOfRange is not carried, so the check's landing keeps its throw.
        Assert.Throws<AliasValidationException>(() => CallIn(Checks.Value, "Unclaimed", -1L));
        Assert.False(Outcome(CallIn(Checks.Value, "Unclaimed", 500L)).IsOk);
    }

    [Theory]
    [InlineData("Qualified")]
    [InlineData("Bare")]
    public void TheHandlingForm_OverChecksOfSeveralOwners_AnswersEachKind(string function)
    {
        Assert.Equal(5L, CallIn(Mixed.Value, function, 5L));
        Assert.Equal(-100L, CallIn(Mixed.Value, function, -1L));
        Assert.Equal(-200L, CallIn(Mixed.Value, function, 20L));
    }

    [Fact]
    public void TheHandlingForm_OverSeveralOwners_ClosesWithAWildcard_AndRunsInALambda()
    {
        Assert.Equal(0L, CallIn(Mixed.Value, "Wildcard", -1L));
        Assert.Equal(-200L, CallIn(Mixed.Value, "Wildcard", 20L));

        var mapped = CallIn(Mixed.Value, "InLambda", TrulicList.Of(1L, -2L, 20L));
        Assert.Equal(new[] { 1L, 0L, 99L }, ((IEnumerable<long>)mapped!).ToArray());
    }

    [Fact]
    public void TheHandlingForm_OverOwnersThatShareAMemberName_AnswersEachQualifiedArm()
    {
        Assert.Equal(5L, CallIn(Shared.Value, "Qualified", 5L));
        Assert.Equal(-100L, CallIn(Shared.Value, "Qualified", -1L));
        Assert.Equal(-200L, CallIn(Shared.Value, "Qualified", 20L));

        var mapped = CallIn(Shared.Value, "InLambda", TrulicList.Of(1L, -2L, 20L));
        Assert.Equal(new[] { 1L, 0L, 99L }, ((IEnumerable<long>)mapped!).ToArray());
    }
}
