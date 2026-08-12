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
/// The axis is import form crossed with spelling and with the POSITION the
/// qualifier appears in. Both positions reach a different resolver, and each one
/// was broken on its own: a call target resolves through the symbol table, and a
/// variant pattern's prefix through <c>ImportBindings</c>. Clean is the default —
/// every cell must analyse clean AND compile under Roslyn.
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
    /// Whether a module-wide binder carries the qualifier's HEAD. This is an
    /// axis and not a footnote: the #593 decline keys on it, so a grid without
    /// it cannot tell "the spelling does not bind" from "the head is shadowed",
    /// and a comment restating which cells fail cannot be re-taken by anyone.
    /// </summary>
    private static readonly bool[] Shadows = [false, true];

    /// <summary>
    /// The cells that do NOT compile, with the issue that explains each. Clean
    /// is the default, so this list is the whole of the exception.
    /// <para>
    /// One entry. The emitter's qualifier strip declines whenever a module-wide
    /// binder carries the head — it cannot tell a member path from a module
    /// reference — and the path is emitted as written. That is only FATAL where
    /// the head names nothing in C#: <c>Lib</c> and <c>Sp.Lib</c> survive
    /// because they are real emitted namespace segments, and the written alias
    /// is not a namespace anywhere.
    /// </para>
    /// <para>
    /// Pre-existing and untouched by #714: identical on this branch and on the
    /// merge-base. The rest of the cross is what moved — at the merge-base
    /// FOUR more cells failed, all of them `aliased-import` reached through the
    /// module path's last segment, at the call and pattern positions, with and
    /// without a shadow. That they failed with no shadow present is what says
    /// they were the spelling defect rather than this decline.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, (string[] Roslyn, string Why)> KnownDeclines =
        new(StringComparer.Ordinal)
        {
            ["aliased-import/Vendor/variant-value/shadowed"] =
                (["CS0103"],
                 "#593: a shadowed head makes the qualifier strip decline, and a written alias "
                 + "is not a C# namespace, so the path it leaves resolves to nothing"),
        };

    public static IEnumerable<object[]> Cells()
    {
        foreach (var (form, alias) in ImportForms)
            foreach (var qualifier in Qualifiers(LibraryPath, alias))
                foreach (var position in Positions)
                    foreach (var shadow in Shadows)
                        yield return [form, qualifier, position, shadow];
    }

    private static string Consumer(string? alias, string qualifier, string position, bool shadow)
    {
        var importLine = $"import {LibraryPath}" + (alias is null ? "" : " as " + alias);
        // A field carrying the qualifier's HEAD is what makes the dotted name
        // ambiguous with a member path — the head is what a member path roots
        // at, so `Sp.Lib` is shadowed by `Sp`, not by `Lib`.
        var shadowDecl = shadow
            ? $$"""
                /// Binds the qualifier's head module-wide.
                shape Holder {
                  {{qualifier.Split('.')[0]}}: Integer
                }
                """
            : "";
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
            module Sp.App

            {importLine}

            {shadowDecl}

            {body}
            """;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void EverySpellingOfAnImport_AnalysesCleanAndCompiles(
        string form, string qualifier, string position, bool shadow)
    {
        var cell = $"{form}/{qualifier}/{position}/{(shadow ? "shadowed" : "plain-head")}";
        var alias = ImportForms.Single(f => f.Form == form).Alias;
        var modules = new[] { Library, Consumer(alias, qualifier, position, shadow) }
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
            ? known.Roslyn.OrderBy(id => id, StringComparer.Ordinal).ToList()
            : [];
        Assert.True(expected.SequenceEqual(roslyn, StringComparer.Ordinal),
            $"{cell}: expected [{string.Join(", ", expected)}] from the emitted C#, got "
            + $"[{string.Join(", ", roslyn)}]"
            + (known.Why is null ? "" : $"\n  on record: {known.Why}"));
    }
}
