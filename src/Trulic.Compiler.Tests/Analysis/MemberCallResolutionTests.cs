using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A call whose spelling names no member, no function and no intrinsic at the
/// written argument count gets a Trulic diagnostic, not a host error
/// (#1036 U1). The head kinds are a value, an import qualifier and a Color
/// Color value; the call forms are bare, qualified and written on a receiver.
/// </summary>
public sealed class MemberCallResolutionTests
{
    private const string Blob = """
        shape Blob {
          A: Integer
        }

        pure Twice(b: Blob, x: Integer, y: Integer): Integer
          verify "adds" {
            (Blob { A: 1 }, 1, 2) == 3
          }
        {
          return x + y;
        }

        """;

    private const string Lib = """
        module Test.Lib

        pure Other(s: String): Integer
          verify "one" {
            ("a") == 1
          }
        {
          return 1;
        }
        """;

    private static string Use(string parameters, string expression) => $$"""
        module Test.App

        import Test.Lib as Foo

        {{Blob}}pure Use({{parameters}}): Integer
          verify "smoke" {
            (Blob { A: 1 }) == 1
          }
        {
          return {{expression}};
        }
        """;

    [Theory]
    // A value head with a member nothing answers.
    [InlineData("Blobby: Blob", "Blobby.FromHex(\"00ff\")", "TRULIC2002",
        "Member call 'FromHex' is not a Trulic intrinsic or a known function")]
    // The same with the value named like a built-in (#706).
    [InlineData("Bytes: Blob", "Bytes.FromHex(\"00ff\")", "TRULIC2002",
        "Member call 'FromHex' is not a Trulic intrinsic or a known function")]
    // An import qualifier whose module declares no such function.
    [InlineData("v: Blob", "Foo.Missing(\"x\")", "TRULIC2002",
        "Function 'Missing' is not declared in module 'Test.Lib', which this module imports as 'Foo'")]
    // A declared function at the wrong argument count, in each call form.
    [InlineData("v: Blob", "Twice(v, 1)", "TRULIC2128",
        "'Twice' takes 3 arguments, and this call passes 2.")]
    [InlineData("v: Blob", "v.Twice(1)", "TRULIC2128",
        "'Twice' takes 3 arguments, and this call passes 2. A receiver written before the name is the first argument.")]
    [InlineData("Blobby: Blob", "Blobby.Twice(1)", "TRULIC2128",
        "'Twice' takes 3 arguments, and this call passes 2. A receiver written before the name is the first argument.")]
    [InlineData("v: Blob", "Foo.Other()", "TRULIC2128",
        "'Other' takes 1 argument, and this call passes 0.")]
    public void AnUnansweredCall_IsRefused(string parameters, string expression, string code, string message)
    {
        var diagnostic = Assert.Single(Errors(Use(parameters, expression)));

        Assert.Equal(code, diagnostic.Code);
        Assert.StartsWith(message, diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(21, diagnostic.Location.Line);
    }

    [Theory]
    [InlineData("Blobby: Blob", "Blobby.Twice(1, 2)")]
    [InlineData("v: Blob", "v.Twice(1, 2)")]
    [InlineData("v: Blob", "Twice(v, 1, 2)")]
    [InlineData("v: Blob", "Test.App.Twice(v, 1, 2)")]
    [InlineData("v: Blob", "Foo.Other(\"a\")")]
    [InlineData("Items: Blob", "[1, 2].map(x => x).length")]
    public void AnAnsweredCall_IsSilent(string parameters, string expression)
    {
        Assert.Empty(Errors(Use(parameters, expression)));
    }

    /// <summary>
    /// A capability is not a written argument: the emitter passes it, so a
    /// contextual call counts only what the author writes.
    /// </summary>
    [Fact]
    public void AContextualCall_CountsOnlyTheWrittenArguments()
    {
        Assert.Empty(Errors("""
            module Test.Contextual

            contextual Sorted(values: List<String>): List<String>
              using [Collation]
              verify "Swedish" { (["Åke", "Zed"], "sv-SE") == ["Zed", "Åke"] }
            {
              return values.sort(value => value, Collation);
            }

            contextual First(values: List<String>): List<String>
              using [Collation]
              verify "Swedish" { (["Åke", "Zed"], "sv-SE") == ["Zed", "Åke"] }
            {
              return Sorted(values);
            }
            """));
    }

    /// <summary>
    /// A Color Color value keeps the static reading, so the built-in
    /// constructor and a variant construction answer the call.
    /// </summary>
    [Fact]
    public void AColorColorValue_KeepsTheStaticReading()
    {
        Assert.Empty(Errors("""
            module Test.Color

            union Status {
              Ready(Label: String)
              Idle
            }

            pure Make(Status: Status): Status
              verify "ready" {
                (Status.Idle) == Status.Ready("a")
              }
            {
              return Status.Ready("a");
            }

            pure Utc(Zone: Zone): Zone
              verify "utc" {
                (Zone.Utc) == Zone.Of("UTC")
              }
            {
              return Zone.Of("UTC");
            }
            """));
    }

    /// <summary>
    /// A Color Color value whose same-named user function takes another count
    /// is written on the receiver, and the count decides (#1036, A-B8).
    /// </summary>
    [Fact]
    public void AColorColorValueWithAFunctionOfAnotherCount_IsRefused()
    {
        var diagnostic = Assert.Single(Errors("""
            module Test.Color

            pure FromHex(b: Bytes, x: Integer, y: Integer): Integer
              verify "adds" {
                (Bytes.Empty, 1, 2) == 3
              }
            {
              return x + y;
            }

            pure Make(Bytes: Bytes): Integer
              verify "one" {
                (Bytes.Empty) == 1
              }
            {
              return Bytes.FromHex("00");
            }
            """));

        Assert.Equal("TRULIC2128", diagnostic.Code);
        Assert.StartsWith("'FromHex' takes 3 arguments, and this call passes 2.", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(16, diagnostic.Location.Line);
    }

    private static List<Diagnostic> Errors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source), TrulicParser.Parse(Lib)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != "TRULIC3001")
            .ToList();
}
