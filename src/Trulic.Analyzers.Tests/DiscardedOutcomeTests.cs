using Microsoft.CodeAnalysis;

namespace Trulic.Analyzers.Tests;

public sealed class DiscardedOutcomeTests
{
    private const string Module = """
        module Discard.Domain
        type Quantity: Integer
          check value > 0 rejects InvalidQuantity("positive")
        enum Color { Red, Blue }
        error Failure { Denied }
        union Event { Sent }
        pure Decide(ok: Boolean): Boolean
          rejects Failure
          check ok rejects Failure.Denied
        {
          return ok

          verify "yes" { (true) == true }
          verify "no" { (false) rejects Failure.Denied }
        }
        pure Send(): Boolean
        {
          emit Event.Sent; return true

          verify "sent" { () == true emits [Event.Sent] }
        }
        pure Submit(ok: Boolean): Boolean
          rejects Failure
          check ok rejects Failure.Denied
        {
          emit Event.Sent; return true

          verify "yes" { (true) == true emits [Event.Sent] }
          verify "no" { (false) rejects Failure.Denied }
        }
        """;

    public static IEnumerable<object[]> Cases()
    {
        var calls = new[] {
            ("DomainFunctions.Decide(true)", "the successful value or the rejection"),
            ("DomainFunctions.Send()", "the value and any intents for the host"),
            ("Quantity.Parse(1L)", "the parsed value or the collected parse errors"),
            ("ColorBoundary.TryParse(\"Red\")", "the value or its absence"),
            ("Quantity.Validate(1L)", "the Boolean decision about whether the value satisfies the alias checks"),
            ("DomainFunctions.Submit(true)", "the successful value and any intents for the host, or the rejection") };
        foreach (var referenced in new[] { false, true })
        foreach (var (call, loss) in calls)
        foreach (var form in new[] { "bare", "lambda", "delegate", "voidMethod", "assign", "discard", "forward", "return", "handle", "valueLambda" })
        {
            yield return [referenced, call, loss, form, false];
            // A delegate invocation does not retain the generated validator's method attribute.
            if (!call.StartsWith("Quantity.Validate(", StringComparison.Ordinal))
                yield return [referenced, call, loss, form, true];
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void WholeValueDiscard(bool referenced, string call, string loss, string form, bool conditional)
    {
        var setup = conditional ? "var callback = () => " + call + "; " : "";
        if (conditional) call = "callback?.Invoke()";
        var body = form switch {
            "bare" => call + ";",
            "lambda" => "System.Action action = () => " + call + ";",
            "delegate" => "System.Action action = delegate { " + call + "; };",
            "voidMethod" => "void Local() => " + call + ";",
            "assign" => "var value = " + call + ";",
            "discard" => "_ = " + call + ";",
            "forward" => "Accept(" + call + ");",
            "return" => "object Local() => " + call + ";",
            "handle" => "if ((" + call + ").Equals(null)) {}",
            _ => "System.Func<object> action = () => " + call + ";" };
        var source = "using Discard.Domain; class Host { void Run() { " + setup + body + " } void Accept(object value) {} }";
        var diagnostics = HostCompilation.AnalyzeDiscards(source, Module, referenced);
        if (form is "bare" or "lambda" or "delegate" or "voidMethod")
        {
            var diagnostic = Assert.Single(diagnostics);
            Assert.Equal("TRULICA002", diagnostic.Id);
            Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
            var owner = conditional ? "Func.Invoke" : call[..call.IndexOf('(')];
            Assert.Equal($"Call '{owner}' implicitly discards {loss}. Use the value or write '_ = ...' to discard it explicitly.", diagnostic.GetMessage());
            Assert.Equal(conditional ? ".Invoke()" : call, source.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length));
            Assert.Equal(HostCompilation.HostFilePath, diagnostic.Location.SourceTree!.FilePath);
        }
        else Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConditionalAccessWarnsOnlyWhenItsResultIsDropped(bool referenced)
    {
        const string source = """
            using Discard.Domain;
            using Trulic.Runtime;
            class Host
            {
                void Run(System.Func<Result<bool, Failure>> callback)
                {
                    callback?.Invoke();
                    System.Action action = () => callback?.Invoke();
                    var value = callback?.Invoke();
                    _ = callback?.Invoke();
                    System.Func<Result<bool, Failure>?> used = () => callback?.Invoke();
                }
            }
            """;
        var diagnostics = HostCompilation.AnalyzeDiscards(source, Module, referenced);
        Assert.Equal(2, diagnostics.Length);
        Assert.Equal(new[] { 7, 8 }, diagnostics.Select(d => d.Location.GetLineSpan().StartLinePosition.Line + 1).Order().ToArray());
        Assert.All(diagnostics, d => Assert.Equal("TRULICA002", d.Id));
    }

    /// <summary>C# warns about a missing <c>await</c> only in an async method.</summary>
    [Fact]
    public void A_Host_Check_Without_An_Await_Warns()
    {
        const string source = """
            using System.Threading.Tasks;
            using Trulic.HostTesting;
            class Tests
            {
                static Task<HostReport> Check(IHostUnderTest<string, string> host) =>
                    HostCheck.RunAsync(host, (state, step) => state + step, [new("a case", "", ["a"])]);

                void Forgotten(IHostUnderTest<string, string> host)
                {
                    Check(host);
                }

                async Task Awaited(IHostUnderTest<string, string> host)
                {
                    await Check(host);
                    _ = Check(host);
                }
            }
            """;

        var diagnostic = Assert.Single(HostCompilation.AnalyzeDiscards(source, Module, referenced: true));
        Assert.Equal("Call 'Tests.Check' implicitly discards the task of a host check, so a difference cannot fail the test. Use the value or write '_ = ...' to discard it explicitly.",
            diagnostic.GetMessage());
        Assert.Equal(10, diagnostic.Location.GetLineSpan().StartLinePosition.Line + 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnrelatedNamesAreSilent(bool referenced)
    {
        Assert.Empty(HostCompilation.AnalyzeDiscards("""
            namespace Trulic.Runtime { class Result<T,E> {} class DomainOutcome<T> {} class Option<T> {} class ParseResult<T> {} }
            [System.AttributeUsage(System.AttributeTargets.Method)] class TrulicAliasValidatorAttribute : System.Attribute {}
            class Host {
              static Trulic.Runtime.Result<int,int> R() => new(); static Trulic.Runtime.DomainOutcome<int> D() => new();
              static Trulic.Runtime.Option<int> O() => new(); static Trulic.Runtime.ParseResult<int> P() => new();
              [TrulicAliasValidator] static bool Validate(int value) => true;
              void Run() { R(); D(); O(); P(); Validate(1); System.Console.WriteLine("ok"); }
            }
            """, "module Empty", referenced));
    }
}
