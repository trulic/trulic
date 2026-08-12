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
    /// import-prefix registry.
    /// <para>
    /// A THIRD position exists and is NOT crossed here: a variant reference in
    /// VALUE position (<c>return Vendor.Ev.Started;</c>). It is clean while the
    /// qualifier is unshadowed, and it fails only when a module-wide binder
    /// shadows the qualifier — the documented #593 decline, where the emitter
    /// cannot tell a member path from a module reference and leaves the path
    /// alone. That decline is pre-existing and orthogonal to the spelling rule.
    /// Measured across this change: at base the shadowed case failed at BOTH
    /// the pattern and the value position, and it now fails only at the value
    /// position, so the spelling fix narrowed it rather than widening it. The
    /// axis is named rather than covered, because closing it is #593's job
    /// (PR #718 review).
    /// </para>
    /// </summary>
    private static readonly string[] Positions = ["call-target", "variant-pattern"];

    public static IEnumerable<object[]> Cells()
    {
        foreach (var (form, alias) in ImportForms)
            foreach (var qualifier in Qualifiers(LibraryPath, alias))
                foreach (var position in Positions)
                    yield return [form, qualifier, position];
    }

    private static string Consumer(string? alias, string qualifier, string position)
    {
        var importLine = $"import {LibraryPath}" + (alias is null ? "" : " as " + alias);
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
            _ => throw new ArgumentOutOfRangeException(nameof(position), position, "unknown position"),
        };

        return $"""
            module Sp.App

            {importLine}

            {body}
            """;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void EverySpellingOfAnImport_AnalysesCleanAndCompiles(
        string form, string qualifier, string position)
    {
        var cell = $"{form}/{qualifier}/{position}";
        var alias = ImportForms.Single(f => f.Form == form).Alias;
        var modules = new[] { Library, Consumer(alias, qualifier, position) }
            .Select(TrulicParser.Parse)
            .ToList();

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
            .ToList();
        Assert.True(roslyn.Count == 0,
            $"{cell}: `compile check` passed and the emitted C# does not compile:\n"
            + string.Join(Environment.NewLine, roslyn.Select(d => $"  {d.Id} {d.GetMessage()}")));
    }
}
