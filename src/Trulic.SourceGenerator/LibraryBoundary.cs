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
        bool isValidHeader,
        string? headerProblem,
        int line,
        int column,
        ImmutableArray<BoundaryIssue> memberIssues)
    {
        Namespace = @namespace;
        Name = name;
        IsValidHeader = isValidHeader;
        HeaderProblem = headerProblem;
        Line = line;
        Column = column;
        MemberIssues = memberIssues;
    }

    public string Namespace { get; }
    public string Name { get; }
    public bool IsValidHeader { get; }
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
            || IsValidHeader != other.IsValidHeader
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
            hash = hash * 397 ^ (IsValidHeader ? 1 : 0);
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
        ImmutableArray<BoundaryIssue> fileIssues,
        ImmutableArray<DeclaredFunctionsClass> classes)
    {
        FilePath = filePath;
        SdkKind = sdkKind;
        FileIssues = fileIssues;
        Classes = classes;
    }

    public string FilePath { get; }
    public SdkInfrastructureKind SdkKind { get; }
    public ImmutableArray<BoundaryIssue> FileIssues { get; }
    public ImmutableArray<DeclaredFunctionsClass> Classes { get; }

    public bool Equals(CSharpFileSummary? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        if (!string.Equals(FilePath, other.FilePath, StringComparison.Ordinal)
            || SdkKind != other.SdkKind
            || FileIssues.Length != other.FileIssues.Length
            || Classes.Length != other.Classes.Length)
        {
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
            hash = hash * 397 ^ FileIssues.Length;
            hash = hash * 397 ^ Classes.Length;
            return hash;
        }
    }
}

internal sealed class CSharpInputSnapshot : IEquatable<CSharpInputSnapshot>
{
    public static readonly CSharpInputSnapshot Empty = new(ImmutableArray<CSharpFileSummary>.Empty);

    public CSharpInputSnapshot(ImmutableArray<CSharpFileSummary> files)
    {
        Files = files;
    }

    public ImmutableArray<CSharpFileSummary> Files { get; }

    public bool Equals(CSharpInputSnapshot? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        if (Files.Length != other.Files.Length) return false;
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
/// (ADR-0055, TRULIC4024, TRULIC4025). Shared by both the source generator and <c>trulic compile</c>.</summary>
internal static class LibraryBoundary
{
    public const string SentinelFileName = "TrulicGeneratorSentinel.g.cs";

    public static CSharpInputSnapshot Capture(Compilation compilation, CancellationToken cancellationToken)
    {
        var trees = compilation.SyntaxTrees;
        if (!trees.Any())
            return CSharpInputSnapshot.Empty;

        var builder = ImmutableArray.CreateBuilder<CSharpFileSummary>();
        foreach (var tree in trees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            builder.Add(Summarize(tree, cancellationToken));
        }
        return new CSharpInputSnapshot(builder.ToImmutable());
    }

    public static CSharpFileSummary Summarize(SyntaxTree tree, CancellationToken cancellationToken)
    {
        var root = tree.GetRoot(cancellationToken) as CompilationUnitSyntax;
        if (root is null)
        {
            return new CSharpFileSummary(
                tree.FilePath ?? string.Empty,
                SdkInfrastructureKind.None,
                ImmutableArray<BoundaryIssue>.Empty,
                ImmutableArray<DeclaredFunctionsClass>.Empty);
        }

        var sdkKind = ClassifySdkInfrastructure(root);
        var fileIssues = ImmutableArray.CreateBuilder<BoundaryIssue>();
        var classes = ImmutableArray.CreateBuilder<DeclaredFunctionsClass>();

        foreach (var ext in root.Externs)
            fileIssues.Add(Issue("'extern alias' directives are not allowed in an extern implementation file.", ext));

        foreach (var u in root.Usings)
        {
            if (!u.GlobalKeyword.IsKind(SyntaxKind.None))
                fileIssues.Add(Issue("'global using' directives are not allowed in an extern implementation file.", u));
        }

        foreach (var attr in root.AttributeLists)
            fileIssues.Add(Issue("Assembly and module attributes are not allowed in an extern implementation file.", attr));

        foreach (var member in root.Members)
            CollectMember(member, currentNamespace: null, fileIssues, classes);

        return new CSharpFileSummary(
            tree.FilePath ?? string.Empty,
            sdkKind,
            fileIssues.ToImmutable(),
            classes.ToImmutable());
    }

    public static IReadOnlyList<CompilerDiagnostic> ValidateLibraryInputs(
        CSharpInputSnapshot snapshot,
        string? intermediateOutputDir,
        IReadOnlyDictionary<string, IReadOnlyList<ExternImplTarget>> declaredImpls,
        string? projectDirectory = null)
    {
        if (snapshot.Files.IsDefaultOrEmpty)
            return Array.Empty<CompilerDiagnostic>();

        var diagnostics = new List<CompilerDiagnostic>();
        var canonicalIntermediate = string.IsNullOrWhiteSpace(intermediateOutputDir)
            ? null
            : ProjectFolders.CanonicalOrParent(intermediateOutputDir!);

        foreach (var file in snapshot.Files)
        {
            if (IsRequiredSdkInfrastructure(file, intermediateOutputDir, canonicalIntermediate))
                continue;

            var canonicalPath = string.IsNullOrWhiteSpace(file.FilePath)
                ? string.Empty
                : ProjectFolders.CanonicalOrParent(file.FilePath);

            if (canonicalPath.Length > 0 && declaredImpls.TryGetValue(canonicalPath, out var targets))
            {
                diagnostics.AddRange(ValidateExternImplSummary(file, targets));
                continue;
            }

            var display = DisplayPath(file.FilePath, projectDirectory);
            diagnostics.Add(UndeclaredHostSourceDiagnostic(file.FilePath, display));
        }

        return diagnostics;
    }

    public static IReadOnlyList<CompilerDiagnostic> ValidateExternImplTree(
        SyntaxTree tree,
        IReadOnlyList<ExternImplTarget> targets,
        CancellationToken cancellationToken)
    {
        var summary = Summarize(tree, cancellationToken);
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
            var matchesTarget = targets.Any(t =>
                string.Equals(t.EmitNamespace, cls.Namespace, StringComparison.Ordinal)
                && string.Equals(t.FunctionsClassName, cls.Name, StringComparison.Ordinal));

            if (!matchesTarget)
            {
                var expected = string.Join(", ", targets.Select(t => $"{t.EmitNamespace}.{t.FunctionsClassName}"));
                Add(
                    $"Unrelated declaration '{cls.Namespace}.{cls.Name}' is not allowed in an extern implementation file. " +
                    $"Only partial class {expected} may appear here.",
                    cls.Line,
                    cls.Column);
                continue;
            }

            if (!cls.IsValidHeader && cls.HeaderProblem is not null)
                Add(cls.HeaderProblem, cls.Line, cls.Column);

            foreach (var memberIssue in cls.MemberIssues)
                Add(memberIssue.Message, memberIssue.Line, memberIssue.Column);
        }

        return diagnostics;
    }

    private static bool IsRequiredSdkInfrastructure(
        CSharpFileSummary file,
        string? intermediateOutputDir,
        string? canonicalIntermediate)
    {
        if (file.SdkKind == SdkInfrastructureKind.None
            || string.IsNullOrWhiteSpace(file.FilePath)
            || string.IsNullOrWhiteSpace(intermediateOutputDir)
            || canonicalIntermediate is null)
        {
            return false;
        }

        var fileName = Path.GetFileName(file.FilePath);
        if (string.IsNullOrEmpty(fileName))
            return false;

        var expectedKind = ExpectedSdkKindForFileName(fileName);
        if (expectedKind != file.SdkKind)
            return false;

        var dir = Path.GetDirectoryName(file.FilePath);
        if (string.IsNullOrEmpty(dir))
            return false;

        if (!ProjectFolders.SamePath(dir!, intermediateOutputDir!))
            return false;

        var canonicalDir = ProjectFolders.CanonicalOrParent(dir!);
        if (!ProjectFolders.SamePath(canonicalDir, canonicalIntermediate))
            return false;

        // Also resolve links on the file itself so a symlink inside obj/ pointing outside obj/ is refused.
        var canonicalFile = ProjectFolders.CanonicalOrParent(file.FilePath);
        return ProjectFolders.IsAtOrBelow(canonicalIntermediate, canonicalFile)
            && !ProjectFolders.SamePath(canonicalIntermediate, canonicalFile);
    }

    private static SdkInfrastructureKind ExpectedSdkKindForFileName(string fileName)
    {
        if (fileName.Equals(SentinelFileName, StringComparison.OrdinalIgnoreCase))
            return SdkInfrastructureKind.TrulicSentinelOnly;
        if (fileName.EndsWith(".GlobalUsings.g.cs", StringComparison.OrdinalIgnoreCase))
            return SdkInfrastructureKind.GlobalUsingsOnly;
        if (fileName.EndsWith(".AssemblyAttributes.cs", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".AssemblyInfo.cs", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".SourceLink.g.cs", StringComparison.OrdinalIgnoreCase))
        {
            return SdkInfrastructureKind.AssemblyAttributesOnly;
        }
        return SdkInfrastructureKind.None;
    }

    private static SdkInfrastructureKind ClassifySdkInfrastructure(CompilationUnitSyntax root)
    {
        if (root.Externs.Count > 0)
            return SdkInfrastructureKind.None;

        if (root.Members.Count == 0)
        {
            if (root.AttributeLists.Count == 0)
            {
                if (root.Usings.Count > 0 && root.Usings.All(u => !u.GlobalKeyword.IsKind(SyntaxKind.None)))
                    return SdkInfrastructureKind.GlobalUsingsOnly;
                return SdkInfrastructureKind.None;
            }

            var allLocalUsings = root.Usings.All(u => u.GlobalKeyword.IsKind(SyntaxKind.None));
            var allAssemblyAttributes = root.AttributeLists.All(a =>
                a.Target is not null && a.Target.Identifier.IsKind(SyntaxKind.AssemblyKeyword));
            return allLocalUsings && allAssemblyAttributes
                ? SdkInfrastructureKind.AssemblyAttributesOnly
                : SdkInfrastructureKind.None;
        }

        if (root.Usings.Count == 0
            && root.AttributeLists.Count == 0
            && root.Members.Count == 1
            && IsExactTrulicSentinel(root.Members[0]))
        {
            return SdkInfrastructureKind.TrulicSentinelOnly;
        }

        return SdkInfrastructureKind.None;
    }

    private static bool IsExactTrulicSentinel(MemberDeclarationSyntax member)
    {
        if (member is not BaseNamespaceDeclarationSyntax ns
            || ns.Usings.Count > 0
            || ns.Externs.Count > 0
            || ns.Members.Count != 1
            || !string.Equals(ns.Name.ToString(), "Trulic.Generated", StringComparison.Ordinal))
        {
            return false;
        }

        if (ns.Members[0] is not ClassDeclarationSyntax cls
            || cls.AttributeLists.Count > 0
            || cls.BaseList is not null
            || cls.TypeParameterList is not null
            || cls.ParameterList is not null
            || cls.Members.Count != 1
            || !string.Equals(cls.Identifier.Text, "__TrulicGeneratorSentinel", StringComparison.Ordinal)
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
            && string.Equals(method.Identifier.Text, "__RequireGenerator", StringComparison.Ordinal)
            && string.Equals(method.ReturnType.ToString(), "int", StringComparison.Ordinal)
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
                foreach (var u in ns.Usings)
                {
                    if (!u.GlobalKeyword.IsKind(SyntaxKind.None))
                        fileIssues.Add(Issue("'global using' directives are not allowed in an extern implementation file.", u));
                }
                var fullNs = string.IsNullOrEmpty(currentNamespace)
                    ? ns.Name.ToString()
                    : currentNamespace + "." + ns.Name;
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
        var name = cls.Identifier.Text;
        var (line, column) = StartPosition(cls.Identifier);
        string? headerProblem = null;

        if (!cls.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword))
            || !cls.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)))
        {
            headerProblem = $"Extern implementation class '{@namespace}.{name}' must be declared 'public static partial class {name}'.";
        }
        else if (cls.Modifiers.Any(m =>
            m.IsKind(SyntaxKind.PrivateKeyword)
            || m.IsKind(SyntaxKind.InternalKeyword)
            || m.IsKind(SyntaxKind.ProtectedKeyword)
            || m.IsKind(SyntaxKind.FileKeyword)
            || m.IsKind(SyntaxKind.AbstractKeyword)
            || m.IsKind(SyntaxKind.SealedKeyword)
            || m.IsKind(SyntaxKind.NewKeyword)))
        {
            headerProblem = $"Extern implementation class '{@namespace}.{name}' has disallowed modifiers; declare it as 'public static partial class {name}'.";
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
        foreach (var member in cls.Members)
            InspectClassMember(member, memberIssues);

        return new DeclaredFunctionsClass(
            @namespace,
            name,
            headerProblem is null,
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
                        $"Extern implementation method '{method.Identifier.Text}' must be private; unrelated public or internal helpers are not allowed.",
                        method.Identifier));
                }
                else if (!method.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword)))
                {
                    issues.Add(Issue(
                        $"Extern implementation method '{method.Identifier.Text}' must be static.",
                        method.Identifier));
                }
                else if (method.Modifiers.Any(m => m.IsKind(SyntaxKind.ExternKeyword)))
                {
                    issues.Add(Issue(
                        $"Extern implementation method '{method.Identifier.Text}' must not use the C# 'extern' modifier.",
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
                else if (!field.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword) || m.IsKind(SyntaxKind.ConstKeyword)))
                {
                    issues.Add(Issue(
                        $"Extern implementation field '{DescribeDeclaration(field)}' must be static or const.",
                        field));
                }
                return;

            case PropertyDeclarationSyntax prop:
                if (HasNonPrivateVisibility(prop.Modifiers))
                {
                    issues.Add(Issue(
                        $"Extern implementation property '{prop.Identifier.Text}' must be private.",
                        prop.Identifier));
                }
                else if (!prop.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword)))
                {
                    issues.Add(Issue(
                        $"Extern implementation property '{prop.Identifier.Text}' must be static.",
                        prop.Identifier));
                }
                return;

            case EventDeclarationSyntax ev:
                if (HasNonPrivateVisibility(ev.Modifiers))
                {
                    issues.Add(Issue(
                        $"Extern implementation event '{ev.Identifier.Text}' must be private.",
                        ev.Identifier));
                }
                return;

            case EventFieldDeclarationSyntax evf:
                if (HasNonPrivateVisibility(evf.Modifiers))
                {
                    issues.Add(Issue(
                        $"Extern implementation event '{DescribeDeclaration(evf)}' must be private.",
                        evf));
                }
                return;

            case ConstructorDeclarationSyntax ctor when ctor.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword)):
                return;

            default:
                issues.Add(Issue(
                    $"Unrelated declaration '{DescribeDeclaration(member)}' is not allowed inside an extern implementation class.",
                    member));
                return;
        }
    }

    private static bool HasNonPrivateVisibility(SyntaxTokenList modifiers) =>
        modifiers.Any(m =>
            m.IsKind(SyntaxKind.PublicKeyword)
            || m.IsKind(SyntaxKind.InternalKeyword)
            || m.IsKind(SyntaxKind.ProtectedKeyword)
            || m.IsKind(SyntaxKind.FileKeyword));

    private static string DescribeDeclaration(MemberDeclarationSyntax member) => member switch
    {
        TypeDeclarationSyntax t => string.IsNullOrEmpty(t.Identifier.Text)
            ? t.Keyword.Text
            : $"{t.Keyword.Text} {t.Identifier.Text}",
        EnumDeclarationSyntax e => $"enum {e.Identifier.Text}",
        DelegateDeclarationSyntax d => $"delegate {d.Identifier.Text}",
        FieldDeclarationSyntax f => f.Declaration.Variables.FirstOrDefault()?.Identifier.Text ?? "field",
        EventFieldDeclarationSyntax ef => ef.Declaration.Variables.FirstOrDefault()?.Identifier.Text ?? "event",
        MethodDeclarationSyntax m => $"method {m.Identifier.Text}",
        PropertyDeclarationSyntax p => $"property {p.Identifier.Text}",
        ConstructorDeclarationSyntax c => $"constructor {c.Identifier.Text}",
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
