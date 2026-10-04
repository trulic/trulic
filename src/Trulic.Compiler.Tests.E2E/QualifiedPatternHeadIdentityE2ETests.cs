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
/// <see cref="RefusalCells"/> spell a different union that shares the name, or a
/// variant the field's union does not declare, at the same depths, spellings
/// and sites. Each must be refused with exactly one TRULIC2098 or TRULIC2100 at
/// the head.
/// </para>
/// </summary>
public class QualifiedPatternHeadIdentityE2ETests
{
    [AxisWithNoOwner(
        "the spellings that reach the payload union Inner from the consuming module: its "
        + "own declaration, a selective or whole import, a module alias, the module path's "
        + "last segment or full path, a type alias declared here or imported, and a bare or "
        + "qualified head over a field union the module does not import. They are the "
        + "qualifier routes of docs/language-reference.md 'Qualified names' plus the alias "
        + "rule and the unimported union")]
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
        HiddenQualified,
    }

    [AxisWithNoOwner(
        "where the head sits: the arm itself, inside one or two destructuring patterns, "
        + "or inside Some(...) over an Option payload field. Two is the first depth where "
        + "the head's field belongs to a sub-pattern rather than to the subject's union")]
    public enum HeadDepth { Top, One, Two, OneInSome }

    [AxisWithNoOwner(
        "the two destructuring spellings ADR-0013 defines, and a qualified nullary variant "
        + "under a positional or a named outer pattern; no owner enumerates pattern "
        + "spellings, because a pattern parses through the whole expression grammar")]
    public enum HeadSpelling { Positional, Named, Nullary, NamedNullary }

    [AxisWithNoOwner(
        "the two constructs whose patterns the rewriter and TRULIC2098 judge against a "
        + "declared type: a match arm and a table row column")]
    public enum HeadSite { Match, Table }

    [AxisWithNoOwner(
        "the ways a head can fail to name a variant of its position's union: a different "
        + "union that shares the simple name (declared here, through a type alias of it, or "
        + "in another module under its module alias), and the right union with a variant "
        + "it does not declare")]
    public enum RefusedHeadRoute
    {
        LocalSameName,
        LocalAliasOfSameName,
        OtherModuleSameName,
        MissingVariant,
    }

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
          Empty
        }
        """;

    private const string LocalInner = """
        union Inner {
          Box(X: Integer)
          Empty
        }
        """;

    /// <summary>
    /// The full cross, less the cells the language cannot spell or spells twice:
    /// a <see cref="HeadRoute.HiddenBare"/> head at <see cref="HeadDepth.Top"/>
    /// needs a parameter typed by a union the module does not import; a bare
    /// nullary leaf in a destructuring pattern binds a name rather than naming a
    /// variant; and <see cref="HeadSpelling.NamedNullary"/> at
    /// <see cref="HeadDepth.Top"/> has no outer pattern, so it is
    /// <see cref="HeadSpelling.Nullary"/> again.
    /// </summary>
    public static TheoryData<HeadRoute, HeadDepth, HeadSpelling, HeadSite> SilenceCells()
    {
        var data = new TheoryData<HeadRoute, HeadDepth, HeadSpelling, HeadSite>();
        foreach (var route in Enum.GetValues<HeadRoute>())
            foreach (var depth in Enum.GetValues<HeadDepth>())
                foreach (var spelling in Enum.GetValues<HeadSpelling>())
                    foreach (var site in Enum.GetValues<HeadSite>())
                        if (Spellable(depth, spelling)
                            && !(route == HeadRoute.HiddenBare
                                 && (depth == HeadDepth.Top || IsNullary(spelling))))
                            data.Add(route, depth, spelling, site);
        return data;
    }

    public static TheoryData<RefusedHeadRoute, HeadDepth, HeadSpelling, HeadSite> RefusalCells()
    {
        var data = new TheoryData<RefusedHeadRoute, HeadDepth, HeadSpelling, HeadSite>();
        foreach (var route in Enum.GetValues<RefusedHeadRoute>())
            foreach (var depth in Enum.GetValues<HeadDepth>())
                foreach (var spelling in Enum.GetValues<HeadSpelling>())
                    foreach (var site in Enum.GetValues<HeadSite>())
                        if (Spellable(depth, spelling))
                            data.Add(route, depth, spelling, site);
        return data;
    }

    private static bool Spellable(HeadDepth depth, HeadSpelling spelling) =>
        !(depth == HeadDepth.Top && spelling == HeadSpelling.NamedNullary);

    private static bool IsNullary(HeadSpelling spelling) =>
        spelling is HeadSpelling.Nullary or HeadSpelling.NamedNullary;

    [Fact]
    public void TheGrids_AreTheFullCrosses()
    {
        // 10 routes x 4 depths x 4 spellings x 2 sites, less NamedNullary at Top
        // (10 routes x 2 sites), the rest of HiddenBare at Top (3 spellings x 2
        // sites) and HiddenBare nullary below Top (3 depths x 2 spellings x 2 sites).
        Assert.Equal((10 * 4 * 4 * 2) - (10 * 2) - (3 * 2) - (3 * 2 * 2), SilenceCells().Count);
        Assert.Equal((4 * 4 * 4 * 2) - (4 * 2), RefusalCells().Count);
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
            HeadRoute.HiddenQualified => ("import Probe.Lib { IA, Outer, Maybe, Top, MAKER }", ""),
            _ => ("import Probe.Lib { Outer, Maybe, Top, MAKER }", LocalInner),
        };
        var qualifier = route switch
        {
            HeadRoute.ModuleAlias => "L.Inner.",
            HeadRoute.ModuleLastSegment => "Lib.Inner.",
            HeadRoute.ModulePath => "Probe.Lib.Inner.",
            HeadRoute.TypeAliasHere => "IB.",
            HeadRoute.TypeAliasImported => "IA.",
            HeadRoute.HiddenBare => "",
            _ => "Inner.",
        };
        var head = qualifier + (IsNullary(spelling) ? "Empty" : "Box");
        var topType = route is HeadRoute.TypeAliasImported or HeadRoute.HiddenQualified ? "IA" : "Inner";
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
            HeadDepth.Top when topType == "IA" =>
                Activator.CreateInstance(assembly.GetType($"{ns}.IA")!, inner)!,
            HeadDepth.Top => inner,
            HeadDepth.One => Value(assembly, ns, "Outer", "Holds", inner),
            HeadDepth.Two => Value(assembly, ns, "Top", "Wraps", Value(assembly, ns, "Outer", "Holds", inner)),
            _ => Value(assembly, ns, "Maybe", "Has", SomeOf(assembly.GetType($"{ns}.Inner")!, inner)),
        };

        Assert.Equal(IsNullary(spelling) ? 0L : 4L, Invoke(assembly, Subject(Inner("Box", 4L))));
        Assert.Equal(IsNullary(spelling) ? 7L : 0L, Invoke(assembly, Subject(Inner("Empty"))));
    }

    // -----------------------------------------------------------------------
    // Refusal: a different union that shares the name, or no such variant
    // -----------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(RefusalCells))]
    public void HeadThatCannotMatchItsPosition_IsRefusedInTrulicVocabulary(
        RefusedHeadRoute route, HeadDepth depth, HeadSpelling spelling, HeadSite site)
    {
        const string imports = "import Probe.Lib { IA, Outer, Maybe, Top, MAKER }";
        var (routeImports, local, qualifier, owner) = route switch
        {
            RefusedHeadRoute.LocalSameName => (imports, LocalInner, "Inner", "Probe.App.Inner"),
            RefusedHeadRoute.LocalAliasOfSameName => (imports, LocalInner + "\ntype IB: Inner\n", "IB", "Probe.App.Inner"),
            RefusedHeadRoute.OtherModuleSameName => (imports + "\nimport Probe.Other as O", "", "O.Inner", "Probe.Other.Inner"),
            _ => ("import Probe.Lib as L { IA, Outer, Maybe, Top, Inner, MAKER }", "", "L.Inner", "Inner"),
        };
        var variant = route == RefusedHeadRoute.MissingVariant ? "Ghost"
            : IsNullary(spelling) ? "Empty" : "Box";
        var head = $"{qualifier}.{variant}";
        var app = App(routeImports, local, depth, spelling, site, head, topType: "IA");

        var diagnostics = Analyze([Lib, Other, app]);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        var position = depth switch
        {
            HeadDepth.Top => site == HeadSite.Match ? "match subject 's'" : "table input 's'",
            HeadDepth.OneInSome => "payload field 'Slot' of 'Has'",
            _ => "payload field 'Slot' of 'Holds'",
        };
        var siteNoun = site == HeadSite.Match ? "arm" : "row";
        if (route == RefusedHeadRoute.MissingVariant)
        {
            Assert.Equal(DiagnosticCodes.UnknownVariantPattern, diagnostic.Code);
            Assert.Equal(
                $"Pattern 'Ghost' is not a variant of '{owner}' — the declared union of {position}. "
                + $"The {siteNoun} can never match; check the spelling or name a variant of '{owner}'.",
                diagnostic.Message);
        }
        else
        {
            Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, diagnostic.Code);
            Assert.Equal(
                $"Pattern '{variant}' is a variant of '{owner}', not of 'Probe.Lib.Inner' — the declared union "
                + $"of {position}. The {siteNoun} can never match; they are different declarations that "
                + "share a name — the pattern must name a variant of 'Probe.Lib.Inner' or remove it.",
                diagnostic.Message);
        }
        var lines = app.Split('\n');
        var line = Array.FindIndex(
            lines, l => l.Contains(head, StringComparison.Ordinal) && l.Contains("=>", StringComparison.Ordinal));
        Assert.Equal(line + 1, diagnostic.Location.Line);
        Assert.Equal(lines[line].IndexOf(head, StringComparison.Ordinal) + 1, diagnostic.Location.Column);
    }

    /// <summary>
    /// A nested head is judged against the payload of the variant its OUTER
    /// head names. When the outer head's qualifier names nothing this module
    /// can see, there is no such variant, so the nested head is not judged
    /// against the subject's same-named variant.
    /// </summary>
    [Theory]
    [InlineData("Gamma.Other.Outer.Holds(Inner.Box(r))")]
    [InlineData("Gamma.Other.Outer.Holds { Slot: Inner.Box { X: r } }")]
    public void NestedHead_UnderAnOuterHeadThatNamesNothing_IsNotJudged(string pattern)
    {
        var app = $$"""
            module Probe.App

            import Probe.Lib { Outer, MakeOuter }

            {{LocalInner}}

            pure Cell(s: Outer): Integer
              verify "hit" {
                (MakeOuter(4)) == 4
                (MakeOuter(0)) == 0
              }
            {
              return match s {
                {{pattern}} => r
                _ => 0
              };
            }
            """;

        var refusals = Analyze([Lib, app])
            .Where(d => d.Code is DiagnosticCodes.ForeignUnionVariantPattern or DiagnosticCodes.UnknownVariantPattern)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}")
            .ToList();

        Assert.Empty(refusals);
    }

    // -----------------------------------------------------------------------
    // Fixture
    // -----------------------------------------------------------------------

    private static string Pattern(HeadDepth depth, HeadSpelling spelling, string head) => (depth, spelling) switch
    {
        (HeadDepth.Top, HeadSpelling.Nullary) => head,
        (HeadDepth.One, HeadSpelling.Nullary) => $"Holds({head})",
        (HeadDepth.Two, HeadSpelling.Nullary) => $"Wraps(Holds({head}))",
        (HeadDepth.OneInSome, HeadSpelling.Nullary) => $"Has(Some({head}))",
        (HeadDepth.One, HeadSpelling.NamedNullary) => $"Holds {{ Slot: {head} }}",
        (HeadDepth.Two, HeadSpelling.NamedNullary) => $"Wraps {{ Slot: Holds {{ Slot: {head} }} }}",
        (HeadDepth.OneInSome, HeadSpelling.NamedNullary) => $"Has {{ Slot: Some({head}) }}",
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
        var nullary = IsNullary(spelling);
        var result = nullary ? "7" : "r";
        var body = site == HeadSite.Match
            ? $$"""
                return match s {
                  {{pattern}} => {{result}}
                  _ => 0
                };
                """
            : $$"""
                return table (s, k) {
                  ({{pattern}}, _) => {{result}}
                  (_, _) => 0
                };
                """;
        return $$"""
            module Probe.App

            {{imports.Replace("MAKER", maker, StringComparison.Ordinal)}}

            {{local}}

            pure Cell(s: {{subjectType}}, k: Integer): Integer
              verify "hit" {
                ({{maker}}(4), 1) == {{(nullary ? 0 : 4)}}
                ({{maker}}(0), 1) == {{(nullary ? 7 : 0)}}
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
