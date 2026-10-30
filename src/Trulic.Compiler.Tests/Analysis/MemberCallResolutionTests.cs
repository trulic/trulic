using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A call whose spelling names no member, no function and no intrinsic at the
/// written argument count gets a Trulic diagnostic, not a host error
/// (#1036 U1). The head kinds are a value, an import qualifier and a Color
/// Color value; the call forms are bare, qualified and written on a receiver.
/// <para>
/// A value name starts lowercase (#1241, D16), so a PascalCase value here is
/// also refused at its declaration by <c>TRULIC2165</c>, once. The cells hold
/// what the CALL gets, so <see cref="Errors"/> sets that code aside;
/// <c>ValueNameCaseTests</c> owns it.
/// </para>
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

        union Status {
          Draft
          Ready(N: Integer)
        }

        pure Other(s: String): Integer
          verify "one" {
            ("a") == 1
          }
        {
          return 1;
        }

        pure Hidden(s: String): Integer
          verify "two" {
            ("a") == 2
          }
        {
          return 2;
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
    // A module qualifier whose module declares no such function, in each
    // spelling of the qualifier.
    [InlineData("v: Blob", "Foo.Missing(\"x\")", "TRULIC2002",
        "'Foo.Missing' names no function: 'Foo' is a module qualifier, and the module it names declares no function 'Missing' this module can see, or the import's list does not name it. A variant is written after its union.")]
    [InlineData("v: Blob", "Test.Lib.Missing(\"x\")", "TRULIC2002",
        "'Test.Lib.Missing' names no function: 'Test.Lib' is a module qualifier, and the module it names declares no function 'Missing' this module can see, or the import's list does not name it. A variant is written after its union.")]
    [InlineData("v: Blob", "Test.App.Missing(v)", "TRULIC2002",
        "'Test.App.Missing' names no function: 'Test.App' is a module qualifier, and the module it names declares no function 'Missing' this module can see, or the import's list does not name it. A variant is written after its union.")]
    // A variant after a module qualifier has no lowering (CS0103 before).
    [InlineData("v: Blob", "Foo.Ready(1)", "TRULIC2002",
        "'Foo.Ready' names no function: 'Foo' is a module qualifier, and the module it names declares no function 'Ready' this module can see, or the import's list does not name it. A variant is written after its union.")]
    [InlineData("v: Blob", "Test.App.Twice(v, 1)", "TRULIC2128",
        "'Twice' takes 3 arguments, and this call passes 2.")]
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
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(21, diagnostic.Location.Line);
    }

    [Theory]
    [InlineData("Blobby: Blob", "Blobby.Twice(1, 2)")]
    [InlineData("v: Blob", "v.Twice(1, 2)")]
    [InlineData("v: Blob", "Twice(v, 1, 2)")]
    [InlineData("v: Blob", "Test.App.Twice(v, 1, 2)")]
    [InlineData("v: Blob", "Foo.Other(\"a\")")]
    [InlineData("Items: Blob", "[1, 2].map(x => x).Length")]
    public void AnAnsweredCall_IsSilent(string parameters, string expression)
    {
        Assert.Empty(Errors(Use(parameters, expression)));
    }

    [Theory]
    [InlineData("Marker()")]
    [InlineData("""Marker("a", "b")""")]
    public void AnAliasCallAtTheWrongArity_IsRefused(string expression)
    {
        var diagnostic = Assert.Single(Errors($$"""
            module Test.AliasArity
            type Marker: String
            pure Make(): Marker
              verify "marker" { () == Marker("a") }
            { return {{expression}}; }
            """));

        Assert.Equal("TRULIC2128", diagnostic.Code);
    }

    [Fact]
    public void AnAliasCallWithTheWrongScalarType_IsRefused()
    {
        var diagnostic = Assert.Single(Errors("""
            module Test.AliasArgument
            type Marker: String
            pure Make(): Marker
              verify "marker" { () == Marker("a") }
            { return Marker(1); }
            """));

        Assert.Equal("TRULIC2115", diagnostic.Code);
    }

    [Theory]
    [InlineData("Marker()", "TRULIC2128")]
    [InlineData("Marker(1 / 2)", "TRULIC2076")]
    public void ALexicalBindingNamedAfterAnAlias_DoesNotUseTheAliasSlots(
        string expression, string aliasSlotDiagnostic)
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.AliasShadow
            type Marker: Integer
            pure Make(values: List<Integer>): List<Integer>
              verify "marker" { ([1]) == [1] }
            { return values.map(Marker => {{expression}}); }
            """)]).Diagnostics;

        Assert.DoesNotContain(diagnostics, d => d.Code == aliasSlotDiagnostic);
    }

    /// <summary>
    /// A selective import admits only the names it lists, so a qualified call
    /// to another function of that module names nothing here.
    /// </summary>
    [Fact]
    public void ASelectiveImport_AdmitsOnlyItsNames()
    {
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test.App

            import Test.Lib as Foo { Other }

            pure Use(s: String): Integer
              verify "smoke" {
                ("a") == 3
              }
            {
              return Foo.Other(s) + Foo.Hidden(s);
            }
            """), TrulicParser.Parse(Lib)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != "TRULIC3001")
            .ToList();

        var diagnostic = Assert.Single(errors);
        Assert.Equal("TRULIC2002", diagnostic.Code);
        Assert.Equal(
            "'Foo.Hidden' names no function: 'Foo' is a module qualifier, and the module it names declares no function 'Hidden' this module can see, or the import's list does not name it. A variant is written after its union.",
            diagnostic.Message);
        Assert.Equal(new Ast.SourceLocation(10, 25), diagnostic.Location);
    }

    /// <summary>
    /// A value that shadows a union and calls one of its variants reads the
    /// value, which has no such member, so it is refused. A pure body and a
    /// `reject` are both refusals (they were CS1061).
    /// </summary>
    [Theory]
    [InlineData("pure G(Status: Blob): Status\n  verify \"g\" {\n    (Blob { A: 1 }) == Status.Draft\n  }\n{\n  return Status.Ready(1);\n}",
        "Member call 'Ready' is not a Trulic intrinsic or a known function; did you mean 'Head'?", 21)]
    [InlineData("pure F(E: Blob): Integer\n  rejects E\n  verify \"f\" {\n    (Blob { A: 1 }) rejects E.Bad\n  }\n{\n  reject E.Bad(\"x\");\n}",
        "Member call 'Bad' is not a Trulic intrinsic or a known function", 22)]
    public void AValueThatShadowsAUnion_IsRefused(string function, string message, int line)
    {
        var diagnostic = Assert.Single(Errors($$"""
            module Test.Shadow

            shape Blob {
              A: Integer
            }

            union Status {
              Draft
              Ready(N: Integer)
            }

            error E {
              Bad(Why: String)
            }

            {{function}}
            """));

        Assert.Equal("TRULIC2002", diagnostic.Code);
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(line, diagnostic.Location.Line);
    }

    /// <summary>
    /// A transition entry parameter that captures the block's error channel is
    /// PascalCase, which TRULIC2165 refuses (#1241, D16; TRULIC2104 refused it
    /// before), so the variant it calls is not reported a second time.
    /// </summary>
    [Fact]
    public void ATransitionParameterThatCapturesTheChannel_IsReportedOnce()
    {
        var codes = AllErrors("""
            module Test.Capture

            error OrderError {
              BadPay(Amount: Integer)
            }

            union Status {
              Confirmed
              Paid
            }

            shape Order {
              Total: Integer
              Status: Status

              example Draft {
                Total: 5
                Status: Status.Confirmed
              }

              transitions on Status {
                verify "pay" {
                  Pay(Order.Draft, 5) is { Status: Status.Paid }
                }

                Pay(OrderError: Integer) {
                  Confirmed => Paid
                    check OrderError >= 0 rejects OrderError.BadPay(OrderError)
                }
              }
            }
            """).Select(d => d.Code).Where(code => code != "TRULIC3002").ToList();

        Assert.Equal([DiagnosticCodes.PascalCaseValueName], codes);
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
    /// has two readings, whatever the count: one cause, one report (#1088,
    /// A-B8).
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

        Assert.Equal("TRULIC2130", diagnostic.Code);
        Assert.Equal(
            "'Bytes.FromHex' has two readings: the built-in constructor 'Bytes.FromHex', and the function 'FromHex' called with the value 'Bytes' first. Write 'FromHex(Bytes, …)' to call the function, or rename the value to read the type's member.",
            diagnostic.Message);
        Assert.Equal(16, diagnostic.Location.Line);
    }

    /// <summary>The errors the program gets, less the PascalCase value
    /// name's (see the class remarks).</summary>
    private static List<Diagnostic> Errors(string source) =>
        AllErrors(source).Where(d => d.Code != DiagnosticCodes.PascalCaseValueName).ToList();

    private static List<Diagnostic> AllErrors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source), TrulicParser.Parse(Lib)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != "TRULIC3001")
            .ToList();
}
