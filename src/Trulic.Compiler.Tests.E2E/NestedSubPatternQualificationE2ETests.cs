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
/// A destructuring SUB-pattern names a variant of the enclosing FIELD's
/// declared type, not of the match subject's union (#627). Each cell compiles,
/// executes, and asserts the answer for a hit, a near miss inside the field,
/// and an outer miss, so a sub-pattern resolved to the wrong union, or read as
/// a binding, changes a value.
/// <para>
/// <see cref="Cells"/> is the full cross of spelling (positional or named
/// record), depth (one or two nested variant patterns), site (a <c>match</c>
/// arm or a <c>table</c> row), head (bare or union-qualified), and whether a
/// second visible union declares the same variant names. It also crosses the
/// payload field's union route: plain, direct alias, or two-hop alias chain.
/// The field-type routes outside that cross are named cells: an <c>Option</c> field
/// (<see cref="SubPattern_InsideSome_TakesTheVariantArm"/>) and a union the
/// consumer does not import
/// (<see cref="SubPattern_OfAHiddenPayloadUnion_TakesTheVariantArm"/>). A
/// A field typed through an alias is covered separately because the subject
/// unwrap and the nested variant qualification must agree on the alias chain.
/// </para>
/// </summary>
public class NestedSubPatternQualificationE2ETests
{
    [AxisWithNoOwner(
        "the two destructuring spellings ADR-0013 defines; no owner enumerates pattern "
        + "spellings, because a sub-pattern parses through the whole expression grammar")]
    public enum Spelling { Positional, Named }

    [AxisWithNoOwner(
        "nesting depth has no finite population; two is the first depth where a "
        + "sub-pattern's own field type differs from the one its parent was qualified against")]
    public enum Depth { One, Two }

    [AxisWithNoOwner(
        "the two constructs whose patterns the rewriter qualifies against a declared type: "
        + "a match arm and a table row column. A new pattern-hosting construct needs a value")]
    public enum Site { Match, Table }

    [AxisWithNoOwner(
        "how the author spells the variant head: bare, or with its union. A module- or "
        + "alias-qualified head takes the same owner rule as a top-level pattern and is not "
        + "crossed here")]
    public enum Head { Bare, Qualified }

    [AxisWithNoOwner(
        "whether a second visible union declares the same variant names, which is the one "
        + "state where a lookup by variant name alone has two answers")]
    public enum Collision { Unique, SharedWithRival }

    [AxisWithNoOwner(
        "the declared route from a payload field to its union: plain, one alias hop, "
        + "or two alias hops. Three is the bounded subcube that distinguishes no wrapper "
        + "from the first wrapper and chain continuation")]
    public enum PayloadType { Plain, DirectAlias, ChainedAlias }

    public static TheoryData<Spelling, Depth, Site, Head, Collision, PayloadType> Cells()
    {
        var data = new TheoryData<Spelling, Depth, Site, Head, Collision, PayloadType>();
        foreach (var spelling in Enum.GetValues<Spelling>())
            foreach (var depth in Enum.GetValues<Depth>())
                foreach (var site in Enum.GetValues<Site>())
                    foreach (var head in Enum.GetValues<Head>())
                        foreach (var collision in Enum.GetValues<Collision>())
                            foreach (var payloadType in Enum.GetValues<PayloadType>())
                                data.Add(spelling, depth, site, head, collision, payloadType);
        return data;
    }

    [Fact]
    public void TheGrid_IsTheFullCross()
    {
        Assert.Equal(96, Cells().Count);
    }

    private static string Prelude(PayloadType payloadType) => $$"""
        union Inner {
          Box(X: Integer)
          Empty
        }
        {{(payloadType == PayloadType.Plain ? "" : "type Kept: Inner")}}
        {{(payloadType == PayloadType.ChainedAlias ? "type Carried: Kept" : "")}}
        union Outer {
          Holds(Slot: {{payloadType switch {
              PayloadType.Plain => "Inner",
              PayloadType.DirectAlias => "Kept",
              _ => "Carried",
          }}})
          Nothing
        }
        union Top {
          Wraps(Slot: Outer)
          Bare
        }
        """;

    // Declares `Box` and `Holds` again, with a different payload, so a
    // sub-pattern read by variant name alone has two candidates.
    private const string Rival = """
        union Rival {
          Box(Y: Boolean)
          Holds(Slot: Boolean)
          Other
        }
        """;

    [Theory]
    [MemberData(nameof(Cells))]
    public void NestedSubPattern_TakesTheVariantArm(
        Spelling spelling, Depth depth, Site site, Head head, Collision collision,
        PayloadType payloadType)
    {
        // One compilation per cell, so a cell fails only for its own emit.
        const string ns = "Test.NestedSubCell";
        var name = CellName(spelling, depth, site, head, payloadType);
        var assembly = CompileSingle(
            ns,
            Prelude(payloadType) + (collision == Collision.SharedWithRival ? Rival : "")
            + CellFunction(spelling, depth, site, head, payloadType));

        object Wrap(object outer) => depth == Depth.One ? outer : Value(assembly, ns, "Top", "Wraps", outer);
        object Payload(object inner) => payloadType switch
        {
            PayloadType.Plain => inner,
            PayloadType.DirectAlias => Activator.CreateInstance(assembly.GetType($"{ns}.Kept")!, inner)!,
            _ => Activator.CreateInstance(
                assembly.GetType($"{ns}.Carried")!,
                Activator.CreateInstance(assembly.GetType($"{ns}.Kept")!, inner)!)!,
        };
        var hit = Wrap(Value(assembly, ns, "Outer", "Holds", Payload(Value(assembly, ns, "Inner", "Box", 4L))));
        var nearMiss = Wrap(Value(assembly, ns, "Outer", "Holds", Payload(Value(assembly, ns, "Inner", "Empty"))));
        var outerMiss = Wrap(Value(assembly, ns, "Outer", "Nothing"));

        Assert.Equal(4L, Invoke(assembly, ns, name, hit, 1L));
        Assert.Equal(0L, Invoke(assembly, ns, name, nearMiss, 1L));
        Assert.Equal(0L, Invoke(assembly, ns, name, outerMiss, 1L));
    }

    private static string CellName(
        Spelling spelling, Depth depth, Site site, Head head, PayloadType payloadType) =>
        $"{spelling}{depth}{site}{head}{payloadType}";

    private static string Pattern(Spelling spelling, Depth depth, Head head)
    {
        var box = head == Head.Bare ? "Box" : "Inner.Box";
        var holds = head == Head.Bare ? "Holds" : "Outer.Holds";
        var one = spelling == Spelling.Positional
            ? $"Holds({box}(r))"
            : $"Holds {{ Slot: {box} {{ X: r }} }}";
        if (depth == Depth.One) return one;
        return spelling == Spelling.Positional
            ? $"Wraps({holds}({box}(r)))"
            : $"Wraps {{ Slot: {holds} {{ Slot: {box} {{ X: r }} }} }}";
    }

    private static string CellFunction(
        Spelling spelling, Depth depth, Site site, Head head, PayloadType payloadType)
    {
        var subject = depth == Depth.One ? "Outer" : "Top";
        var pattern = Pattern(spelling, depth, head);
        var body = site == Site.Match
            ? $$"""
                return match s {
                  {{pattern}} => r
                  _ => 0
                };
                """
            : $$"""
                return table (s, k) {
                  ({{pattern}}, _) => r
                  (_, _) => 0
                };
                """;
        string Wrap(string outer) => depth == Depth.One ? outer : $"Top.Wraps({outer})";
        return $$"""

            pure {{CellName(spelling, depth, site, head, payloadType)}}(s: {{subject}}, k: Integer): Integer
              verify "cell" {
                ({{Wrap("Outer.Holds(Inner.Box(4))")}}, 1) == 4
                ({{Wrap("Outer.Holds(Inner.Empty)")}}, 1) == 0
                ({{Wrap("Outer.Nothing")}}, 1) == 0
              }
            {
              {{body}}
            }
            """;
    }

    // -----------------------------------------------------------------------
    // Named routes outside the cross
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("Holds { Slot: Some(Box { X: r }) }")]
    [InlineData("Holds(Some(Box(r)))")]
    public void SubPattern_InsideSome_TakesTheVariantArm(string pattern)
    {
        const string ns = "Test.NestedSubSome";
        var assembly = CompileSingle(ns, $$"""
            union Inner {
              Box(X: Integer)
              Empty
            }
            union Outer {
              Holds(Slot: Option<Inner>)
              Nothing
            }

            pure Peek(s: Outer, k: Integer): Integer
              verify "some" {
                (Outer.Holds(Some(Inner.Box(4))), 1) == 4
                (Outer.Holds(None), 1) == 0
                (Outer.Nothing, 1) == 0
              }
            {
              return match s {
                {{pattern}} => r
                _ => 0
              };
            }
            """);

        var some = typeof(Trulic.Runtime.Option).GetMethods()
            .Single(m => m.Name == "Some" && m.IsGenericMethodDefinition);
        var innerType = assembly.GetType($"{ns}.Inner")!;
        object Holds(object? payload) => Value(assembly, ns, "Outer", "Holds", payload!);
        var boxed = some.MakeGenericMethod(innerType).Invoke(null, [Value(assembly, ns, "Inner", "Box", 4L)])!;
        var empty = some.MakeGenericMethod(innerType).Invoke(null, [Value(assembly, ns, "Inner", "Empty")])!;
        var none = Activator.CreateInstance(typeof(Trulic.Runtime.Option<>).MakeGenericType(innerType))!;

        Assert.Equal(4L, Invoke(assembly, ns, "Peek", Holds(boxed), 1L));
        Assert.Equal(0L, Invoke(assembly, ns, "Peek", Holds(empty), 1L));
        Assert.Equal(0L, Invoke(assembly, ns, "Peek", Holds(none), 1L));
        Assert.Equal(0L, Invoke(assembly, ns, "Peek", Value(assembly, ns, "Outer", "Nothing"), 1L));
    }

    [Theory]
    [InlineData("Holds { Slot: Box { X: r } }")]
    [InlineData("Holds(Box(r))")]
    public void SubPattern_ThroughAnAliasOfAUnion_TakesTheVariantArm(string pattern)
    {
        const string ns = "Test.NestedSubAlias";
        var assembly = CompileSingle(ns, $$"""
            union Inner {
              Box(X: Integer)
              Empty
            }
            type Kept: Inner
            union Outer {
              Holds(Slot: Kept)
              Nothing
            }

            pure Peek(s: Outer): Integer
              verify "alias payload" {
                (Outer.Nothing) == 0
              }
            {
              return match s {
                {{pattern}} => r
                _ => 0
              };
            }
            """);

        var inner = Value(assembly, ns, "Inner", "Box", 4L);
        var kept = Activator.CreateInstance(assembly.GetType($"{ns}.Kept")!, inner)!;
        var hit = Value(assembly, ns, "Outer", "Holds", kept);
        Assert.Equal(4L, Invoke(assembly, ns, "Peek", hit));
        Assert.Equal(0L, Invoke(assembly, ns, "Peek", Value(assembly, ns, "Outer", "Nothing")));
    }

    /// <summary>
    /// The consumer imports <c>Outer</c> only. <c>Inner</c> is the type of
    /// <c>Outer.Holds</c>'s field, so the sub-pattern resolves in the module
    /// that declared the field, not in the consumer's visible names.
    /// </summary>
    [Theory]
    [InlineData("Holds { Slot: Box { X: r } }")]
    [InlineData("Holds(Box(r))")]
    public void SubPattern_OfAHiddenPayloadUnion_TakesTheVariantArm(string pattern)
    {
        const string lib = """
            module Test.NestedSubLib

            union Inner {
              Box(X: Integer)
              Empty
            }
            union Outer {
              Holds(Slot: Inner)
              Nothing
            }

            pure MakeBox(n: Integer): Outer
              verify "make" {
                (4) == Outer.Holds(Inner.Box(4))
              }
            {
              return Outer.Holds(Inner.Box(n));
            }
            """;
        var app = $$"""
            module Test.NestedSubApp

            import Test.NestedSubLib { Outer, MakeBox }

            pure Peek(s: Outer): Integer
              verify "hidden" {
                (MakeBox(4)) == 4
                (Outer.Nothing) == 0
              }
            {
              return match s {
                {{pattern}} => r
                _ => 0
              };
            }
            """;
        var assembly = Compile("NestedSubHidden", lib, app);

        var hit = Value(assembly, "Test.NestedSubLib", "Outer", "Holds",
            Value(assembly, "Test.NestedSubLib", "Inner", "Box", 4L));
        var nearMiss = Value(assembly, "Test.NestedSubLib", "Outer", "Holds",
            Value(assembly, "Test.NestedSubLib", "Inner", "Empty"));
        var peek = assembly.GetType("Test.NestedSubApp.NestedSubAppFunctions")!
            .GetMethod("Peek", BindingFlags.Public | BindingFlags.Static)!;

        Assert.Equal(4L, peek.Invoke(null, [hit]));
        Assert.Equal(0L, peek.Invoke(null, [nearMiss]));
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private static object Value(Assembly assembly, string ns, string union, string variant, params object[] payload)
    {
        var type = assembly.GetType($"{ns}.{union}")
            ?? throw new InvalidOperationException($"Type '{ns}.{union}' not found");
        if (payload.Length == 0)
        {
            var member = (MemberInfo?)type.GetField(variant, BindingFlags.Public | BindingFlags.Static)
                ?? type.GetProperty(variant, BindingFlags.Public | BindingFlags.Static)
                ?? throw new InvalidOperationException($"Variant '{union}.{variant}' not found");
            return member is FieldInfo field ? field.GetValue(null)! : ((PropertyInfo)member).GetValue(null)!;
        }
        return type.GetMethod(variant, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, payload)!;
    }

    private static object Invoke(Assembly assembly, string ns, string function, params object[] args)
    {
        var typeName = $"{ns}.{ns[(ns.LastIndexOf('.') + 1)..]}Functions";
        var method = assembly.GetType(typeName)?.GetMethod(function, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Method '{typeName}.{function}' not found");
        return method.Invoke(null, args)!;
    }

    private static Assembly CompileSingle(string moduleName, string body) =>
        Compile(moduleName, $"module {moduleName}\n\n{body}");

    private static Assembly Compile(string label, params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Unexpected analysis errors:\n" + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = modules.SelectMany(m => CSharpEmitter.Emit(m, modules)).ToList();
        var compilation = CSharpCompilation.Create(
            label.Replace('.', '_') + "_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted,
            "A nested sub-pattern emitted C# that does not compile");
        return Assembly.Load(pe.ToArray());
    }
}
