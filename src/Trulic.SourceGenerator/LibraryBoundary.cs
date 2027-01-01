using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using CompilerSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Boundary;

internal enum SdkInfrastructureKind
{
    None,
    Empty,
    GlobalUsingsOnly,
    AssemblyAttributesOnly,
    TrulicSentinelOnly,
}

internal sealed class BoundaryIssue : IEquatable<BoundaryIssue>
{
    public BoundaryIssue(string message, int line, int column)
    {
        Message = message;
        Line = line;
        Column = column;
    }

    public string Message { get; }
    public int Line { get; }
    public int Column { get; }

    public bool Equals(BoundaryIssue? other) =>
        other is not null
        && Line == other.Line
        && Column == other.Column
        && string.Equals(Message, other.Message, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is BoundaryIssue other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = Line * 397 ^ Column;
            return hash * 397 ^ StringComparer.Ordinal.GetHashCode(Message);
        }
    }
}

internal sealed class DeclaredFunctionsClass : IEquatable<DeclaredFunctionsClass>
{
    public DeclaredFunctionsClass(
        string @namespace,
        string name,
        Visibility? visibility,
        string? headerProblem,
        int line,
        int column,
        ImmutableArray<BoundaryIssue> memberIssues)
    {
        Namespace = @namespace;
        Name = name;
        Visibility = visibility;
        HeaderProblem = headerProblem;
        Line = line;
        Column = column;
        MemberIssues = memberIssues;
    }

    public string Namespace { get; }
    public string Name { get; }
    public Visibility? Visibility { get; }
    public string? HeaderProblem { get; }
    public int Line { get; }
    public int Column { get; }
    public ImmutableArray<BoundaryIssue> MemberIssues { get; }

    public bool Equals(DeclaredFunctionsClass? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        if (!string.Equals(Namespace, other.Namespace, StringComparison.Ordinal)
            || !string.Equals(Name, other.Name, StringComparison.Ordinal)
            || Visibility != other.Visibility
            || !string.Equals(HeaderProblem, other.HeaderProblem, StringComparison.Ordinal)
            || Line != other.Line
            || Column != other.Column
            || MemberIssues.Length != other.MemberIssues.Length)
        {
            return false;
        }
        for (var i = 0; i < MemberIssues.Length; i++)
        {
            if (!MemberIssues[i].Equals(other.MemberIssues[i]))
                return false;
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is DeclaredFunctionsClass other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = StringComparer.Ordinal.GetHashCode(Namespace);
            hash = hash * 397 ^ StringComparer.Ordinal.GetHashCode(Name);
            hash = hash * 397 ^ Visibility.GetHashCode();
            hash = hash * 397 ^ (HeaderProblem is null ? 0 : StringComparer.Ordinal.GetHashCode(HeaderProblem));
            hash = hash * 397 ^ Line;
            hash = hash * 397 ^ Column;
            hash = hash * 397 ^ MemberIssues.Length;
            return hash;
        }
    }
}

internal sealed class CSharpFileSummary : IEquatable<CSharpFileSummary>
{
    public CSharpFileSummary(
        string filePath,
        SdkInfrastructureKind sdkKind,
        ImmutableArray<string> disallowedSdkAttributes,
        ImmutableArray<BoundaryIssue> fileIssues,
        ImmutableArray<DeclaredFunctionsClass> classes,
        string? textDigest)
    {
        FilePath = filePath;
        SdkKind = sdkKind;
        DisallowedSdkAttributes = disallowedSdkAttributes;
        FileIssues = fileIssues;
        Classes = classes;
        TextDigest = textDigest;
    }

    public string FilePath { get; }
    public SdkInfrastructureKind SdkKind { get; }
    public ImmutableArray<string> DisallowedSdkAttributes { get; }
    public ImmutableArray<BoundaryIssue> FileIssues { get; }
    public ImmutableArray<DeclaredFunctionsClass> Classes { get; }
    /// <summary>The digest of the file for a <see cref="BuildStamp"/>, or null when the build writes no stamp.</summary>
    public string? TextDigest { get; }

    public bool Equals(CSharpFileSummary? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        if (!string.Equals(FilePath, other.FilePath, StringComparison.Ordinal)
            || !string.Equals(TextDigest, other.TextDigest, StringComparison.Ordinal)
            || SdkKind != other.SdkKind
            || DisallowedSdkAttributes.Length != other.DisallowedSdkAttributes.Length
            || FileIssues.Length != other.FileIssues.Length
            || Classes.Length != other.Classes.Length)
        {
            return false;
        }
        for (var i = 0; i < DisallowedSdkAttributes.Length; i++)
        {
            if (!string.Equals(DisallowedSdkAttributes[i], other.DisallowedSdkAttributes[i], StringComparison.Ordinal))
                return false;
        }
        for (var i = 0; i < FileIssues.Length; i++)
        {
            if (!FileIssues[i].Equals(other.FileIssues[i]))
                return false;
        }
        for (var i = 0; i < Classes.Length; i++)
        {
            if (!Classes[i].Equals(other.Classes[i]))
                return false;
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is CSharpFileSummary other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = StringComparer.Ordinal.GetHashCode(FilePath);
            hash = hash * 397 ^ (int)SdkKind;
            hash = hash * 397 ^ DisallowedSdkAttributes.Length;
            hash = hash * 397 ^ FileIssues.Length;
            hash = hash * 397 ^ Classes.Length;
            return hash;
        }
    }
}

internal sealed class CSharpInputSnapshot : IEquatable<CSharpInputSnapshot>
{
    public static readonly CSharpInputSnapshot Empty = new(ImmutableArray<CSharpFileSummary>.Empty);

    public CSharpInputSnapshot(ImmutableArray<CSharpFileSummary> files, ImmutableArray<(string Key, string Digest)> referenced = default)
    {
        Files = files;
        Referenced = referenced.IsDefault ? ImmutableArray<(string, string)>.Empty : referenced;
    }

    public ImmutableArray<CSharpFileSummary> Files { get; }

    /// <summary>The digests that the <see cref="BuildStamp"/> of each referenced library states for its C# files.</summary>
    public ImmutableArray<(string Key, string Digest)> Referenced { get; }

    /// <summary>The digest that a referenced library states for a file behind one of its modules, or null when none does.</summary>
    public string? ReferencedDigestOf(string module, string path) =>
        Referenced.FirstOrDefault(entry => entry.Key == BuildStamp.KeyOf(module, path)).Digest;

    /// <summary>The digest of the file at a canonical path, or null when the build does not compile it.</summary>
    public string? TextDigestOf(string canonicalPath) =>
        Files.FirstOrDefault(file => !string.IsNullOrWhiteSpace(file.FilePath)
            && ProjectFolders.SamePath(ProjectFolders.CanonicalOrParent(file.FilePath), canonicalPath))?.TextDigest;

    public bool Equals(CSharpInputSnapshot? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        if (Files.Length != other.Files.Length || !Referenced.SequenceEqual(other.Referenced)) return false;
        for (var i = 0; i < Files.Length; i++)
        {
            if (!Files[i].Equals(other.Files[i]))
                return false;
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is CSharpInputSnapshot other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = Files.Length;
            for (var i = 0; i < Files.Length; i++)
                hash = hash * 397 ^ Files[i].GetHashCode();
            return hash;
        }
    }
}

/// <summary>Single owner of standalone domain library C# input and extern-implementation boundary checks
/// (ADR-0058, TRULIC4024, TRULIC4025). Shared by both the source generator and <c>trulic compile</c>.</summary>
internal static class LibraryBoundary
{
    public const string SentinelFileName = "TrulicGeneratorSentinel.g.cs";
    public const string BuildContextFileName = "TrulicBuildContext.g.txt";

    private static readonly HashSet<string> PermittedSdkAssemblyAttributes = new(StringComparer.Ordinal)
    {
        "TargetFramework",
        "TargetFrameworkAttribute",
        "System.Runtime.Versioning.TargetFramework",
        "System.Runtime.Versioning.TargetFrameworkAttribute",
        "AssemblyCompany",
        "AssemblyCompanyAttribute",
        "System.Reflection.AssemblyCompany",
        "System.Reflection.AssemblyCompanyAttribute",
        "AssemblyConfiguration",
        "AssemblyConfigurationAttribute",
        "System.Reflection.AssemblyConfiguration",
        "System.Reflection.AssemblyConfigurationAttribute",
        "AssemblyCopyright",
        "AssemblyCopyrightAttribute",
        "System.Reflection.AssemblyCopyright",
        "System.Reflection.AssemblyCopyrightAttribute",
        "AssemblyCulture",
        "AssemblyCultureAttribute",
        "System.Reflection.AssemblyCulture",
        "System.Reflection.AssemblyCultureAttribute",
        "AssemblyDescription",
        "AssemblyDescriptionAttribute",
        "System.Reflection.AssemblyDescription",
        "System.Reflection.AssemblyDescriptionAttribute",
        "AssemblyFileVersion",
        "AssemblyFileVersionAttribute",
        "System.Reflection.AssemblyFileVersion",
        "System.Reflection.AssemblyFileVersionAttribute",
        "AssemblyInformationalVersion",
        "AssemblyInformationalVersionAttribute",
        "System.Reflection.AssemblyInformationalVersion",
        "System.Reflection.AssemblyInformationalVersionAttribute",
        "AssemblyMetadata",
        "AssemblyMetadataAttribute",
        "System.Reflection.AssemblyMetadata",
        "System.Reflection.AssemblyMetadataAttribute",
        "AssemblyProduct",
        "AssemblyProductAttribute",
        "System.Reflection.AssemblyProduct",
        "System.Reflection.AssemblyProductAttribute",
        "AssemblyTitle",
        "AssemblyTitleAttribute",
        "System.Reflection.AssemblyTitle",
        "System.Reflection.AssemblyTitleAttribute",
        "AssemblyTrademark",
        "AssemblyTrademarkAttribute",
        "System.Reflection.AssemblyTrademark",
        "System.Reflection.AssemblyTrademarkAttribute",
        "AssemblyVersion",
        "AssemblyVersionAttribute",
        "System.Reflection.AssemblyVersion",
        "System.Reflection.AssemblyVersionAttribute",
        "NeutralResourcesLanguage",
        "NeutralResourcesLanguageAttribute",
        "System.Resources.NeutralResourcesLanguage",
        "System.Resources.NeutralResourcesLanguageAttribute",
        "SupportedOSPlatform",
        "SupportedOSPlatformAttribute",
        "System.Runtime.Versioning.SupportedOSPlatform",
        "System.Runtime.Versioning.SupportedOSPlatformAttribute",
        "TargetPlatform",
        "TargetPlatformAttribute",
        "System.Runtime.Versioning.TargetPlatform",
        "System.Runtime.Versioning.TargetPlatformAttribute",
        "CLSCompliant",
        "CLSCompliantAttribute",
        "System.CLSCompliant",
        "System.CLSCompliantAttribute",
    };

    private static readonly HashSet<string> PermittedExternMemberAttributes = new(StringComparer.Ordinal)
    {
        "MethodImpl",
        "MethodImplAttribute",
        "System.Runtime.CompilerServices.MethodImpl",
        "System.Runtime.CompilerServices.MethodImplAttribute",
        "SuppressMessage",
        "SuppressMessageAttribute",
        "System.Diagnostics.CodeAnalysis.SuppressMessage",
        "System.Diagnostics.CodeAnalysis.SuppressMessageAttribute",
        "ExcludeFromCodeCoverage",
        "ExcludeFromCodeCoverageAttribute",
        "System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage",
        "System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverageAttribute",
        "DebuggerStepThrough",
        "DebuggerStepThroughAttribute",
        "System.Diagnostics.DebuggerStepThrough",
        "System.Diagnostics.DebuggerStepThroughAttribute",
        "Obsolete",
        "ObsoleteAttribute",
        "System.Obsolete",
        "System.ObsoleteAttribute",
    };

    private static readonly HashSet<string> TrulicAnalyzerFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Trulic.SourceGenerator.dll",
        "Trulic.Compiler.dll",
        "Trulic.Runtime.dll",
        "Trulic.Analyzers.dll",
        "Microsoft.Bcl.AsyncInterfaces.dll",
    };

    public static CSharpInputSnapshot Capture(Compilation compilation, bool digests, CancellationToken cancellationToken)
    {
        var builder = ImmutableArray.CreateBuilder<CSharpFileSummary>();
        foreach (var tree in compilation.SyntaxTrees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            builder.Add(Summarize(tree, digests, cancellationToken));
        }
        return new CSharpInputSnapshot(builder.ToImmutable(), digests ? ReferencedDigests(compilation).ToImmutableArray() : default);
    }

    private static IEnumerable<(string Key, string Digest)> ReferencedDigests(Compilation compilation) =>
        from reference in compilation.References
        let assembly = compilation.GetAssemblyOrModuleSymbol(reference) as IAssemblySymbol
        where assembly is not null
        from attribute in assembly.GetAttributes()
        where attribute.AttributeClass?.Name == nameof(System.Reflection.AssemblyMetadataAttribute) && attribute.ConstructorArguments.Length == 2
        let key = attribute.ConstructorArguments[0].Value as string
        let digest = attribute.ConstructorArguments[1].Value as string
        where key is not null && digest is not null && key.StartsWith(BuildStamp.ImplFilePrefix, StringComparison.Ordinal)
        select (key, digest);

    public static CSharpFileSummary Summarize(SyntaxTree tree, bool digests, CancellationToken cancellationToken)
    {
        var textDigest = digests ? Digest.OfText(tree.GetText(cancellationToken).ToString()) : null;
        var root = tree.GetRoot(cancellationToken) as CompilationUnitSyntax;
        if (root is null)
        {
            return new CSharpFileSummary(
                tree.FilePath ?? string.Empty,
                SdkInfrastructureKind.None,
                ImmutableArray<string>.Empty,
                ImmutableArray<BoundaryIssue>.Empty,
                ImmutableArray<DeclaredFunctionsClass>.Empty,
                textDigest);
        }

        var (sdkKind, disallowedSdkAttrs) = ClassifySdkInfrastructure(root);
        var fileIssues = ImmutableArray.CreateBuilder<BoundaryIssue>();
        var classes = ImmutableArray.CreateBuilder<DeclaredFunctionsClass>();

        foreach (var ext in root.Externs)
            fileIssues.Add(Issue("'extern alias' directives are not allowed in an extern implementation file.", ext));

        CheckUsings(root.Usings, fileIssues);
        CheckConditionalCompilation(root, fileIssues);

        foreach (var attr in root.AttributeLists)
            fileIssues.Add(Issue("Assembly and module attributes are not allowed in an extern implementation file.", attr));

        foreach (var member in root.Members)
            CollectMember(member, currentNamespace: null, fileIssues, classes);

        return new CSharpFileSummary(
            tree.FilePath ?? string.Empty,
            sdkKind,
            disallowedSdkAttrs,
            fileIssues.ToImmutable(),
            classes.ToImmutable(),
            textDigest);
    }

    /// <summary>Validates compiled C# inputs in a standalone domain library (TRULIC4024, TRULIC4025), or validates
    /// declared <c>extern impl</c> files alone when <paramref name="enforceLibraryBoundary"/> is false.</summary>
    public static IReadOnlyList<CompilerDiagnostic> ValidateInputs(
        CSharpInputSnapshot snapshot,
        bool enforceLibraryBoundary,
        IReadOnlyCollection<string> sdkFiles,
        string? intermediateOutputDir,
        IReadOnlyDictionary<string, IReadOnlyList<ExternImplTarget>> declaredImpls,
        IReadOnlyCollection<string>? unparsedHeaderImpls = null,
        IReadOnlyCollection<string>? analyzers = null,
        string? netCoreRoot = null,
        string? projectDirectory = null)
    {
        var diagnostics = new List<CompilerDiagnostic>();

        if (enforceLibraryBoundary && analyzers is { Count: > 0 })
            diagnostics.AddRange(ValidateLibraryAnalyzers(analyzers, netCoreRoot, projectDirectory));

        var files = snapshot.Files.IsDefaultOrEmpty ? ImmutableArray<CSharpFileSummary>.Empty : snapshot.Files;
        var compiledImpls = new HashSet<string>(ProjectFolders.Comparer);

        var canonicalSdkFiles = new HashSet<string>(ProjectFolders.Comparer);
        foreach (var sdk in sdkFiles)
        {
            if (!string.IsNullOrWhiteSpace(sdk))
                canonicalSdkFiles.Add(ProjectFolders.CanonicalOrParent(sdk));
        }

        var canonicalIntermediate = string.IsNullOrWhiteSpace(intermediateOutputDir)
            ? null
            : ProjectFolders.CanonicalOrParent(intermediateOutputDir!);

        foreach (var file in files)
        {
            var canonicalPath = string.IsNullOrWhiteSpace(file.FilePath)
                ? string.Empty
                : ProjectFolders.CanonicalOrParent(file.FilePath);

            if (canonicalPath.Length > 0 && declaredImpls.TryGetValue(canonicalPath, out var targets))
            {
                compiledImpls.Add(canonicalPath);
                diagnostics.AddRange(ValidateExternImplSummary(file, targets));
                continue;
            }

            if (!enforceLibraryBoundary)
                continue;

            if (canonicalPath.Length > 0 && unparsedHeaderImpls is not null && unparsedHeaderImpls.Contains(canonicalPath))
                continue;

            if (TryValidateSdkInfrastructure(file, canonicalPath, canonicalSdkFiles, canonicalIntermediate, projectDirectory, out var sdkError))
            {
                if (sdkError is not null)
                    diagnostics.Add(sdkError);
                continue;
            }

            var display = DisplayPath(file.FilePath, projectDirectory);
            diagnostics.Add(UndeclaredHostSourceDiagnostic(file.FilePath, display));
        }

        // Verification compiles the declared file from disk; when the build leaves it out, another file could supply
        // the body the library ships, unchecked.
        foreach (var declared in declaredImpls)
        {
            var canonicalImpl = declared.Key;
            var targets = declared.Value;
            if (compiledImpls.Contains(canonicalImpl))
                continue;
            diagnostics.Add(new CompilerDiagnostic(
                DiagnosticCodes.ExternImplFileNotFound,
                $"extern module '{targets[0].ModuleName}' binds implementation '{DisplayPath(canonicalImpl, projectDirectory)}', " +
                "but the project does not compile that file. Check that the file exists and that no <Compile Remove> drops it.",
                CompilerSeverity.Error,
                new SourceLocation(1, 1))
            {
                SourceFile = canonicalImpl,
            });
        }

        return diagnostics;
    }

    public static IReadOnlyList<CompilerDiagnostic> ValidateLibraryAnalyzers(
        IEnumerable<string> analyzerPaths,
        string? netCoreRoot,
        string? projectDirectory = null)
    {
        var diagnostics = new List<CompilerDiagnostic>();
        var canonicalSdkRoot = string.IsNullOrWhiteSpace(netCoreRoot)
            ? null
            : ProjectFolders.CanonicalOrParent(netCoreRoot!);
        var selfLocation = typeof(LibraryBoundary).Assembly.Location;
        var selfDir = string.IsNullOrWhiteSpace(selfLocation)
            ? null
            : Path.GetDirectoryName(selfLocation);
        var canonicalSelfDir = string.IsNullOrWhiteSpace(selfDir)
            ? null
            : ProjectFolders.CanonicalOrParent(selfDir!);

        var seen = new HashSet<string>(ProjectFolders.Comparer);
        foreach (var raw in analyzerPaths)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            var canonical = ProjectFolders.CanonicalOrParent(raw);
            if (!seen.Add(canonical))
                continue;

            if (IsPermittedLibraryAnalyzer(canonical, canonicalSdkRoot, canonicalSelfDir))
                continue;

            var display = DisplayPath(raw, projectDirectory);
            diagnostics.Add(DisallowedAnalyzerDiagnostic(raw, display));
        }
        return diagnostics;
    }

    public static bool IsPermittedLibraryAnalyzer(string canonicalPath, string? canonicalSdkRoot, string? canonicalSelfDir)
    {
        if (canonicalSdkRoot is not null && ProjectFolders.IsAtOrBelow(canonicalSdkRoot, canonicalPath))
            return true;

        var fileName = Path.GetFileName(canonicalPath);
        if (string.IsNullOrEmpty(fileName))
            return false;

        if (TrulicAnalyzerFileNames.Contains(fileName))
            return true;

        if (canonicalSelfDir is not null)
        {
            var dir = Path.GetDirectoryName(canonicalPath);
            if (!string.IsNullOrEmpty(dir)
                && ProjectFolders.SamePath(dir!, canonicalSelfDir)
                && fileName.StartsWith("Trulic.", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static IReadOnlyList<CompilerDiagnostic> ValidateExternImplTree(
        SyntaxTree tree,
        IReadOnlyList<ExternImplTarget> targets,
        CancellationToken cancellationToken)
    {
        var summary = Summarize(tree, digests: false, cancellationToken);
        return ValidateExternImplSummary(summary, targets);
    }

    public static CompilerDiagnostic UndeclaredHostSourceDiagnostic(string? filePath, string displayPath) =>
        new(
            DiagnosticCodes.LibraryUndeclaredHostSource,
            $"Standalone domain library compiles undeclared C# source '{displayPath}'. " +
            "A standalone library accepts only .trulic modules and C# files named by an extern module's 'impl' clause; " +
            "move host code into a referencing application project, or set \"layout\": \"in-host\" in trulic.json.",
            CompilerSeverity.Error,
            new SourceLocation(1, 1))
        {
            SourceFile = string.IsNullOrEmpty(filePath) ? null : filePath,
        };

    public static CompilerDiagnostic DisallowedSdkAttributeDiagnostic(string? filePath, string displayPath, string attributeName) =>
        new(
            DiagnosticCodes.LibraryUndeclaredHostSource,
            $"Standalone domain library declares disallowed assembly attribute '{attributeName}' in '{displayPath}'. " +
            "Standalone domain libraries cannot grant friend access or inject arbitrary assembly attributes; " +
            "remove the attribute or set \"layout\": \"in-host\" in trulic.json.",
            CompilerSeverity.Error,
            new SourceLocation(1, 1))
        {
            SourceFile = string.IsNullOrEmpty(filePath) ? null : filePath,
        };

    public static CompilerDiagnostic DisallowedAnalyzerDiagnostic(string? filePath, string displayPath) =>
        new(
            DiagnosticCodes.LibraryUndeclaredHostSource,
            $"Standalone domain library includes non-Trulic analyzer or source generator '{displayPath}'. " +
            "Keep additional source generators in a referencing application project, or set \"layout\": \"in-host\" in trulic.json.",
            CompilerSeverity.Error,
            new SourceLocation(1, 1))
        {
            SourceFile = string.IsNullOrEmpty(filePath) ? null : filePath,
        };

    public static bool IsPermittedSdkAssemblyAttributeName(string rawName) =>
        PermittedSdkAssemblyAttributes.Contains(NormalizeAttributeNameString(rawName));

    public static IReadOnlyList<CompilerDiagnostic> ValidateExternImplSummary(
        CSharpFileSummary summary,
        IReadOnlyList<ExternImplTarget> targets)
    {
        var diagnostics = new List<CompilerDiagnostic>();
        var fileName = string.IsNullOrEmpty(summary.FilePath) ? "<impl>" : Path.GetFileName(summary.FilePath);

        void Add(string message, int line, int column)
        {
            diagnostics.Add(new CompilerDiagnostic(
                DiagnosticCodes.ExternImplUnrelatedDeclaration,
                $"[{fileName}] {message}",
                CompilerSeverity.Error,
                new SourceLocation(line, column))
            {
                SourceFile = string.IsNullOrEmpty(summary.FilePath) ? null : summary.FilePath,
            });
        }

        foreach (var issue in summary.FileIssues)
            Add(issue.Message, issue.Line, issue.Column);

        foreach (var cls in summary.Classes)
        {
            var target = targets.FirstOrDefault(t =>
                string.Equals(t.EmitNamespace, cls.Namespace, StringComparison.Ordinal)
                && string.Equals(t.FunctionsClassName, cls.Name, StringComparison.Ordinal));

            if (target is null)
            {
                var expected = string.Join(", ", targets.Select(t => $"{t.EmitNamespace}.{t.FunctionsClassName}"));
                Add(
                    $"Unrelated declaration '{cls.Namespace}.{cls.Name}' is not allowed in an extern implementation file. " +
                    $"Only partial class {expected} may appear here.",
                    cls.Line,
                    cls.Column);
                continue;
            }

            if (cls.HeaderProblem is not null)
                Add(cls.HeaderProblem, cls.Line, cls.Column);
            else if (cls.Visibility is { } visibility && visibility != target.Visibility)
                Add($"Remove '{visibility.CSharpAccessibility()}' from '{cls.Namespace}.{cls.Name}' to match the generated class.",
                    cls.Line, cls.Column);

            foreach (var memberIssue in cls.MemberIssues)
                Add(memberIssue.Message, memberIssue.Line, memberIssue.Column);
        }

        return diagnostics;
    }

    private static bool TryValidateSdkInfrastructure(
        CSharpFileSummary file,
        string canonicalFile,
        HashSet<string> canonicalSdkFiles,
        string? canonicalIntermediate,
        string? projectDirectory,
        out CompilerDiagnostic? error)
    {
        error = null;
        if (canonicalFile.Length == 0 || !canonicalSdkFiles.Contains(canonicalFile))
            return false;

        // The path is one MSBuild recorded for an SDK output; it must also stay inside the intermediate folder after
        // symlinks resolve, and hold only the shape the SDK writes.
        if (canonicalIntermediate is not null
            && (!ProjectFolders.IsAtOrBelow(canonicalIntermediate, canonicalFile)
                || ProjectFolders.SamePath(canonicalIntermediate, canonicalFile)))
        {
            return false;
        }

        switch (file.SdkKind)
        {
            case SdkInfrastructureKind.TrulicSentinelOnly:
            case SdkInfrastructureKind.GlobalUsingsOnly:
            case SdkInfrastructureKind.Empty:
                return true;
            case SdkInfrastructureKind.AssemblyAttributesOnly:
                if (!file.DisallowedSdkAttributes.IsDefaultOrEmpty)
                {
                    var display = DisplayPath(file.FilePath, projectDirectory);
                    error = DisallowedSdkAttributeDiagnostic(file.FilePath, display, file.DisallowedSdkAttributes[0]);
                }
                return true;
            default:
                return false;
        }
    }

    private static (SdkInfrastructureKind Kind, ImmutableArray<string> DisallowedAttributes) ClassifySdkInfrastructure(
        CompilationUnitSyntax root)
    {
        if (root.Externs.Count > 0)
            return (SdkInfrastructureKind.None, ImmutableArray<string>.Empty);

        if (root.Members.Count == 0)
        {
            if (root.AttributeLists.Count == 0)
            {
                if (root.Usings.Count == 0)
                    return (SdkInfrastructureKind.Empty, ImmutableArray<string>.Empty);
                if (root.Usings.All(u => !u.GlobalKeyword.IsKind(SyntaxKind.None)))
                    return (SdkInfrastructureKind.GlobalUsingsOnly, ImmutableArray<string>.Empty);
                if (root.Usings.All(u => u.GlobalKeyword.IsKind(SyntaxKind.None)))
                    return (SdkInfrastructureKind.AssemblyAttributesOnly, ImmutableArray<string>.Empty);
                return (SdkInfrastructureKind.None, ImmutableArray<string>.Empty);
            }

            var allLocalUsings = root.Usings.All(u => u.GlobalKeyword.IsKind(SyntaxKind.None));
            var allAssemblyAttributes = root.AttributeLists.All(a =>
                a.Target is not null && a.Target.Identifier.IsKind(SyntaxKind.AssemblyKeyword));
            if (!allLocalUsings || !allAssemblyAttributes)
                return (SdkInfrastructureKind.None, ImmutableArray<string>.Empty);

            var disallowed = ImmutableArray.CreateBuilder<string>();
            foreach (var list in root.AttributeLists)
            {
                foreach (var attr in list.Attributes)
                {
                    var attrName = NormalizeName(attr.Name);
                    if (!PermittedSdkAssemblyAttributes.Contains(attrName))
                        disallowed.Add(attrName);
                }
            }
            return (SdkInfrastructureKind.AssemblyAttributesOnly, disallowed.ToImmutable());
        }

        if (root.Usings.Count == 0
            && root.AttributeLists.Count == 0
            && root.Members.Count == 1
            && IsExactTrulicSentinel(root.Members[0]))
        {
            return (SdkInfrastructureKind.TrulicSentinelOnly, ImmutableArray<string>.Empty);
        }

        return (SdkInfrastructureKind.None, ImmutableArray<string>.Empty);
    }

    private static bool IsExactTrulicSentinel(MemberDeclarationSyntax member)
    {
        if (member is not BaseNamespaceDeclarationSyntax ns
            || ns.Usings.Count > 0
            || ns.Externs.Count > 0
            || ns.Members.Count != 1
            || !string.Equals(NormalizeName(ns.Name), "Trulic.Generated", StringComparison.Ordinal))
        {
            return false;
        }

        if (ns.Members[0] is not ClassDeclarationSyntax cls
            || cls.AttributeLists.Count > 0
            || cls.BaseList is not null
            || cls.TypeParameterList is not null
            || cls.ParameterList is not null
            || cls.Members.Count != 1
            || !string.Equals(cls.Identifier.ValueText, "__TrulicGeneratorSentinel", StringComparison.Ordinal)
            || !HasExactModifiers(cls.Modifiers, SyntaxKind.InternalKeyword, SyntaxKind.StaticKeyword, SyntaxKind.PartialKeyword))
        {
            return false;
        }

        return cls.Members[0] is MethodDeclarationSyntax method
            && method.AttributeLists.Count == 0
            && method.TypeParameterList is null
            && method.ParameterList.Parameters.Count == 0
            && method.Body is null
            && method.ExpressionBody is null
            && string.Equals(method.Identifier.ValueText, "__RequireGenerator", StringComparison.Ordinal)
            && method.ReturnType is PredefinedTypeSyntax predefined
            && predefined.Keyword.IsKind(SyntaxKind.IntKeyword)
            && HasExactModifiers(method.Modifiers, SyntaxKind.InternalKeyword, SyntaxKind.StaticKeyword, SyntaxKind.PartialKeyword);
    }

    private static bool HasExactModifiers(SyntaxTokenList modifiers, params SyntaxKind[] expected)
    {
        if (modifiers.Count != expected.Length)
            return false;
        foreach (var kind in expected)
        {
            if (!modifiers.Any(m => m.IsKind(kind)))
                return false;
        }
        return true;
    }

    private static void CollectMember(
        MemberDeclarationSyntax member,
        string? currentNamespace,
        ImmutableArray<BoundaryIssue>.Builder fileIssues,
        ImmutableArray<DeclaredFunctionsClass>.Builder classes)
    {
        switch (member)
        {
            case GlobalStatementSyntax globalStmt:
                fileIssues.Add(Issue("Top-level statements are not allowed in an extern implementation file.", globalStmt));
                return;

            case BaseNamespaceDeclarationSyntax ns:
                foreach (var ext in ns.Externs)
                    fileIssues.Add(Issue("'extern alias' directives are not allowed in an extern implementation file.", ext));
                CheckUsings(ns.Usings, fileIssues);
                var normalizedNs = NormalizeName(ns.Name);
                var fullNs = string.IsNullOrEmpty(currentNamespace)
                    ? normalizedNs
                    : currentNamespace + "." + normalizedNs;
                foreach (var child in ns.Members)
                    CollectMember(child, fullNs, fileIssues, classes);
                return;

            case ClassDeclarationSyntax cls when !string.IsNullOrEmpty(currentNamespace):
                classes.Add(InspectFunctionsClass(currentNamespace!, cls));
                return;

            default:
                fileIssues.Add(Issue(
                    $"Unrelated declaration '{DescribeDeclaration(member)}' is not allowed in an extern implementation file.",
                    member));
                return;
        }
    }

    private static DeclaredFunctionsClass InspectFunctionsClass(string @namespace, ClassDeclarationSyntax cls)
    {
        var name = cls.Identifier.ValueText;
        var (line, column) = StartPosition(cls.Identifier);
        string? headerProblem = null;

        if (!cls.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword))
            || !cls.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)))
        {
            headerProblem = $"Extern implementation class '{@namespace}.{name}' must be declared 'static partial class {name}'.";
        }
        else if (cls.Modifiers.Any(m =>
            m.IsKind(SyntaxKind.PrivateKeyword)
            || m.IsKind(SyntaxKind.ProtectedKeyword)
            || m.IsKind(SyntaxKind.FileKeyword)
            || m.IsKind(SyntaxKind.AbstractKeyword)
            || m.IsKind(SyntaxKind.SealedKeyword)
            || m.IsKind(SyntaxKind.NewKeyword)
            || m.IsKind(SyntaxKind.UnsafeKeyword)))
        {
            headerProblem = $"Extern implementation class '{@namespace}.{name}' has disallowed modifiers; declare it as 'static partial class {name}'.";
        }
        else if (cls.BaseList is not null)
        {
            headerProblem = $"Extern implementation class '{@namespace}.{name}' must not declare a base type or interface list.";
        }
        else if (cls.TypeParameterList is not null || cls.ParameterList is not null)
        {
            headerProblem = $"Extern implementation class '{@namespace}.{name}' must not declare type parameters or a primary constructor.";
        }

        var memberIssues = ImmutableArray.CreateBuilder<BoundaryIssue>();
        CheckPermittedAttributes(cls.DescendantNodes().OfType<AttributeSyntax>(), memberIssues);
        foreach (var member in cls.Members)
            InspectClassMember(member, memberIssues);

        return new DeclaredFunctionsClass(
            @namespace,
            name,
            cls.Modifiers.Any(SyntaxKind.PublicKeyword) ? Visibility.Public
                : cls.Modifiers.Any(SyntaxKind.InternalKeyword) ? Visibility.Internal : null,
            headerProblem,
            line,
            column,
            memberIssues.ToImmutable());
    }

    private static void InspectClassMember(MemberDeclarationSyntax member, ImmutableArray<BoundaryIssue>.Builder issues)
    {
        switch (member)
        {
            case MethodDeclarationSyntax method:
                if (HasNonPrivateVisibility(method.Modifiers))
                {
                    issues.Add(Issue(
                        $"Extern implementation method '{method.Identifier.ValueText}' must be private; unrelated public or internal helpers are not allowed.",
                        method.Identifier));
                }
                else if (!method.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword)))
                {
                    issues.Add(Issue(
                        $"Extern implementation method '{method.Identifier.ValueText}' must be static.",
                        method.Identifier));
                }
                else if (method.Modifiers.Any(m => m.IsKind(SyntaxKind.ExternKeyword)))
                {
                    issues.Add(Issue(
                        $"Extern implementation method '{method.Identifier.ValueText}' must not use the C# 'extern' modifier.",
                        method.Identifier));
                }
                else if (method.Modifiers.Any(m => m.IsKind(SyntaxKind.UnsafeKeyword)))
                {
                    issues.Add(Issue(
                        $"Extern implementation method '{method.Identifier.ValueText}' must not use the 'unsafe' modifier.",
                        method.Identifier));
                }
                return;

            case FieldDeclarationSyntax field:
                if (HasNonPrivateVisibility(field.Modifiers))
                {
                    issues.Add(Issue(
                        $"Extern implementation field '{DescribeDeclaration(field)}' must be private.",
                        field));
                }
                else if (field.Modifiers.Any(m => m.IsKind(SyntaxKind.UnsafeKeyword)))
                {
                    issues.Add(Issue(
                        $"Extern implementation field '{DescribeDeclaration(field)}' must not use the 'unsafe' modifier.",
                        field));
                }
                else if (!field.Modifiers.Any(m => m.IsKind(SyntaxKind.ConstKeyword))
                    && !(field.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword))
                        && field.Modifiers.Any(m => m.IsKind(SyntaxKind.ReadOnlyKeyword))))
                {
                    issues.Add(Issue(
                        $"Extern implementation field '{DescribeDeclaration(field)}' must be 'private const' or 'private static readonly'.",
                        field));
                }
                return;

            case PropertyDeclarationSyntax prop:
                if (HasNonPrivateVisibility(prop.Modifiers))
                {
                    issues.Add(Issue(
                        $"Extern implementation property '{prop.Identifier.ValueText}' must be private.",
                        prop.Identifier));
                }
                else if (!prop.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword)))
                {
                    issues.Add(Issue(
                        $"Extern implementation property '{prop.Identifier.ValueText}' must be static.",
                        prop.Identifier));
                }
                else if (prop.Modifiers.Any(m => m.IsKind(SyntaxKind.UnsafeKeyword)))
                {
                    issues.Add(Issue(
                        $"Extern implementation property '{prop.Identifier.ValueText}' must not use the 'unsafe' modifier.",
                        prop.Identifier));
                }
                else if (!IsGetOnlyProperty(prop))
                {
                    issues.Add(Issue(
                        $"Extern implementation property '{prop.Identifier.ValueText}' must be get-only; mutable static properties are not allowed.",
                        prop.Identifier));
                }
                return;

            default:
                issues.Add(Issue(
                    $"Unrelated declaration '{DescribeDeclaration(member)}' is not allowed inside an extern implementation class.",
                    member));
                return;
        }
    }

    private static bool IsGetOnlyProperty(PropertyDeclarationSyntax prop)
    {
        if (prop.ExpressionBody is not null)
            return true;
        if (prop.AccessorList is null || prop.AccessorList.Accessors.Count == 0)
            return false;
        return prop.AccessorList.Accessors.All(a => a.IsKind(SyntaxKind.GetAccessorDeclaration));
    }

    /// <summary>Checks every attribute in the functions class, on members, parameters, accessors, return values,
    /// and local functions alike. Names compare by spelling, which <see cref="CheckUsings"/> keeps sound by refusing
    /// <c>using</c> aliases.</summary>
    private static void CheckPermittedAttributes(
        IEnumerable<AttributeSyntax> attributes,
        ImmutableArray<BoundaryIssue>.Builder issues)
    {
        foreach (var attr in attributes)
        {
            var attrName = NormalizeName(attr.Name);
            if (!PermittedExternMemberAttributes.Contains(attrName))
            {
                issues.Add(Issue(
                    $"Attribute '{attrName}' is not allowed in an extern implementation file.",
                    attr));
            }
        }
    }

    private static void CheckUsings(SyntaxList<UsingDirectiveSyntax> usings, ImmutableArray<BoundaryIssue>.Builder issues)
    {
        foreach (var u in usings)
        {
            if (!u.GlobalKeyword.IsKind(SyntaxKind.None))
                issues.Add(Issue("'global using' directives are not allowed in an extern implementation file.", u));
            else if (u.Alias is not null)
                issues.Add(Issue("'using' aliases are not allowed in an extern implementation file; name the type or namespace directly.", u));
        }
    }

    /// <summary>Conditional compilation would let <c>dotnet build</c>, <c>trulic compile</c>, and verification see
    /// different declarations and bodies, so an extern implementation file holds none (ADR-0058).</summary>
    private static void CheckConditionalCompilation(CompilationUnitSyntax root, ImmutableArray<BoundaryIssue>.Builder issues)
    {
        if (!root.ContainsDirectives)
            return;
        foreach (var trivia in root.DescendantTrivia())
        {
            if (trivia.IsKind(SyntaxKind.IfDirectiveTrivia)
                || trivia.IsKind(SyntaxKind.ElifDirectiveTrivia)
                || trivia.IsKind(SyntaxKind.DefineDirectiveTrivia)
                || trivia.IsKind(SyntaxKind.UndefDirectiveTrivia))
            {
                issues.Add(Issue(
                    "Conditional compilation ('#if', '#elif', '#define', '#undef') is not allowed in an extern implementation file.",
                    trivia.GetStructure()!));
            }
        }
    }

    private static bool HasNonPrivateVisibility(SyntaxTokenList modifiers) =>
        modifiers.Any(m =>
            m.IsKind(SyntaxKind.PublicKeyword)
            || m.IsKind(SyntaxKind.InternalKeyword)
            || m.IsKind(SyntaxKind.ProtectedKeyword)
            || m.IsKind(SyntaxKind.FileKeyword));

    private static string NormalizeName(NameSyntax name) => name switch
    {
        IdentifierNameSyntax id => id.Identifier.ValueText,
        GenericNameSyntax gen => gen.Identifier.ValueText,
        QualifiedNameSyntax q => NormalizeName(q.Left) + "." + NormalizeName(q.Right),
        AliasQualifiedNameSyntax a when a.Alias.Identifier.ValueText == "global" => NormalizeName(a.Name),
        AliasQualifiedNameSyntax a => a.Alias.Identifier.ValueText + "::" + NormalizeName(a.Name),
        _ => name.ToString().Trim(),
    };

    private static string NormalizeAttributeNameString(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.StartsWith("global::", StringComparison.Ordinal))
            trimmed = trimmed.Substring("global::".Length);
        return trimmed;
    }

    private static string DescribeDeclaration(MemberDeclarationSyntax member) => member switch
    {
        TypeDeclarationSyntax t => string.IsNullOrEmpty(t.Identifier.ValueText)
            ? t.Keyword.Text
            : $"{t.Keyword.Text} {t.Identifier.ValueText}",
        EnumDeclarationSyntax e => $"enum {e.Identifier.ValueText}",
        DelegateDeclarationSyntax d => $"delegate {d.Identifier.ValueText}",
        FieldDeclarationSyntax f => f.Declaration.Variables.FirstOrDefault()?.Identifier.ValueText ?? "field",
        EventDeclarationSyntax ev => $"event {ev.Identifier.ValueText}",
        EventFieldDeclarationSyntax ef => $"event {ef.Declaration.Variables.FirstOrDefault()?.Identifier.ValueText ?? "event"}",
        MethodDeclarationSyntax m => $"method {m.Identifier.ValueText}",
        PropertyDeclarationSyntax p => $"property {p.Identifier.ValueText}",
        ConstructorDeclarationSyntax c => $"constructor {c.Identifier.ValueText}",
        _ => member.Kind().ToString(),
    };

    private static BoundaryIssue Issue(string message, SyntaxNode node)
    {
        var (line, col) = StartPosition(node);
        return new BoundaryIssue(message, line, col);
    }

    private static BoundaryIssue Issue(string message, SyntaxToken token)
    {
        var (line, col) = StartPosition(token);
        return new BoundaryIssue(message, line, col);
    }

    private static (int Line, int Column) StartPosition(SyntaxNode node)
    {
        var span = node.GetLocation().GetLineSpan();
        return (span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1);
    }

    private static (int Line, int Column) StartPosition(SyntaxToken token)
    {
        var span = token.GetLocation().GetLineSpan();
        return (span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1);
    }

    private static string DisplayPath(string? filePath, string? projectDirectory)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return "<unnamed C# file>";
        if (!string.IsNullOrWhiteSpace(projectDirectory))
        {
            var rel = TrulicSources.RelativeToRoot(projectDirectory!, filePath!);
            if (rel is not null)
                return rel;
        }
        return filePath!;
    }
}
