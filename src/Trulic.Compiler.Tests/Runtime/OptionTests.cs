using Trulic.Runtime;

namespace Trulic.Compiler.Tests.Runtime;

public class OptionTests
{
    // --- Some ---

    [Fact]
    public void Some_IsSome_ReturnsTrue() =>
        Assert.True(Option.Some(42).IsSome);

    [Fact]
    public void Some_IsNone_ReturnsFalse() =>
        Assert.False(Option.Some(42).IsNone);

    [Fact]
    public void Some_Value_ReturnsValue() =>
        Assert.Equal(42, Option.Some(42).Value);

    [Fact]
    public void Some_StringValue_ReturnsValue() =>
        Assert.Equal("hello", Option.Some("hello").Value);

    // --- None ---

    [Fact]
    public void None_IsSome_ReturnsFalse() =>
        Assert.False(Option.None<int>().IsSome);

    [Fact]
    public void None_IsNone_ReturnsTrue() =>
        Assert.True(Option.None<int>().IsNone);

    [Fact]
    public void None_Value_Throws() =>
        Assert.Throws<InvalidOperationException>(() => Option.None<int>().Value);

    // --- Match ---

    [Fact]
    public void Some_Match_CallsSomeBranch()
    {
        var result = Option.Some(10).Match(v => v * 2, () => -1);
        Assert.Equal(20, result);
    }

    [Fact]
    public void None_Match_CallsNoneBranch()
    {
        var result = Option.None<int>().Match(v => v * 2, () => -1);
        Assert.Equal(-1, result);
    }

    // --- Map ---

    [Fact]
    public void Some_Map_TransformsValue()
    {
        var mapped = Option.Some(5).Map(v => v.ToString());
        Assert.True(mapped.IsSome);
        Assert.Equal("5", mapped.Value);
    }

    [Fact]
    public void None_Map_RemainsNone()
    {
        var mapped = Option.None<int>().Map(v => v.ToString());
        Assert.True(mapped.IsNone);
    }

    // --- Bind ---

    [Fact]
    public void Some_Bind_WithSomeResult_ReturnsSome()
    {
        var bound = Option.Some(5).Bind(v => Option.Some(v * 10));
        Assert.Equal(50, bound.Value);
    }

    [Fact]
    public void Some_Bind_WithNoneResult_ReturnsNone()
    {
        var bound = Option.Some(5).Bind(_ => Option.None<int>());
        Assert.True(bound.IsNone);
    }

    [Fact]
    public void None_Bind_ReturnsNone()
    {
        var bound = Option.None<int>().Bind(v => Option.Some(v * 10));
        Assert.True(bound.IsNone);
    }

    // --- GetValueOrDefault ---

    [Fact]
    public void Some_GetValueOrDefault_ReturnsValue() =>
        Assert.Equal(42, Option.Some(42).GetValueOrDefault(0));

    [Fact]
    public void None_GetValueOrDefault_ReturnsDefault() =>
        Assert.Equal(0, Option.None<int>().GetValueOrDefault(0));

    // --- Equality ---

    [Fact]
    public void Some_Equals_SameValue_True() =>
        Assert.Equal(Option.Some(42), Option.Some(42));

    [Fact]
    public void Some_Equals_DifferentValue_False() =>
        Assert.NotEqual(Option.Some(42), Option.Some(99));

    [Fact]
    public void None_Equals_None_True() =>
        Assert.Equal(Option.None<int>(), Option.None<int>());

    [Fact]
    public void Some_NotEquals_None() =>
        Assert.NotEqual(Option.Some(42), Option.None<int>());

    [Fact]
    public void EqualityOperator_Works()
    {
        Assert.True(Option.Some(1) == Option.Some(1));
        Assert.True(Option.None<int>() == Option.None<int>());
        Assert.False(Option.Some(1) == Option.None<int>());
        Assert.True(Option.Some(1) != Option.Some(2));
    }

    // --- ToString ---

    [Fact]
    public void Some_ToString_ShowsValue() =>
        Assert.Equal("Some(42)", Option.Some(42).ToString());

    [Fact]
    public void None_ToString_ShowsNone() =>
        Assert.Equal("None", Option.None<int>().ToString());

    // --- GetHashCode ---

    [Fact]
    public void Some_SameValue_SameHashCode() =>
        Assert.Equal(Option.Some(42).GetHashCode(), Option.Some(42).GetHashCode());

    [Fact]
    public void None_SameHashCode() =>
        Assert.Equal(Option.None<string>().GetHashCode(), Option.None<string>().GetHashCode());

    // --- Defensive paths ---

    [Fact]
    public void Some_Null_ThrowsArgumentNullException() =>
        Assert.Throws<ArgumentNullException>(() => Option.Some<string>(null!));

    [Fact]
    public void Equals_NonOptionObject_ReturnsFalse() =>
        Assert.False(Option.Some(42).Equals("not an option"));

    [Fact]
    public void Equals_Null_ReturnsFalse() =>
        Assert.False(Option.Some(42).Equals(null));

    [Fact]
    public void Equals_BoxedOption_SameValue_True() =>
        Assert.True(Option.Some(42).Equals((object)Option.Some(42)));

    [Fact]
    public void Equals_BoxedOption_DifferentValue_False() =>
        Assert.False(Option.Some(42).Equals((object)Option.Some(7)));

    [Fact]
    public void Some_DifferentValues_DifferentHashCodes() =>
        Assert.NotEqual(Option.Some(1).GetHashCode(), Option.Some(2).GetHashCode());

    [Fact]
    public void InequalityOperator_Works()
    {
        Assert.True(Option.Some(1) != Option.Some(2));
        Assert.False(Option.Some(1) != Option.Some(1));
    }

    // --- Map null-return contract (#511) ---

    [Fact]
    public void Map_NullReturningSelector_ThrowsInvalidOperation()
    {
        // #511 corollary: a selector returning null previously threw a confusing
        // ArgumentNullException about "value" (an internal parameter). Map's
        // contract is now explicit: the selector must return a non-null value;
        // use Bind returning None to represent absence.
        // Pinned exactly so a Contains("Map") can't silently match another
        // combinator's message.
        var ex = Assert.Throws<InvalidOperationException>(
            () => Option.Some("x").Map(_ => (string?)null));
        Assert.Equal(
            "Option.Map selector returned null; Map must return a non-null value. Use Bind returning None to represent absence.",
            ex.Message);
    }

    [Fact]
    public void Map_NullDelegate_ThrowsArgumentNull()
    {
        var ex = Assert.Throws<ArgumentNullException>(
            () => Option.Some(1).Map<int>(null!));
        Assert.Equal("map", ex.ParamName);
    }

    [Fact]
    public void None_Map_NullReturningSelector_StaysNone()
    {
        // None short-circuits: the selector is never invoked, so a
        // null-returning selector is harmless on None.
        var mapped = Option.None<string>().Map(_ => (string?)null);
        Assert.True(mapped.IsNone);
    }

    // --- Filter / GetOrElse combinators (#393) ---

    [Fact]
    public void Filter_Some_PredicateTrue_StaysSome() =>
        Assert.Equal(Option.Some(4), Option.Some(4).Filter(v => v % 2 == 0));

    [Fact]
    public void Filter_Some_PredicateFalse_BecomesNone() =>
        Assert.True(Option.Some(3).Filter(v => v % 2 == 0).IsNone);

    [Fact]
    public void Filter_None_StaysNone_PredicateNotInvoked()
    {
        var invoked = false;
        var result = Option.None<int>().Filter(_ => { invoked = true; return true; });
        Assert.True(result.IsNone);
        Assert.False(invoked);
    }

    [Fact]
    public void Filter_NullPredicate_Throws() =>
        Assert.Equal("predicate", Assert.Throws<ArgumentNullException>(
            () => Option.Some(1).Filter(null!)).ParamName);

    // --- Delegate null-guards ---

    [Fact]
    public void Match_NullSomeDelegate_ThrowsArgumentNullException() =>
        Assert.Equal("some", Assert.Throws<ArgumentNullException>(
            () => Option.Some(1).Match<int>(null!, () => -1)).ParamName);

    [Fact]
    public void Match_NullNoneDelegate_ThrowsArgumentNullException() =>
        Assert.Equal("none", Assert.Throws<ArgumentNullException>(
            () => Option.Some(1).Match<int>(v => v, null!)).ParamName);

    [Fact]
    public void Bind_NullDelegate_ThrowsArgumentNullException() =>
        Assert.Equal("bind", Assert.Throws<ArgumentNullException>(
            () => Option.Some(1).Bind<int>(null!)).ParamName);

    [Fact]
    public void GetOrElse_Some_ReturnsValue_ThunkNotInvoked()
    {
        var invoked = false;
        var value = Option.Some(42).GetOrElse(() => { invoked = true; return -1; });
        Assert.Equal(42, value);
        Assert.False(invoked);
    }

    [Fact]
    public void GetOrElse_None_InvokesThunk() =>
        Assert.Equal(-1, Option.None<int>().GetOrElse(() => -1));

    [Fact]
    public void GetOrElse_NullThunk_Throws() =>
        Assert.Equal("fallback", Assert.Throws<ArgumentNullException>(
            () => Option.None<int>().GetOrElse(null!)).ParamName);

    // --- Fold (#393) ---

    [Fact]
    public void Fold_Some_AppliesFoldToValue() =>
        Assert.Equal(43, Option.Some(42).Fold(0, v => v + 1));

    [Fact]
    public void Fold_None_ReturnsSeed_FoldNotInvoked()
    {
        var invoked = false;
        var result = Option.None<int>().Fold(-1, v => { invoked = true; return v; });
        Assert.Equal(-1, result);
        Assert.False(invoked);
    }

    [Fact]
    public void Fold_CanChangeResultType() =>
        Assert.Equal("42", Option.Some(42).Fold("none", v => v.ToString()));

    [Fact]
    public void Fold_NullFold_Throws() =>
        Assert.Equal("fold", Assert.Throws<ArgumentNullException>(
            () => Option.Some(1).Fold(0, (Func<int, int>)null!)).ParamName);
}
