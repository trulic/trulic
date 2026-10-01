using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Round-trip pins for #664: a <c>match</c> whose SUBJECT is a match-arm
/// payload binding (<c>Distinguished(channel) =&gt; match channel { … }</c>).
/// The rewriter resolved the inner subject's union from its scope, which did
/// not carry arm-payload bindings — so the inner patterns went unqualified:
/// bare variant names emitted as unresolved identifiers (CS0103) and
/// module-qualified ones as non-constant constant patterns (CS9135), silent at
/// analysis, fatal at host compile. The binder owns arm-binding payload types
/// (<c>ExpressionTypes.ExtendWithArmBindings</c>); the rewriter now threads the
/// same typing into the arm's scope, positively resolved from the subject's
/// variant domain — or removes the name when it cannot (decline, never guess).
/// <para>
/// Every fixture executes and asserts VALUES: payloads are chosen so a pattern
/// re-bound to the wrong union or arm would change the answer, not just build.
/// </para>
/// </summary>
public class NestedArmPayloadMatchE2ETests
{
    private const string ModuleName = "Test.NestedArmPayload";

    private const string Source = """
        module Test.NestedArmPayload

        union Channel {
          RowFailure
          Defect(Code: Integer)
        }

        union Outcome {
          Distinguished(Via: Channel)
          Missed
        }

        pure BareInner(o: Outcome): Integer
          verify "bare" {
            (Outcome.Distinguished { Via: Channel.RowFailure }) == 1
            (Outcome.Distinguished { Via: Channel.Defect(7) }) == 7
            (Outcome.Missed) == 0
          }
        {
          return match o {
            Distinguished(channel) => match channel {
              RowFailure => 1
              Defect(code) => code
            }
            Missed => 0
          };
        }

        pure QualifiedInner(o: Outcome): Integer
          verify "qualified" {
            (Outcome.Distinguished { Via: Channel.RowFailure }) == 1
            (Outcome.Missed) == 0
          }
        {
          return match o {
            Distinguished(channel) => match channel {
              Channel.RowFailure => 1
              _ => 2
            }
            Missed => 0
          };
        }

        pure NamedRecordOuter(o: Outcome): Integer
          verify "named" {
            (Outcome.Distinguished { Via: Channel.Defect(9) }) == 9
            (Outcome.Missed) == 0
          }
        {
          return match o {
            Distinguished { Via: channel } => match channel {
              RowFailure => 1
              Defect(code) => code
            }
            Missed => 0
          };
        }
        """;

    private static readonly Lazy<Assembly> Compiled = new(() => CompileToAssembly(Source));

    [Theory]
    [InlineData("BareInner")]
    [InlineData("NamedRecordOuter")]
    public void InnerMatch_OverAnArmPayloadBinding_TakesTheVariantArms(string function)
    {
        Assert.Equal(1L, Invoke(function, Distinguished(RowFailure())));
        Assert.Equal(7L, Invoke(function, Distinguished(Defect(7))));
        Assert.Equal(0L, Invoke(function, Missed()));
    }

    [Fact]
    public void InnerMatch_WithModuleQualifiedPatterns_TakesTheVariantArms()
    {
        Assert.Equal(1L, Invoke("QualifiedInner", Distinguished(RowFailure())));
        Assert.Equal(2L, Invoke("QualifiedInner", Distinguished(Defect(3))));
        Assert.Equal(0L, Invoke("QualifiedInner", Missed()));
    }

    // -----------------------------------------------------------------------
    // #618: the same inner match, crossed over the site that binds the
    // subject (a match arm or a table row), the spelling of the binding
    // pattern, and the depth of the binder inside it. A nested binder
    // (`Around(Wrapped(g))`) takes its type from the enclosing field, and its
    // named-record spelling also needs #627's sub-pattern qualification.
    // The axes are hand-kept, not derived: a new binding construct or pattern
    // spelling is not covered until it gets a value here.
    // -----------------------------------------------------------------------

    [AxisWithNoOwner(
        "the two constructs whose arm or row pattern binds names into a result: a match arm "
        + "and a table row. A new binding construct needs a value")]
    public enum BindingSite { Match, Table }

    [AxisWithNoOwner(
        "the two destructuring spellings ADR-0013 defines; no owner enumerates pattern spellings")]
    public enum BindingSpelling { Positional, Named }

    [AxisWithNoOwner(
        "whether the binder sits in the top-level pattern or one sub-pattern down, the two "
        + "routes ArmScope types a binding by. Deeper nesting takes the nested route again")]
    public enum BinderDepth { Top, Nested }

    public static TheoryData<BindingSite, BindingSpelling, BinderDepth> BindingCells()
    {
        var data = new TheoryData<BindingSite, BindingSpelling, BinderDepth>();
        foreach (var site in Enum.GetValues<BindingSite>())
            foreach (var spelling in Enum.GetValues<BindingSpelling>())
                foreach (var depth in Enum.GetValues<BinderDepth>())
                    data.Add(site, spelling, depth);
        return data;
    }

    private const string BindingModule = "Test.ArmBindingSubject";

    // One compilation per cell, so a cell fails only for its own emit.
    private static string BindingSource(BindingSite site, BindingSpelling spelling, BinderDepth depth)
    {
        var wrapped = spelling == BindingSpelling.Positional ? "Wrapped(g)" : "Wrapped { G: g }";
        var pattern = depth == BinderDepth.Top
            ? wrapped
            : spelling == BindingSpelling.Positional
                ? $"Around({wrapped})"
                : $"Around {{ W: {wrapped} }}";
        var subject = depth == BinderDepth.Top ? "Wrapper" : "Shell";
        const string inner = """
            match g {
                Pass => 1
                Fail => 2
              }
            """;
        var body = site == BindingSite.Match
            ? $$"""
                return match s {
                  {{pattern}} => {{inner}}
                  _ => 0
                };
                """
            : $$"""
                return table (s, k) {
                  ({{pattern}}, _) => {{inner}}
                  (_, _) => 0
                };
                """;
        string Wrap(string wrapper) => depth == BinderDepth.Top ? wrapper : $"Shell.Around({wrapper})";
        return $$"""
            module {{BindingModule}}

            union Grade {
              Pass
              Fail
            }
            union Wrapper {
              Wrapped(G: Grade)
              Empty
            }
            union Shell {
              Around(W: Wrapper)
              Hollow
            }

            pure {{site}}{{spelling}}{{depth}}(s: {{subject}}, k: Integer): Integer
              verify "cell" {
                ({{Wrap("Wrapper.Wrapped(Grade.Pass)")}}, 1) == 1
                ({{Wrap("Wrapper.Wrapped(Grade.Fail)")}}, 1) == 2
                ({{Wrap("Wrapper.Empty")}}, 1) == 0
              }
            {
              {{body}}
            }
            """;
    }

    [Theory]
    [MemberData(nameof(BindingCells))]
    public void InnerMatch_OverABindingOfAnyArmOrRowPattern_TakesTheVariantArm(
        BindingSite site, BindingSpelling spelling, BinderDepth depth)
    {
        var assembly = CompileToAssembly(BindingSource(site, spelling, depth));
        object Make(string union, string variant, params object[] payload)
        {
            var type = assembly.GetType($"{BindingModule}.{union}")!;
            return payload.Length == 0
                ? type.GetField(variant, BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!
                : type.GetMethod(variant, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, payload)!;
        }
        object Wrap(object wrapper) => depth == BinderDepth.Top ? wrapper : Make("Shell", "Around", wrapper);
        var function = assembly.GetType($"{BindingModule}.ArmBindingSubjectFunctions")!
            .GetMethod($"{site}{spelling}{depth}", BindingFlags.Public | BindingFlags.Static)!;

        Assert.Equal(1L, function.Invoke(null, [Wrap(Make("Wrapper", "Wrapped", Make("Grade", "Pass"))), 1L]));
        Assert.Equal(2L, function.Invoke(null, [Wrap(Make("Wrapper", "Wrapped", Make("Grade", "Fail"))), 1L]));
        Assert.Equal(0L, function.Invoke(null, [Wrap(Make("Wrapper", "Empty")), 1L]));
    }

    [Fact]
    public void TheBindingGrid_IsTheFullCross()
    {
        Assert.Equal(8, BindingCells().Count);
    }

    // -----------------------------------------------------------------------
    // Silence corpus: matches whose subject is an ORDINARY binding — a
    // function parameter or a let-bound union value — already qualified
    // correctly and must keep doing so through the same emit, unchanged.
    // -----------------------------------------------------------------------

    private const string SilenceSource = """
        module Test.NestedArmPayloadSilence

        union Channel {
          RowFailure
          Defect(Code: Integer)
        }

        pure OverParameter(c: Channel): Integer
          verify "param" {
            (Channel.RowFailure) == 1
            (Channel.Defect(4)) == 4
          }
        {
          return match c {
            RowFailure => 1
            Defect(code) => code
          };
        }

        pure OverLet(flag: Boolean): Integer
          verify "let" {
            (true) == 1
          }
        {
          let c: Channel = Channel.RowFailure;
          return match c {
            RowFailure => 1
            Defect(code) => code
          };
        }
        """;

    [Fact]
    public void MatchOverParameterAndLetBoundSubjects_StillCompileAndAnswer()
    {
        var assembly = CompileToAssembly(SilenceSource);
        var functions = assembly.GetType("Test.NestedArmPayloadSilence.NestedArmPayloadSilenceFunctions")!;
        var channel = assembly.GetType("Test.NestedArmPayloadSilence.Channel")!;
        var rowFailure = channel.GetField("RowFailure", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        var defect = channel.GetMethod("Defect", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [4L])!;

        var overParameter = functions.GetMethod("OverParameter", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(1L, overParameter.Invoke(null, [rowFailure]));
        Assert.Equal(4L, overParameter.Invoke(null, [defect]));

        var overLet = functions.GetMethod("OverLet", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(1L, overLet.Invoke(null, [true]));
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private static object RowFailure() =>
        ChannelType().GetField("RowFailure", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

    private static object Defect(long code) =>
        ChannelType().GetMethod("Defect", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [code])!;

    private static object Distinguished(object channel) =>
        OutcomeType().GetMethod("Distinguished", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [channel])!;

    private static object Missed() =>
        OutcomeType().GetField("Missed", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

    private static Type ChannelType() =>
        Compiled.Value.GetType($"{ModuleName}.Channel")
        ?? throw new InvalidOperationException($"Type '{ModuleName}.Channel' not found");

    private static Type OutcomeType() =>
        Compiled.Value.GetType($"{ModuleName}.Outcome")
        ?? throw new InvalidOperationException($"Type '{ModuleName}.Outcome' not found");

    private static object Invoke(string function, params object[] args)
    {
        var typeName = $"{ModuleName}.NestedArmPayloadFunctions";
        var type = Compiled.Value.GetType(typeName)
            ?? throw new InvalidOperationException($"Type '{typeName}' not found");
        var method = type.GetMethod(function, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Method '{function}' not found");
        return method.Invoke(null, args)!;
    }

    private static Assembly CompileToAssembly(string trulicSource)
    {
        ModuleDecl module = TrulicParser.Parse(trulicSource);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Unexpected analysis errors:\n" + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var trees = emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)).ToList();
        var compilation = CSharpCompilation.Create(
            "NestedArmPayload_" + Guid.NewGuid().ToString("N"),
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted,
            "A match over an arm payload binding emitted C# that does not compile");
        pe.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(pe.ToArray());
    }
}
