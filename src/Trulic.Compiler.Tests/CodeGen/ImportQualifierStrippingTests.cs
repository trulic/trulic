using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// #593. An import qualifier — the <c>as</c> alias, the module path's last
/// segment, or the full module path — names a Trulic module, which has no C#
/// counterpart. The emitters strip it so a qualified reference lowers to
/// exactly what the unqualified spelling lowers to; these tests pin the
/// registry that decides what counts as a qualifier and the strip itself,
/// including the shapes it must leave alone.
/// </summary>
public class ImportQualifierStrippingTests : IDisposable
{
    private const string LibSource = """
        module Probe.Lib

        error SharedError {
          Boom
        }

        union Ev {
          Tick(N: Integer)
          Tock
        }

        shape Doc {
          Level: Integer
        }

        type Level: Integer

        trait Billable {
          Total: Integer
        }

        pure Helper(n: Integer): Integer {
          return n;
        }
        """;

    public void Dispose()
    {
        // The registry is ThreadStatic; leaving it set would leak into every
        // later emitter test that runs on this thread.
        ExpressionEmitter.ClearRegistries();
        GC.SuppressFinalize(this);
    }

    private static IReadOnlyDictionary<string, IReadOnlyCollection<string>> Build(string importClause)
    {
        var lib = TrulicParser.Parse(LibSource);
        var app = TrulicParser.Parse($"module Probe.App\n\n{importClause}\n\ntype Marker: String\n");
        return ExpressionEmitter.BuildImportedTypesByQualifier(
            app, CSharpEmitter.BuildModuleLookup([lib, app]));
    }

    // -- the registry -------------------------------------------------------

    [Fact]
    public void AliasImport_RegistersAlias_ShortName_AndFullPath()
    {
        var map = Build("import Probe.Lib as L");

        Assert.Equal(
            new[] { "L", "Lib", "Probe.Lib" },
            map.Keys.OrderBy(k => k, StringComparer.Ordinal));
    }

    [Fact]
    public void PlainImport_RegistersShortName_AndFullPath_Only()
    {
        var map = Build("import Probe.Lib");

        Assert.Equal(
            new[] { "Lib", "Probe.Lib" },
            map.Keys.OrderBy(k => k, StringComparer.Ordinal));
    }

    /// <summary>
    /// Every declaration kind that emits a named C# type is registered;
    /// functions are not — a qualified call is resolved upstream by
    /// <c>UfcsRewriter</c> against the imported module's functions class, and
    /// registering <c>Helper</c> here would strip the qualifier off a call the
    /// rewriter had deliberately left alone.
    /// </summary>
    [Fact]
    public void Registry_HoldsEveryTypeDeclaration_AndNoFunction()
    {
        var map = Build("import Probe.Lib as L");

        Assert.Equal(
            new[] { "Billable", "Doc", "Ev", "Level", "SharedError" },
            map["L"].OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void SelectiveImport_RegistersOnlyTheListedTypes()
    {
        var map = Build("import Probe.Lib as L { SharedError }");

        Assert.Equal(["SharedError"], map["L"].OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void ImportOfAModuleOutsideTheCompilation_RegistersNothing()
    {
        var app = TrulicParser.Parse("module Probe.App\n\nimport Absent.Module as A\n\ntype Marker: String\n");
        var map = ExpressionEmitter.BuildImportedTypesByQualifier(
            app, CSharpEmitter.BuildModuleLookup([app]));

        Assert.Empty(map);
    }

    [Fact]
    public void NoModuleLookup_RegistersNothing()
    {
        var app = TrulicParser.Parse("module Probe.App\n\nimport Probe.Lib as L\n\ntype Marker: String\n");

        Assert.Empty(ExpressionEmitter.BuildImportedTypesByQualifier(app, null));
    }

    // -- shadowing: the negative the membership check cannot answer ----------

    /// <summary>
    /// The case that makes the strip dangerous rather than merely incomplete
    /// (#616 review). `Lib.Doc.Level` reads identically whether `Lib` is the
    /// imported module's short name or a value in scope, and `Doc` is a type
    /// that import really does export — so the membership check alone would
    /// strip it and silently re-bind the path.
    /// <para>
    /// Covers every binder kind in every POSITION one can occupy, because each
    /// one can root a member path. The two axes are independent, and the second
    /// is where the #616 review's blocking defect lived: the binder kinds were
    /// covered, but only inside executable code. A `match` arm binder in a
    /// verify input is the same binder kind in a position `CodeRootEnumerator`
    /// does not enumerate — and `ManifestEmitter` lowers that row through the
    /// same `ExpressionEmitter` that performs the strip.
    /// </para>
    /// </summary>
    public static TheoryData<string, string> ShadowingBinders() => new()
    {
        // -- binder kinds, in executable code --------------------------------
        { "shape field", "shape Holder {\n  Lib: Doc\n}\n" },
        { "entity field", "entity Holder {\n  Lib: Doc\n}\n" },
        {
            "function parameter",
            "pure Reach(Lib: Doc): Integer {\n  return Lib.Level;\n}\n"
        },
        {
            "lambda parameter",
            "pure Reach(ds: List<Integer>): List<Integer> {\n  return ds.map(Lib => Lib);\n}\n"
        },
        {
            "match arm binder",
            "pure Reach(e: Ev): Integer {\n  return match e {\n    Ev.Tick(Lib) => Lib\n    Ev.Tock => 0\n  };\n}\n"
        },
        {
            "decision-table row binder",
            "pure Reach(e: Ev): Integer {\n  return table (e) {\n"
            + "    (Ev.Tick(Lib)) => Lib\n    (_) => 0\n  };\n}\n"
        },
        {
            "transition entry parameter",
            "shape Holder {\n  State: Ev\n\n  transitions on State {\n"
            + "    Go(Lib: Integer) {\n      Tock => Tick(Lib)\n      Tick => Tock\n    }\n  }\n}\n"
        },

        // -- the same binders, in SPECIFICATION positions ---------------------
        // CodeRootEnumerator stops at executable code; these rows are what the
        // manifest lowers, and a binder here was invisible to the guard.
        {
            "match arm binder in a verify input",
            "pure Reach(n: Integer): Integer\n"
            + "  verify \"arm binder\" {\n    (match Ev.Tick(1) {\n"
            + "      Ev.Tick(Lib) => Lib\n      Ev.Tock => 0\n    }) == 1\n  }\n"
            + "{\n  return n;\n}\n"
        },
        {
            "match arm binder in a verify expectation",
            "pure Reach(n: Integer): Integer\n"
            + "  verify \"arm binder\" {\n    (1) == match Ev.Tick(1) {\n"
            + "      Ev.Tick(Lib) => Lib\n      Ev.Tock => 0\n    }\n  }\n"
            + "{\n  return n;\n}\n"
        },
        {
            "forall binding in a proof block",
            "pure Reach(n: Integer): Integer\n"
            + "  proof \"identity\" forall (Lib: Integer) {\n    (Lib) == Lib\n  }\n"
            + "{\n  return n;\n}\n"
        },
        {
            "match arm binder in a proof where-filter",
            "pure Reach(n: Integer): Integer\n"
            + "  proof \"identity\" forall (n) where (match Ev.Tick(1) {\n"
            + "      Ev.Tick(Lib) => Lib\n      Ev.Tock => 0\n    }) == 1 {\n    (n) == n\n  }\n"
            + "{\n  return n;\n}\n"
        },
        {
            "forall binding in a conjecture block",
            "pure Reach(n: Integer): Integer\n"
            + "  conjecture \"identity\" forall (Lib: Integer) {\n    (Lib) == Lib\n  }\n"
            + "{\n  return n;\n}\n"
        },
        {
            "match arm binder in a transitions verify block",
            "shape Holder {\n  State: Ev\n\n  transitions on State {\n"
            + "    Go() {\n      Tock => Tick(1)\n      Tick => Tock\n    }\n\n"
            + "    verify \"arm binder\" {\n"
            + "      Go(Holder.Sample) is { State: match Ev.Tick(1) {\n"
            + "        Ev.Tick(Lib) => Ev.Tick(Lib)\n        Ev.Tock => Ev.Tock\n      } }\n    }\n  }\n\n"
            + "  example Sample {\n    State: Ev.Tock\n  }\n}\n"
        },
    };

    [Theory]
    [MemberData(nameof(ShadowingBinders))]
    public void AQualifierShadowedByABinding_IsNotRegistered(string label, string declaration)
    {
        var lib = TrulicParser.Parse(LibSource);
        var app = TrulicParser.Parse($"module Probe.App\n\nimport Probe.Lib\n\n{declaration}");

        var map = ExpressionEmitter.BuildImportedTypesByQualifier(
            app, CSharpEmitter.BuildModuleLookup([lib, app]));

        Assert.False(map.ContainsKey("Lib"),
            $"{label}: 'Lib' binds a value here, so it must not be usable as an import qualifier.");
        // The full module path stays available: its head, `Probe`, is not bound.
        Assert.True(map.ContainsKey("Probe.Lib"),
            $"{label}: the full module path is not shadowed and must stay registered.");
    }

    /// <summary>
    /// The one binder kind absent from <see cref="ShadowingBinders"/> is
    /// <c>let</c>, and it is absent because the GRAMMAR excludes the collision,
    /// not because the case was overlooked: a `let` binds only a lowercase
    /// name, while every import-qualifier spelling is uppercase-initial (an
    /// `as` alias and each module-path segment are all `Name`s). The two
    /// refusals are pinned together, so a grammar change that admits either
    /// spelling fails here and forces the binder back into the theory above.
    /// </summary>
    [Fact]
    public void ALetCanNeverShadowAQualifier_BecauseTheGrammarsDoNotOverlap()
    {
        // A `let` will not take an uppercase name...
        var upperLet = Assert.Throws<ParseException>(() => TrulicParser.Parse(
            "module Probe.App\n\npure Reach(d: Integer): Integer {\n  let Lib = d;\n  return Lib;\n}\n"));
        Assert.Contains("let", upperLet.Message, StringComparison.Ordinal);

        // ...and an import alias will not take a lowercase one.
        var lowerAlias = Assert.Throws<ParseException>(() => TrulicParser.Parse(
            "module Probe.App\n\nimport Probe.Lib as lib\n\ntype Marker: String\n"));
        Assert.Contains("alias", lowerAlias.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Shadowing is judged on the spelling's HEAD, because that is what a
    /// member path would root at: a binding named `Probe` shadows
    /// `Probe.Lib.…`, one named `Lib` does not.
    /// </summary>
    [Fact]
    public void AMultiSegmentQualifier_IsShadowedByItsHead()
    {
        var lib = TrulicParser.Parse(LibSource);
        var app = TrulicParser.Parse(
            "module Probe.App\n\nimport Probe.Lib\n\nshape Holder {\n  Probe: Doc\n}\n");

        var map = ExpressionEmitter.BuildImportedTypesByQualifier(
            app, CSharpEmitter.BuildModuleLookup([lib, app]));

        Assert.False(map.ContainsKey("Probe.Lib"));
        Assert.True(map.ContainsKey("Lib"));
    }

    /// <summary>
    /// A name bound anywhere in the module shadows the qualifier everywhere in
    /// it: the strip has no per-position scope, so it takes the conservative
    /// answer rather than guessing. Stated as a test because it is a real
    /// limitation, not an accident — the qualified reference then stays
    /// un-lowered and fails loudly, never silently re-bound.
    /// </summary>
    [Fact]
    public void ShadowingIsModuleWide_NotPerCodeRoot()
    {
        var lib = TrulicParser.Parse(LibSource);
        var app = TrulicParser.Parse(
            "module Probe.App\n\nimport Probe.Lib\n\n"
            + "pure Elsewhere(Lib: Doc): Integer {\n  return Lib.Level;\n}\n");

        var map = ExpressionEmitter.BuildImportedTypesByQualifier(
            app, CSharpEmitter.BuildModuleLookup([lib, app]));

        Assert.False(map.ContainsKey("Lib"));
    }

    // -- the strip ----------------------------------------------------------

    public static TheoryData<string, string[], string[]> StripCases() => new()
    {
        { "alias", ["L", "SharedError", "Boom"], ["SharedError", "Boom"] },
        { "module short name", ["Lib", "SharedError", "Boom"], ["SharedError", "Boom"] },
        { "full module path", ["Probe", "Lib", "SharedError", "Boom"], ["SharedError", "Boom"] },
        { "qualifier + payload path", ["L", "Doc", "Level"], ["Doc", "Level"] },
        // Nothing to strip.
        { "already unqualified", ["SharedError", "Boom"], ["SharedError", "Boom"] },
        { "unknown qualifier", ["Other", "SharedError", "Boom"], ["Other", "SharedError", "Boom"] },
        { "qualifier, unexported name", ["L", "Absent", "Boom"], ["L", "Absent", "Boom"] },
        { "imported function", ["L", "Helper", "X"], ["L", "Helper", "X"] },
        // A member path whose head merely starts uppercase must survive intact,
        // or `Items.length` in a shape check would lose a segment.
        { "member path", ["Order", "Items", "length"], ["Order", "Items", "length"] },
    };

    [Theory]
    [MemberData(nameof(StripCases))]
    public void StripImportQualifier_Cases(string label, string[] parts, string[] expected)
    {
        ExpressionEmitter.SetImportedTypesByQualifier(Build("import Probe.Lib as L"));

        var actual = ExpressionEmitter.StripImportQualifier(parts);
        Assert.True(expected.SequenceEqual(actual),
            $"{label}: expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]");
    }

    /// <summary>
    /// The loop's upper bound (#616 review). The qualifier must be followed by
    /// an exported type <b>and</b> at least one more segment: what remains has
    /// to be a `Type.Member` reference, because a bare type is not an
    /// expression. Letting the type be the last segment would strip
    /// `L.SharedError` to `SharedError` — a spelling that cannot occur in
    /// expression position — while widening the window in which a member path
    /// can be mistaken for a qualified reference. Pinned so the bound is a
    /// decision rather than an off-by-one.
    /// </summary>
    [Theory]
    [InlineData("L", "SharedError")]
    [InlineData("Probe", "Lib")]
    public void StripImportQualifier_LeavesATrailingTypeAlone(string first, string second)
    {
        ExpressionEmitter.SetImportedTypesByQualifier(Build("import Probe.Lib as L"));

        string[] parts = [first, second];
        Assert.Equal(parts, ExpressionEmitter.StripImportQualifier(parts));
    }

    [Fact]
    public void StripImportQualifier_WithoutARegistry_IsIdentity()
    {
        ExpressionEmitter.SetImportedTypesByQualifier(null);

        string[] parts = ["L", "SharedError", "Boom"];
        Assert.Equal(parts, ExpressionEmitter.StripImportQualifier(parts));
    }

    /// <summary>
    /// When both a module and a submodule are imported, a dotted name can be
    /// read two ways. The longest qualifier wins, so <c>A.B.C</c> is the
    /// submodule's <c>C</c> rather than module <c>A</c>'s type <c>B</c>
    /// followed by a member.
    /// </summary>
    [Fact]
    public void StripImportQualifier_PrefersTheLongestQualifier()
    {
        var outer = TrulicParser.Parse("module A\n\nunion B {\n  C\n}\n");
        var inner = TrulicParser.Parse("module A.B\n\nunion C {\n  D\n}\n");
        var app = TrulicParser.Parse("module App\n\nimport A\nimport A.B\n\ntype Marker: String\n");
        IReadOnlyList<ModuleDecl> modules = [outer, inner, app];

        ExpressionEmitter.SetImportedTypesByQualifier(
            ExpressionEmitter.BuildImportedTypesByQualifier(
                app, CSharpEmitter.BuildModuleLookup(modules)));

        Assert.Equal(["C", "D"], ExpressionEmitter.StripImportQualifier(["A", "B", "C", "D"]));
    }

    /// <summary>
    /// Two imports answering to one spelling — here an alias that collides with
    /// another import's short name — union their type sets, so a reference
    /// through either resolves. Both modules' emit namespaces are in scope via
    /// the file's <c>using</c> directives, so dropping the qualifier is safe
    /// whichever module the name came from.
    /// </summary>
    [Fact]
    public void CollidingQualifierSpellings_UnionTheirTypes()
    {
        var lib = TrulicParser.Parse(LibSource);
        var other = TrulicParser.Parse("module Probe.Other\n\nunion Flag {\n  Up\n}\n");
        var app = TrulicParser.Parse(
            "module Probe.App\n\nimport Probe.Lib\nimport Probe.Other as Lib\n\ntype Marker: String\n");

        var map = ExpressionEmitter.BuildImportedTypesByQualifier(
            app, CSharpEmitter.BuildModuleLookup([lib, other, app]));

        Assert.Contains("SharedError", map["Lib"]);
        Assert.Contains("Flag", map["Lib"]);
    }
}
