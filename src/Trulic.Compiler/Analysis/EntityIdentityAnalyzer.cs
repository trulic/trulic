using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

public static class EntityIdentityAnalyzer
{
    private static readonly HashSet<string> CollectionTypeNames = new(StringComparer.Ordinal)
    {
        "List", "Map"
    };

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
        var fieldNames = decl.Fields
            .GroupBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        if (decl.IdentityFields is { } explicitFields)
        {
            var ok = true;
            foreach (var name in explicitFields)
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

            return ValidateIdentityFields(decl, explicitFields, fieldNames, diagnostics)
                ? explicitFields
                : null;
        }

        var entityNameBase = StripTypeParams(decl.Name);
        var candidates = decl.Fields
            .Where(f => string.Equals(f.Name, "Id", StringComparison.Ordinal)
                     || string.Equals(f.Name, entityNameBase + "Id", StringComparison.Ordinal))
            .ToList();

        if (candidates.Count == 0)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.EntityNoIdentityField,
                BuildNoIdentityMessage(decl.Name, decl.TypeParameters, decl.Fields.Select(f => f.Name), entityNameBase),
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

            var typeName = field.Type.Head;
            if (string.Equals(typeName, "Option", StringComparison.Ordinal))
            {
                var inner = field.Type.Arity > 0 ? field.Type.Arguments[0].Head : "?";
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
            else if (field.Type.Arity > 0)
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

    internal static ISet<string> CollectCheckAndTransitionBindingNames(BoundEntityDecl entity)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        void Collect(BoundNode? root)
        {
            if (root is null) return;
            foreach (var node in HirWalk.DescendantsAndSelf(root))
            {
                switch (node)
                {
                    case BoundLet let:
                        names.Add(let.Name);
                        break;
                    case BoundLambda lambda:
                        names.Add(lambda.Parameter);
                        break;
                    case BoundBinderPattern binder:
                        names.Add(binder.Name);
                        break;
                    case BoundParameter param:
                        names.Add(param.Name);
                        break;
                    case BoundTransitionEntry entry when entry.Binding is { } b:
                        names.Add(b);
                        break;
                }
            }
        }
        foreach (var check in entity.Checks)
        {
            Collect(check.Condition);
            Collect(check.Rejects);
        }
        if (entity.Transitions is { } transitions)
        {
            foreach (var entry in transitions.Entries)
                Collect(entry);
            foreach (var lent in transitions.Lent)
            {
                foreach (var param in lent.Parameters)
                    names.Add(param.Name);
                Collect(lent.Clauses);
            }
            foreach (var group in transitions.Handles)
                Collect(group);
        }
        return names;
    }

    internal static IReadOnlyList<string>? ResolveIdentity(
        EntityDecl decl, List<Diagnostic> diagnostics)
    {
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
                BuildNoIdentityMessage(decl, entityNameBase),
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
            else if (field.Type.TypeArgs.Count > 0)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.GenericIdentityField,
                    $"entity '{decl.Name}' identity field '{name}' must not be a generic type; "
                        + $"found '{RenderType(field.Type)}'. Identity must be a scalar or alias key.",
                    DiagnosticSeverity.Error,
                    field.Location));
                ok = false;
            }
        }

        return ok;
    }

    private static string BuildNoIdentityMessage(EntityDecl decl, string entityNameBase) =>
        BuildNoIdentityMessage(decl.Name, decl.TypeParams, decl.Fields.Select(f => f.Name), entityNameBase);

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

    public static ISet<string> CollectCheckAndTransitionBindingNames(EntityDecl entity)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var holder = new ModuleDecl("", [], [entity], null, entity.Location);
        var analysis = ModuleAnalysis.BuildWithoutCallReturnTypes(holder, [holder]);
        var noScope = new Dictionary<string, string>(StringComparer.Ordinal);

        void CollectBindings(AstNode? node)
        {
            if (node is not null)
                names.UnionWith(HirReader.After.BindersUnder(node, noScope, analysis));
        }

        foreach (var check in entity.Checks)
        {
            CollectBindings(check.Condition);
            CollectBindings(check.RejectsExpr);
        }

        if (entity.Transitions is { } transitions)
        {
            foreach (var entry in transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts)))
            {
                foreach (var param in entry.Params)
                    names.Add(param.Name);
                if (entry.Binding is { } binding)
                    names.Add(binding);
                // A head or a source that is a pattern (#1241 D16) binds its names.
                foreach (var binder in TransitionPatterns.Binders(entry.HeadPattern))
                    names.Add(binder.Name);
                foreach (var arrow in entry.Arrows)
                    foreach (var binder in TransitionPatterns.AllSourceBinders(arrow))
                        names.Add(binder.Name);

                CollectBindings(entry.OtherwiseRejects);
                foreach (var arrow in entry.Arrows)
                {
                    CollectBindings(arrow.Inherited ? null : arrow.TargetVariant);
                    CollectBindings(arrow.Guard);
                    foreach (var check in arrow.Checks)
                    {
                        CollectBindings(check.Condition);
                        CollectBindings(check.RejectsExpr);
                    }
                    foreach (var update in arrow.WithUpdates)
                        CollectBindings(update);
                }
            }
        }

        return names;
    }

    private static string RenderType(TypeRef type) =>
        type.TypeArgs.Count == 0
            ? type.Name
            : $"{type.Name}<{string.Join(", ", type.TypeArgs.Select(RenderType))}>";

    private static string FormatTypeParams(IReadOnlyList<string> typeParams) =>
        typeParams.Count == 0 ? string.Empty : "<" + string.Join(", ", typeParams) + ">";

    private static string StripTypeParams(string name)
    {
        var idx = name.IndexOf('<');
        return idx >= 0 ? name[..idx] : name;
    }

    /// <summary>The fields an entity's identity is made of: the declared ones when all exist; without a declaration, the one
    /// field named <c>Id</c> or <c>&lt;Name&gt;Id</c>; otherwise none.</summary>
    public static IReadOnlyList<string> IdentityFieldsOf(EntityDecl decl)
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
