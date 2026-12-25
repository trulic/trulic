using Trulic.Runtime;

namespace Trulic.Compiler.Tests.Runtime;

public class ResultTests
{
    // --- Ok ---

    [Fact]
    public void Ok_IsOk_True() =>
        Assert.True(Result.Ok<int, string>(42).IsOk);

    [Fact]
    public void Ok_IsError_False() =>
        Assert.False(Result.Ok<int, string>(42).IsError);

    [Fact]
    public void Ok_Value_ReturnsValue() =>
        Assert.Equal(42, Result.Ok<int, string>(42).Value);

    [Fact]
    public void Ok_Error_Throws() =>
        Assert.Throws<InvalidOperationException>(() => Result.Ok<int, string>(42).Error);

    // --- Error ---

    [Fact]
    public void Error_IsOk_False() =>
        Assert.False(Result.Error<int, string>("fail").IsOk);

    [Fact]
    public void Error_IsError_True() =>
        Assert.True(Result.Error<int, string>("fail").IsError);

    [Fact]
    public void Error_Error_ReturnsError() =>
        Assert.Equal("fail", Result.Error<int, string>("fail").Error);

    [Fact]
    public void Error_Value_Throws() =>
        Assert.Throws<InvalidOperationException>(() => Result.Error<int, string>("fail").Value);

    // --- Match ---

    [Fact]
    public void Ok_Match_CallsOkBranch()
    {
        var result = Result.Ok<int, string>(10).Match(v => v * 2, _ => -1);
        Assert.Equal(20, result);
    }

    [Fact]
    public void Error_Match_CallsErrorBranch()
    {
        var result = Result.Error<int, string>("fail").Match(v => v * 2, e => e.Length);
        Assert.Equal(4, result);
    }

    // --- Map ---

    [Fact]
    public void Ok_Map_TransformsValue()
    {
        var mapped = Result.Ok<int, string>(5).Map(v => v.ToString());
        Assert.True(mapped.IsOk);
        Assert.Equal("5", mapped.Value);
    }

    [Fact]
    public void Error_Map_PreservesError()
    {
        var mapped = Result.Error<int, string>("fail").Map(v => v.ToString());
        Assert.True(mapped.IsError);
        Assert.Equal("fail", mapped.Error);
    }

    // --- Bind ---

    [Fact]
    public void Ok_Bind_WithOkResult_ReturnsOk()
    {
        var bound = Result.Ok<int, string>(5).Bind(v => Result.Ok<string, string>(v.ToString()));
        Assert.Equal("5", bound.Value);
    }

    [Fact]
    public void Ok_Bind_WithErrorResult_ReturnsError()
    {
        var bound = Result.Ok<int, string>(5).Bind<string>(_ => Result.Error<string, string>("nope"));
        Assert.True(bound.IsError);
        Assert.Equal("nope", bound.Error);
    }

    [Fact]
    public void Error_Bind_ReturnsError()
    {
        var bound = Result.Error<int, string>("fail").Bind(v => Result.Ok<string, string>(v.ToString()));
        Assert.True(bound.IsError);
        Assert.Equal("fail", bound.Error);
    }

    // --- Equality ---

    [Fact]
    public void Ok_Equals_SameValue_True() =>
        Assert.Equal(Result.Ok<int, string>(42), Result.Ok<int, string>(42));

    [Fact]
    public void Ok_Equals_DifferentValue_False() =>
        Assert.NotEqual(Result.Ok<int, string>(42), Result.Ok<int, string>(99));

    [Fact]
    public void Error_Equals_SameError_True() =>
        Assert.Equal(Result.Error<int, string>("a"), Result.Error<int, string>("a"));

    [Fact]
    public void Error_Equals_DifferentError_False() =>
        Assert.NotEqual(Result.Error<int, string>("a"), Result.Error<int, string>("b"));

    [Fact]
    public void Ok_NotEquals_Error() =>
        Assert.NotEqual(Result.Ok<int, string>(0), Result.Error<int, string>("x"));

    [Fact]
    public void EqualityOperator_Works()
    {
        Assert.True(Result.Ok<int, string>(1) == Result.Ok<int, string>(1));
        Assert.True(Result.Error<int, string>("a") == Result.Error<int, string>("a"));
        Assert.False(Result.Ok<int, string>(1) == Result.Error<int, string>("a"));
        Assert.True(Result.Ok<int, string>(1) != Result.Ok<int, string>(2));
    }

    // --- ToString ---

    [Fact]
    public void Ok_ToString() =>
        Assert.Equal("Ok(42)", Result.Ok<int, string>(42).ToString());

    [Fact]
    public void Error_ToString() =>
        Assert.Equal("Error(\"fail\")", Result.Error<int, string>("fail").ToString());

    // --- GetHashCode ---

    [Fact]
    public void Ok_SameValue_SameHashCode() =>
        Assert.Equal(
            Result.Ok<int, string>(42).GetHashCode(),
            Result.Ok<int, string>(42).GetHashCode());

    [Fact]
    public void Error_SameError_SameHashCode() =>
        Assert.Equal(
            Result.Error<int, string>("x").GetHashCode(),
            Result.Error<int, string>("x").GetHashCode());

    // --- Defensive paths ---

    [Fact]
    public void Equals_NonResultObject_ReturnsFalse() =>
        Assert.False(Result.Ok<int, string>(1).Equals("not a result"));

    [Fact]
    public void Equals_Null_ReturnsFalse() =>
        Assert.False(Result.Ok<int, string>(1).Equals(null));

    [Fact]
    public void Equals_BoxedResult_SameOkValue_True() =>
        Assert.True(Result.Ok<int, string>(42).Equals((object)Result.Ok<int, string>(42)));

    [Fact]
    public void Equals_BoxedResult_NonResultObject_False() =>
        Assert.False(Result.Ok<int, string>(42).Equals("not a result"));

    [Fact]
    public void GetHashCode_OkAndError_Differ()
    {
        var ok = Result.Ok<int, string>(1);
        var error = Result.Error<int, string>("boom");
        Assert.NotEqual(ok.GetHashCode(), error.GetHashCode());
    }

    [Fact]
    public void InequalityOperator_Works()
    {
        Assert.True(Result.Ok<int, string>(1) != Result.Ok<int, string>(2));
        Assert.False(Result.Ok<int, string>(1) != Result.Ok<int, string>(1));
    }

    [Fact]
    public void GetHashCode_DefaultStruct_IsZero()
    {
        // default(Result<,>) carries a null error payload; hashing must not throw.
        Assert.Equal(0, default(Result<int, string>).GetHashCode());
    }

    // --- MapError (#393) ---

    [Fact]
    public void MapError_Error_TransformsErrorChannel()
    {
        var mapped = Result.Error<int, string>("boom").MapError(e => e.Length);
        Assert.True(mapped.IsError);
        Assert.Equal(4, mapped.Error);
    }

    [Fact]
    public void MapError_Ok_PreservesValue_SelectorNotInvoked()
    {
        var invoked = false;
        var mapped = Result.Ok<int, string>(7).MapError(e => { invoked = true; return e.Length; });
        Assert.True(mapped.IsOk);
        Assert.Equal(7, mapped.Value);
        Assert.False(invoked);
    }

    [Fact]
    public void MapError_NullSelector_Throws() =>
        Assert.Equal("mapError", Assert.Throws<ArgumentNullException>(
            () => Result.Ok<int, string>(1).MapError<int>(null!)).ParamName);

    // --- No-null policy (#475) ---

    [Fact]
    public void Ok_NullValue_ThrowsArgumentNullException() =>
        Assert.Equal("value", Assert.Throws<ArgumentNullException>(
            () => Result.Ok<string, string>(null!)).ParamName);

    [Fact]
    public void Error_NullError_ThrowsArgumentNullException() =>
        Assert.Equal("error", Assert.Throws<ArgumentNullException>(
            () => Result.Error<string, string>(null!)).ParamName);

    [Fact]
    public void Map_NullSelector_Throws() =>
        Assert.Equal("map", Assert.Throws<ArgumentNullException>(
            () => Result.Ok<int, string>(1).Map<string>(null!)).ParamName);

    [Fact]
    public void Map_SelectorReturnsNull_ThrowsInvalidOperationException()
    {
        // A null selector result must fail as a selector-contract violation,
        // not surface as a confusing ArgumentNullException("value") from the
        // Ok factory. Pinned exactly: a Contains("Result.Map") would also
        // match the MapError message.
        var ex = Assert.Throws<InvalidOperationException>(
            () => Result.Ok<int, string>(1).Map<string>(_ => null!));
        Assert.Equal(
            "Result.Map selector returned null; Map must return a non-null value.",
            ex.Message);
    }

    [Fact]
    public void MapError_SelectorReturnsNull_ThrowsInvalidOperationException()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => Result.Error<int, string>("boom").MapError<string>(_ => null!));
        Assert.Equal(
            "Result.MapError selector returned null; MapError must return a non-null error.",
            ex.Message);
    }

    // --- Delegate null-guards ---

    [Fact]
    public void Match_NullOkDelegate_ThrowsArgumentNullException() =>
        Assert.Equal("ok", Assert.Throws<ArgumentNullException>(
            () => Result.Ok<int, string>(1).Match<int>(null!, e => -1)).ParamName);

    [Fact]
    public void Match_NullErrorDelegate_ThrowsArgumentNullException() =>
        Assert.Equal("error", Assert.Throws<ArgumentNullException>(
            () => Result.Ok<int, string>(1).Match<int>(v => v, null!)).ParamName);

    [Fact]
    public void Bind_NullDelegate_ThrowsArgumentNullException() =>
        Assert.Equal("bind", Assert.Throws<ArgumentNullException>(
            () => Result.Ok<int, string>(1).Bind<int>(null!)).ParamName);

    [Fact]
    public void UntouchedSlot_CannotDispatchEitherBranch()
    {
        var slot = default(Result<int, string>);
        Assert.Throws<InvalidOperationException>(() => slot.Value);
        Assert.Throws<InvalidOperationException>(() => slot.Error);
        Assert.Throws<InvalidOperationException>(() => slot.Match(x => x, _ => -1));
        Assert.Throws<InvalidOperationException>(() => slot.Map(x => x));
        Assert.Throws<InvalidOperationException>(() => slot.Bind(x => Result.Ok<int, string>(x)));
        Assert.Throws<InvalidOperationException>(() => slot.MapError(x => x));
        Assert.Equal("Uninitialized", slot.ToString());
        Assert.NotEqual(default, Result.Error<int, int>(0));
        Assert.NotEqual(default, Result.Ok<int, int>(0));
    }
}
