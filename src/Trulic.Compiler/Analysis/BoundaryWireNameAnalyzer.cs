using System;
using System.Collections.Generic;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Detects normalized boundary wire-name collisions when <c>boundary.casing</c> is configured
/// (for example <c>"camel"</c>, where <c>URL</c> and <c>Url</c> both map to <c>"url"</c>),
/// reporting both colliding fields at their source locations (#1669).
/// </summary>
public static class BoundaryWireNameAnalyzer
{
    public static IReadOnlyList<ModuleDiagnostic> Analyze(
        IReadOnlyList<ParsedModule> modules,
        TrulicProjectConfig? config)
    {
        var diagnostics = new List<ModuleDiagnostic>();
        foreach (var module in modules)
        {
            var boundary = config?.BoundaryFor(module.Name) ?? BoundaryConfig.Default;
            if (boundary.Casing == BoundaryCasing.Pascal)
                continue;
            if (module.SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
                continue;
            foreach (var declaration in syntax.Declarations)
            {
                switch (declaration)
                {
                    case RecordDeclarationSyntax { Name: { } recordName } record:
                        CheckFields(module.Name, recordName, record.Fields, boundary, diagnostics);
                        break;
                    case UnionDeclarationSyntax { Name: { } unionName } union:
                        foreach (var variant in union.Variants)
                            if (variant.Name is { } variantName)
                                CheckFields(module.Name, $"{unionName}.{variantName}", variant.Fields, boundary, diagnostics);
                        break;
                    case ErrorDeclarationSyntax { Name: { } errorName } error:
                        foreach (var variant in error.Variants)
                            if (variant.Name is { } variantName)
                                CheckFields(module.Name, $"{errorName}.{variantName}", variant.Fields, boundary, diagnostics);
                        break;
                }
            }
        }
        return diagnostics;
    }

    private static void CheckFields(
        string moduleName,
        string ownerName,
        IReadOnlyList<FieldDeclarationSyntax> fields,
        BoundaryConfig boundary,
        List<ModuleDiagnostic> diagnostics)
    {
        if (fields.Count < 2)
            return;

        var byWire = new Dictionary<string, List<FieldDeclarationSyntax>>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (field.Name is not { Length: > 0 } name)
                continue;
            var wire = boundary.WireName(name);
            if (!byWire.TryGetValue(wire, out var list))
                byWire[wire] = list = [];
            list.Add(field);
        }

        foreach (var pair in byWire)
        {
            if (pair.Value.Count < 2)
                continue;
            var distinctNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in pair.Value)
                if (f.Name is { } n)
                    distinctNames.Add(n);
            // Identical source names are already owned by DuplicateFieldName (TRULIC2036).
            if (distinctNames.Count < 2)
                continue;

            var wire = pair.Key;
            var allNames = string.Join(", ", distinctNames);
            foreach (var field in pair.Value)
            {
                diagnostics.Add(new ModuleDiagnostic(moduleName, new Diagnostic(
                    DiagnosticCodes.BoundaryWireNameCollision,
                    $"Field '{field.Name}' in '{ownerName}' normalizes to boundary wire name '{wire}', colliding with [{allNames}] under boundary.casing \"{boundary.Casing.ToString().ToLowerInvariant()}\".",
                    DiagnosticSeverity.Error,
                    field.Location)
                {
                    Length = field.Name?.Length ?? 0,
                    Label = $"collides on wire name '{wire}'",
                    Help = "Rename one of the colliding fields so each field maps to a distinct wire name.",
                }));
            }
        }
    }
}
