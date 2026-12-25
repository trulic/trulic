using System;
using System.Globalization;
using System.Threading;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.Runtime;

/// <summary>
/// #471 (runtime half): every runtime wrapper's <c>ToString</c> must render with
/// invariant culture. Under a comma-decimal locale (e.g. sv-SE) the default
/// <c>ToString()</c> would render <c>Some(1,5)</c> / <c>[1,5, 2,5]</c> — the
/// decimal comma colliding with the element separator — making captured verify
/// traces and diagnostics depend on the CI machine's locale. Each wrapper also
/// implements <see cref="IFormattable"/> so it participates in
/// VerificationContext.FormatValue's invariant path.
/// </summary>
public class RuntimeCultureFormattingTests
{
    private static void InCulture(string name, Action body)
    {
        var culture = CultureInfo.GetCultureInfo(name);
        var prevCulture = Thread.CurrentThread.CurrentCulture;
        var prevUiCulture = Thread.CurrentThread.CurrentUICulture;
        Thread.CurrentThread.CurrentCulture = culture;
        Thread.CurrentThread.CurrentUICulture = culture;
        try { body(); }
        finally
        {
            Thread.CurrentThread.CurrentCulture = prevCulture;
            Thread.CurrentThread.CurrentUICulture = prevUiCulture;
        }
    }

    [Fact]
    public void Option_ToString_IsInvariant() =>
        InCulture("sv-SE", () => Assert.Equal("Some(1.5)", Option.Some(1.5m).ToString()));

    [Fact]
    public void Result_Ok_ToString_IsInvariant() =>
        InCulture("sv-SE", () => Assert.Equal("Ok(1.5)", Result.Ok<decimal, string>(1.5m).ToString()));

    [Fact]
    public void Result_Error_ToString_IsInvariant() =>
        InCulture("sv-SE", () => Assert.Equal("Error(2.5)", Result.Error<string, decimal>(2.5m).ToString()));

    [Fact]
    public void TrulicList_ToString_IsInvariant() =>
        InCulture("sv-SE", () => Assert.Equal("[1.5, 2.5]", TrulicList.Of(1.5m, 2.5m).ToString()));

    [Fact]
    public void TrulicMap_ToString_IsInvariant() =>
        InCulture("sv-SE", () => Assert.Equal("{\"k\": 1.5}", TrulicMap.Of(("k", 1.5m)).ToString()));

    [Fact]
    public void ParseResult_Success_ToString_IsInvariant() =>
        InCulture("sv-SE", () => Assert.Equal("Success(1.5)", ParseResult.Success(1.5m).ToString()));

    [Fact]
    public void NestedWrappers_ToString_IsInvariant() =>
        InCulture("sv-SE", () =>
            Assert.Equal("Some([1.5, 2.5])", Option.Some(TrulicList.Of(1.5m, 2.5m)).ToString()));

    [Fact]
    public void Option_IFormattable_UsesInvariant_WhenProviderNull() =>
        InCulture("sv-SE", () =>
            Assert.Equal("Some(1.5)", ((IFormattable)Option.Some(1.5m)).ToString(null, null)));

    [Fact]
    public void TrulicList_IFormattable_HonorsProvidedCulture() =>
        // Passing an explicit culture is honored (proper IFormattable contract);
        // only the default ToString() forces invariant.
        Assert.Equal("[1,5, 2,5]",
            ((IFormattable)TrulicList.Of(1.5m, 2.5m)).ToString(null, CultureInfo.GetCultureInfo("sv-SE")));

    [Fact]
    public void AHeldDate_HonorsTheCultureThatTheHostNames()
    {
        IFormattable day = Option.Some(new DateOnly(2026, 2, 1));
        Assert.Equal("Some(01/02/2026)", day.ToString(null, CultureInfo.GetCultureInfo("en-GB")));
        Assert.Equal("Some(2026-02-01)", day.ToString(null, null));
    }

    [Fact]
    public void IFormattable_HonorsFormatString()
    {
        // The format argument is threaded through to wrapped values, honoring
        // the full IFormattable contract (format AND provider).
        Assert.Equal("Some(1.500)",
            ((IFormattable)Option.Some(1.5m)).ToString("F3", CultureInfo.InvariantCulture));
        Assert.Equal("[1.50, 2.50]",
            ((IFormattable)TrulicList.Of(1.5m, 2.5m)).ToString("F2", CultureInfo.InvariantCulture));
        Assert.Equal("Ok(1.50)",
            ((IFormattable)Result.Ok<decimal, string>(1.5m)).ToString("F2", CultureInfo.InvariantCulture));
    }
}
