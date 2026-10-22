using System.IO;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Config;

/// <summary>
/// A Trulic system (#922): the directory of the first <c>trulic.json</c> found
/// by walking up from a start directory (the walk stops at a directory that
/// holds <c>.git</c>), that file's settings, and the sources
/// <see cref="TrulicSources.Scan"/> finds under it. Every CLI command acts on
/// one whole system; the language server opens the system of its workspace
/// folder.
/// </summary>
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

    /// <summary>The root directory, a full path.</summary>
    public string Directory { get; }

    /// <summary>The root's <c>trulic.json</c>, a full path.</summary>
    public string ConfigPath { get; }

    /// <summary>The settings of <see cref="ConfigPath"/>.</summary>
    public TrulicProjectConfig Config { get; }

    /// <summary>
    /// The system's <c>.trulic</c> files as full paths, in ordinal order of
    /// their root-relative paths. Empty when <see cref="HasErrors"/> is true.
    /// </summary>
    public IReadOnlyList<string> Sources { get; }

    /// <summary>The loader's diagnostics, then the scan's.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    /// <summary>Whether a diagnostic is an error, so the system must not be built.</summary>
    public bool HasErrors => Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);

    /// <summary>
    /// The system that holds <paramref name="startDirectory"/>, or null when no
    /// <c>trulic.json</c> is found before the walk stops.
    /// </summary>
    public static TrulicRoot? Find(string startDirectory)
    {
        var configPath = TrulicProjectConfigLoader.FindConfigFile(startDirectory);
        return configPath is null ? null : Open(configPath);
    }

    /// <summary>
    /// Loads <paramref name="configPath"/> and scans its directory. A config
    /// with an error is not scanned: its exclude list may be what is wrong.
    /// </summary>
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
