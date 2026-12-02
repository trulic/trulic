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
/// #593 round-trip. A variant of an imported union reached through an import
/// qualifier — the <c>as</c> alias, the module path's last segment, or the
/// full module path — must lower to exactly the C# the unqualified spelling
/// lowers to. The qualifier is a Trulic-level name with no C# counterpart, so
/// leaking it into the emitted text produced a raw <c>CS0103</c> over generated
/// code the author never wrote.
/// <para>
/// Every declaration kind that can carry a <c>reject</c> is exercised in one
/// module — a function body, a function precondition <c>check … rejects</c>, a
/// transition arrow's <c>check … rejects</c>, and a read model's fact
/// <c>check … rejects</c> (re-expressed from a projection handler, #744 D5) — plus
/// the verify blocks whose <c>rejects</c> and <c>emits</c> expectations the
/// verification manifest lowers, an <c>emit</c> statement, and a plain union
/// value in return position.
/// </para>
/// <para>
/// <b>Not covered here:</b> a qualifier on a <c>match</c>/<c>table</c>
/// <i>pattern</i> (<c>L.Ev.Stopped =&gt; …</c>). Patterns are qualified upstream
/// by <c>UfcsRewriter.QualifyVariantPattern</c>, which only accepts a two-part
/// <c>Union.Variant</c>, so a three-part spelling falls through unqualified.
/// That is the same seam #595 and #613 own; fixing it here would collide with
/// them.
/// </para>
/// </summary>
public class QualifiedVariantReferenceE2ETests
{
    private const string LibSource = """
        module Probe.Lib

        error SharedError {
          Boom
          Fizz(Reason: String)
        }

        union Ev {
          Started(N: Integer)
          Stopped
        }

        union St {
          Off
          On
        }
        """;

    /// <summary>
    /// The application module, parameterised by the import clause and the
    /// qualifier every reference to an imported type is written with. All four
    /// spellings name the same union, so all four must emit the same code.
    /// </summary>
    private static string AppSource(string importClause, string q) => $$"""
        module Probe.App

        {{importClause}}

        pure Fn(n: Integer): Integer rejects SharedError
          verify "passes through" { (10) is 10 }
          verify "boom" { (0 - 1) rejects {{q}}SharedError.Boom }
          verify "fizz" { (1) rejects {{q}}SharedError.Fizz("d") }
          check n < 100 rejects {{q}}SharedError.Fizz("too big")
        {
          if (n < 0) {
            reject {{q}}SharedError.Boom;
          }
          if (n == 1) {
            reject {{q}}SharedError.Fizz("d");
          }
          if (n == 2) {
            reject {{q}}SharedError.Fizz { Reason: "named-record form" };
          }
          return n;
        }

        contextual Announce(n: Integer): Integer
          verify "emits a started event" {
            (3) == 3 emits [ {{q}}Ev.Started { N: 3 } ]
          }
          verify "emits a stopped event" {
            (0) == 0 emits [ {{q}}Ev.Stopped ]
          }
        {
          if (n > 0) {
            emit {{q}}Ev.Started { N: n };
          } else {
            emit {{q}}Ev.Stopped;
          }
          return n;
        }

        pure Latch(b: Boolean): Ev
          verify "on" { (true) is Ev.Stopped }
          verify "off" { (false) is Ev.Started(1) }
        {
          if (b) {
            return {{q}}Ev.Stopped;
          }
          return {{q}}Ev.Started(1);
        }

        shape Doc {
          Level: Integer
          State: St

          transitions on State {
            Go {
              Off => On
                check Level > 0
                  rejects {{q}}SharedError.Boom
              On => On
            }

            verify "go" {
              Go(Doc { Level: 1, State: St.Off }) is { State: St.On }
              Go(Doc { Level: 0, State: St.Off }) rejects {{q}}SharedError.Boom
            }
          }
        }

        shape Counter {
          Total: Integer

          transitions {
            init { Total: 0 }

            Ev {
              Started evt: _ => with { Total: Total + evt.N }
                check evt.N >= 0 rejects {{q}}SharedError.Boom
              Stopped: _ => unchanged
                check Total != 0 rejects {{q}}SharedError.Fizz("nothing to stop")
            }

            verify "accumulates" {
              [Ev.Started { N: 2 }] is { Total: 2 }
            }

            verify "rejects a negative step" {
              [Ev.Started { N: 0 - 1 }] rejects {{q}}SharedError.Boom
            }

            verify "rejects a stop before a step" {
              [Ev.Stopped] rejects {{q}}SharedError.Fizz
            }
          }
        }
        """;

    private const string AliasImport = "import Probe.Lib as L";
    private const string PlainImport = "import Probe.Lib";

    /// <summary>Every qualifier spelling the analyzer accepts, with the import
    /// clause that makes it legal. The empty qualifier is the reference form.</summary>
    public static TheoryData<string, string, string> Qualifiers() => new()
    {
        { "alias", AliasImport, "L." },
        { "module short name", PlainImport, "Lib." },
        { "full module path", PlainImport, "Probe.Lib." },
        { "unqualified", PlainImport, "" },
    };

    [Theory]
    [MemberData(nameof(Qualifiers))]
    public void QualifiedVariantReference_EmittedCode_Compiles(
        string label, string importClause, string qualifier)
    {
        var modules = ParseAndAnalyze(importClause, qualifier);
        var emitted = EmitAll(modules);

        var compilation = CSharpCompilation.Create(
            "Qualified_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            RoslynReferences.NrtStrictOptions);

        RoslynCompilationAssert.NoErrors(
            compilation, emitted,
            $"Emitted C# for the '{label}' qualifier has compilation errors");
    }

    /// <summary>
    /// The whole-output pin. Every qualifier spelling must emit code
    /// byte-identical to the unqualified spelling — not merely code that
    /// happens to compile. Doc comments are excluded because they render the
    /// author's own Trulic source, where the qualifier is intentionally kept.
    /// </summary>
    [Theory]
    [MemberData(nameof(Qualifiers))]
    public void QualifiedVariantReference_EmitsSameCodeAsUnqualified(
        string label, string importClause, string qualifier)
    {
        var reference = CodeOnly(EmitAll(ParseAndAnalyze(PlainImport, "")));
        var actual = CodeOnly(EmitAll(ParseAndAnalyze(importClause, qualifier)));

        Assert.True(reference == actual,
            $"The '{label}' qualifier does not emit the same C# as the unqualified spelling."
            + "\n--- unqualified ---\n" + reference
            + $"\n--- {label} ---\n" + actual);
    }

    /// <summary>
    /// The qualifier must not survive anywhere in the emitted C#. Identical
    /// output above already implies this, but stated separately so a regression names
    /// the defect instead of dumping a whole-file diff.
    /// </summary>
    [Theory]
    [MemberData(nameof(Qualifiers))]
    public void QualifiedReferencesUseTheDeclaringNamespace(
        string label, string importClause, string qualifier)
    {
        if (qualifier.Length == 0) return;

        foreach (var file in EmitAll(ParseAndAnalyze(importClause, qualifier)))
        {
            var code = CodeOnly([file]);
            if (!code.Contains("namespace Probe.App", StringComparison.Ordinal))
                continue;
            if (code.Contains("SharedError", StringComparison.Ordinal))
                Assert.True(code.Contains("global::Probe.Lib.SharedError", StringComparison.Ordinal),
                    $"The '{label}' spelling did not resolve SharedError to its declaring namespace in {file.HintName}.");
            if (code.Contains("Ev.", StringComparison.Ordinal))
                Assert.Contains("global::Probe.Lib.Ev.", code, StringComparison.Ordinal);
            if (qualifier == "L.")
                Assert.DoesNotContain("L.", code, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The verification manifest is its own emission entry point (source
    /// generator, and the verification pipeline the LSP drives), so it must
    /// establish the import-qualifier registry
    /// itself rather than inherit whatever a preceding <see cref="CSharpEmitter"/>
    /// run left behind. Clearing the registry first is what makes this test
    /// distinguish the two.
    /// </summary>
    [Fact]
    public void Manifest_StripsTheQualifier_WhenEmittedOnItsOwn()
    {
        var modules = ParseAndAnalyze(AliasImport, "L.");
        ExpressionEmitter.ClearRegistries();

        var manifest = string.Join(
            "\n", modules.SelectMany(m => ManifestEmitter.Emit(m, modules)).Select(o => o.SourceText));

        Assert.Contains("__result.Error is not global::Probe.Lib.SharedError.Variants.Boom", manifest, StringComparison.Ordinal);
        Assert.DoesNotContain("L.SharedError", manifest, StringComparison.Ordinal);
    }

    /// <summary>Execution round-trip: the alias-qualified rejects are the ones
    /// the emitted code actually returns.</summary>
    [Fact]
    public void AliasQualifiedRejects_Execute()
    {
        var emitted = EmitAll(ParseAndAnalyze(AliasImport, "L."));
        var compilation = CSharpCompilation.Create(
            "QualifiedExec_" + Guid.NewGuid().ToString("N"),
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
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));

        var assembly = Assembly.Load(peStream.ToArray());
        var functions = assembly.GetType("Probe.App.AppFunctions");
        Assert.NotNull(functions);
        var fn = functions!.GetMethod("Fn", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(fn);

        var ok = fn!.Invoke(null, [10L])!;
        Assert.False((bool)ok.GetType().GetProperty("IsError")!.GetValue(ok)!);

        var boom = fn.Invoke(null, [-1L])!;
        Assert.True((bool)boom.GetType().GetProperty("IsError")!.GetValue(boom)!);
        var error = boom.GetType().GetProperty("Error")!.GetValue(boom)!;
        Assert.Equal("Boom", error.GetType().Name);
    }

    /// <summary>
    /// The review subcube crosses three binder scopes (parameter, collection
    /// lambda, match payload) with the value-headed reading and retains one
    /// declaration-headed control. The declaration arrives through a selective
    /// import and a configured emit namespace, so the wrong branch has an
    /// observable <c>global::Acme.Probe.Lib.Entry</c> spelling. The qualifier
    /// spelling axis remains covered by <see cref="Qualifiers"/>; unfiltered
    /// import parity remains covered by the five-cell import-order fixture.
    /// A value name starts lowercase (#1241, D16), so each binder is the
    /// type's spelling less its case; the PascalCase spelling is refused at
    /// the binder (<c>TRULIC2165</c>, <see cref="ValueNameCaseAnalyzer"/>).
    /// </summary>
    [Fact]
    public void ValueHeadSharingADeclaredTypeName_RemainsAValuePath()
    {
        var lib = TrulicParser.Parse("""
            module Probe.Lib
            shape Entry {
              Value: Integer
              example Sample { Value: 11 }
            }
            """);
        var app = TrulicParser.Parse("""
            module Probe.App
            import Probe.Lib { Entry }

            union Holder { One(Value: Entry) }

            pure Read(entry: Entry): Integer
              verify "parameter value path" { (Entry { Value: 7 }) is 7 }
            {
              return entry.Value;
            }

            pure ReadLambda(entries: List<Entry>): List<Integer>
              verify "lambda value path" { ([Entry { Value: 7 }]) is [7] }
            {
              return entries.map(entry => entry.Value);
            }

            pure ReadPattern(holder: Holder): Integer
              verify "pattern value path" { (Holder.One(Entry { Value: 7 })) is 7 }
            {
              return match holder {
                One(entry) => entry.Value
              };
            }

            pure ReadStatic(): Integer
              verify "static declaration path" { () is 11 }
            {
              return Entry.Sample.Value;
            }
            """);
        IReadOnlyList<ModuleDecl> modules = [lib, app];
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Empty(errors);

        var config = Trulic.Compiler.Config.TrulicProjectConfig.Empty with
        {
            NamespacePrefix = "Acme",
        };
        var emitted = EmitAll(modules, config);
        var appCode = string.Join("\n", emitted
            .Where(file => file.SourceText.Contains("namespace Acme.Probe.App", StringComparison.Ordinal))
            .Select(file => file.SourceText));
        var appFunctions = Assert.Single(emitted, file =>
            file.HintName == "AppFunctions.g.cs"
            && file.SourceText.Contains("namespace Acme.Probe.App;", StringComparison.Ordinal));
        // Each return's operand; the functions record their calls (#1281), so
        // they return through VerificationContext.Exited.
        Assert.Contains("__line, entry.Value);", appCode, StringComparison.Ordinal);
        Assert.Contains(" entry) => entry.Value", appCode, StringComparison.Ordinal);
        Assert.Contains("__line, global::Acme.Probe.Lib.Entry.Sample.Value);", appCode, StringComparison.Ordinal);
        Assert.DoesNotContain("global::Acme.Probe.Lib.Entry.Value", appCode, StringComparison.Ordinal);
        Assert.Equal(3, appFunctions.SourceText.Split(
            ["entry.Value"], StringSplitOptions.None).Length - 1);
        Assert.Equal(1, appFunctions.SourceText.Split(
            ["global::Acme.Probe.Lib.Entry.Sample.Value"], StringSplitOptions.None).Length - 1);

        var compilation = CSharpCompilation.Create(
            "ValueHead_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            RoslynReferences.NrtStrictOptions);
        using var stream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(
            compilation, stream, emitted, "value-headed declared-name collision");
        stream.Position = 0;
        var entries = EmittedManifest.EntriesIn(Assembly.Load(stream.ToArray()));
        Assert.Equal(4, entries.Count);
        foreach (var entry in entries)
        {
            var context = new RecordingRunContext();
            entry.Run(context);
            Assert.Equal(VerifyOutcome.Pass, context.Outcome);
        }
    }

    // -----------------------------------------------------------------------

    private static IReadOnlyList<ModuleDecl> ParseAndAnalyze(string importClause, string qualifier)
    {
        var lib = TrulicParser.Parse(LibSource);
        var app = TrulicParser.Parse(AppSource(importClause, qualifier));
        IReadOnlyList<ModuleDecl> modules = [lib, app];

        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Analysis reported errors on code that must stay legal:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));

        return modules;
    }

    private static List<(string HintName, string SourceText)> EmitAll(
        IReadOnlyList<ModuleDecl> modules,
        Trulic.Compiler.Config.TrulicProjectConfig? config = null)
    {
        var emitted = new List<(string HintName, string SourceText)>();
        foreach (var module in modules)
        {
            emitted.AddRange(CSharpEmitter.Emit(module, modules, config: config));
            emitted.AddRange(ManifestEmitter.Emit(module, modules, config: config));
        }
        Assert.NotEmpty(emitted);
        return emitted;
    }

    /// <summary>
    /// The emitted text with the two lines that legitimately differ between
    /// two <b>different source programs</b> removed:
    /// <list type="bullet">
    ///   <item><description>XML doc comments render the author's Trulic source
    ///   verbatim, qualifier included — that is the point of them.</description></item>
    ///   <item><description>The Logic Hash is a content hash of the normalized
    ///   AST (#207) and is purely source-derived, so two spellings of the same
    ///   reference hash differently. The fix never rewrites the AST, so it does
    ///   not move any hash; the manifest goldens and
    ///   <c>BootstrapSnapshotTests</c> pin that.</description></item>
    /// </list>
    /// Everything else — every character of emitted C# — must match.
    /// </summary>
    private static string CodeOnly(IReadOnlyList<(string HintName, string SourceText)> emitted) =>
        string.Join("\n", emitted.Select(e =>
            e.HintName + "\n" + string.Join("\n", e.SourceText
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Split('\n')
                .Where(l => !l.TrimStart().StartsWith("///", StringComparison.Ordinal)
                            && !l.TrimStart().StartsWith("LogicHash:", StringComparison.Ordinal)))));
}
