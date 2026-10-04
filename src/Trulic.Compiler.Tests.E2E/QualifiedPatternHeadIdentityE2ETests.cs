using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Diagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A qualified variant pattern head names a union DECLARATION, module and
/// name, in the module that writes it. The rewriter re-roots the head only
/// when that declaration is the union of the position it sits in, and
/// TRULIC2098 refuses a head that names another declaration — at the top
/// level and inside a destructuring pattern.
/// <para>
/// <see cref="SilenceCells"/> are legal programs: every way to spell the right
/// union crossed with depth, spelling and site. Each cell must analyse with no
/// diagnostic, compile, and select the arm by execution.
/// <see cref="RefusalCells"/> spell a different union that shares the name, at
/// the same depths, spellings and sites. Each must be refused with exactly one
/// TRULIC2098 at the head.
/// </para>
/// </summary>
public class QualifiedPatternHeadIdentityE2ETests
{
    [AxisWithNoOwner(
        "the spellings that reach the payload union Inner from the consuming module: its "
        + "own declaration, a selective or whole import, a module alias, the module path's "
        + "last segment or full path, a type alias declared here or imported, and a bare "
        + "head over a field union the module does not import. They are the qualifier "
        + "routes of docs/language-reference.md 'Qualified names' plus the alias rule")]
    public enum HeadRoute
    {
        Own,
        SelectiveImport,
        WholeImport,
        ModuleAlias,
        ModuleLastSegment,
        ModulePath,
        TypeAliasHere,
        TypeAliasImported,
        HiddenBare,
    }

    [AxisWithNoOwner(
        "where the head sits: the arm itself, inside one or two destructuring patterns, "
        + "or inside Some(...) over an Option payload field. Two is the first depth where "
        + "the head's field belongs to a sub-pattern rather than to the subject's union")]
    public enum HeadDepth { Top, One, Two, OneInSome }

    [AxisWithNoOwner(
        "the two destructuring spellings ADR-0013 defines; no owner enumerates pattern "
        + "spellings, because a pattern parses through the whole expression grammar")]
    public enum HeadSpelling { Positional, Named }

    [AxisWithNoOwner(
        "the two constructs whose patterns the rewriter and TRULIC2098 judge against a "
        + "declared type: a match arm and a table row column")]
    public enum HeadSite { Match, Table }

    [AxisWithNoOwner(
        "the ways a head can name a different union that shares the payload union's simple "
        + "name: a union declared here, a type alias of that union, and a union of another "
        + "module under its module alias")]
    public enum WrongHeadRoute { LocalSameName, LocalAliasOfSameName, OtherModuleSameName }

    private const string Lib = """
        module Probe.Lib

        union Inner {
          Box(X: Integer)
          Empty
        }

        type IA: Inner

        union Outer {
          Holds(Slot: Inner)
          Nothing
        }

        union Maybe {
          Has(Slot: Option<Inner>)
          Gone
        }

        union Top {
          Wraps(Slot: Outer)
          Bare
        }

        pure MakeInner(n: Integer): Inner
          verify "make" {
            (4) == Inner.Box(4)
            (0) == Inner.Empty
          }
        {
          if (n > 0) {
            return Inner.Box(n);
          }
          return Inner.Empty;
        }

        pure MakeIA(n: Integer): IA
          verify "make" {
            (4) == Inner.Box(4)
            (0) == Inner.Empty
          }
        {
          if (n > 0) {
            return Inner.Box(n);
          }
          return Inner.Empty;
        }

        pure MakeOuter(n: Integer): Outer
          verify "make" {
            (4) == Outer.Holds(Inner.Box(4))
            (0) == Outer.Holds(Inner.Empty)
          }
        {
          if (n > 0) {
            return Outer.Holds(Inner.Box(n));
          }
          return Outer.Holds(Inner.Empty);
        }

        pure MakeTop(n: Integer): Top
          verify "make" {
            (4) == Top.Wraps(Outer.Holds(Inner.Box(4)))
            (0) == Top.Wraps(Outer.Holds(Inner.Empty))
          }
        {
          if (n > 0) {
            return Top.Wraps(Outer.Holds(Inner.Box(n)));
          }
          return Top.Wraps(Outer.Holds(Inner.Empty));
        }

        pure MakeMaybe(n: Integer): Maybe
          verify "make" {
            (4) == Maybe.Has(Some(Inner.Box(4)))
            (0) == Maybe.Has(Some(Inner.Empty))
          }
        {
          if (n > 0) {
            return Maybe.Has(Some(Inner.Box(n)));
          }
          return Maybe.Has(Some(Inner.Empty));
        }
        """;

    /// <summary>A second declaration of the same simple name, with the same
    /// variant names, in another module.</summary>
    private const string Other = """
        module Probe.Other

        union Inner {
          Box(X: Integer)
          Other
        }
        """;

    private const string LocalInner = """
        union Inner {
          Box(X: Integer)
          Other
        }
        """;

    /// <summary>
    /// The full cross, less the one cell the language cannot spell: a
    /// <see cref="HeadRoute.HiddenBare"/> head at <see cref="HeadDepth.Top"/> needs a
    /// parameter typed by a union the module does not import.
    /// </summary>
    public static TheoryData<HeadRoute, HeadDepth, HeadSpelling, HeadSite> SilenceCells()
    {
        var data = new TheoryData<HeadRoute, HeadDepth, HeadSpelling, HeadSite>();
        foreach (var route in Enum.GetValues<HeadRoute>())
            foreach (var depth in Enum.GetValues<HeadDepth>())
                foreach (var spelling in Enum.GetValues<HeadSpelling>())
                    foreach (var site in Enum.GetValues<HeadSite>())
                        if (!(route == HeadRoute.HiddenBare && depth == HeadDepth.Top))
                            data.Add(route, depth, spelling, site);
        return data;
    }

    public static TheoryData<WrongHeadRoute, HeadDepth, HeadSpelling, HeadSite> RefusalCells()
    {
        var data = new TheoryData<WrongHeadRoute, HeadDepth, HeadSpelling, HeadSite>();
        foreach (var route in Enum.GetValues<WrongHeadRoute>())
            foreach (var depth in Enum.GetValues<HeadDepth>())
                foreach (var spelling in Enum.GetValues<HeadSpelling>())
                    foreach (var site in Enum.GetValues<HeadSite>())
                        data.Add(route, depth, spelling, site);
        return data;
    }

    [Fact]
    public void TheGrids_AreTheFullCrosses()
    {
        Assert.Equal((9 * 4 * 2 * 2) - (1 * 2 * 2), SilenceCells().Count);
        Assert.Equal(3 * 4 * 2 * 2, RefusalCells().Count);
    }

    // -----------------------------------------------------------------------
    // Silence: the right union, every spelling
    // -----------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(SilenceCells))]
    public void HeadNamingTheFieldsOwnUnion_IsSilent_AndSelectsTheArm(
        HeadRoute route, HeadDepth depth, HeadSpelling spelling, HeadSite site)
    {
        var (imports, local) = route switch
        {
            HeadRoute.Own => ("", Lib[(Lib.IndexOf('\n') + 1)..]),
            HeadRoute.SelectiveImport => ("import Probe.Lib { Inner, Outer, Maybe, Top, MAKER }", ""),
            HeadRoute.WholeImport or HeadRoute.ModuleLastSegment or HeadRoute.ModulePath => ("import Probe.Lib", ""),
            HeadRoute.ModuleAlias => ("import Probe.Lib as L", ""),
            HeadRoute.TypeAliasHere => ("import Probe.Lib { Inner, Outer, Maybe, Top, MAKER }", "type IB: Inner\n"),
            HeadRoute.TypeAliasImported => ("import Probe.Lib { IA, Outer, Maybe, Top, MAKER }", ""),
            _ => ("import Probe.Lib { Outer, Maybe, Top, MAKER }", LocalInner),
        };
        var head = route switch
        {
            HeadRoute.ModuleAlias => "L.Inner.Box",
            HeadRoute.ModuleLastSegment => "Lib.Inner.Box",
            HeadRoute.ModulePath => "Probe.Lib.Inner.Box",
            HeadRoute.TypeAliasHere => "IB.Box",
            HeadRoute.TypeAliasImported => "IA.Box",
            HeadRoute.HiddenBare => "Box",
            _ => "Inner.Box",
        };
        var topType = route == HeadRoute.TypeAliasImported ? "IA" : "Inner";
        var app = App(imports, local, depth, spelling, site, head, topType);

        var sources = route == HeadRoute.Own ? new[] { app } : [Lib, app];
        var diagnostics = Analyze(sources);
        Assert.True(diagnostics.Count == 0,
            "A head naming the field's own union must be silent:\n"
            + string.Join("\n", diagnostics.Select(d => $"  {d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"))
            + "\n" + app);

        var assembly = Compile(sources);
        var ns = route == HeadRoute.Own ? "Probe.App" : "Probe.Lib";
        object Inner(string variant, params object[] payload) => Value(assembly, ns, "Inner", variant, payload);
        object Subject(object inner) => depth switch
        {
            HeadDepth.Top when route == HeadRoute.TypeAliasImported =>
                Activator.CreateInstance(assembly.GetType($"{ns}.IA")!, inner)!,
            HeadDepth.Top => inner,
            HeadDepth.One => Value(assembly, ns, "Outer", "Holds", inner),
            HeadDepth.Two => Value(assembly, ns, "Top", "Wraps", Value(assembly, ns, "Outer", "Holds", inner)),
            _ => Value(assembly, ns, "Maybe", "Has", SomeOf(assembly.GetType($"{ns}.Inner")!, inner)),
        };

        Assert.Equal(4L, Invoke(assembly, Subject(Inner("Box", 4L))));
        Assert.Equal(0L, Invoke(assembly, Subject(Inner("Empty"))));
    }

    // -----------------------------------------------------------------------
    // Refusal: a different union that shares the name
    // -----------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(RefusalCells))]
    public void HeadNamingADifferentSameNamedUnion_IsRefusedWithTrulic2098(
        WrongHeadRoute route, HeadDepth depth, HeadSpelling spelling, HeadSite site)
    {
        var (imports, local, head, owner) = route switch
        {
            WrongHeadRoute.LocalSameName => (
                "import Probe.Lib { IA, Outer, Maybe, Top, MAKER }", LocalInner, "Inner.Box", "Probe.App.Inner"),
            WrongHeadRoute.LocalAliasOfSameName => (
                "import Probe.Lib { IA, Outer, Maybe, Top, MAKER }", LocalInner + "\ntype IB: Inner\n", "IB.Box",
                "Probe.App.Inner"),
            _ => (
                "import Probe.Lib { IA, Outer, Maybe, Top, MAKER }\nimport Probe.Other as O", "", "O.Inner.Box",
                "Probe.Other.Inner"),
        };
        var app = App(imports, local, depth, spelling, site, head, topType: "IA");

        var diagnostics = Analyze([Lib, Other, app]);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        var position = depth switch
        {
            HeadDepth.Top => site == HeadSite.Match ? "match subject 's'" : "table input 's'",
            HeadDepth.OneInSome => "payload field 'Slot' of 'Has'",
            _ => "payload field 'Slot' of 'Holds'",
        };
        var siteNoun = site == HeadSite.Match ? "arm" : "row";
        Assert.Equal(
            $"Pattern 'Box' is a variant of '{owner}', not of 'Probe.Lib.Inner' — the declared union "
            + $"of {position}. The {siteNoun} can never match; they are different declarations that "
            + "share a name — the pattern must name a variant of 'Probe.Lib.Inner' or remove it.",
            diagnostic.Message);
        var lines = app.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains(" => r", StringComparison.Ordinal));
        Assert.Equal(line + 1, diagnostic.Location.Line);
        Assert.Equal(lines[line].IndexOf(head, StringComparison.Ordinal) + 1, diagnostic.Location.Column);
    }

    // -----------------------------------------------------------------------
    // Fixture
    // -----------------------------------------------------------------------

    private static string Pattern(HeadDepth depth, HeadSpelling spelling, string head) => (depth, spelling) switch
    {
        (HeadDepth.Top, HeadSpelling.Positional) => $"{head}(r)",
        (HeadDepth.Top, _) => $"{head} {{ X: r }}",
        (HeadDepth.One, HeadSpelling.Positional) => $"Holds({head}(r))",
        (HeadDepth.One, _) => $"Holds {{ Slot: {head} {{ X: r }} }}",
        (HeadDepth.Two, HeadSpelling.Positional) => $"Wraps(Holds({head}(r)))",
        (HeadDepth.Two, _) => $"Wraps {{ Slot: Holds {{ Slot: {head} {{ X: r }} }} }}",
        (_, HeadSpelling.Positional) => $"Has(Some({head}(r)))",
        _ => $"Has {{ Slot: Some({head} {{ X: r }}) }}",
    };

    private static string App(
        string imports, string local, HeadDepth depth, HeadSpelling spelling, HeadSite site, string head, string topType)
    {
        var subjectType = depth switch
        {
            HeadDepth.Top => topType,
            HeadDepth.One => "Outer",
            HeadDepth.Two => "Top",
            _ => "Maybe",
        };
        var maker = depth switch
        {
            HeadDepth.Top => topType == "IA" ? "MakeIA" : "MakeInner",
            HeadDepth.One => "MakeOuter",
            HeadDepth.Two => "MakeTop",
            _ => "MakeMaybe",
        };
        var pattern = Pattern(depth, spelling, head);
        var body = site == HeadSite.Match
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
        return $$"""
            module Probe.App

            {{imports.Replace("MAKER", maker, StringComparison.Ordinal)}}

            {{local}}

            pure Cell(s: {{subjectType}}, k: Integer): Integer
              verify "hit" {
                ({{maker}}(4), 1) == 4
                ({{maker}}(0), 1) == 0
              }
            {
              {{body}}
            }
            """;
    }

    private static List<Diagnostic> Analyze(IEnumerable<string> sources) =>
        SemanticAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList()).Diagnostics.ToList();

    private static Assembly Compile(IEnumerable<string> sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var emitted = modules.SelectMany(m => CSharpEmitter.Emit(m, modules)).ToList();
        var compilation = CSharpCompilation.Create(
            "QualifiedHead_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted,
            "A qualified pattern head emitted C# that does not compile");
        return Assembly.Load(pe.ToArray());
    }

    private static object SomeOf(Type type, object value) =>
        typeof(Trulic.Runtime.Option).GetMethods()
            .Single(m => m.Name == "Some" && m.IsGenericMethodDefinition)
            .MakeGenericMethod(type)
            .Invoke(null, [value])!;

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

    private static object Invoke(Assembly assembly, object subject) =>
        assembly.GetType("Probe.App.AppFunctions")!
            .GetMethod("Cell", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [subject, 1L])!;
}
