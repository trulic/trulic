using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.IdentityPolicy;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using Trulic.Runtime;
using Selection = Trulic.Compiler.Analysis.IdentityPolicy.IdentitySelection.Variants;

namespace Trulic.Compiler.Analysis;

public static class EntityIdentityAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ParsedModule module,
        out Dictionary<string, IReadOnlyList<string>> resolved) =>
        Analyze(HirBinder.Bind([module])[0], out resolved);

    internal static IReadOnlyList<Diagnostic> Analyze(
        BoundModule hir,
        out Dictionary<string, IReadOnlyList<string>> resolved)
    {
        var diagnostics = new List<Diagnostic>();
        resolved = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        foreach (var decl in hir.Declarations.OfType<BoundEntityDecl>())
        {
            var identity = ResolveIdentity(decl, diagnostics);
            if (identity is not null)
                resolved[decl.Name] = identity;
        }

        return diagnostics;
    }

    internal static IReadOnlyList<string>? ResolveIdentity(
        BoundEntityDecl decl, List<Diagnostic> diagnostics)
    {
        var entityNameBase = StripTypeParams(decl.Name);
        var fieldNames = new Dictionary<string, BoundField>(StringComparer.Ordinal);
        foreach (var field in decl.Fields)
            if (!fieldNames.ContainsKey(field.Name)) fieldNames.Add(field.Name, field);
        var selection = Select(entityNameBase, decl.Fields.Select(f => f.Name), decl.IdentityFields, fieldNames.ContainsKey);
        if (selection is Selection.Missing missing)
        {
            foreach (var name in missing.Names)
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.EntityIdentityFieldNotFound,
                    $"entity '{decl.Name}' declares identity field '{name}', but no field '{name}' is defined in its body",
                    DiagnosticSeverity.Error,
                    decl.Location));
            return null;
        }

        if (selection is Selection.NoIdentity)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.EntityNoIdentityField,
                BuildNoIdentityMessage(decl.Name, decl.TypeParameters, decl.Fields.Select(f => f.Name), entityNameBase),
                DiagnosticSeverity.Error,
                decl.Location));
            return null;
        }

        if (selection is Selection.Ambiguous { Names: var candidates })
        {
            var names = string.Join(", ", candidates.Select(f => $"'{f}'"));
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.EntityAmbiguousIdentity,
                $"entity '{decl.Name}' has both {names} fields; identity cannot be inferred. Specify explicitly: 'entity {decl.Name}({candidates[0]})' or 'entity {decl.Name}({candidates[1]})'",
                DiagnosticSeverity.Error,
                decl.Location));
            return null;
        }

        IReadOnlyList<string> identity = decl.IdentityFields is { } keys
            ? keys : ((Selection.Selected)selection).Names.ToArray();
        return ValidateIdentityFields(decl, identity, fieldNames, diagnostics) ? identity : null;
    }

    private static IdentitySelection Select(string owner, IEnumerable<string> fields,
        IReadOnlyList<string>? declared, Func<string, bool> exists) =>
        IdentityPolicyFunctions.SelectIdentity(owner,
            declared is null ? TrulicList.From(fields) : TrulicList.Empty<string>(),
            declared is null ? Option.None<TrulicList<IdentityKey>>()
                : Option.Some(TrulicList.From(declared.Select(name => new IdentityKey(name, exists(name))))));

    private static bool ValidateIdentityFields(
        BoundEntityDecl decl,
        IReadOnlyList<string> identityNames,
        Dictionary<string, BoundField> fieldMap,
        List<Diagnostic> diagnostics)
    {
        var ok = true;
        foreach (var name in identityNames)
        {
            if (!fieldMap.TryGetValue(name, out var field))
                continue;

            var kind = IdentityPolicyFunctions.FieldKind(field.Type.Head, field.Type.Arity > 0);
            if (kind == IdentityField.Optional)
            {
                var inner = field.Type.Arity > 0 ? field.Type.Arguments[0].Head : "?";
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.EntityOptionalIdentityField,
                    $"entity '{decl.Name}' identity field '{name}' must be non-optional; found 'Option<{inner}>'",
                    DiagnosticSeverity.Error,
                    field.Location));
                ok = false;
            }
            else if (kind == IdentityField.Collection)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.EntityCollectionIdentityField,
                    $"entity '{decl.Name}' identity field '{name}' must not be a collection type",
                    DiagnosticSeverity.Error,
                    field.Location));
                ok = false;
            }
            else if (kind == IdentityField.Generic)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.GenericIdentityField,
                    $"entity '{decl.Name}' identity field '{name}' must not be a generic type; "
                        + $"found '{field.Type.Spelling}'. Identity must be a scalar or alias key.",
                    DiagnosticSeverity.Error,
                    field.Location));
                ok = false;
            }
        }

        return ok;
    }

    private static string BuildNoIdentityMessage(
        string name, IReadOnlyList<string> typeParams, IEnumerable<string> fieldNames, string entityNameBase)
    {
        var displayName = name + FormatTypeParams(typeParams);

        var nearMisses = fieldNames
            .Where(n => IsIdentityNearMiss(n, entityNameBase))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (nearMisses.Count == 0)
        {
            return $"entity '{displayName}' has no identity field. Identity is matched by exact "
                + $"field name: declare 'Id' or '{entityNameBase}Id', or specify it explicitly "
                + $"with 'entity {displayName}(FieldName)'.";
        }

        var prefix = $"entity '{displayName}' has no identity field. Identity is matched by exact "
            + $"field name ('Id' or '{entityNameBase}Id'). ";
        var suggestion = $"'entity {displayName}({nearMisses[0]})'";

        if (nearMisses.Count == 1)
        {
            return prefix + $"Field '{nearMisses[0]}' is a near-miss; declare it explicitly with "
                + $"{suggestion}, or rename it.";
        }

        var listed = string.Join(", ", nearMisses.Select(n => $"'{n}'"));
        return prefix + $"Fields {listed} are near-misses; declare one explicitly with "
            + $"{suggestion}, or rename it.";
    }

    private static bool IsIdentityNearMiss(string fieldName, string entityNameBase)
    {
        var segments = SplitSegments(fieldName);
        if (segments.Count > 0)
        {
            var last = segments[^1];
            if (last.Equals("Id", StringComparison.OrdinalIgnoreCase)
                || last.Equals("Identifier", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return StartsWithEntityBase(fieldName, entityNameBase);
    }

    private static bool StartsWithEntityBase(string fieldName, string entityNameBase)
    {
        if (entityNameBase.Length == 0 || fieldName.Length <= entityNameBase.Length)
            return false;
        if (!fieldName.StartsWith(entityNameBase, StringComparison.OrdinalIgnoreCase))
            return false;

        var next = fieldName[entityNameBase.Length];
        return next == '_' || char.IsUpper(next) || char.IsDigit(next);
    }

    private static List<string> SplitSegments(string name)
    {
        var segments = new List<string>();
        var current = new System.Text.StringBuilder();

        foreach (var ch in name)
        {
            if (ch == '_')
            {
                if (current.Length > 0)
                {
                    segments.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }

            if (char.IsUpper(ch) && current.Length > 0 && !char.IsUpper(current[^1]))
            {
                segments.Add(current.ToString());
                current.Clear();
            }

            current.Append(ch);
        }

        if (current.Length > 0)
            segments.Add(current.ToString());

        return segments;
    }

    private static string FormatTypeParams(IReadOnlyList<string> typeParams) =>
        typeParams.Count == 0 ? string.Empty : "<" + string.Join(", ", typeParams) + ">";

    private static string StripTypeParams(string name)
    {
        var idx = name.IndexOf('<');
        return idx >= 0 ? name[..idx] : name;
    }

    /// <summary>The fields an entity's identity is made of: the declared ones when all exist; without a declaration, the one
    /// field named <c>Id</c> or <c>&lt;Name&gt;Id</c>; otherwise none.</summary>
    public static IReadOnlyList<string> IdentityFieldsOf(EntityDeclarationSyntax decl)
    {
        var names = decl.Fields.Select(f => f.Name).OfType<string>();
        var declared = decl.ExplicitIdentityFields;
        var index = declared is null ? null : new HashSet<string>(names, StringComparer.Ordinal);
        var selection = Select(StripTypeParams(decl.Name ?? ""), names, declared, name => index!.Contains(name));
        return selection is Selection.Selected selected ? declared ?? selected.Names.ToList() : Array.Empty<string>();
    }
}
