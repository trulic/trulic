using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Compiler.Docs;
using Trulic.Testing;
using Trulic.Verification;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class PolicyQuestionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Read(string name) => File.ReadAllText(Path.Combine(_root, "docs", "generated", name));
    private static string Example(string name) => File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "examples", name + ".trulic"));

    private JsonElement[] Compile(string source, int exit = 0)
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """
            {"docs":{"formats":["markdown","json","html"]},"formatting":{"indentStyle":"Spaces2"}}
            """);
        File.WriteAllText(Path.Combine(_root, "Rules.trulic"), source);
        var run = CheckCommandTests.RunIn(_root, "compile", "--no-explore");
        Assert.True(run.Exit == exit, run.Output);
        var docs = JsonSerializer.Deserialize<JsonElement>(Read("docs.json"));
        var module = Assert.Single(docs.GetProperty("modules").EnumerateArray());
        var questions = module.TryGetProperty("policyQuestions", out var items) ? items.EnumerateArray().ToArray() : [];
        var markdown = Read(module.GetProperty("name").GetString() + ".md");
        var html = Read("index.html");
        foreach (var question in questions)
        {
            Assert.Equal(docs.GetProperty("revision").GetProperty("sourceDigest").GetString(), Text(question, "sourceDigest"));
            Assert.Contains(Text(question, "anchor"), markdown);
            Assert.Contains(Text(question, "anchor"), html);
            Assert.False(question.TryGetProperty("expected", out _));
        }
        Assert.Equal(questions.Length, questions.Select(Id).Distinct().Count());
        return questions;
    }

    private static string Text(JsonElement question, string field) => question.GetProperty(field).GetString()!;
    private static string Id(JsonElement question) => Text(question, "id");
    private static string Input(JsonElement question) => Text(question, "input");

    [Fact]
    public void ParcelQuestionsStayIndependentOfTheAnswer()
    {
        var source = Example("MutationStrengthened");
        var questions = Compile(source);
        Assert.Equal(["ParcelFee(-1)", "ParcelFee(0)", "ParcelFee(1)", "ParcelFee(21)", "ParcelFee(19)"], questions.Select(Input));
        var negative = Assert.Single(questions, q => Input(q) == "ParcelFee(-1)");
        Assert.Equal("returned", Text(negative, "execution"));
        Assert.Equal("5", Text(negative, "observed"));
        Assert.Equal("Should ParcelFee return a value when weightKg is -1?", Text(negative, "question"));
        Assert.Equal(questions.Select(q => q.GetRawText()), Compile(source).Select(q => q.GetRawText()));
        var answered = source.Replace("verify \"Bulk", "verify \"negative\" { (-1) == 5 }\n  verify \"Bulk");
        Assert.Equal(questions.Where(q => Id(q) != Id(negative)).Select(Id), Compile(answered).Select(Id));
    }

    [Fact]
    public void PaymentQuestionSurvivesAPolicyEditUntilAnExampleAnswersIt()
    {
        var source = Example("Orders");
        var minimum = source.Replace("amount == Total", "amount >= Total");
        var exact = Compile(source);
        Assert.Equal(["Pay(Order.Draft, 20.01)", "Pay(Order.Draft, 0.00)", "Pay(Order.Draft, 0.01)"], exact.Select(Input));
        var payment = Assert.Single(exact, q => Input(q) == "Pay(Order.Draft, 20.01)");
        Assert.Equal("Pay", Text(payment, "command"));
        Assert.Equal("Order", Text(payment.GetProperty("rule"), "name"));
        Assert.Equal("rejected", Text(payment, "execution"));
        Assert.Equal("OrderError.InvalidPayment", Text(payment, "observed"));
        Assert.Equal("Should Pay accept 20.01 on Order.Draft when Total is 20.00?", Text(payment, "question"));
        var another = Compile(source.Replace("2026-03-01T00:00", "2026-03-01T13:00"));
        Assert.Empty(another.Select(Id).Intersect(exact.Select(Id)));
        var changed = Compile(minimum);
        var allowed = Assert.Single(changed, q => Id(q) == Id(payment));
        Assert.Equal("returned", Text(allowed, "execution"));
        Assert.Equal("OrderStatus.Paid", Text(allowed, "observed"));
        const string rejected = "rejects OrderError.InvalidPayment";
        const string paid = "is { Status: OrderStatus.Paid }";
        static string Answer(string policy, string expectation) => policy.Replace("verify \"lifecycle\"", """
            verify "overpayment" { Pay(Order.Draft, 20.010) EXPECT }
                verify "lifecycle"
            """.Replace("EXPECT", expectation));
        var remaining = exact.Where(q => Id(q) != Id(payment)).Select(Id).ToArray();
        Assert.Equal(remaining, Compile(Answer(source, rejected)).Select(Id));
        Assert.Equal(remaining, Compile(Answer(minimum, paid)).Select(Id));
        Assert.Equal(remaining, Compile(Answer(minimum, rejected), 1).Select(Id));
    }

    [Fact]
    public void AProtectedRuleAndStaleResultsGiveNoQuestions()
    {
        var source = Example("MutationStrengthened");
        Assert.Empty(Compile(source.Replace("/// Flat", "tag Secret redacts\n/// Flat").Replace("pure ParcelFee", "@Secret\npure ParcelFee")));
        Assert.DoesNotContain("Generated questions", Read("index.html"));
        Assert.DoesNotContain("Generated questions", Read("Examples.MutationStrengthened.md"));
        var path = Path.Combine(_root, "Rules.trulic");
        File.WriteAllText(path, source);
        var run = VerifyRunner.RunFiles([path]);
        var digest = DocSystemBuilder.SourceDigest(run.Modules);
        var facts = new DocRunFacts
        {
            EvidenceRevision = digest,
            Claims = DocClaimStatusMap.Build(run.Modules, run.Results, run.SkippedClaims),
            PolicyQuestions = new PolicyQuestions(run, digest).For,
        };
        var current = DocSystemBuilder.Build(run.Modules, run.Analysis, run: facts).System;
        Assert.NotEmpty(Assert.Single(current.Modules).PolicyQuestions);
        File.WriteAllText(path, source.Replace("> 20", ">= 20"));
        var edited = VerifyRunner.RunFiles([path]);
        var stale = DocSystemBuilder.Build(edited.Modules, edited.Analysis, run: facts).System;
        Assert.True(stale.Revision!.StaleEvidence);
        Assert.Empty(Assert.Single(stale.Modules).PolicyQuestions);
    }

    [Fact]
    public void DecimalAnswersMatchByValueAndFaultsSupplyNoObservation()
    {
        const string source = """
            module Limits
            pure Price(total: Decimal): Boolean {
              return total >= 20.00
              verify "threshold" {
                (19.99) == false
                (20.00) == true
                (20.010) == true
              }
            }
            pure Add(n: Integer): Integer {
              return n >= 0 ? n + 9223372036854775807 : 0
              verify "rates" {
                (0) == 9223372036854775807
                (-1) == 0
              }
            }
            """;
        var questions = Compile(source);
        Assert.Equal(["Price(-0.01)", "Price(0.00)", "Price(0.01)"], questions.Select(Input));
    }

    [Fact]
    public void AnAnswerAppliesOnlyToTheSelectedOverload()
    {
        const string source = """
            module Orders
            error Fault { TooSmall }
            union State {
              Draft
              Paid
              transitions {
                Pay(n: Integer, _rush: Boolean): Draft => Paid
                  check n >= 5 rejects Fault.TooSmall
                Pay(n: Decimal, _rush: Boolean): Draft => Paid
                  check n >= 5.00 rejects Fault.TooSmall
                verify "whole" {
                  Pay(State.Draft, 5, true) == State.Paid
                  Pay(State.Draft, 4, true) rejects Fault.TooSmall
                }
                verify "fractional" {
                  Pay(State.Draft, 5.00, true) == State.Paid
                  Pay(State.Draft, 4.99, true) rejects Fault.TooSmall
                }
              }
            }
            """;
        var before = Compile(source);
        var zero = Assert.Single(before, q => Input(q) == "Pay(State.Draft, 0, true)");
        Assert.Equal("Pay(Integer, Boolean)", Text(zero, "command"));
        Assert.Equal("Pay(Decimal, Boolean)", Text(Assert.Single(before, q => Input(q) == "Pay(State.Draft, 0.00, true)"), "command"));
        Assert.Equal("Should Pay(Integer, Boolean) accept 0 for n on State.Draft?", Text(zero, "question"));
        var after = Compile(source.Replace("verify \"whole\" {", "verify \"whole\" {\n      Pay(State.Draft, 0, true) rejects Fault.TooSmall"));
        Assert.Equal(before.Where(q => Id(q) != Id(zero)).Select(Id), after.Select(Id));
    }

    [Fact]
    public void PrivateRulesGiveNoQuestions()
    {
        Assert.Empty(Compile(Example("MutationStrengthened").Replace("pure ParcelFee", "private pure ParcelFee")));
    }

    [Fact]
    public void AnAnswerDoesNotChangeTheOtherInputsForReview()
    {
        const string source = """
            module Limits
            pure Enough(a: Integer, b: Integer): Boolean {
              return a >= b
              verify "enough" {
                (10, 0) == true
                (1, 1) == true
              }
            }
            """;
        var before = Compile(source);
        var zero = Assert.Single(before, q => Input(q) == "Enough(0, 0)");
        var after = Compile(source.Replace("(10, 0)", "(0, 0) == true\n    (10, 0)"));
        Assert.Equal(before.Where(q => Id(q) != Id(zero)).Select(Id), after.Select(Id));
    }

    [Fact]
    public void ReplayOmitsAnOversizedListBeforeItAllocates()
    {
        const string source = """
            module Limits
            pure Count(n: Integer): Integer {
              return n >= 25000 ? List.Repeat(1, n).Length : 0
              verify "small" {
                (1) == 0
                (25000) == 25000
              }
            }
            """;
        Assert.Equal(["Count(-1)", "Count(0)", "Count(24999)"], Compile(source).Select(Input));
    }

    [Fact]
    public void FractionalLimitsKeepTheirExactValue()
    {
        const string source = """
            module Limits
            const Third: Rational = 1.0 / 3.0
            pure Enough(n: Rational): Boolean {
              return n >= Third
              verify "threshold" {
                (1.0 / 3.0) == true
                (0.0) == false
              }
            }
            """;
        Assert.Equal(["Enough(-0.01)", "Enough(0.01)", "Enough(103/300)", "Enough(97/300)"], Compile(source).Select(Input));
    }

    [Fact]
    public void AnsweringAQuestionThatReachesANestedComparisonKeepsTheOtherQuestions()
    {
        const string source = """
            module Limits
            pure Price(n: Integer): Integer {
              if (n < 0) {
                return n < -10 ? 2 : 1
              }
              return 0
              verify "zero" { (0) == 0 }
            }
            """;
        var before = Compile(source, 1);
        var negative = Assert.Single(before, q => Input(q) == "Price(-1)");
        var after = Compile(source.Replace("verify", "verify \"negative\" { (-1) == 1 }\n  verify"), 1);
        Assert.Equal(before.Where(q => Id(q) != Id(negative)).Select(Id), after.Select(Id));
    }

    [Fact]
    public void ReplayChargesEachListThatANumericConversionRebuilds()
    {
        const string source = """
            module Limits
            pure Count(n: Integer): Integer {
              if (n < 30) {
                let rows = List.Repeat(List.Repeat(List.Repeat(1, n), n), n)
                let wide: List<List<List<Decimal>>> = rows
                return wide.Length
              }
              return 0
              verify "small" {
                (2) == 2
                (30) == 0
              }
            }
            """;
        Assert.Equal(["Count(-1)", "Count(0)", "Count(1)", "Count(31)"], Compile(source).Select(Input));
    }

    [Fact]
    public void ReplayBoundsEqualityOfNestedLists()
    {
        const string source = """
            module Limits
            pure Same(n: Integer): Boolean {
              if (n < 30) {
                let a = List.Repeat(List.Repeat(List.Repeat(1, n), n), n)
                let b = List.Repeat(List.Repeat(List.Repeat(1, n), n), n)
                return a == b
              }
              return false
              verify "small" {
                (2) == true
                (30) == false
              }
            }
            """;
        Assert.Equal(["Same(-1)", "Same(0)", "Same(1)", "Same(31)"], Compile(source).Select(Input));
    }
}
