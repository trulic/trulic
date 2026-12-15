using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

public static class ModuleIdentityResolver
{
    public static (IReadOnlyList<string> Names, IReadOnlyList<ModuleDiagnostic> Diagnostics) Resolve(
        IReadOnlyList<ModuleSyntax> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        string? configDirectory)
    {
        var moduleNames = config?.ModuleNames;
        if (moduleNames is null || moduleNames.Mode == ModuleNamesMode.Declared || string.IsNullOrEmpty(configDirectory))
        {
            var declared = new string[modules.Count];
            for (var i = 0; i < modules.Count; i++)
                declared[i] = modules[i].Name ?? "";
            return (declared, System.Array.Empty<ModuleDiagnostic>());
        }

        var inputs = new (string Name, SourceLocation Location)[modules.Count];
        for (var i = 0; i < modules.Count; i++)
            inputs[i] = (modules[i].Name ?? "", modules[i].Location);
        return ResolveCore(inputs, modulePaths, moduleNames, configDirectory!);
    }

    public static (IReadOnlyList<ModuleDecl> Modules, IReadOnlyList<ModuleDiagnostic> Diagnostics) Resolve(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        string? configDirectory)
    {
        var moduleNames = config?.ModuleNames;
        if (moduleNames is null || moduleNames.Mode == ModuleNamesMode.Declared)
            return (modules, System.Array.Empty<ModuleDiagnostic>());

        if (string.IsNullOrEmpty(configDirectory))
            return (modules, System.Array.Empty<ModuleDiagnostic>());

        var inputs = new (string Name, SourceLocation Location)[modules.Count];
        for (var i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            var location = VariantDomains.TryModuleSyntax(module)?.Location ?? new SourceLocation(0, 0);
            inputs[i] = (module.Name, location);
        }

        var (names, diagnostics) = ResolveCore(inputs, modulePaths, moduleNames, configDirectory!);
        var derived = new ModuleDecl[modules.Count];
        for (var i = 0; i < modules.Count; i++)
        {
            derived[i] = string.Equals(names[i], modules[i].Name, System.StringComparison.Ordinal)
                ? modules[i]
                : modules[i] with { Name = names[i] };
        }
        return (derived, diagnostics);
    }

    private static (string[] Names, List<ModuleDiagnostic> Diagnostics) ResolveCore(
        (string Name, SourceLocation Location)[] modules,
        IReadOnlyList<string> modulePaths,
        ModuleNamesConfig moduleNames,
        string configDirectory)
    {
        var diagnostics = new List<ModuleDiagnostic>();
        var rootDir = NormalizeDir(Path.GetFullPath(
            Path.Combine(configDirectory, string.IsNullOrEmpty(moduleNames.Root) ? "." : moduleNames.Root!)));

        var prefixSegments = string.IsNullOrEmpty(moduleNames.Prefix)
            ? System.Array.Empty<string>()
            : moduleNames.Prefix!.Split('.');

        var siblings = new Dictionary<string, Dictionary<string, SortedSet<string>>>(System.StringComparer.Ordinal);

        var derived = new string[modules.Length];
        var segmentsPerModule = new string[modules.Length][];
        var outsideRoot = new bool[modules.Length];

        for (var i = 0; i < modules.Length; i++)
        {
            var module = modules[i];
            var path = i < modulePaths.Count ? modulePaths[i] : null;
            derived[i] = module.Name;

            if (string.IsNullOrEmpty(path))
                continue;

            var fileAbs = NormalizeDir(Path.GetFullPath(path!));
            var folderSegments = RelativeFolderSegments(rootDir, fileAbs);
            if (folderSegments is null)
            {
                outsideRoot[i] = true;
                diagnostics.Add(new ModuleDiagnostic(module.Name, new Diagnostic(
                    DiagnosticCodes.ModuleFileOutsideRoot,
                    $"Module file '{path}' is outside the configured module_names root '{rootDir}'. " +
                    "Move the file under root, or widen root.",
                    DiagnosticSeverity.Error,
                    module.Location)));
                continue;
            }

            segmentsPerModule[i] = folderSegments;

            // Record sibling occurrences for the collision pass.
            var parent = string.Empty;
            foreach (var seg in folderSegments)
            {
                if (!siblings.TryGetValue(parent, out var byKey))
                {
                    byKey = new Dictionary<string, SortedSet<string>>(System.StringComparer.Ordinal);
                    siblings[parent] = byKey;
                }
                var key = CollisionKey(seg);
                if (!byKey.TryGetValue(key, out var names))
                {
                    names = new SortedSet<string>(System.StringComparer.Ordinal);
                    byKey[key] = names;
                }
                names.Add(seg);
                parent = parent.Length == 0 ? seg : parent + "/" + seg;
            }
        }

        var reportedCollisions = new HashSet<string>(System.StringComparer.Ordinal);
        for (var i = 0; i < modules.Length; i++)
        {
            var segs = segmentsPerModule[i];
            if (segs is null)
                continue;
            var parent = string.Empty;
            foreach (var seg in segs)
            {
                var key = CollisionKey(seg);
                var collisionId = parent + "\0" + key;
                if (siblings[parent][key].Count > 1 && reportedCollisions.Add(collisionId))
                {
                    var names = string.Join(", ", siblings[parent][key].Select(n => $"'{n}'"));
                    diagnostics.Add(new ModuleDiagnostic(modules[i].Name, new Diagnostic(
                        DiagnosticCodes.AmbiguousFolderCasing,
                        $"Sibling folders {names} differ only by case or by '-'/'_' and would collide " +
                        "on a case-insensitive filesystem. Rename one so derived module names stay portable.",
                        DiagnosticSeverity.Error,
                        modules[i].Location)));
                }
                parent = parent.Length == 0 ? seg : parent + "/" + seg;
            }
        }

        for (var i = 0; i < modules.Length; i++)
        {
            var module = modules[i];
            var segs = segmentsPerModule[i];
            if (outsideRoot[i] || segs is null)
                continue;

            var nameSegments = new List<string>(prefixSegments);
            var mappable = true;
            foreach (var seg in segs)
            {
                if (!TryMapSegment(seg, out var mapped))
                {
                    mappable = false;
                    diagnostics.Add(new ModuleDiagnostic(module.Name, new Diagnostic(
                        DiagnosticCodes.UnmappableFolderSegment,
                        $"Folder segment '{seg}' cannot form a module-name segment: after mapping '-' to '_' " +
                        "it is empty or not a valid identifier ([A-Za-z_][A-Za-z0-9_]*). Rename the folder.",
                        DiagnosticSeverity.Error,
                        module.Location)));
                    continue;
                }
                nameSegments.Add(mapped);
            }

            if (!mappable)
                continue;

            // The declared name supplies the leaf (which may itself be dotted).
            nameSegments.AddRange(module.Name.Split('.'));
            var fqn = string.Join(".", nameSegments);

            var declaredLeaf = module.Name.Split('.').Last();
            var stem = TrulicIdentifier.Canonicalize(
                Path.GetFileNameWithoutExtension(modulePaths[i]));
            if (!string.Equals(declaredLeaf, stem, System.StringComparison.Ordinal))
            {
                diagnostics.Add(new ModuleDiagnostic(fqn, new Diagnostic(
                    DiagnosticCodes.FilenameDoesNotMatchModuleLeaf,
                    $"Module leaf '{declaredLeaf}' does not match filename '{stem}'. The declaration is " +
                    $"authoritative; rename the file to '{declaredLeaf}.trulic' to match.",
                    DiagnosticSeverity.Warning,
                    module.Location)));
            }

            derived[i] = fqn;
        }

        return (derived, diagnostics);
    }

    private static string[]? RelativeFolderSegments(string rootDir, string fileAbs)
    {
        if (string.Equals(fileAbs, rootDir, System.StringComparison.Ordinal))
            return System.Array.Empty<string>();
        var prefix = rootDir.EndsWith("/", System.StringComparison.Ordinal) ? rootDir : rootDir + "/";
        if (!fileAbs.StartsWith(prefix, System.StringComparison.Ordinal))
            return null;
        var rel = fileAbs.Substring(prefix.Length);
        var parts = rel.Split('/');
        // Drop the filename (last part).
        return parts.Take(parts.Length - 1).ToArray();
    }

    private static bool TryMapSegment(string segment, out string mapped)
    {
        mapped = segment.Replace('-', '_');
        if (mapped.Length == 0)
            return false;
        if (!IsIdentifierStart(mapped[0]))
            return false;
        for (var i = 1; i < mapped.Length; i++)
        {
            if (!IsIdentifierPart(mapped[i]))
                return false;
        }
        return true;
    }

    private static string CollisionKey(string segment) =>
        segment.Replace('-', '_').ToLower(CultureInfo.InvariantCulture);

    private static string NormalizeDir(string path) => path.Replace('\\', '/');

    private static bool IsIdentifierStart(char c) =>
        c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '_';

    private static bool IsIdentifierPart(char c) =>
        IsIdentifierStart(c) || c is >= '0' and <= '9';
}
