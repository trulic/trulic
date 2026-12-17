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
                return 0
            }
            return n
        }

        pure Price(n: Integer): Integer
            rejects GateError
            verify "Price" {
                (100) == 1000
                (300) rejects GateError.TooBig
            }
        {
            let clamped = Clamp(n)
            return clamped * 10
        }

        """;

    private const string SecretSource = """
        module Test.Docs.Through

        tag Secret propagates blocks [Logging]

        pure Mask(pin: @Secret Integer, n: Integer): Integer
            verify "mask" {
                (1234, 5) == 5
            }
        {
            if (n > 10) {
                return 10
            }
            return n
        }

        pure Login(code: @Secret Integer, n: Integer): Integer
            verify "login" {
                (-9876, 20) == 10
            }
        {
            return Mask(code, n)
        }

        """;

    private const string TaggedPayloadSource = """
        module Test.Docs.Payloads

        tag Secret propagates blocks [Logging]

        union Credential { Card(@Secret Pin: Integer) }

        union Pair { Both(@Secret Pin: Integer, N: Integer) }

        error AuthError { Denied(@Secret Pin: Integer) }

        shape User {
            @Secret
            Pin: Integer
            N: Integer
        }

        pure CheckCard(c: Credential, n: Integer): Integer
            verify "card" { (Credential.Card(1), 5) == 5 }
        {
            return n > 10 ? 10 : n
        }

        pure CheckPair(c: Pair, n: Integer): Integer
            verify "pair" { (Pair.Both { Pin: 1, N: 2 }, 5) == 5 }
        {
            return n > 10 ? 10 : n
        }

        pure CheckCards(c: List<Credential>, n: Integer): Integer
            verify "cards" { ([Credential.Card(1)], 5) == 5 }
        {
            return n > 10 ? 10 : n
        }

        pure CheckUser(c: User, n: Integer): Integer
            verify "user" { (User { Pin: 1, N: 2 }, 5) == 5 }
        {
            return n > 10 ? 10 : n
        }

        pure Deny(pin: Integer, n: Integer): AuthError
            verify "deny" { (1, 10) == AuthError.Denied(0) }
        {
            if (n > 10) {
                return AuthError.Denied(pin)
            }
            return AuthError.Denied(0)
        }

        pure Login(card: Credential, pair: Pair, cards: List<Credential>, user: User, pin: @Secret Integer, n: Integer): AuthError
            verify "login" {
                (Credential.Card(987651), Pair.Both { Pin: 987652, N: 2 }, [Credential.Card(987654)], User { Pin: 987655, N: 2 }, 987653, 20) == AuthError.Denied(987653)
            }
        {
            let a = CheckCard(card, n)
            let b = CheckPair(pair, n)
            let c = CheckCards(cards, n)
            let d = CheckUser(user, n)
            return Deny(pin, n)
        }

        """;

    /// <summary>
    /// A page quotes no secret a variant, an error kind, a list of variants or
    /// a shape carries in a caller's call (ADR-0017): each rendering that may
    /// show a tagged field reads <c>[redacted]</c>, on the Markdown page and in
    /// the JSON artifact.
    /// </summary>
    [Fact]
    public void ThePages_RedactATaggedFieldInEveryRenderingOfACallersCall()
    {
        var input = Path.Combine(_dir, "root");
        CliCommandHarness.MakeRoot(input);
        File.WriteAllText(Path.Combine(input, "Module.trulic"), TaggedPayloadSource);
        File.WriteAllText(Path.Combine(input, "trulic.json"), """{ "docs": { "formats": ["markdown", "json"] } }""");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(input, "compile");

        Assert.True(exit == 0, output);
        var generated = Path.Combine(input, "docs", "generated");
        var page = File.ReadAllText(Path.Combine(generated, "Test.Docs.Payloads.md"));
        var row = "(via Login \"login\": (Credential.Card([redacted]), Pair.Both { Pin: [redacted], N: 2 }, "
            + "[Credential.Card([redacted])], User { Pin: [redacted], N: 2 }, [redacted], 20) == AuthError.Denied([redacted]))";
        Assert.Equal(
            [
                $"- `CheckCard([redacted], 20) → 10 {row}`",
                $"- `CheckPair([redacted], 20) → 10 {row}`",
                $"- `CheckCards([redacted], 20) → 10 {row}`",
                $"- `CheckUser([redacted], 20) → 10 {row}`",
                $"- `Deny([redacted], 20) → [redacted] {row}`",
            ],
            page.ReplaceLineEndings("\n").Split('\n').Where(line => line.StartsWith("- `", StringComparison.Ordinal) && line.Contains(" → ", StringComparison.Ordinal)).ToArray());
        var artifacts = Directory.GetFiles(generated, "*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".md", StringComparison.Ordinal) || path.EndsWith(".json", StringComparison.Ordinal))
            .ToList();
        Assert.Contains(artifacts, path => path.EndsWith(".json", StringComparison.Ordinal));
        foreach (var secret in new[] { "987651", "987652", "987653", "987654", "987655" })
            Assert.All(artifacts, path => Assert.DoesNotContain(secret, File.ReadAllText(path), StringComparison.Ordinal));
    }

    /// <summary>The page section of one function: its heading up to the next.</summary>
    private static string Section(string page, string heading)
    {
        var start = page.IndexOf(heading, StringComparison.Ordinal);
        Assert.True(start >= 0, $"no `{heading}` on the page");
        var next = page.IndexOf("\n<a id=\"/declarations/", start + heading.Length, StringComparison.Ordinal);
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
            ### `pure Clamp`(n: `Integer`): `Integer`

            **Rejects:** [GateError](Test.Docs.Through.md#/declarations/error/476174654572726f72)

            **Preconditions:**

            - `n <= 100` rejects `GateError.TooBig`

            **Rule:** conditional

            | when | result | shown by |
            |---|---|---|
            | n is less than 0 (`n < 0`) | `0` | ["below zero", row 1](Test.Docs.Through.md#/functions/Clamp/verify/1/row/1) |
            | n is at least 0 | `n` | ["Price", row 1](Test.Docs.Through.md#/functions/Price/verify/1/row/1) |

            **Called by Trulic functions:** [Test.Docs.Through.Price](Test.Docs.Through.md#/declarations/function/5072696365)

            **Verified behaviors:**

            - **below zero** _[verified]_ — listed examples checked
              - <a id="/functions/Clamp/verify/1/row/1"></a>`-5` == 0 _[verified]_ — returned `0`
              - <a id="/functions/Clamp/verify/1/row/2"></a>`500` rejects GateError.TooBig _[verified]_ — rejected

            **Verified through callers:** 4 outcomes · 4 by example (1 through callers: Price "Price")

            - `Clamp(100) → 100 (via Price "Price": (100) == 1000)`

            **Evidence:** 4 outcomes · 4 by rows · CC 3

            **Mutation:** 4 variants · 3 by rows · 1 equivalent (Z3)

            - `n <= 100 -> true` (occurrence 1) caught by `Test.Docs.Through.Clamp` ["below zero", row 2](Test.Docs.Through.md#/functions/Clamp/verify/1/row/2), `Test.Docs.Through.Price` ["Price", row 2](Test.Docs.Through.md#/functions/Price/verify/1/row/2)
            - `<= -> <` (occurrence 1) caught by `Test.Docs.Through.Price` ["Price", row 1](Test.Docs.Through.md#/functions/Price/verify/1/row/1)
            - `if (n < 0) { … } -> (removed)` (occurrence 1) caught by `Test.Docs.Through.Clamp` ["below zero", row 1](Test.Docs.Through.md#/functions/Clamp/verify/1/row/1)
            """.ReplaceLineEndings("\n"),
            Section(page, "### `pure Clamp`(").TrimEnd('\n'));
        Assert.DoesNotContain("Verified through callers", Section(page, "### `pure Price`("), StringComparison.Ordinal);
    }

    /// <summary>
    /// The quotes on the callee's page redact as each page redacts its own
    /// rows (review r4438976623, ADR-0017): the argument at Mask's @Secret
    /// parameter and the input of Login's row at Login's @Secret parameter
    /// read `[redacted]`, so the secret appears nowhere on the page.
    /// </summary>
    [Fact]
    public void TheHelpersPage_RedactsTheSecretsOfTheCallersRow()
    {
        var input = Path.Combine(_dir, "root");
        CliCommandHarness.MakeRoot(input);
        File.WriteAllText(Path.Combine(input, "Module.trulic"), SecretSource);
        File.WriteAllText(Path.Combine(input, "trulic.json"), "{}");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(input, "compile");

        Assert.True(exit == 0, output);
        var page = File.ReadAllText(Path.Combine(input, "docs", "generated", "Test.Docs.Through.md"));
        Assert.Equal(
            """
            ### `pure Mask`(pin: @Secret `Integer`, n: `Integer`): `Integer`

            **Rule:** conditional

            | when | result | shown by |
            |---|---|---|
            | n is greater than 10 (`n > 10`) | `10` | ["login", row 1](Test.Docs.Through.md#/functions/Login/verify/1/row/1) |
            | n is at most 10 | `n` | ["mask", row 1](Test.Docs.Through.md#/functions/Mask/verify/1/row/1) |

            **Called by Trulic functions:** [Test.Docs.Through.Login](Test.Docs.Through.md#/declarations/function/4c6f67696e)

            **Verified behaviors:**

            - **mask** _[verified]_ — listed examples checked
              - <a id="/functions/Mask/verify/1/row/1"></a>`([redacted], 5)` == 5 _[verified]_ — returned a value

            **Verified through callers:** 2 outcomes · 2 by example (1 through callers: Login "login")

            - `Mask([redacted], 20) → 10 (via Login "login": ([redacted], 20) == 10)`

            **Evidence:** 2 outcomes · 2 by rows · CC 2

            **Mutation:** 3 variants · 2 by rows · 1 equivalent (Z3)
            """.ReplaceLineEndings("\n"),
            Section(page, "### `pure Mask`(").TrimEnd('\n'));
        Assert.DoesNotContain("9876", page, StringComparison.Ordinal);
    }
}
