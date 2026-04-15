using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Resolves and validates the identity field(s) for every entity declaration.
/// Implements the three-step identity resolution algorithm:
/// 1. Explicit parenthesized clause → validate each field exists.
/// 2. Convention: single field named "Id" or "{EntityName}Id".
/// 3. Emit a diagnostic when resolution fails or the result is invalid.
/// </summary>
public static class EntityIdentityAnalyzer
{
    private static readonly HashSet<string> CollectionTypeNames = new(StringComparer.Ordinal)
    {
        "List", "Map"
    };

    /// <summary>
    /// Analyze all entity declarations in <paramref name="module"/> and return diagnostics.
    /// Successfully resolved identity fields are returned via <paramref name="resolved"/>.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module,
        out Dictionary<string, IReadOnlyList<string>> resolved)
    {
        var diagnostics = new List<Diagnostic>();
        resolved = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        foreach (var decl in module.Declarations.OfType<EntityDecl>())
        {
            var identity = ResolveIdentity(decl, diagnostics);
            if (identity is not null)
                resolved[decl.Name] = identity;
        }

        return diagnostics;
    }

    /// <summary>
    /// Resolve and validate identity fields for a single entity. Returns the resolved
    /// identity field name list, or null when resolution failed.
    /// </summary>
    internal static IReadOnlyList<string>? ResolveIdentity(
        EntityDecl decl, List<Diagnostic> diagnostics)
    {
        // Group-first so a duplicate field name (reported separately by the type
        // checker) doesn't crash identity resolution.
        var fieldNames = decl.Fields
            .GroupBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        // Step 1: explicit clause
        if (decl.ExplicitIdentityFields is not null)
        {
            var ok = true;
            foreach (var name in decl.ExplicitIdentityFields)
            {
                if (!fieldNames.ContainsKey(name))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.EntityIdentityFieldNotFound,
                        $"entity '{decl.Name}' declares identity field '{name}', but no field '{name}' is defined in its body",
                        DiagnosticSeverity.Error,
                        decl.Location));
                    ok = false;
                }
            }

            if (!ok)
                return null;

            // Validate each resolved field
            return ValidateIdentityFields(decl, decl.ExplicitIdentityFields, fieldNames, diagnostics)
                ? decl.ExplicitIdentityFields
                : null;
        }

        // Step 2: convention
        var entityNameBase = StripTypeParams(decl.Name);
        var candidates = decl.Fields
            .Where(f => string.Equals(f.Name, "Id", StringComparison.Ordinal)
                     || string.Equals(f.Name, entityNameBase + "Id", StringComparison.Ordinal))
            .ToList();

        if (candidates.Count == 0)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.EntityNoIdentityField,
                $"entity '{decl.Name}' has no identity field. Declare an 'Id' or '{entityNameBase}Id' field, or specify identity explicitly: 'entity {decl.Name}(FieldName)'",
                DiagnosticSeverity.Error,
                decl.Location));
            return null;
        }

        if (candidates.Count >= 2)
        {
            var names = string.Join(", ", candidates.Select(f => $"'{f.Name}'"));
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.EntityAmbiguousIdentity,
                $"entity '{decl.Name}' has both {names} fields; identity cannot be inferred. Specify explicitly: 'entity {decl.Name}({candidates[0].Name})' or 'entity {decl.Name}({candidates[1].Name})'",
                DiagnosticSeverity.Error,
                decl.Location));
            return null;
        }

        var conventionField = new[] { candidates[0].Name };
        return ValidateIdentityFields(decl, conventionField, fieldNames, diagnostics)
            ? conventionField
            : null;
    }

    private static bool ValidateIdentityFields(
        EntityDecl decl,
        IReadOnlyList<string> identityNames,
        Dictionary<string, FieldDecl> fieldMap,
        List<Diagnostic> diagnostics)
    {
        var ok = true;
        foreach (var name in identityNames)
        {
            if (!fieldMap.TryGetValue(name, out var field))
                continue; // already reported as not-found

            var typeName = field.Type.Name;

            if (string.Equals(typeName, "Option", StringComparison.Ordinal))
            {
                var inner = field.Type.TypeArgs.Count > 0 ? field.Type.TypeArgs[0].Name : "?";
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.EntityOptionalIdentityField,
                    $"entity '{decl.Name}' identity field '{name}' must be non-optional; found 'Option<{inner}>'",
                    DiagnosticSeverity.Error,
                    field.Location));
                ok = false;
            }
            else if (CollectionTypeNames.Contains(typeName))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.EntityCollectionIdentityField,
                    $"entity '{decl.Name}' identity field '{name}' must not be a collection type",
                    DiagnosticSeverity.Error,
                    field.Location));
                ok = false;
            }
        }

        return ok;
    }

    /// <summary>Strip generic type parameters from entity name for convention matching.</summary>
    private static string StripTypeParams(string name)
    {
        var idx = name.IndexOf('<');
        return idx >= 0 ? name[..idx] : name;
    }

    /// <summary>
    /// Resolve identity fields for code generation without producing diagnostics.
    /// Applies the same algorithm as <see cref="ResolveIdentity"/>: explicit clause first,
    /// then convention (<c>Id</c> or <c>{EntityName}Id</c>). Returns an empty list when
    /// resolution is impossible (no identity field, ambiguous convention, etc.) —
    /// in that case the semantic analyzer will have already reported the error and
    /// code generation should omit identity-dependent output (e.g., equality overrides).
    /// This is the single source of truth for identity resolution across the pipeline.
    /// </summary>
    public static IReadOnlyList<string> ResolveForCodeGen(EntityDecl decl)
    {
        if (decl.ExplicitIdentityFields is not null)
        {
            var fieldNames = new HashSet<string>(decl.Fields.Select(f => f.Name), StringComparer.Ordinal);
            return decl.ExplicitIdentityFields.All(fieldNames.Contains)
                ? decl.ExplicitIdentityFields
                : Array.Empty<string>();
        }

        var entityNameBase = StripTypeParams(decl.Name);
        var candidates = decl.Fields
            .Where(f => string.Equals(f.Name, "Id", StringComparison.Ordinal)
                     || string.Equals(f.Name, entityNameBase + "Id", StringComparison.Ordinal))
            .Select(f => f.Name)
            .ToList();

        return candidates.Count == 1 ? candidates : Array.Empty<string>();
    }
}
