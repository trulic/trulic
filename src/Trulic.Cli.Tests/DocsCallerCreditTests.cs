using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// A function's page quotes the callers' rows that took its outcomes (#1278
/// D): a row counts wherever it runs, so <c>Clamp</c>'s page says which of
/// <c>Price</c>'s rows took the side its own row does not, with the call and
/// what it gave. A function no caller's row credits has no such section.
/// </summary>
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
        {
            if (n < 0) {
                return 0
            }
            return n

            verify "below zero" {
                (-5) == 0
                (500) rejects GateError.TooBig
            }
        }

        pure Price(n: Integer): Integer
            rejects GateError
        {
            let clamped = Clamp(n)
            return clamped * 10

            verify "Price" {
                (100) == 1000
                (300) rejects GateError.TooBig
            }
        }

        """;

    [Fact]
    public void HelperCreditsAProtectedExampleWithoutNamingTheRow()
    {
        CliCommandHarness.MakeRoot(_dir);
        File.WriteAllText(Path.Combine(_dir, "Module.trulic"),
            Source.Replace("pure Price", "tag Secret redacts\n@Secret\npure Price", StringComparison.Ordinal)
                .Replace("verify \"Price\"", "verify \"ProtectedRow329\"", StringComparison.Ordinal));
        File.WriteAllText(Path.Combine(_dir, "trulic.json"), """{"docs":{"formats":["markdown","html","json"]}}""");
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.True(exit == 0, output);
        var path = Path.Combine(_dir, "docs", "generated");
        Assert.Contains("| n is at least 0 | `n` | Protected example |",
            File.ReadAllText(Path.Combine(path, "Test.Docs.Through.md")), StringComparison.Ordinal);
        Assert.Contains("<div class=\"shown-by\"><span>Protected example</span></div>",
            File.ReadAllText(Path.Combine(path, "index.html")), StringComparison.Ordinal);
        Assert.DoesNotContain("ProtectedRow329", File.ReadAllText(Path.Combine(path, "docs.json")), StringComparison.Ordinal);
    }

    private const string SecretSource = """
        module Test.Docs.Through

        tag Secret propagates redacts

        pure Mask(pin: @Secret Integer, n: Integer): Integer
        {
            if (n > 10) {
                return 10
            }
            return n

            verify "mask" {
                (1234, 5) == 5
            }
        }

        pure Login(code: @Secret Integer, n: Integer): Integer
        {
            return Mask(code, n)

            verify "login" {
                (-9876, 20) == 10
            }
        }

        """;

    private const string TaggedPayloadSource = """
        module Test.Docs.Payloads

        tag Secret propagates redacts

        union Credential { Card(@Secret Pin: Integer) }

        union Pair { Both(@Secret Pin: Integer, N: Integer) }

        error AuthError { Denied(@Secret Pin: Integer) }

        shape User {
            @Secret
            Pin: Integer
            N: Integer
        }

        pure CheckCard(c: Credential, n: Integer): Integer
        {
            return n > 10 ? 10 : n

            verify "card" { (Credential.Card(1), 5) == 5 }
        }

        pure CheckPair(c: Pair, n: Integer): Integer
        {
            return n > 10 ? 10 : n

            verify "pair" { (Pair.Both { Pin: 1, N: 2 }, 5) == 5 }
        }

        pure CheckCards(c: List<Credential>, n: Integer): Integer
        {
            return n > 10 ? 10 : n

            verify "cards" { ([Credential.Card(1)], 5) == 5 }
        }

        pure CheckUser(c: User, n: Integer): Integer
        {
            return n > 10 ? 10 : n

            verify "user" { (User { Pin: 1, N: 2 }, 5) == 5 }
        }

        pure Deny(pin: Integer, n: Integer): AuthError
        {
            if (n > 10) {
                return AuthError.Denied(pin)
            }
            return AuthError.Denied(0)

            verify "deny" { (1, 10) == AuthError.Denied(0) }
        }

        pure Login(card: Credential, pair: Pair, cards: List<Credential>, user: User, pin: @Secret Integer, n: Integer): AuthError
        {
            let a = CheckCard(card, n)
            let b = CheckPair(pair, n)
            let c = CheckCards(cards, n)
            let d = CheckUser(user, n)
            return Deny(pin, n)

            verify "login" {
                (Credential.Card(987651), Pair.Both { Pin: 987652, N: 2 }, [Credential.Card(987654)], User { Pin: 987655, N: 2 }, 987653, 20) == AuthError.Denied(987653)
            }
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

            **Generated questions**

            Ask the policy owner for the expected result. Each replay shows what the current rule does.

            - <a id="/declarations/function/436c616d70/questions/3B54BBC008EC87197EEEE9D76B4DE59B92CC4E94F0C1BD6A1BB3657D2988C889"></a>**What should Clamp do when n is 100?**
              `Clamp(100)` returned `100`. Based on ["below zero", row 1](Test.Docs.Through.md#/functions/Clamp/verify/1/row/1).
            - <a id="/declarations/function/436c616d70/questions/D49D702469989565DD5137713C51BBA85F2FA1BC5E8DD816D246B0FC5CD66B24"></a>**Should Clamp return a value when n is -1?**
              `Clamp(-1)` returned `0`. Based on ["below zero", row 1](Test.Docs.Through.md#/functions/Clamp/verify/1/row/1).
            - <a id="/declarations/function/436c616d70/questions/E04270017A297C8DD68FDCDE4397CEC6578CAED2DBEC9C0868193A3C1531CB7A"></a>**What should Clamp do when n is 0?**
              `Clamp(0)` returned `0`. Based on ["below zero", row 1](Test.Docs.Through.md#/functions/Clamp/verify/1/row/1).
            - <a id="/declarations/function/436c616d70/questions/BD13B439E3964EA6DC25EDC2706FF1C49B377F2BE05CE55B49D553280ED17730"></a>**What should Clamp do when n is 1?**
              `Clamp(1)` returned `1`. Based on ["below zero", row 1](Test.Docs.Through.md#/functions/Clamp/verify/1/row/1).
            - <a id="/declarations/function/436c616d70/questions/CFBFEFB2F152A9A7C107F539120DAD2CE733BAB6517B48FE23AEBF97FF2341A4"></a>**What should Clamp do when n is 101?**
              `Clamp(101)` rejected with `GateError.TooBig`. Based on ["below zero", row 1](Test.Docs.Through.md#/functions/Clamp/verify/1/row/1).
            - <a id="/declarations/function/436c616d70/questions/29743709F6F6467DE32CBC3C7331CEA03D25A22ADC8A4D43527D44DD9BB7737F"></a>**What should Clamp do when n is 99?**
              `Clamp(99)` returned `99`. Based on ["below zero", row 1](Test.Docs.Through.md#/functions/Clamp/verify/1/row/1).

            **Verified through callers:** 4 outcomes · 4 by example (1 through callers: Price "Price")

            - `Clamp(100) → 100 (via Price "Price": (100) == 1000)`

            **Discovered limits**

            Trulic found this limit in the current code. The author does not require it.

            - Every result is at least 0.

            _Proven for every input that the rule accepts, and checked by running 112 inputs. This does not show that any input reaches 0._

            **Evidence:** 4 outcomes · 4 by rows · CC 3

            **Mutation:** 4 changes · 3 caught by examples · 1 proved equivalent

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

            **Mutation:** 3 changes · 2 caught by examples · 1 proved equivalent
            """.ReplaceLineEndings("\n"),
            Section(page, "### `pure Mask`(").TrimEnd('\n'));
        Assert.DoesNotContain("9876", page, StringComparison.Ordinal);
    }

    private const string EmittingSource = """
        module Probe.Emits

        tag Secret propagates redacts

        union Audit {
          Coded(Code: String)
        }

        error GateError {
          TooBig(Code: Integer)
        }

        shape Badge {
          @Secret
          Pin: Integer
          Code: String
        }

        private pure Gate(region: String): Integer {
          emit Audit.Coded(region)
          return 1
        }

        pure Submit(region: String): Integer {
          return Gate(region)

          verify "decision" {
            ("PUB1") == 1 emits [Audit.Coded("PUB1")]
          }
        }

        private pure Route(region: String): Integer {
          emit Audit.Coded(region)
          if (region == "EU") {
            return 7
          }
          return 41
        }

        pure Price(region: String): Integer {
          return Route(region) + 1

          verify "price" {
            ("US") == 42 emits [Audit.Coded("US")]
            ("EU") == 5 emits [Audit.Coded("EU")]
            ("UK") == 42 emits [Audit.Coded("FR")]
          }
        }

        private pure Guard(n: Integer): Integer
          rejects GateError
          check n <= 10 rejects GateError.TooBig(4242)
        {
          emit Audit.Coded("G")
          return n + 600
        }

        pure Wrap(n: Integer): Integer
          rejects GateError
        {
          return Guard(n)

          verify "wrap" {
            (3) == 603 emits [Audit.Coded("G")]
            (30) rejects GateError.TooBig(4242)
          }
        }

        private pure Seal(region: String): @Secret Integer {
          emit Audit.Coded(region)
          return 7919000
        }

        pure Sealed(region: String): Boolean {
          return Seal(region) > 0

          verify "sealed" {
            ("S1") == true emits [Audit.Coded("S1")]
          }
        }

        private pure Issue(region: String): Badge {
          emit Audit.Coded(region)
          return Badge { Pin: 8282000, Code: region }
        }

        pure Issued(region: String): String {
          return Issue(region).Code

          verify "issued" {
            ("S2") == "S2" emits [Audit.Coded("S2")]
          }
        }
        """;

    /// <summary>
    /// A helper that emits is quoted with the value it returned (#1978), not
    /// the host's outcome that carries its events, on both routes a quote
    /// takes and for a caller's row that passes or fails. The value is the
    /// helper's own, so it differs from what the caller's row expects; the
    /// caller's row still checks its events, and a protected return stays
    /// hidden.
    /// </summary>
    [Fact]
    public void AnEmittingHelpersQuote_ShowsTheValueItReturned_InEveryFormat()
    {
        var input = Path.Combine(_dir, "root");
        CliCommandHarness.MakeRoot(input);
        File.WriteAllText(Path.Combine(input, "Module.trulic"), EmittingSource);
        File.WriteAllText(Path.Combine(input, "trulic.json"), """{ "docs": { "formats": ["markdown", "json", "html"] } }""");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(input, "compile", "--verbose");

        Assert.Equal(1, exit);
        Assert.Equal([
            "  FAIL Module.trulic(45,5) Price \"price\" row 2 (region = EU)",
            "  FAIL Module.trulic(46,5) Price \"price\" row 3 (region = UK)",
        ], output.ReplaceLineEndings("\n").Split('\n').Where(line => line.Contains("FAIL ", StringComparison.Ordinal)));
        (string Function, string[] Quotes)[] expected =
        [
            ("Gate", ["Gate(PUB1) → 1 (via Submit \"decision\": (\"PUB1\") == 1 emits [Audit.Coded(\"PUB1\")])"]),
            ("Route", [
                "Route(US) → 41 (via Price \"price\": (\"US\") == 42 emits [Audit.Coded(\"US\")])",
                "Route(EU) → 7 (via Price \"price\": (\"EU\") == 5 emits [Audit.Coded(\"EU\")])",
                "Route(UK) → 41 (via Price \"price\": (\"UK\") == 42 emits [Audit.Coded(\"FR\")])",
            ]),
            ("Guard", [
                "Guard(3) → 603 (via Wrap \"wrap\": (3) == 603 emits [Audit.Coded(\"G\")])",
                "Guard(30) → rejects GateError.TooBig(4242) (via Wrap \"wrap\": (30) rejects GateError.TooBig(4242))",
            ]),
            ("Seal", ["Seal(S1) → [redacted] (via Sealed \"sealed\": (\"S1\") == [redacted] emits [Audit.Coded([redacted])])"]),
            ("Issue", ["Issue(S2) → [redacted] (via Issued \"issued\": (\"S2\") == \"S2\" emits [Audit.Coded(\"S2\")])"]),
        ];
        var generated = Path.Combine(input, "docs", "generated");
        var markdown = File.ReadAllText(Path.Combine(generated, "Probe.Emits.md")).ReplaceLineEndings("\n");
        var html = File.ReadAllText(Path.Combine(generated, "index.html"));
        var json = File.ReadAllText(Path.Combine(generated, "docs.json"));
        var functions = JsonNode.Parse(json)!["modules"]![0]!["functions"]!.AsArray().Select(f => f!).ToList();
        foreach (var (function, quotes) in expected)
        {
            var credited = functions.Single(f => f["name"]!.GetValue<string>() == function);
            Assert.Equal(quotes, credited["callers"]!["quotes"]!.AsArray().Select(q => q!.GetValue<string>()));
            foreach (var quote in quotes)
            {
                Assert.Single(markdown.Split("- `" + quote + "`\n").Skip(1));
                Assert.Single(html.Split("<code>" + quote.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;") + "</code>").Skip(1));
            }
        }
        Assert.Equal(expected.Sum(e => e.Quotes.Length), functions.Sum(f => f["callers"]?["quotes"]?.AsArray().Count ?? 0));
        foreach (var text in new[] { markdown, html, json })
            foreach (var hidden in new[] { "7919000", "8282000", "DomainOutcome" })
                Assert.DoesNotContain(hidden, text, StringComparison.Ordinal);
    }
}
