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
    public void DefaultParseResult_IsSuccessEmpty()
    {
        // default(struct) must behave as an empty success so a host's
        // `default` slot never throws on Errors enumeration.
        var result = default(ParseResult<int>);
        Assert.True(result.IsSuccess);
        Assert.Empty(result.Errors);
    }
}
