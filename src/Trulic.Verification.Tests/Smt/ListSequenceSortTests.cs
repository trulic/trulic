using System;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// #729, ADR-0028 — <c>List</c> encodes as a Z3 sequence sort, and the members
/// that sort cannot model refuse rather than answer.
///
/// <para>Three groups, and the third is the point of the file. The first pins
/// what the sequence sort buys: <c>length</c>, <c>take</c> and <c>drop</c>
/// discharge, so a proof about a truncated list is a proof and not a shrug. The
/// second pins the refusal boundary member by member — a member the encoder
/// cannot model must come back <c>Refused</c>, never <c>Verified</c>, because
/// only one of those two is a wrong answer. The third is the differential
/// surface ADR-0028 asks for: this change moves an OWNER-LEVEL sort, so every
/// claim that already refused over a list must still refuse afterwards.</para>
///
/// <para>Asserting <c>Refused</c> alone would be too weak. A member that
/// silently fell through to an uninterpreted projection would let Z3 answer a
/// claim the encoder never modelled, and that is exactly the shape this group
/// exists to catch — so each refusal pin also states, separately, that the
/// outcome is not <c>Verified</c>. The two assertions read as one, but they
/// fail differently, and the second is the one that matters.</para>
/// </summary>
public class ListSequenceSortTests
{
    [Fact]
    public void Refuses_CollatedSortBeforeEncodingTheHostCapability()
    {
        var result = Discharge("""
            module Test.CollatedProof

            contextual Ordered(xs: List<String>): List<String>
              using [Collation]
              verify "host collation" forall (xs) {
                (xs) == xs
              }
            {
              return xs.sort(x => x, Collation);
            }
            """);

        AssertRefused(result);
        Assert.Contains("linguistic collation", result.Detail, StringComparison.Ordinal);
        Assert.Contains("host supplies the collation table", result.Detail, StringComparison.Ordinal);
    }

    private static ProofDischargeEngine.Result Discharge(string source)
    {
        var module = TrulicParser.Parse(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, module);
    }

    private static void AssertRefused(ProofDischargeEngine.Result r)
    {
        // Stated apart from the equality below: `Verified` is the one outcome
        // that is WRONG here, and it is the one a fall-through to an
        // uninterpreted projection produces. `Unverified` would merely be
        // useless; this assertion is about soundness, the next about the
        // reporting tier (a refusal warns, an unknown fails the build).
        Assert.NotEqual(ProofDischargeEngine.Outcome.Verified, r.Outcome);
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.NotNull(r.Detail);
    }

    // ----------------------------------------------------------------------
    // What the sequence sort buys. Under the uninterpreted encoding every one
    // of these came back undischarged: `xs.length` was an opaque projection
    // with no arithmetic behind it, and `take` did not exist at all.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_LengthOfAList_IsNonNegative()
    {
        // The control for the whole file. An uninterpreted projection admits a
        // negative length, so this claim is the smallest one that distinguishes
        // a sequence sort from the opaque sort it replaced.
        var r = Discharge(@"
module Test.Seq

pure Size(xs: List<Integer>): Integer
  verify ""a length is never negative"" forall (xs) {
    (xs) >= 0
  }
{
  return xs.length;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_TakeNeverGrowsTheList()
    {
        var r = Discharge(@"
module Test.Seq

pure FirstThree(xs: List<Integer>): Integer
  verify ""take never grows the list"" forall (xs) {
    (xs) <= xs.length
  }
{
  return xs.take(3).length;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_TakeIsBoundedByItsCount()
    {
        // The other half of `take`'s contract, and the half that needs
        // seq.extract's own clamping: a shorter list yields fewer than `n`, so
        // the bound is `<=` and never `==`.
        var r = Discharge(@"
module Test.Seq

pure FirstThree(xs: List<Integer>): Integer
  verify ""take yields at most its count"" forall (xs) {
    (xs) <= 3
  }
{
  return xs.take(3).length;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_TakeOfZero_IsEmpty()
    {
        var r = Discharge(@"
module Test.Seq

pure Nothing(xs: List<Integer>): Integer
  verify ""taking none yields none"" forall (xs) {
    (xs) == 0
  }
{
  return xs.take(0).length;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_DropNeverGrowsTheList()
    {
        var r = Discharge(@"
module Test.Seq

pure Rest(xs: List<Integer>): Integer
  verify ""drop never grows the list"" forall (xs) {
    (xs) <= xs.length
  }
{
  return xs.drop(2).length;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_DropOfZero_KeepsTheWholeList()
    {
        // The guard `drop` needs and `take` does not. SMT-LIB's seq.extract
        // yields the EMPTY sequence for a negative offset, so a non-positive
        // count has to be routed around the extraction rather than through it —
        // drop(0) must keep the list, not erase it.
        var r = Discharge(@"
module Test.Seq

pure Rest(xs: List<Integer>): Integer
  verify ""dropping none keeps everything"" forall (xs) {
    (xs) == xs.length
  }
{
  return xs.drop(0).length;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_TakeAndDrop_PartitionTheList()
    {
        // The law that ties the pair together, and the one a wrong offset in
        // either encoding breaks while both single-member laws above still
        // pass. It holds on BOTH sides of the split point — below it, `take`
        // clamps to the whole list and `drop` yields nothing — so no `where`
        // narrows it to the easy case; the bound below is about the Integer range, not
        // about the law. See `Refuses_ArithmeticOnAnUnboundedLength`.
        var r = Discharge(@"
module Test.Seq

pure SplitSize(xs: List<Integer>): Integer
  verify ""take and drop partition the list"" forall (xs) where xs.length <= 1000 {
    (xs) == xs.length
  }
{
  return xs.take(2).length + xs.drop(2).length;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    /// <summary>
    /// A consequence of the sequence sort that adopters WILL hit, so it is
    /// pinned rather than left to be rediscovered.
    /// <para>
    /// <c>seq.len</c> is a mathematical integer with no upper bound. A length
    /// is therefore an unbounded integer intermediate, and ADR-0009 requires
    /// <c>Verified</c> to promise defect-freedom — so the moment a proof does
    /// ARITHMETIC on a length, the Integer-range obligation cannot be discharged
    /// and the claim refuses. Comparing lengths is unaffected, which is why the
    /// <c>&lt;=</c> laws above need no bound and the partition law does.
    /// </para>
    /// <para>
    /// The refusal names its own remedy (a <c>where</c> clause or a
    /// <c>check</c> precondition), so this is a signpost and not a dead end.
    /// </para>
    /// </summary>
    [Fact]
    public void Refuses_ArithmeticOnAnUnboundedLength()
    {
        var r = Discharge(@"
module Test.Seq

pure Rest(xs: List<Integer>): Integer
  verify ""drop removes exactly its count"" forall (xs) where xs.length >= 2 {
    (xs) == xs.length - 2
  }
{
  return xs.drop(2).length;
}
");
        AssertRefused(r);
        Assert.Contains("Integer", r.Detail!, StringComparison.Ordinal);
    }

    [Fact]
    public void Verifies_DropRemovesExactlyItsCount_OnceTheLengthIsBounded()
    {
        // The control for the refusal above: the SAME claim, with the bound the
        // refusal asks for, discharges. That is what makes the refusal a
        // signpost — the law was always true, and only the Integer-range obligation
        // stood in the way.
        var r = Discharge(@"
module Test.Seq

pure Rest(xs: List<Integer>): Integer
  verify ""drop removes exactly its count"" forall (xs) where xs.length >= 2 && xs.length <= 1000 {
    (xs) == xs.length - 2
  }
{
  return xs.drop(2).length;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Fails_ClaimThatTakeAlwaysYieldsItsCount()
    {
        // The counter-example side. `take` is TOTAL and clamps, so a list
        // shorter than the count yields fewer elements; a claim of equality is
        // refutable and must be REFUTED, not vacuously discharged against a
        // sequence the encoder over-constrained.
        var r = Discharge(@"
module Test.Seq

pure FirstThree(xs: List<Integer>): Integer
  verify ""take always yields its count"" forall (xs) {
    (xs) == 3
  }
{
  return xs.take(3).length;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
        Assert.NotNull(r.Detail);
    }

    // ----------------------------------------------------------------------
    // The refusal boundary, one member at a time. Each is named in the encoder
    // rather than reached by a fallback, so each earns its own pin.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_Reverse()
    {
        var r = Discharge(@"
module Test.Seq

pure Backwards(xs: List<Integer>): Integer
  verify ""reverse keeps length"" forall (xs) {
    (xs) == xs.length
  }
{
  return xs.reverse.length;
}
");
        AssertRefused(r);
    }

    /// <summary>
    /// The refusal must describe the encoding this encoder actually builds.
    /// <para>
    /// It claimed a `Map` was a Z3 ARRAY. It is not — the policy answers
    /// <c>SortFamily("Map") == Uninterpreted</c>, pinned by its own verify row
    /// — so the message explained a model that does not exist. That is the same
    /// defect as a refusal naming the Z3 sort <c>Seq</c> where the user wrote
    /// <c>List</c>, which this change also fixes, and nothing caught either one
    /// because asserting <c>Refused</c> alone never reads the reason. This
    /// assertion is why the pair cannot drift apart again.
    /// </para>
    /// </summary>
    [Fact]
    public void Refuses_Keys()
    {
        var r = Discharge(@"
module Test.Seq

pure KeyCount(m: Map<String, Integer>): Integer
  verify ""a key count is never negative"" forall (m) {
    (m) >= 0
  }
{
  return m.keys.length;
}
");
        AssertRefused(r);
        Assert.Contains("uninterpreted", r.Detail!, StringComparison.Ordinal);
    }

    [Fact]
    public void Refuses_Values()
    {
        var r = Discharge(@"
module Test.Seq

pure ValueCount(m: Map<String, Integer>): Integer
  verify ""a value count is never negative"" forall (m) {
    (m) >= 0
  }
{
  return m.values.length;
}
");
        AssertRefused(r);
    }

    [Fact]
    public void Refuses_ToLower()
    {
        var r = Discharge(@"
module Test.Seq

pure Lowered(s: String): Integer
  verify ""case mapping keeps length"" forall (s) {
    (s) == s.length
  }
{
  return s.toLower(Locale.Invariant).length;
}
");
        AssertRefused(r);
    }

    [Fact]
    public void Refuses_ToUpper()
    {
        var r = Discharge(@"
module Test.Seq

pure Uppered(s: String): Integer
  verify ""case mapping keeps length"" forall (s) {
    (s) == s.length
  }
{
  return s.toUpper(Locale.Invariant).length;
}
");
        AssertRefused(r);
    }

    /// <summary>
    /// A member reached as a CALL and the same member reached as a projection
    /// must answer alike. They do not share a code path: while only the call
    /// form refused, the parenless spelling fell through to an uninterpreted
    /// projection and Z3 ANSWERED a claim the encoder cannot model — the exact
    /// unsoundness the refusal table exists to prevent. Both spellings are
    /// legal Trulic for the same member, so both are pinned.
    /// </summary>
    [Fact]
    public void Refuses_Reverse_InCallForm_AsWellAsPropertyForm()
    {
        var r = Discharge(@"
module Test.Seq

pure Backwards(xs: List<Integer>): Integer
  verify ""reverse keeps length"" forall (xs) {
    (xs) == xs.length
  }
{
  return xs.reverse().length;
}
");
        AssertRefused(r);
    }

    [Fact]
    public void Refuses_Keys_InCallForm_AsWellAsPropertyForm()
    {
        var r = Discharge(@"
module Test.Seq

pure KeyCount(m: Map<String, Integer>): Integer
  verify ""a key count is never negative"" forall (m) {
    (m) >= 0
  }
{
  return m.keys().length;
}
");
        AssertRefused(r);
    }

    // ----------------------------------------------------------------------
    // Differential surface (ADR-0028). Moving a sort family is owner-level: it
    // can flip a claim that already had an answer. Equality is where that would
    // show first, because a sequence sort HAS a `=` and an uninterpreted sort's
    // `=` was never the declared equality either. The policy keeps equality at
    // a sequence `Inexpressible`, and these pin that it stayed there.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_EqualityBetweenTwoLists()
    {
        // Z3's sequence `=` is structural, and Trulic's §3.7.5 declared
        // equality over a List is not defined. Discharging this from the sort's
        // own `=` would be answering a question the language has not asked.
        var r = Discharge(@"
module Test.Seq

pure SameItems(xs: List<Integer>, ys: List<Integer>): Boolean
  verify ""equal lengths mean equal lists"" forall (xs, ys) where xs.length == ys.length {
    (xs, ys) == true
  }
{
  return xs == ys;
}
");
        AssertRefused(r);
    }

    [Fact]
    public void Refuses_EqualityOverAShapeWithAListField_NamingTheDeclaredType()
    {
        // The refusal message must name the type the user WROTE. It derived the
        // name from the Z3 sort, which read correctly only by coincidence — an
        // opaque value got an uninterpreted sort named after its Trulic type. A
        // sequence sort is called `Seq`, so the coincidence broke and the
        // refusal reported a type absent from the program.
        var r = Discharge(@"
module Test.Seq

shape Basket {
  Items: List<String>
  Owner: String
}

pure SameBasket(x: Basket, y: Basket): Boolean
  verify ""baskets with the same owner are equal"" forall (x, y) where x.Owner == y.Owner {
    (x, y) == true
  }
{
  return x == y;
}
");
        AssertRefused(r);
        Assert.Contains("Basket.Items", r.Detail!, StringComparison.Ordinal);
        Assert.Contains("List", r.Detail!, StringComparison.Ordinal);
        Assert.DoesNotContain("Seq", r.Detail!, StringComparison.Ordinal);
    }

    [Fact]
    public void Refuses_EqualityBetweenListsOfDifferentElementTypes()
    {
        // Every List shares ONE opaque element sort, because this adapter is
        // handed a type NAME and a name has already lost its type arguments.
        // That is only safe while equality refuses: if it did not, two lists
        // over unrelated element types would land in the same sort and Z3 could
        // relate them. This is the pin that makes the shared element sort a
        // deliberate choice rather than a latent hole.
        var r = Discharge(@"
module Test.Seq

shape Pair {
  Numbers: List<Integer>
  Words: List<String>
}

pure Mixed(p: Pair): Boolean
  verify ""unrelated element types never relate"" forall (p) {
    (p) == true
  }
{
  return p.Numbers.length == p.Words.length;
}
");
        // Not a refusal: both sides are lengths, which the sequence sort models.
        // The point is that it must be REFUTABLE — a shared element sort must
        // not have made two differently-typed lists the same value.
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
        Assert.NotNull(r.Detail);
    }
}
