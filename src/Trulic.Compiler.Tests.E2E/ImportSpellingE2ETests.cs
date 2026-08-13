using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// An <c>as</c> alias ADDS a spelling. It does not replace the other two.
/// <para>
/// <c>docs/language-reference.md</c> §"Qualified names" gives an import three
/// spellings: the <c>as</c> alias when one is written, the module path's last
/// segment, and the full dotted path. Writing an alias used to unbind the other
/// two. The analyzer then saw no reference at all, and the emitter left the
/// qualifier as the author wrote it — so <c>compile check</c> passed and the
/// emitted C# named something that is never emitted (#714 review).
/// </para>
/// <para>
/// Five axes, all derived: import form, written spelling, the POSITION the
/// qualifier appears in, WHICH head a module-wide binder carries, and whether
/// the consumer's namespace encloses the library's. Each position reaches a
/// different resolver, and each was broken on its own. Clean is the default —
/// every cell must analyse clean AND compile under Roslyn — and
/// <see cref="KnownDeclines"/> lists the whole of the exception.
/// </para>
/// </summary>
public class ImportSpellingE2ETests
{
    private const string LibraryPath = "Sp.Lib";

    private const string Library = """
        module Sp.Lib

        /// Events the reader classifies.
        union Ev {
          Started
          Stopped
        }

        /// Doubles a number.
        pure Double(n: Integer): Integer
          verify "doubles a number" {
            (2) == 4
          }
        {
          return n * 2;
        }
        """;

    /// <summary>The spellings that name one import, from the documented rule.
    /// The alias comes first when written, then the module path's last segment,
    /// then the full dotted path.</summary>
    private static IEnumerable<string> Qualifiers(string modulePath, string? alias)
    {
        if (alias is not null)
            yield return alias;
        yield return modulePath.Split('.')[^1];
        yield return modulePath;
    }

    private static readonly (string Form, string? Alias)[] ImportForms =
    [
        ("plain-import", null),
        ("aliased-import", "Vendor"),
    ];

    /// <summary>
    /// The qualifier positions, each resolved by a different owner. A call
    /// target reads the symbol table. A variant pattern's prefix reads the
    /// import-prefix registry. A variant reference in VALUE position reads the
    /// emitter's qualifier strip, which declines on a shadowed head (#593).
    /// </summary>
    private static readonly string[] Positions =
        ["call-target", "variant-pattern", "variant-value"];

    /// <summary>
    /// WHICH head a module-wide binder carries, drawn from the heads of the same
    /// documented spellings — <c>null</c> for none. Independent of the spelling
    /// the author WRITES, which is the crossing that matters: the language
    /// reference's remedy for a head collision is to write a different spelling,
    /// and that is only demonstrated where the bound head and the written head
    /// can differ.
    /// </summary>
    private static IEnumerable<string?> ShadowedHeads(string modulePath, string? alias) =>
        Qualifiers(modulePath, alias)
            .Select(q => q.Split('.')[0])
            .Distinct(StringComparer.Ordinal)
            .Prepend(null);

    /// <summary>
    /// Whether the consuming module is a namespace SIBLING of the library
    /// (<c>Sp.App</c> beside <c>Sp.Lib</c>) or unrelated to it
    /// (<c>Other.App</c>). This is an axis because C# resolves an un-stripped
    /// qualifier by enclosing-namespace lookup: a sibling consumer finds
    /// <c>Lib</c> and an unrelated one does not, so the same decline is fatal in
    /// one and invisible in the other.
    /// </summary>
    private static readonly (string Axis, string Module)[] ConsumerModules =
    [
        ("sibling-namespace", "Sp.App"),
        ("unrelated-namespace", "Other.App"),
    ];

    /// <summary>
    /// The cells that do NOT compile, with the issue that explains each. Clean
    /// is the default, so this list is the whole of the exception.
    /// <para>
    /// All of them are #593: the emitter's qualifier strip declines whenever a
    /// module-wide binder carries the head, because it cannot tell a member path
    /// from a module reference, and the path is emitted as written. Whether that
    /// is FATAL depends on the consumer's namespace, which is why that is an
    /// axis here rather than a fixture detail.
    /// </para>
    /// <para>
    /// The grid takes the measurement; nothing is restated here.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, string[]> KnownDeclines =
        new(StringComparer.Ordinal)
        {
            ["aliased-import/Vendor/variant-value/shadow-Vendor/sibling-namespace"] = ["CS0103"],
            ["aliased-import/Vendor/variant-value/shadow-Vendor/unrelated-namespace"] = ["CS0103"],
            ["aliased-import/Lib/variant-value/shadow-Lib/unrelated-namespace"] = ["CS0103"],
            ["plain-import/Lib/variant-value/shadow-Lib/unrelated-namespace"] = ["CS0103"],
        };

    public static IEnumerable<object[]> Cells()
    {
        foreach (var (form, alias) in ImportForms)
            foreach (var qualifier in Qualifiers(LibraryPath, alias))
                foreach (var position in Positions)
                    foreach (var shadowedHead in ShadowedHeads(LibraryPath, alias))
                        foreach (var (consumerAxis, _) in ConsumerModules)
                            yield return
                                [form, qualifier, position, shadowedHead ?? "", consumerAxis];
    }

    private static string Consumer(
        string? alias, string qualifier, string position, string? shadowedHead,
        string consumerModule)
    {
        var importLine = $"import {LibraryPath}" + (alias is null ? "" : " as " + alias);
        // A field carrying a HEAD is what makes a dotted name ambiguous with a
        // member path — the head is what a member path roots at, so `Sp.Lib` is
        // shadowed by `Sp`, not by `Lib`.
        var shadowDecl = shadowedHead is null
            ? ""
            : $$"""
                /// Binds a spelling's head module-wide.
                shape Holder {
                  {{shadowedHead}}: Integer
                }
                """;
        var body = position switch
        {
            "call-target" => $$"""
                /// Adds one to a doubled number.
                pure Bump(n: Integer): Integer
                  verify "bumps a number" {
                    (2) == 5
                  }
                {
                  let doubled = {{qualifier}}.Double(n);
                  return doubled + 1;
                }
                """,
            "variant-pattern" => $$"""
                /// Names an event.
                pure Read(e: Ev): String
                  verify "names the started event" {
                    (Ev.Started) == "s"
                  }
                {
                  return match e {
                    {{qualifier}}.Ev.Started => "s"
                    _ => "x"
                  };
                }
                """,
            "variant-value" => $$"""
                /// Picks the started event.
                pure Pick(): Ev
                  verify "picks started" {
                    () == Ev.Started
                  }
                {
                  return {{qualifier}}.Ev.Started;
                }
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(position), position, "unknown position"),
        };

        return $"""
            module {consumerModule}

            {importLine}

            {shadowDecl}

            {body}
            """;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void EverySpellingOfAnImport_AnalysesCleanAndCompiles(
        string form, string qualifier, string position, string shadowedHead, string consumerAxis)
    {
        var bound = string.IsNullOrEmpty(shadowedHead) ? null : shadowedHead;
        var cell = $"{form}/{qualifier}/{position}/"
            + $"{(bound is null ? "no-shadow" : "shadow-" + bound)}/{consumerAxis}";
        var alias = ImportForms.Single(f => f.Form == form).Alias;
        var consumerModule = ConsumerModules.Single(c => c.Axis == consumerAxis).Module;
        var modules = new[]
            { Library, Consumer(alias, qualifier, position, bound, consumerModule) }
            .Select(TrulicParser.Parse)
            .ToList();

        // Analysis is clean in EVERY cell, including the known decline: the
        // decline is an emit-time strip, so the program passes `compile check`
        // either way. That is what makes it an invariant break rather than a
        // refusal, and why it is pinned rather than endorsed.
        var analysis = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysis.Count == 0,
            $"{cell}: expected a clean analysis, got:\n"
            + string.Join(Environment.NewLine, analysis.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CodeGenPipeline
            .EmitProject(modules, ["Lib.trulic", "App.trulic"], config: null)
            .ToList();
        var compilation = CSharpCompilation.Create(
            "ImportSpelling_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var roslyn = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.Id)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();

        // Both directions, so a decline that gets FIXED fails here and is
        // re-classified rather than absorbed.
        var expected = KnownDeclines.TryGetValue(cell, out var known)
            ? known.OrderBy(id => id, StringComparer.Ordinal).ToList()
            : [];
        Assert.True(expected.SequenceEqual(roslyn, StringComparer.Ordinal),
            $"{cell}: expected [{string.Join(", ", expected)}] from the emitted C#, got "
            + $"[{string.Join(", ", roslyn)}] — every non-clean cell is #593, the qualifier "
            + "strip declining on a shadowed head");
    }
}
