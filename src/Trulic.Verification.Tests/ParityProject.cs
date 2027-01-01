using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests;

internal sealed record ParityProject(TrulicRoot Root, List<ParsedModule> Modules, List<string> Paths, List<SourceModule> Sources)
{
    internal static ParityProject Open(string configPath)
    {
        var root = TrulicRoot.Open(configPath);
        Assert.False(root.HasErrors, string.Join(Environment.NewLine, root.Diagnostics.Select(d => d.Message)));
        var projects = ProjectBoundaries.For(root);
        var paths = root.Sources.Concat(projects?.ReferenceFiles ?? []).Select(Path.GetFullPath).ToList();
        var sources = paths.Select(path => SourceModule.Parse(File.ReadAllText(path), path)).ToList();
        var analysis = SemanticAnalyzer.Analyze([.. sources.Select(s => s.Module)], root.Config, paths, root.Directory, projects);
        var errors = analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));

        // Keep the member first so only its own declarations get variants. Its imports supply the rest of the program.
        var scope = ModuleLinks.Of(analysis.Modules).WithImports(Enumerable.Range(0, root.Sources.Count));
        return new(root, [.. scope.Select(i => analysis.Modules[i])], [.. scope.Select(i => paths[i])], [.. scope.Select(i => sources[i])]);
    }
}
