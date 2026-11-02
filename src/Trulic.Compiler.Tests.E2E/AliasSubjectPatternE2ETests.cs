using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// #620 round-trip: a <c>match</c> (or <c>table</c>) whose subject is typed by
/// an ALIAS over a union. The alias RENAMES the union, so every pattern
/// spelling legal over the union is legal over the alias — but pattern
/// qualification looked the subject's declared type name up in the union index
/// and an alias found nothing there, while the emitted subject stayed the alias
/// struct rather than the union it wraps. Each spelling leaked a different raw
/// Roslyn error over generated C# the author never wrote:
/// <list type="bullet">
///   <item>bare nullary — <c>CS0103</c> (pattern left unqualified);</item>
///   <item>positional payload — <c>CS8121</c> (pattern qualified, subject not
///   unwrapped: <c>StatusAlias</c> cannot be handled by a pattern of type
///   <c>Status.Variants.Active</c>);</item>
///   <item>qualified nullary — <c>CS9135</c> (the same, read as a constant
///   pattern);</item>
///   <item>alias over an ERROR union, and an alias-typed <c>table</c> column —
///   <c>CS0103</c>.</item>
/// </list>
/// <para>
/// Asserting the emitted C# merely COMPILES would not settle it: an unwrap
/// applied to the wrong depth, or a pattern re-rooted under the wrong union,
/// compiles just as well and silently selects a different arm. So this
/// executes and asserts the ARM SELECTED for every variant of every spelling.
/// </para>
/// <para>
/// Emission goes through <see cref="CodeGenPipeline.EmitProject"/> — the
/// canonical path production compiles (domain code AND verification manifests,
/// project-wide ordering) — so a manifest-only regression cannot hide behind a
/// clean per-module emit.
/// </para>
/// </summary>
public class AliasSubjectPatternE2ETests
{
    private const string Source = """
        module Test.AliasSubject

        union Status {
          Draft
          Active(Level: Integer)
        }

        error Rej {
          Nope
          Deep(Code: Integer)
        }

        type StatusAlias: Status
        type RejAlias: Rej

        /// Bare nullary arm over a one-hop alias (the issue's repro).
        pure Bare(s: StatusAlias): Integer
          verify "bare" {
            (Status.Draft) == 0
            (Status.Active(7)) == 1
          }
        {
          return match s {
            Draft => 0
            _ => 1
          };
        }

        /// Union-qualified nullary arm — the same subject, a different spelling.
        pure Qualified(s: StatusAlias): Integer
          verify "qualified" {
            (Status.Draft) == 0
            (Status.Active(7)) == 1
          }
        {
          return match s {
            Status.Draft => 0
            _ => 1
          };
        }

        /// Positional payload: the binding must carry the union's payload, so a
        /// wrong unwrap depth or a mis-rooted pattern changes the ANSWER.
        pure Positional(s: StatusAlias): Integer
          verify "positional" {
            (Status.Active(7)) == 7
            (Status.Draft) == -1
          }
        {
          return match s {
            Active(k) => k
            _ => -1
          };
        }

        /// Named-record payload, the other destructuring spelling.
        pure NamedRecord(s: StatusAlias): Integer
          verify "named" {
            (Status.Active(9)) == 9
            (Status.Draft) == -1
          }
        {
          return match s {
            Active { Level: k } => k
            _ => -1
          };
        }

        /// An alias over an ERROR union is the same rename.
        pure ErrorAliased(e: RejAlias): Integer
          verify "error alias" {
            (Rej.Nope) == 0
            (Rej.Deep(5)) == 5
          }
        {
          return match e {
            Nope => 0
            Deep(c) => c
            _ => -1
          };
        }

        /// A decision TABLE column typed by the alias.
        pure Tabled(s: StatusAlias): Integer
          verify "tabled" {
            (Status.Draft) == 0
            (Status.Active(7)) == 1
          }
        {
          return table (s) {
            (Draft) => 0
            (_) => 1
          };
        }

        /// A name at the top binds the alias value as its type states (#1241,
        /// D16), so the subject stays the alias and each other arm reads
        /// through its `Value`.
        pure Kept(s: StatusAlias): Integer
          verify "kept" {
            (Status.Draft) == 0
            (Status.Active(7)) == 7
          }
        {
          return match s {
            Draft => 0
            held => Positional(held)
          };
        }

        /// The same in a decision TABLE column.
        pure KeptTabled(s: StatusAlias): Integer
          verify "kept tabled" {
            (Status.Draft) == 0
            (Status.Active(7)) == 7
          }
        {
          return table (s) {
            (Draft) => 0
            (held) => Positional(held)
          };
        }

        /// A GUARDED arm over an alias subject: the guard reads the payload the
        /// pattern bound, so subject unwrap and binding must agree.
        pure Guarded(s: StatusAlias): Integer
          verify "guarded" {
            (Status.Active(7)) == 100
            (Status.Active(1)) == 1
            (Status.Draft) == 0
          }
        {
          return match s {
            Active(k) when k > 5 => 100
            Active(k) => k
            _ => 0
          };
        }
        """;

    private static readonly Lazy<Assembly> Compiled = new(CompileFixture);

    private static Assembly CompileFixture()
    {
        var module = TrulicParser.Parse(Source);

        // A fixture that does not analyse clean is not a fixture for "check
        // passes but emit does not compile" — production never reaches codegen
        // on an analysis error.
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Analysis reported errors on code that must stay legal:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CodeGenPipeline.EmitProject(
            [module], ["AliasSubject.trulic"], config: null).ToList();
        Assert.NotEmpty(emitted);

        var compilation = CSharpCompilation.Create(
            "AliasSubject_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        Assert.True(result.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                result.Diagnostics
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}")));

        return Assembly.Load(peStream.ToArray());
    }

    private static Type TypeNamed(string name)
    {
        var type = Compiled.Value.GetType($"Test.AliasSubject.{name}");
        Assert.NotNull(type);
        return type!;
    }

    private static MethodInfo Function(string name)
    {
        var functions = Compiled.Value.GetType("Test.AliasSubject.AliasSubjectFunctions");
        Assert.NotNull(functions);
        var method = functions!.GetMethod(name, BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(method);
        return method!;
    }

    /// <summary>A union value, wrapped in one alias struct per name in
    /// <paramref name="aliasChain"/> (innermost first) — the shape the
    /// function's parameter declares.</summary>
    private static object Aliased(object value, params string[] aliasChain)
    {
        foreach (var aliasName in aliasChain)
            value = Activator.CreateInstance(TypeNamed(aliasName), value)!;
        return value;
    }

    private static object Variant(string unionName, string variant, params object[] args)
    {
        var unionType = TypeNamed(unionName);
        if (args.Length == 0)
        {
            var field = unionType.GetField(variant, BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(field);
            return field!.GetValue(null)!;
        }

        var factory = unionType.GetMethod(variant, BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(factory);
        return factory!.Invoke(null, args)!;
    }

    private static object Status(string variant, params object[] args) =>
        Aliased(Variant("Status", variant, args), "StatusAlias");

    // -----------------------------------------------------------------------
    // One case per spelling, both arms, so a wrong-arm selection fails.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("Bare")]
    [InlineData("Qualified")]
    [InlineData("Tabled")]
    public void NullaryArm_OverAnAliasSubject_SelectsPerVariant(string function)
    {
        var f = Function(function);
        Assert.Equal(0L, (long)f.Invoke(null, [Status("Draft")])!);
        Assert.Equal(1L, (long)f.Invoke(null, [Status("Active", 7L)])!);
    }

    [Theory]
    [InlineData("Positional")]
    [InlineData("NamedRecord")]
    public void PayloadArm_OverAnAliasSubject_BindsThePayload(string function)
    {
        // The payload value is returned, so a pattern re-rooted under the wrong
        // union — or a subject unwrapped to the wrong depth — cannot pass by
        // accident: it would have to bind the same number.
        var f = Function(function);
        Assert.Equal(42L, (long)f.Invoke(null, [Status("Active", 42L)])!);
        Assert.Equal(-1L, (long)f.Invoke(null, [Status("Draft")])!);
    }

    [Theory]
    [InlineData("Kept")]
    [InlineData("KeptTabled")]
    public void ANameAtTheTop_KeepsTheAlias_AndTheOtherArmsReadThroughIt(string function)
    {
        var f = Function(function);
        Assert.Equal(0L, (long)f.Invoke(null, [Status("Draft")])!);
        Assert.Equal(7L, (long)f.Invoke(null, [Status("Active", 7L)])!);
    }

    [Fact]
    public void GuardedArm_OverAnAliasSubject_ReadsTheBoundPayload()
    {
        var f = Function("Guarded");
        Assert.Equal(100L, (long)f.Invoke(null, [Status("Active", 7L)])!);
        Assert.Equal(1L, (long)f.Invoke(null, [Status("Active", 1L)])!);
        Assert.Equal(0L, (long)f.Invoke(null, [Status("Draft")])!);
    }

    // -----------------------------------------------------------------------
    // An alias CHAIN of two hops needs its own fixture: it exercises the
    // pattern half AND the value half at once. C# does not chain user-defined
    // implicit conversions, so `Status.Draft` reaching a `StatusAlias2`
    // parameter is CS1503 unaided (#630). Closed from both ends:
    // `EmitCoerced` writes the chain's hops out at the coercing positions
    // (#645, sound because the chain is declared in this module), and each
    // alias struct emits one implicit conversion per deeper chain type
    // (#641, routed through the direct base so every hop's validation runs).
    // -----------------------------------------------------------------------

    private const string ChainSource = """
        module Test.AliasChain

        union Status {
          Draft
          Active(Level: Integer)
        }

        type StatusAlias: Status
        type StatusAlias2: StatusAlias

        pure Chained(s: StatusAlias2): Integer
          verify "chained" {
            (Status.Draft) == 0
            (Status.Active(7)) == 1
          }
        {
          return match s {
            Draft => 0
            _ => 1
          };
        }
        """;

    [Fact]
    public void AliasChain_UnwrapsOncePerHop_AndTheManifestCompiles()
    {
        var module = TrulicParser.Parse(ChainSource);
        Assert.Empty(SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList());

        var emitted = CodeGenPipeline.EmitProject(
            [module], ["AliasChain.trulic"], config: null).ToList();

        // #630's residual lived EXACTLY here — the manifest's `(Status.Draft)`
        // input could not reach the `StatusAlias2` parameter through two
        // user-defined conversions. The chain conversions close it, so the
        // WHOLE emitted set (domain and manifest) now compiles with zero
        // errors, asserted as the whole id set so a regression that trades one
        // failure for another cannot hide here.
        var whole = CSharpCompilation.Create(
            "AliasChainWhole_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var wholeErrors = whole.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.Equal(
            [],
            wholeErrors.Select(d => d.Id).Distinct().OrderBy(id => id, StringComparer.Ordinal).ToList());

        // The DOMAIN half compiles and executes.
        // Two hops means `s.Value.Value`: one unwrap too few is CS8121, one too
        // many does not compile either, and a chain resolved to the WRONG union
        // would compile and answer wrongly — which the per-variant assertions
        // below catch.
        var domain = CSharpCompilation.Create(
            "AliasChainDomain_" + Guid.NewGuid().ToString("N"),
            emitted
                .Where(e => !e.HintName.Contains("Manifest", StringComparison.Ordinal))
                .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        var result = domain.Emit(peStream);
        Assert.True(result.Success, string.Join(
            Environment.NewLine,
            result.Diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}")));

        var assembly = Assembly.Load(peStream.ToArray());
        var status = assembly.GetType("Test.AliasChain.Status")!;
        var alias1 = assembly.GetType("Test.AliasChain.StatusAlias")!;
        var alias2 = assembly.GetType("Test.AliasChain.StatusAlias2")!;
        var chained = assembly.GetType("Test.AliasChain.AliasChainFunctions")!
            .GetMethod("Chained", BindingFlags.Public | BindingFlags.Static)!;

        object Wrap(object value) => Activator.CreateInstance(
            alias2, Activator.CreateInstance(alias1, value))!;

        Assert.Equal(0L, (long)chained.Invoke(null, [Wrap(status.GetField("Draft")!.GetValue(null)!)])!);
        Assert.Equal(1L, (long)chained.Invoke(null, [Wrap(status.GetMethod("Active")!.Invoke(null, [7L])!)])!);
    }

    [Fact]
    public void AliasOverAnErrorUnion_SelectsPerVariant()
    {
        var f = Function("ErrorAliased");
        Assert.Equal(0L, (long)f.Invoke(null, [Aliased(Variant("Rej", "Nope"), "RejAlias")])!);
        Assert.Equal(5L, (long)f.Invoke(null, [Aliased(Variant("Rej", "Deep", 5L), "RejAlias")])!);
    }

    // -----------------------------------------------------------------------
    // The control: the same spellings over a NON-alias subject must be
    // untouched. Without it, a fix that unwrapped every subject would pass
    // every test above and break every ordinary union match.
    // -----------------------------------------------------------------------

    [Fact]
    public void PlainUnionSubject_IsUnaffected()
    {
        var module = TrulicParser.Parse("""
            module Test.PlainSubject

            union Status {
              Draft
              Active(Level: Integer)
            }

            pure Pick(s: Status): Integer
              verify "smoke" {
                (Status.Draft) == 0
                (Status.Active(3)) == 3
              }
            {
              return match s {
                Active(k) => k
                _ => 0
              };
            }
            """);

        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.Empty(errors);

        var emitted = CodeGenPipeline.EmitProject(
            [module], ["PlainSubject.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "PlainSubject_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        Assert.True(result.Success, string.Join(
            Environment.NewLine,
            result.Diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => $"  {d.Id}: {d.GetMessage()}")));

        var assembly = Assembly.Load(peStream.ToArray());
        var status = assembly.GetType("Test.PlainSubject.Status")!;
        var pick = assembly.GetType("Test.PlainSubject.PlainSubjectFunctions")!
            .GetMethod("Pick", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(
            3L,
            (long)pick.Invoke(null, [status.GetMethod("Active")!.Invoke(null, [3L])])!);
        Assert.Equal(
            0L,
            (long)pick.Invoke(null, [status.GetField("Draft")!.GetValue(null)])!);
    }

    // -----------------------------------------------------------------------
    // The OTHER control: an alias over a PRIMITIVE keeps its own unwrap rule
    // (#289 — relational and constant patterns need the base value), and must
    // not be dragged through the union path.
    // -----------------------------------------------------------------------

    [Fact]
    public void AliasOverAPrimitive_StillUnwrapsForPredicateArms()
    {
        var module = TrulicParser.Parse("""
            module Test.PrimitiveAlias

            type Level: Integer

            pure Tier(n: Level): Integer
              verify "smoke" {
                (50) == 2
                (5) == 1
              }
            {
              return match n {
                >= 10 => 2
                _ => 1
              };
            }
            """);

        Assert.Empty(SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList());

        var emitted = CodeGenPipeline.EmitProject(
            [module], ["PrimitiveAlias.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "PrimitiveAlias_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        Assert.True(result.Success, string.Join(
            Environment.NewLine,
            result.Diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => $"  {d.Id}: {d.GetMessage()}")));

        var assembly = Assembly.Load(peStream.ToArray());
        var levelType = assembly.GetType("Test.PrimitiveAlias.Level")!;
        var tier = assembly.GetType("Test.PrimitiveAlias.PrimitiveAliasFunctions")!
            .GetMethod("Tier", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(2L, (long)tier.Invoke(null, [Activator.CreateInstance(levelType, 50L)])!);
        Assert.Equal(1L, (long)tier.Invoke(null, [Activator.CreateInstance(levelType, 5L)])!);
    }

    // -----------------------------------------------------------------------
    // A type case's binder as a table column. The binder holds the case's
    // value, an alias over a primitive, so the column reads the base value
    // as a parameter of that alias does; it was left the alias record, and
    // a comparison row was a C# error the author never wrote ("A constant
    // value of type 'Years' is expected", TRULIC0001). Bound in this module,
    // and in a module that imports the union.
    // -----------------------------------------------------------------------

    private const string TypeCaseLib = """
        module Test.CaseLib

        type Years: Integer
          check value > 0 rejects NotPositive

        union Pick(Years) {
          Empty
        }
        """;

    private const string TypeCaseTable = """
        pure Halve(p: Pick): Integer
          verify "halves" {
            (Pick.Empty) == 0
            (Years(2)) == 2
            (Years(1)) == 1
          }
        {
          return match p {
            Years y => table (y) {
              (> 1) => 2
              (_) => 1
            }
            Pick.Empty => 0
          };
        }
        """;

    [Fact]
    public void ATypeCaseBindersColumn_ReadsTheValueItsAliasHolds()
    {
        var module = TrulicParser.Parse(TypeCaseLib + "\n" + TypeCaseTable);
        AssertTypeCaseTableRuns([module], "Test.CaseLib", "Test.CaseLib", "CaseLibFunctions");
    }

    [Fact]
    public void AnImportedTypeCaseBindersColumn_ReadsTheValueItsAliasHolds()
    {
        var app = TrulicParser.Parse("""
            module Test.CaseApp

            import Test.CaseLib { Pick, Years }

            """ + TypeCaseTable);
        AssertTypeCaseTableRuns(
            [TrulicParser.Parse(TypeCaseLib), app], "Test.CaseLib", "Test.CaseApp", "CaseAppFunctions");
    }

    private static void AssertTypeCaseTableRuns(
        List<Trulic.Compiler.Ast.ModuleDecl> modules, string unionModule, string functionModule, string functions)
    {
        Assert.Empty(SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList());

        var emitted = CodeGenPipeline.EmitProject(
            modules, [.. modules.Select(m => m.Name + ".trulic")], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "TypeCaseTable_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        Assert.True(result.Success, string.Join(
            Environment.NewLine,
            result.Diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => $"  {d.Id}: {d.GetMessage()}")));

        var assembly = Assembly.Load(peStream.ToArray());
        var years = assembly.GetType($"{unionModule}.Years")!;
        var pick = assembly.GetType($"{unionModule}.Pick")!;
        var halve = assembly.GetType($"{functionModule}.{functions}")!
            .GetMethod("Halve", BindingFlags.Public | BindingFlags.Static)!;
        object Case(long n) => Activator.CreateInstance(pick, Activator.CreateInstance(years, n))!;
        Assert.Equal(2L, (long)halve.Invoke(null, [Case(2L)])!);
        Assert.Equal(1L, (long)halve.Invoke(null, [Case(1L)])!);
        Assert.Equal(0L, (long)halve.Invoke(null, [pick.GetField("Empty")!.GetValue(null)])!);
    }
}
