using System;
using System.IO;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// A function's page quotes the callers' rows that took its outcomes (#1278
/// D): a row counts wherever it runs, so <c>Clamp</c>'s page says which of
/// <c>Price</c>'s rows took the side its own row does not, with the call and
/// what it gave. A function no caller's row credits has no such section.
/// </summary>
[Collection("CliConsole")]
public sealed class DocsCallerCreditTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-docs-callers-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    private const string Source = """
        module Test.Docs.Through

        error GateError {
            TooBig
        }

        pure Clamp(n: Integer): Integer
            rejects GateError
            check n <= 100 rejects GateError.TooBig
            verify "below zero" {
                (-5) == 0
                (500) rejects GateError.TooBig
            }
        {
            if (n < 0) {
                return 0;
            }
            return n;
        }

        pure Price(n: Integer): Integer
            rejects GateError
            verify "Price" {
                (3) == 30
                (300) rejects GateError.TooBig
            }
        {
            let clamped = Clamp(n);
            return clamped * 10;
        }

        """;

    /// <summary>The page section of one function: its heading up to the next.</summary>
    private static string Section(string page, string heading)
    {
        var start = page.IndexOf(heading, StringComparison.Ordinal);
        Assert.True(start >= 0, $"no `{heading}` on the page");
        var next = page.IndexOf("\n### ", start + heading.Length, StringComparison.Ordinal);
        return next < 0 ? page[start..] : page[start..(next + 1)];
    }

    [Fact]
    public void TheHelpersPage_QuotesTheCallersRow_AndTheCallersPageHasNoSuchSection()
    {
        var input = Path.Combine(_dir, "root");
        CliCommandHarness.MakeRoot(input);
        File.WriteAllText(Path.Combine(input, "Module.trulic"), Source);
        File.WriteAllText(Path.Combine(input, "trulic.json"), "{}");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(input, "compile");

        Assert.True(exit == 0, output);
        var page = File.ReadAllText(Path.Combine(input, "docs", "generated", "Test.Docs.Through.md"));
        Assert.Equal(
            """
            ### `pure Clamp(n: Integer): Integer`

            **Obligations:** Happy paths 1/1 · Rejections 1/1

            **Rejects:** `GateError`

            **Preconditions:**

            - `n <= 100` rejects `GateError.TooBig`

            **Verified behaviors:**

            - **below zero** _[verified]_
              - `-5` == 0
              - `500` rejects GateError.TooBig

            **Verified through callers:** 2 outcomes · 2 by example (1 through callers: Price "Price")

            - `Clamp(3) → 3 (via Price "Price": (3) == 30)`
            """,
            Section(page, "### `pure Clamp(").TrimEnd('\n'));
        Assert.DoesNotContain("Verified through callers", Section(page, "### `pure Price("), StringComparison.Ordinal);
    }
}
