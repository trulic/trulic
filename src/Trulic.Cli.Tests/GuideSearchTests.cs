using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>The guide search reads each passage that the page discloses and opens it at its own address.</summary>
public sealed class GuideSearchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-guide-search-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private const string Payouts = """
        module Settle.Long.Department.Payouts

        rationale {
          The spare cent goes to the second recipient.
        }

        tag Restricted redacts

        error SplitError { Negative }

        /// Splits a payment in two halves on the cent grid.
        pure Allocate(total: Rational, _pin: @Restricted Integer): Rational
          rejects SplitError
          check total >= 0.0 rejects SplitError.Negative
        {
          return total / 2.0 rounded Floor by 0.01

          verify "the first recipient gets the cent" {
            (0.01, 7845123) == 0.0
            (0.05, 7845124) == 0.03
            (-1.0, 1) rejects SplitError.Negative
          }
        }
        """;

    private const string Ledger = """
        module Settle.Ledger

        error SplitError { Negative }

        /// Gives the leftover cent to the first part.
        pure Allocate(total: Rational): Rational
          rejects SplitError
          check total >= 0.0 rejects SplitError.Negative
        {
          return total - (total / 2.0 rounded Floor by 0.01)

          verify "the first recipient gets the cent" {
            (0.01) == 0.01
            (-1.0) rejects SplitError.Negative
          }
        }

        error Fault { Bad }

        union State {
          Draft
          Paid
          Closed
          transitions {
            Pay(n: Integer) {
              Draft => Paid when n > 100
              Draft => Paid
                check n != 7 rejects Fault.Bad because "seven is a reserved amount"
            }
            Close: Paid => Closed
            never ever Closed => Draft because "closed invoices stay closed"

            verify "pay" {
              Pay(Draft, 101) == Paid
              Pay(Draft, 5) == Paid
              Pay(Draft, 7) rejects Fault.Bad
              Close(Paid) == Closed
            }
          }
        }

        shape Counter {
          Count: Integer
          transitions {
            Bump: _ => with { Count: Count + 1 }
            Bump(n: Integer): _ => with { Count: Count + n }
            verify "increments" {
              Bump(Counter { Count: 1 }) is { Count: 2 }
              Bump(Counter { Count: 1 }, 3) is { Count: 4 }
            }
          }
        }
        """;

    private const string LedgerModule = "m-Settle.Ledger";
    private const string PayoutsModule = "m-Settle.Long.Department.Payouts";

    private const string AllocateQuestions = LedgerModule + "/declarations/function/416c6c6f63617465/questions/";
    private const string PayQuestions = LedgerModule + "/declarations/union/5374617465/questions/";

    // Each passage a reader can find, in page order: its address, its kind, the result it carries,
    // and words the reader can search for. Written from the fixture, not read from the page.
    private static readonly (string Id, string Kind, string? Verdict, string Words)[] Expected =
    [
        (LedgerModule + "/functions/Allocate/check/0", "Check", null, "total &gt;= 0.0"),
        (LedgerModule + "/functions/Allocate/rule", "Rule", null, "rounded Floor by 0.01"),
        (LedgerModule + "/functions/Allocate/verify/1", "Examples", "verified", "the first recipient gets the cent"),
        (AllocateQuestions, "Generated question", null, "What should Allocate do when total is 0.00?"),
        (AllocateQuestions, "Generated question", null, "Should Allocate return a value when total is -0.01?"),
        (LedgerModule + "/declarations/function/416c6c6f63617465/description", "Author’s description", null, "Gives the leftover cent to the first part."),
        (LedgerModule + "/unions/State/transitions/Pay/Draft-Paid/arrow/1", "Arrow", null, "n &gt; 100"),
        (LedgerModule + "/unions/State/transitions/Pay/Draft-Paid/arrow/2", "Arrow", null, "seven is a reserved amount"),
        (LedgerModule + "/unions/State/transitions/Close/Paid-Closed", "Arrow", null, "Closed"),
        (LedgerModule + "/unions/State/never/1", "Never", null, "closed invoices stay closed"),
        (LedgerModule + "/unions/State/verify/1", "Examples", "verified", "pay"),
        (PayQuestions, "Generated question", null, "Should Pay accept 8 on Draft?"),
        (PayQuestions, "Generated question", null, "Should Pay accept -1 on Draft?"),
        (PayQuestions, "Generated question", null, "Should Pay accept 0 on Draft?"),
        (PayQuestions, "Generated question", null, "Should Pay accept 1 on Draft?"),
        (PayQuestions, "Generated question", null, "Should Pay accept 6 on Draft?"),
        (LedgerModule + "/shapes/Counter/commands/Bump@0/0", "Arrow", null, "Count + 1"),
        (LedgerModule + "/shapes/Counter/commands/Bump@1/0", "Arrow", null, "Count + n"),
        (LedgerModule + "/shapes/Counter/verify/1", "Examples", "verified", "increments"),
        (PayoutsModule + "/rationale", "Rationale", null, "The spare cent goes to the second recipient."),
        (PayoutsModule + "/functions/Allocate/check/0", "Check", null, "total &gt;= 0.0"),
        (PayoutsModule + "/functions/Allocate/rule", "Rule", null, "rounded Floor by 0.01"),
        (PayoutsModule + "/functions/Allocate/verify/1", "Examples", "failed", "the first recipient gets the cent"),
        (PayoutsModule + "/declarations/function/416c6c6f63617465/description", "Author’s description", null, "Splits a payment in two halves on the cent grid."),
    ];

    private string Build(string ledger)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"formats":["markdown","html"]}}""");
        File.WriteAllText(Path.Combine(_root, "Payouts.trulic"), Payouts);
        File.WriteAllText(Path.Combine(_root, "Ledger.trulic"), ledger);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.True(exit == 1, output);
        Assert.Contains("FAIL Payouts.trulic", output);
        return Path.Combine(_root, "docs", "generated");
    }

    private static readonly Regex PassageTag = new(
        "<(?<tag>[a-z]+)[^>]* id=\"(?<id>[^\"]+)\" data-passage=\"(?<kind>[^\"]+)\"(?: data-verdict=\"(?<verdict>[^\"]+)\")?>",
        RegexOptions.CultureInvariant);

    private static List<(string Id, string Kind, string? Verdict, string Line)> Passages(string html) =>
        [.. html.Split('\n').SelectMany(line => PassageTag.Matches(line).Cast<Match>().Select(m => (
            m.Groups["id"].Value,
            m.Groups["kind"].Value,
            m.Groups["verdict"].Success ? m.Groups["verdict"].Value : null,
            Line: line)))];

    // A passage that starts with an anchor reads the rest of its line; a block passage reads to its end.
    private static string TextOf(string html, (string Id, string Kind, string? Verdict, string Line) passage)
    {
        var start = html.IndexOf("id=\"" + passage.Id + "\"", StringComparison.Ordinal);
        var end = passage.Kind is "Rationale" or "Rule" or "Author’s description"
            ? html.IndexOf(passage.Kind == "Rule" ? "</section>" : "</aside>", start, StringComparison.Ordinal)
            : html.IndexOf('\n', start);
        if (passage.Kind == "Rationale") end = html.IndexOf("</details>", start, StringComparison.Ordinal);
        if (passage.Kind == "Rule" && passage.Line.StartsWith("<details", StringComparison.Ordinal))
            end = html.IndexOf("</details>", start, StringComparison.Ordinal);
        return html.Substring(start, end - start);
    }

    [Fact]
    public void EachDisclosedPassage_HasItsOwnAddress_Owner_AndResult()
    {
        var output = Build(Ledger);
        var html = File.ReadAllText(Path.Combine(output, "index.html"));
        var passages = Passages(html);

        Assert.Equal(passages.Count, passages.Select(p => p.Id).Distinct().Count());
        Assert.Equal(Expected.Select(e => (e.Id, e.Kind, e.Verdict)),
            passages.Select(p => (Regex.Replace(p.Id, @"(?<=/questions/)[A-F0-9]{64}$", ""), p.Kind, p.Verdict)));
        foreach (var (expected, passage) in Expected.Zip(passages))
            Assert.Contains(expected.Words, TextOf(html, passage));

        // Two owners use one title; each block keeps its own address and its own result.
        var titled = passages.Where(p => TextOf(html, p).Contains("the first recipient gets the cent", StringComparison.Ordinal)).ToList();
        Assert.Equal(new[] { (LedgerModule, "verified"), (PayoutsModule, "failed") },
            titled.Select(p => (p.Id.Substring(0, p.Id.IndexOf('/')), p.Verdict!)));

        // A failed block does not judge its rows: each row keeps the result of its own run.
        var rows = Regex.Matches(html, "id=\"" + Regex.Escape(PayoutsModule) + "/functions/Allocate/verify/1/row/(\\d)\"[^>]* data-result=\"([a-z]+)\"")
            .Cast<Match>().Select(m => (m.Groups[1].Value, m.Groups[2].Value));
        Assert.Equal(new[] { ("1", "verified"), ("2", "failed"), ("3", "verified") }, rows);

        // The search reads the page, so a protected value is nowhere on it.
        Assert.DoesNotContain("7845123", html);
        Assert.DoesNotContain("7845124", html);
    }

    [Fact]
    public void EveryLink_OpensAnAddressOfTheSameBuild_InBothFormats()
    {
        var output = Build(Ledger);
        var html = File.ReadAllText(Path.Combine(output, "index.html"));
        var ids = Regex.Matches(html, " id=\"([^\"]+)\"").Cast<Match>().Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var targets = Regex.Matches(html, "href=\"#([^\"]+)\"").Cast<Match>().Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Contains(targets, t => t.Contains("/verify/1/row/2", StringComparison.Ordinal));
        Assert.Empty(targets.Where(t => !ids.Contains(t)));

        var pages = Directory.GetFiles(output, "*.md").ToDictionary(path => Path.GetFileName(path), File.ReadAllText, StringComparer.Ordinal);
        var links = pages.Values.SelectMany(page => Regex.Matches(page, @"\]\(([A-Za-z.]+\.md)#([^)]+)\)").Cast<Match>())
            .Select(m => (File: m.Groups[1].Value, Fragment: m.Groups[2].Value)).Distinct().ToList();
        Assert.NotEmpty(links);
        Assert.Empty(links.Where(link => !pages.TryGetValue(link.File, out var page)
            || !page.Contains("<a id=\"" + link.Fragment + "\"></a>", StringComparison.Ordinal)));
    }

    [Fact]
    public void ATitleEdit_ChangesTheWordsThatFindTheBlock_AndKeepsItsAddressAndResult()
    {
        var before = Passages(File.ReadAllText(Path.Combine(Build(Ledger), "index.html")));
        var html = File.ReadAllText(Path.Combine(Build(Ledger.Replace("\"the first recipient gets the cent\"", "\"the first part keeps the cent\"", StringComparison.Ordinal)), "index.html"));
        var after = Passages(html);

        Assert.Equal(before.Select(p => (p.Id, p.Kind, p.Verdict)), after.Select(p => (p.Id, p.Kind, p.Verdict)));
        var block = after.Single(p => p.Id == LedgerModule + "/functions/Allocate/verify/1");
        Assert.Contains("the first part keeps the cent", TextOf(html, block));
        Assert.DoesNotContain("the first recipient gets the cent", TextOf(html, block));
        Assert.Contains("the first recipient gets the cent", TextOf(html, after.Single(p => p.Id == PayoutsModule + "/functions/Allocate/verify/1")));
    }
}
