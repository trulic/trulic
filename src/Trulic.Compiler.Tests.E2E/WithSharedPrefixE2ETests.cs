using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Two paths of one <c>with</c> that share a prefix set two fields (#1353):
/// <c>In.Low: 1, In.High: 2</c>, <c>Items[0].Low: 1, Items[1].High: 2</c>.
/// The emitter rebuilds a shared field once, with every path under it,
/// so the record re-runs its checks once, on the finished value: <c>Range</c>
/// moved from 0..1 to 5..6 never stands at the refused 5..1 between them.
/// </summary>
public class WithSharedPrefixE2ETests
{
    private const string Source = """
        module Wsp.Run

        shape Range {
          Low: Integer
          High: Integer

          check Low <= High rejects Inverted("a range runs upwards")
        }

        type Span: Range

        type Count: Integer

        type Small: Count

        shape Holder {
          In: Range
          Tag: Integer
          Over: Span
        }

        shape Holding {
          Items: List<Range>
          Named: Map<String, Range>
          Rows: List<Holder>
        }

        shape Flagged {
          Flags: Map<Boolean, Range>
        }

        shape Row {
          Tag: Integer
          Flags: Map<Boolean, Range>
        }

        shape Table {
          Rows: List<Row>
        }

        union Phase {
          Open
          Shut
        }

        shape Gate {
          State: Phase
          In: Range

          example Opened {
            State: Phase.Open
            In: Range { Low: 0, High: 1 }
          }

          transitions on State {
            Move(lo: Integer, hi: Integer) {
              Open => Open
                with { In.Low: lo, In.High: hi }
            }

            verify "moves both ends" {
              Move(Gate.Opened, 5, 6) is { In: Range { Low: 5, High: 6 } }
            }
          }
        }

        pure Unit(): Range
          verify "the unit range" {
            () == Range { Low: 0, High: 1 }
          }
        {
          return Range { Low: 0, High: 1 };
        }

        pure Holds(): Holding
          verify "two ranges and a row" {
            () is { Items: [Range { Low: 0, High: 1 }, Range { Low: 0, High: 1 }] }
          }
        {
          let unit = Unit();
          return Holding {
            Items: [unit, unit],
            Named: Map { "a": unit, "b": unit },
            Rows: [Holder { In: unit, Tag: 0, Over: unit }],
          };
        }

        pure Ends(r: Range): Integer
          verify "reads both ends" {
            (Range { Low: 5, High: 6 }) == 506
          }
        {
          return r.Low * 100 + r.High;
        }

        pure EndsAt(m: Map<String, Range>, k: String): Integer
          verify "reads both ends of an entry" {
            (Map { "a": Range { Low: 5, High: 6 } }, "a") == 506
            (Map { "a": Range { Low: 5, High: 6 } }, "b") == -1
          }
        {
          let r = m.get(k);
          if (r == None) {
            return -1;
          }
          return Ends(r);
        }

        pure MoveField(lo: Integer, hi: Integer): Integer
          verify "moves a nested range" {
            (5, 6) == 506
          }
        {
          let h = Holder { In: Unit(), Tag: 0, Over: Unit() };
          let moved = h with { In.Low: lo, In.High: hi };
          return Ends(moved.In);
        }

        pure MoveAlias(lo: Integer, hi: Integer): Integer
          verify "moves a range behind an alias" {
            (5, 6) == 506
          }
        {
          let h = Holder { In: Unit(), Tag: 0, Over: Unit() };
          let moved = h with { Over.Low: lo, Over.High: hi };
          return moved.Over.Low * 100 + moved.Over.High;
        }

        pure MoveTwoItems(a: Integer, b: Integer): Integer
          verify "moves two items" {
            (1, 7) == 1010007
          }
        {
          let moved = Holds() with { Items[0].Low: a, Items[1].High: b };
          return Ends(moved.Items[0]) * 10000 + Ends(moved.Items[1]);
        }

        pure MoveOneItem(lo: Integer, hi: Integer): Integer
          verify "moves both ends of one item" {
            (5, 6) == 506
          }
        {
          let moved = Holds() with { Items[0].Low: lo, Items[0].High: hi };
          return Ends(moved.Items[0]);
        }

        pure MoveEntries(lo: Integer, hi: Integer): Integer
          verify "moves one entry and adds another" {
            (5, 6) == 50600
          }
        {
          let moved = Holds() with { Named["a"].Low: lo, Named["a"].High: hi, Named["b"]: Range { Low: 0, High: 0 } };
          return EndsAt(moved.Named, "a") * 100 + EndsAt(moved.Named, "b");
        }

        pure MoveItemsAt(i: Integer, j: Integer): Integer
          verify "rebuilds each index on its own" {
            (0, 1) == 101
            (0, 0) == 6
          }
        {
          let moved = Holds() with { Items[i].Low: 1, Items[j].High: 6 };
          return Ends(moved.Items[0]);
        }

        pure MoveEntriesAt(k: String, m: String): Integer
          verify "rebuilds each key on its own" {
            ("a", "b") == 101
            ("a", "a") == 6
          }
        {
          let moved = Holds() with { Named[k].Low: 1, Named[m].High: 6 };
          return EndsAt(moved.Named, "a");
        }

        pure MoveItemsInterleaved(i: Integer, j: Integer): Integer
          verify "keeps the item whose last path is written later" {
            (0, 1) == 1060001
            (0, 0) == 1060001
          }
        {
          let moved = Holds() with { Items[i].Low: 1, Items[j].Low: 0, Items[i].High: 6 };
          return Ends(moved.Items[0]) * 10000 + Ends(moved.Items[1]);
        }

        pure MoveEntriesInterleaved(k: String, m: String): Integer
          verify "keeps the entry whose last path is written later" {
            ("a", "b") == 10601
            ("a", "a") == 10601
          }
        {
          let moved = Holds() with { Named[k].Low: 1, Named[m].Low: 0, Named[k].High: 6 };
          return EndsAt(moved.Named, "a") * 100 + EndsAt(moved.Named, "b");
        }

        pure FlagTwice(n: Integer, m: Integer): Integer
          verify "two spellings of one key are two entries" {
            (1, 1) == 7
          }
        {
          let s: Small = n;
          let c: Count = m;
          let flagged = Flagged { Flags: Map<Boolean, Range> { true: Unit() } };
          let moved = flagged with { Flags[s == c].High: 6, Flags[s.Value.Value == c.Value].High: 7 };
          let r = moved.Flags.get(true);
          if (r == None) {
            return -1;
          }
          return Ends(r);
        }

        pure FlagTwiceInARow(n: Integer, m: Integer, t: Integer): Integer
          verify "two spellings of one key under one row keep the row's other field" {
            (1, 1, 3) == 3007
          }
        {
          let s: Small = n;
          let c: Count = m;
          let sheet = Table { Rows: [Row { Tag: 0, Flags: Map<Boolean, Range> { true: Unit() } }] };
          let moved = sheet with { Rows[0].Flags[s == c].High: 6, Rows[0].Tag: t, Rows[0].Flags[s.Value.Value == c.Value].High: 7 };
          let r = moved.Rows[0].Flags.get(true);
          if (r == None) {
            return -1;
          }
          return moved.Rows[0].Tag * 1000 + Ends(r);
        }

        pure MoveBranchItems(f: Boolean): Integer
          verify "two branching indexes are two items" {
            (true) == 1010007
            (false) == 70101
          }
        {
          let moved = Holds() with { Items[if (f) { 0 } else { 1 }].Low: 1, Items[if (f) { 1 } else { 0 }].High: 7 };
          return Ends(moved.Items[0]) * 10000 + Ends(moved.Items[1]);
        }

        pure MoveRow(lo: Integer, hi: Integer, t: Integer): Integer
          verify "moves a row's range and tag" {
            (5, 6, 3) == 5063
          }
        {
          let moved = Holds() with { Rows[0].In.Low: lo, Rows[0].In.High: hi, Rows[0].Tag: t };
          return Ends(moved.Rows[0].In) * 10 + moved.Rows[0].Tag;
        }
        """;

    private static readonly Lazy<System.Reflection.Assembly> Loaded = new(() => AliasLandingE2ETests.CompileAndLoad(Source));

    [Theory]
    [InlineData("MoveField")]
    [InlineData("MoveAlias")]
    [InlineData("MoveOneItem")]
    public void PathsUnderOneField_RebuildItOnce(string function) =>
        Assert.Equal(506L, AliasLandingE2ETests.CallIn(Loaded.Value, function, 5L, 6L));

    [Fact]
    public void PathsUnderTwoItems_UpdateEachItem() =>
        Assert.Equal(1010007L, AliasLandingE2ETests.CallIn(Loaded.Value, "MoveTwoItems", 1L, 7L));

    [Fact]
    public void PathsUnderOneMap_UpdateAndAddEntries() =>
        Assert.Equal(50600L, AliasLandingE2ETests.CallIn(Loaded.Value, "MoveEntries", 5L, 6L));

    [Fact]
    public void PathsUnderOneItem_ReachEveryDepth() =>
        Assert.Equal(5063L, AliasLandingE2ETests.CallIn(Loaded.Value, "MoveRow", 5L, 6L, 3L));

    /// <summary>A merged record still runs its check on the finished value.</summary>
    [Theory]
    [InlineData("MoveField")]
    [InlineData("MoveAlias")]
    [InlineData("MoveOneItem")]
    [InlineData("MoveEntries")]
    public void AMergedRecord_StillRefusesAValueItsChecksRefuse(string function)
    {
        var thrown = Assert.Throws<RecordValidationException>(
            () => AliasLandingE2ETests.CallIn(Loaded.Value, function, 6L, 5L));
        Assert.Equal("Inverted", thrown.Rejection!.GetType().Name);
    }

    [Fact]
    public void AMergedRecordUnderAnItem_StillRefusesAValueItsChecksRefuse()
    {
        var thrown = Assert.Throws<RecordValidationException>(
            () => AliasLandingE2ETests.CallIn(Loaded.Value, "MoveRow", 6L, 5L, 0L));
        Assert.Equal("Inverted", thrown.Rejection!.GetType().Name);
    }

    /// <summary>
    /// Two indexes written differently are two items: each is read from the
    /// collection the <c>with</c> starts from and checked on its own, and two
    /// that are equal at run time keep the later item, in a list as in a map.
    /// </summary>
    [Theory]
    [InlineData("MoveItemsAt", 0L, 1L, 101L)]
    [InlineData("MoveItemsAt", 0L, 0L, 6L)]
    [InlineData("MoveEntriesAt", "a", "b", 101L)]
    [InlineData("MoveEntriesAt", "a", "a", 6L)]
    public void TwoIndexesWrittenDifferently_RebuildTwoItems(string function, object first, object second, long expected) =>
        Assert.Equal(expected, AliasLandingE2ETests.CallIn(Loaded.Value, function, first, second));

    /// <summary>
    /// Of two items equal at run time, the one whose last path is written
    /// later is kept, even where its first path comes earlier.
    /// </summary>
    [Theory]
    [InlineData("MoveItemsInterleaved", 0L, 1L, 1060001L)]
    [InlineData("MoveItemsInterleaved", 0L, 0L, 1060001L)]
    [InlineData("MoveEntriesInterleaved", "a", "b", 10601L)]
    [InlineData("MoveEntriesInterleaved", "a", "a", 10601L)]
    public void InterleavedItems_KeepTheItemWrittenLast(string function, object first, object second, long expected) =>
        Assert.Equal(expected, AliasLandingE2ETests.CallIn(Loaded.Value, function, first, second));

    /// <summary>
    /// Two keys written differently that the C# lowering reads alike
    /// (<c>s == c</c> over two aliases, and the same comparison through
    /// <c>.Value</c>) stay two entries, so the host does not see one member
    /// set twice, and the later entry is kept.
    /// </summary>
    [Fact]
    public void TwoSpellingsOfOneKey_StayTwoEntries() =>
        Assert.Equal(7L, AliasLandingE2ETests.CallIn(Loaded.Value, "FlagTwice", 1L, 1L));

    /// <summary>The two entries sit under one row, which stays one item, so
    /// the row's other field is kept.</summary>
    [Fact]
    public void TwoSpellingsOfOneKeyUnderOneItem_KeepTheItemsOtherFields() =>
        Assert.Equal(3007L, AliasLandingE2ETests.CallIn(Loaded.Value, "FlagTwiceInARow", 1L, 1L, 3L));

    /// <summary>Two indexes the rule cannot read node by node (an <c>if</c>
    /// each) are two items, never one.</summary>
    [Theory]
    [InlineData(true, 1010007L)]
    [InlineData(false, 70101L)]
    public void TwoBranchingIndexes_RebuildTwoItems(bool first, long expected) =>
        Assert.Equal(expected, AliasLandingE2ETests.CallIn(Loaded.Value, "MoveBranchItems", first));

    [Fact]
    public void AnArrowsWith_RebuildsASharedFieldOnce()
    {
        const System.Reflection.BindingFlags Static = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static;
        var gate = Loaded.Value.GetTypes().Single(t => t.Name == "Gate" && t.DeclaringType is null);
        var opened = gate.GetField("Opened", Static)?.GetValue(null) ?? gate.GetProperty("Opened", Static)!.GetValue(null);
        var move = Loaded.Value.GetTypes().Single(t => t.Name == "GateTransitions").GetMethod("Move", Static)!;
        var moved = move.Invoke(null, [opened, 5L, 6L])!;
        if (moved.GetType().GetProperty("IsOk") is not null)
            moved = AliasLandingE2ETests.Outcome(moved).Payload!;
        var range = moved.GetType().GetProperty("In")!.GetValue(moved)!;
        Assert.Equal(5L, range.GetType().GetProperty("Low")!.GetValue(range));
        Assert.Equal(6L, range.GetType().GetProperty("High")!.GetValue(range));
    }

    [Fact]
    public void AnArrowsMergedRecord_StillRefusesAValueItsChecksRefuse()
    {
        const System.Reflection.BindingFlags Static = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static;
        var gate = Loaded.Value.GetTypes().Single(t => t.Name == "Gate" && t.DeclaringType is null);
        var opened = gate.GetField("Opened", Static)?.GetValue(null) ?? gate.GetProperty("Opened", Static)!.GetValue(null);
        var move = Loaded.Value.GetTypes().Single(t => t.Name == "GateTransitions").GetMethod("Move", Static)!;
        var thrown = Assert.Throws<System.Reflection.TargetInvocationException>(() => move.Invoke(null, [opened, 6L, 5L]));
        Assert.Equal("Inverted", Assert.IsType<RecordValidationException>(thrown.InnerException).Rejection!.GetType().Name);
    }
}
