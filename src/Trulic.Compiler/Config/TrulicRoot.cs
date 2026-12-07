using System.IO;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Config;

public sealed class TrulicRoot
{
    private TrulicRoot(
        string directory,
        string configPath,
        TrulicProjectConfig config,
        IReadOnlyList<string> sources,
        IReadOnlyList<Diagnostic> diagnostics)
    {
        Directory = directory;
        ConfigPath = configPath;
        Config = config;
        Sources = sources;
        Diagnostics = diagnostics;
    }

    public string Directory { get; }

    public string ConfigPath { get; }

    public TrulicProjectConfig Config { get; }

    public IReadOnlyList<string> Sources { get; }

    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    public bool HasErrors => Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);

    public static TrulicRoot? Find(string startDirectory)
    {
        var configPath = TrulicProjectConfigLoader.FindConfigFile(startDirectory);
        return configPath is null ? null : Open(configPath);
    }

    public static TrulicRoot Open(string configPath)
    {
        var fullConfigPath = Path.GetFullPath(configPath);
        var directory = Path.GetDirectoryName(fullConfigPath)!;
        var (config, loaderDiagnostics) = TrulicProjectConfigLoader.Load(fullConfigPath);
        if (loaderDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return new TrulicRoot(directory, fullConfigPath, config, [], loaderDiagnostics);

        var scan = TrulicSources.Scan(directory, config.Exclude, fullConfigPath);
        var diagnostics = loaderDiagnostics.Concat(scan.Diagnostics).ToList();
        var sources = scan.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)
            ? []
            : scan.Sources;
        if (scan.Sources.Count == 0 && !scan.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ConfigNoSources,
                $"The root '{directory}' holds no .trulic file. Add a module under it, or check the exclude globs in '{fullConfigPath}'.",
                DiagnosticSeverity.Error,
                new Ast.SourceLocation(0, 0)));
        }
        return new TrulicRoot(directory, fullConfigPath, config, sources, diagnostics);
    }
}
