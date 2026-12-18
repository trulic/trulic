using System.Collections.Generic;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.Runtime;

/// <summary>
/// Behavioral tests for the accumulating-parse runtime types
/// (<see cref="ParseError"/>, <see cref="ParseResult{T}"/>) that back the
/// boundary-parser contract (docs/spec/parse-result.schema.json).
/// </summary>
public class ParseResultTests
{
    [Fact]
    public void Success_IsSuccess_AndCarriesValue()
    {
        var result = ParseResult.Success(42);
        Assert.True(result.IsSuccess);
        Assert.Equal(42, result.Value);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Failure_IsNotSuccess_AndCarriesErrors()
    {
        var result = ParseResult.Failure<int>(new ParseError("email", "MissingRequired"));
        Assert.False(result.IsSuccess);
        Assert.Single(result.Errors);
        Assert.Equal("email", result.Errors[0].Path);
        Assert.Equal("MissingRequired", result.Errors[0].Code);
    }

    [Fact]
    public void Failure_AccessingValue_Throws() =>
        Assert.Throws<System.InvalidOperationException>(() =>
            ParseResult.Failure<int>(new ParseError("", "InvalidFormat")).Value);

    [Fact]
    public void GetValueOrDefault_ReturnsDefault_OnFailure() =>
        Assert.Equal(-1, ParseResult.Failure<int>(new ParseError("", "OutOfRange")).GetValueOrDefault(-1));

    [Fact]
    public void Match_DispatchesOnOutcome()
    {
        var ok = ParseResult.Success("x").Match(v => $"ok:{v}", e => $"err:{e.Count}");
        var bad = ParseResult.Failure<string>(new ParseError("", "InvalidFormat"))
            .Match(v => $"ok:{v}", e => $"err:{e.Count}");
        Assert.Equal("ok:x", ok);
        Assert.Equal("err:1", bad);
    }

    [Fact]
    public void ParseResult_Equality_IsValueBased()
    {
        var a = ParseResult.Failure<int>(new[]
        {
            new ParseError("a", "MissingRequired"),
            new ParseError("b", "OutOfRange"),
        });
        var b = ParseResult.Failure<int>(new[]
        {
            new ParseError("a", "MissingRequired"),
            new ParseError("b", "OutOfRange"),
        });
        Assert.Equal(a, b);
        Assert.True(a == b);
    }

    [Fact]
    public void ParseResult_DifferentErrorOrder_NotEqual()
    {
        var a = ParseResult.Failure<int>(new[]
        {
            new ParseError("a", "MissingRequired"),
            new ParseError("b", "OutOfRange"),
        });
        var b = ParseResult.Failure<int>(new[]
        {
            new ParseError("b", "OutOfRange"),
            new ParseError("a", "MissingRequired"),
        });
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void ParseError_Equality_ComparesMetaByContent()
    {
        var a = new ParseError("p", "OutOfRange", "too big",
            new Dictionary<string, string> { ["expected"] = "<=10", ["actual"] = "11" });
        var b = new ParseError("p", "OutOfRange", "too big",
            new Dictionary<string, string> { ["actual"] = "11", ["expected"] = "<=10" });
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void ParseError_DifferentMeta_NotEqual()
    {
        var a = new ParseError("p", "OutOfRange", "m",
            new Dictionary<string, string> { ["actual"] = "11" });
        var b = new ParseError("p", "OutOfRange", "m",
            new Dictionary<string, string> { ["actual"] = "12" });
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void ToString_And_Inequality_AreCovered()
    {
        var ok = ParseResult.Success(7);
        var bad = ParseResult.Failure<int>(new ParseError("p", "OutOfRange"));
        Assert.Contains("Success", ok.ToString());
        Assert.Contains("Errors", bad.ToString());
        Assert.True(ok != bad);
        Assert.Equal(7, ok.GetValueOrDefault(-1));
    }

    [Fact]
    public void ParseError_ToString_WithAndWithoutMessage()
    {
        Assert.Equal("OutOfRange at \"p\"", new ParseError("p", "OutOfRange").ToString());
        Assert.Equal("OutOfRange at \"p\": too big",
            new ParseError("p", "OutOfRange", "too big").ToString());
        Assert.False(new ParseError("p", "OutOfRange").Equals((object?)null));
    }

    [Fact]
    public void ParseError_Meta_AsymmetricNull_NotEqual()
    {
        var withMeta = new ParseError("p", "OutOfRange", null,
            new Dictionary<string, string> { ["actual"] = "9" });
        var withoutMeta = new ParseError("p", "OutOfRange");
        Assert.NotEqual(withMeta, withoutMeta);
        Assert.NotEqual(withoutMeta, withMeta);
        // Differing Meta length is also unequal.
        var twoEntries = new ParseError("p", "OutOfRange", null,
            new Dictionary<string, string> { ["actual"] = "9", ["expected"] = "<=8" });
        Assert.NotEqual(withMeta, twoEntries);
    }

    [Fact]
    public void Success_Match_TakesSuccessBranch() =>
        Assert.Equal("ok", ParseResult.Success(1).Match(_ => "ok", _ => "err"));

    [Fact]
    public void ToErrorMap_GroupsByPath_InFirstOccurrenceOrder()
    {
        var result = ParseResult.Failure<int>(new[]
        {
            new ParseError("Email", "InvalidEmail", "bad email"),
            new ParseError("Items[0].Quantity", "InvalidQuantity"),
            new ParseError("Email", "MissingRequired"),
        });

        var map = result.ToErrorMap();

        // Default selector is Message ?? Code; same path groups its messages.
        Assert.Equal(new[] { "Email", "Items[0].Quantity" }, map.Keys.ToArray());
        Assert.Equal(new[] { "bad email", "MissingRequired" }, map["Email"].ToArray());
        Assert.Equal(new[] { "InvalidQuantity" }, map["Items[0].Quantity"].ToArray());
    }

    [Fact]
    public void ToErrorMap_CustomSelector_UsesCodeForStableContract()
    {
        var result = ParseResult.Failure<int>(new ParseError("p", "OutOfRange", "too big"));
        var map = result.ToErrorMap(e => e.Code);
        Assert.Equal(new[] { "OutOfRange" }, map["p"].ToArray());
    }

    [Fact]
    public void ToErrorMap_OnSuccess_IsEmpty() =>
        Assert.Empty(ParseResult.Success(1).ToErrorMap());

    [Fact]
    public void UntouchedSlot_HasNeitherValueNorErrors()
    {
        var slot = (new ParseResult<int>[1])[0];
        Assert.False(slot.IsSuccess);
        Assert.Empty(slot.Errors);
        Assert.Empty(slot.ToErrorMap());
        Assert.Equal(-1, slot.GetValueOrDefault(-1));
        Assert.Throws<InvalidOperationException>(() => slot.Value);
        Assert.Throws<InvalidOperationException>(() => slot.Match(x => x, _ => -1));
        Assert.Equal("Uninitialized", slot.ToString());
        var zero = ParseResult.Success(0);
        Assert.NotEqual(slot, zero);
        Assert.Equal(0, zero.Match(x => x, _ => -1));
    }

    [Fact]
    public void Success_RequiresAValue() =>
        Assert.Equal("value", Assert.Throws<ArgumentNullException>(() => ParseResult.Success<string>(null!)).ParamName);

    [Fact]
    public void Failure_NullErrorList_Throws()
    {
        // A null list would otherwise read back as empty Errors — silently
        // turning a failure into a success. Guarded at the public boundary.
        var ex = Assert.Throws<ArgumentNullException>(
            () => ParseResult.Failure<int>((IReadOnlyList<ParseError>)null!));
        Assert.Equal("errors", ex.ParamName);
    }

    [Fact]
    public void Failure_NullSingleError_Throws()
    {
        var ex = Assert.Throws<ArgumentNullException>(
            () => ParseResult.Failure<int>((ParseError)null!));
        Assert.Equal("error", ex.ParamName);
    }

    [Theory]
    [InlineData(null, "Code")]
    [InlineData("path", null)]
    public void ParseError_NullPathOrCode_Throws(string? path, string? code)
    {
        var ex = Assert.Throws<ArgumentNullException>(() => new ParseError(path!, code!));
        Assert.Equal(path is null ? "Path" : "Code", ex.ParamName);
    }

    [Fact]
    public void Match_NullDelegates_Throw()
    {
        var ok = ParseResult.Success(1);
        Assert.Equal("success", Assert.Throws<ArgumentNullException>(
            () => ok.Match<int>(null!, _ => 0)).ParamName);
        Assert.Equal("failure", Assert.Throws<ArgumentNullException>(
            () => ok.Match<int>(_ => 0, null!)).ParamName);
    }

    [Fact]
    public void ParseError_SnapshotsMeta_SoLaterMutationDoesNotDesyncHashOrEquals()
    {
        var meta = new Dictionary<string, string> { ["expected"] = "1", ["actual"] = "2" };
        var error = new ParseError("p", "InvalidFormat", null, meta);
        var hashBefore = error.GetHashCode();
        var twin = new ParseError("p", "InvalidFormat", null,
            new Dictionary<string, string> { ["expected"] = "1", ["actual"] = "2" });

        meta["actual"] = "999"; // mutate the dictionary that was passed in
        meta.Clear();

        Assert.Equal("2", error.Meta!["actual"]); // snapshot is unaffected
        Assert.Equal(hashBefore, error.GetHashCode()); // cached hash stays valid
        Assert.Equal(twin, error); // and still equals an equivalent error
        Assert.Equal(twin.GetHashCode(), error.GetHashCode());
    }

    [Fact]
    public void ToErrorMap_ValueLists_AreNotDowncastMutable()
    {
        var result = ParseResult.Failure<int>(new ParseError("email", "MissingRequired"));
        var map = result.ToErrorMap();
        Assert.IsNotType<List<string>>(map["email"]);
    }

    [Fact]
    public void Failure_EmptyErrorList_Throws()
    {
        // #472: an empty list would read back as IsSuccess == true with a
        // default!/null Value — a "valid" null domain value minted silently.
        var ex = Assert.Throws<ArgumentException>(
            () => ParseResult.Failure<int>(Array.Empty<ParseError>()));
        Assert.Equal("errors", ex.ParamName);
        Assert.Contains("empty", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Failure_ErrorListContainingNull_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(
            () => ParseResult.Failure<int>(new ParseError?[] { new("p", "OutOfRange"), null }!));
        Assert.Equal("errors", ex.ParamName);
        Assert.Contains("null", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Failure_SnapshotsErrorList_SoLaterMutationDoesNotChangeResult()
    {
        var errors = new List<ParseError> { new("a", "MissingRequired") };
        var result = ParseResult.Failure<int>(errors);

        errors.Add(new ParseError("b", "OutOfRange"));
        errors.Clear();

        Assert.False(result.IsSuccess);
        Assert.Single(result.Errors);
        Assert.Equal("a", result.Errors[0].Path);
    }

    /// <summary>
    /// The snapshot is handed out read-only. A snapshot exposed as the array
    /// behind it is a snapshot a receiver casts back and writes an element
    /// into, which changes a result it did not produce. `README.md`: a value
    /// never changes after it exists.
    /// </summary>
    [Fact]
    public void FailureErrors_CannotBeWrittenThroughACastBack()
    {
        var one = ParseResult.Failure<int>(new ParseError("a", "Required"));
        var many = ParseResult.Failure<int>(
            new List<ParseError> { new("a", "Required"), new("b", "OutOfRange") });

        foreach (var errors in new[] { one.Errors, many.Errors })
        {
            Assert.IsNotType<ParseError[]>(errors);
            Assert.Throws<NotSupportedException>(
                () => ((IList<ParseError>)errors)[0] = new ParseError("z", "Z"));
            Assert.Throws<NotSupportedException>(
                () => ((IList<ParseError>)errors).Add(new ParseError("z", "Z")));
        }

        Assert.Equal("a", one.Errors[0].Path);
        Assert.Equal("a", many.Errors[0].Path);
    }
}
