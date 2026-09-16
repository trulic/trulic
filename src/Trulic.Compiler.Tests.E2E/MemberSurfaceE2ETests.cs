using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

public class MemberSurfaceE2ETests
{
    [Theory]
    [InlineData(false, "example")]
    [InlineData(true, "example")]
    [InlineData(false, "variant")]
    [InlineData(true, "variant")]
    public void MappedBuiltInNameNonHostStaticValue_LocalAndImported_IsRejected(
        bool imported,
        string declarationKind)
    {
        var example = declarationKind == "example";
        var modules = BuiltInOwnerModules(
            imported,
            example
                ? """
                  shape String {
                    N: Integer
                    example TrulicOnly { N: 1 }
                  }
                  """
                : "union Uuid { TrulicOnly(N: Integer) }",
            example
                ? "pure Read(): Integer { return String.TrulicOnly.N; }"
                : "pure Read(): Uuid { return Uuid.TrulicOnly(1); }");

        var error = Assert.Single(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            diagnostic => diagnostic.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.UndeclaredMember);
        Assert.Contains("'TrulicOnly'", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void MappedBuiltInNameInstanceField_ParameterAndNested_LocalAndImported_IsRejected(
        bool imported,
        bool nested)
    {
        var modules = BuiltInInstanceOwnerModules(imported, nested);

        var error = Assert.Single(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            diagnostic => diagnostic.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.UndeclaredMember);
        Assert.Contains("'LocalDateTime'", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeclarationWhoseTypeTheEmitterOwns_LocalAndImported_Emits(
        bool imported)
    {
        var modules = BuiltInOwnerModules(
            imported,
            "shape Clock { Code: Integer }",
            """
            pure Read(z: Clock): Integer
              verify "reads" { (Clock { Code: 1 }) == 1 }
            { return z.Code; }
            """);

        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(diagnostic => diagnostic.Severity ==
                Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, errors.Select(error => $"  {error.Code}: {error.Message}")));
        AssertEmits(modules, "DeclaredClockOwner");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MappedBuiltInNameExampleCollision_LocalAndImported_IsRejected(bool imported)
    {
        var expression = imported
            ? "BuiltInTypes.String.Empty.N"
            : "String.Empty.N";
        var modules = BuiltInOwnerModules(
            imported,
            """
            shape String {
              N: Integer
              example Empty { N: 1 }
            }
            """,
            $$"""
            pure Read(): Integer
              verify "closed" { () == 1 }
            { return {{expression}}; }
            """);

        var error = Assert.Single(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            diagnostic => diagnostic.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.UndeclaredMember);
        Assert.Contains("'Empty'", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MappedBuiltInNameVariantCallCollision_LocalAndImported_IsRejected(bool imported)
    {
        var expression = imported
            ? "BuiltInTypes.Uuid.NewGuid(1)"
            : "Uuid.NewGuid(1)";
        var modules = BuiltInOwnerModules(
            imported,
            "union Uuid { NewGuid(N: Integer) }",
            $$"""
            pure Read(): Uuid { return {{expression}}; }
            """);

        var error = Assert.Single(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            diagnostic => diagnostic.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.UndeclaredMember);
        Assert.Contains("'NewGuid'", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("shape Zone {\n  N: Integer\n  example Utc { N: 1 }\n}", "Zone.Utc.N", false)]
    [InlineData("union DayOfWeek { Sunday }", "DayOfWeek.Sunday", false)]
    public void BuiltInNameOwnedByEmittedDeclaration_AnalyzesAndEmits(
        string declaration,
        string expression,
        bool imported)
    {
        var isZone = declaration.StartsWith("shape", StringComparison.Ordinal);
        var modules = BuiltInOwnerModules(
            imported,
            declaration,
            $$"""
            pure Read(): {{(isZone ? "Integer" : "DayOfWeek")}}
              verify "reads declaration" { () == {{expression}} }
            { return {{expression}}; }
            """);

        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(diagnostic => diagnostic.Severity ==
                Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, errors.Select(error => $"  {error.Code}: {error.Message}")));
        AssertEmits(modules, "BuiltInOwner");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeclarationRootedHostTail_LocalAndImported_IsRejected(bool imported)
    {
        var modules = DeclarationRootedModules(imported, """
            pure Read(): Integer
              verify "closed" { () == 0 }
            {
              return Event.Basic.At.LocalDateTime.Hour;
            }
            """);

        var analysis = SemanticAnalyzer.Analyze(modules);
        var error = Assert.Single(
            analysis.Diagnostics,
            diagnostic => diagnostic.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.UndeclaredMember);
        Assert.Contains("'LocalDateTime'", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeclarationRootedLegalPath_LocalAndImported_AnalyzesAndEmits(bool imported)
    {
        var modules = DeclarationRootedModules(imported, """
            pure Render(): String
              verify "renders" { () == "2026-01-01T00:00:00.0000000Z" }
            {
              return Event.Basic.At.text;
            }
            """);

        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.DoesNotContain(
            analysis.Diagnostics,
            diagnostic => diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        AssertEmits(modules, "DeclarationRooted");
    }

    [Theory]
    [InlineData("tag DayOfWeek", false)]
    [InlineData("trait DayOfWeek { Label: String }", false)]
    [InlineData("tag DayOfWeek", true)]
    [InlineData("trait DayOfWeek { Label: String }", true)]
    public void DateDayOfWeek_WithDeclarationNameCollision_AnalyzesAndEmits(
        string declaration,
        bool imported)
    {
        var owner = TrulicParser.Parse($$"""
            module Test.WeekdayOwner
            {{(imported ? "import Test.WeekdayOther" : declaration)}}
            pure IsSunday(d: Date): Boolean
              verify "a Sunday" { (Date("2026-02-01")) == true }
            {
              return d.DayOfWeek == DayOfWeek.Sunday;
            }
            """);
        var modules = new List<Trulic.Compiler.Ast.ModuleDecl> { owner };
        if (imported)
            modules.Add(TrulicParser.Parse($$"""
                module Test.WeekdayOther
                {{declaration}}
                """));

        var analysis = SemanticAnalyzer.Analyze(modules);
        var errors = analysis.Diagnostics
            .Where(diagnostic => diagnostic.Severity ==
                Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, errors.Select(error => $"  {error.Code}: {error.Message}")));

        var emitted = modules.SelectMany(module => CSharpEmitter.Emit(module, modules)).ToList();
        Assert.NotEmpty(emitted);
        var compilation = CSharpCompilation.Create(
            "WeekdayCollision_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var emitResult = compilation.Emit(peStream);
        Assert.True(emitResult.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                emitResult.Diagnostics
                    .Where(diagnostic => diagnostic.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(diagnostic => $"  {diagnostic.Location}: {diagnostic.GetMessage()}")));
    }

    [Fact]
    public void DeclaredFields_Intrinsics_AndUfcs_AnalyzeEmitAndExecute()
    {
        var module = TrulicParser.Parse("""
            module Test.MemberSurfaceLegal

            shape Item { Name: String }

            pure Normalize(s: String): String
              verify "normalizes" { ("ada") == "ADA" }
            { return s.toUpper(Locale.Invariant); }
            pure Read(item: Item): String
              verify "reads field" { (Item { Name: "ada" }) == "ADA" }
            { return item.Name.Normalize(); }
            pure Total(s: String): String
              verify "calls UFCS" { ("ada") == "ADA" }
            {
              return Read(Item { Name: s });
            }
            """);

        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(diagnostic => diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, errors.Select(error => $"  {error.Code}: {error.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);
        var compilation = CSharpCompilation.Create(
            "MemberSurface_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var emitResult = compilation.Emit(peStream);
        Assert.True(emitResult.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                emitResult.Diagnostics
                    .Where(diagnostic => diagnostic.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(diagnostic => $"  {diagnostic.Location}: {diagnostic.GetMessage()}")));

        var assembly = Assembly.Load(peStream.ToArray());
        var functions = assembly.GetType(
            "Test.MemberSurfaceLegal.MemberSurfaceLegalFunctions");
        var total = functions?.GetMethod("Total", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(total);
        Assert.Equal("ADA", total!.Invoke(null, ["ada"]));
    }

    private static List<Trulic.Compiler.Ast.ModuleDecl> DeclarationRootedModules(
        bool imported,
        string function)
    {
        const string declaration = """
            shape Event {
              At: Instant
              example Basic { At: "2026-01-01T00:00:00Z" }
            }
            """;
        var owner = TrulicParser.Parse($$"""
            module Test.DeclarationRooted
            {{(imported ? "import Test.DeclarationRootedTypes" : declaration)}}
            {{function}}
            """);
        var modules = new List<Trulic.Compiler.Ast.ModuleDecl> { owner };
        if (imported)
            modules.Add(TrulicParser.Parse($$"""
                module Test.DeclarationRootedTypes
                {{declaration}}
                """));
        return modules;
    }

    private static List<Trulic.Compiler.Ast.ModuleDecl> BuiltInOwnerModules(
        bool imported,
        string declaration,
        string function)
    {
        var owner = TrulicParser.Parse($$"""
            module Test.BuiltInOwner
            {{(imported ? "import Test.BuiltInTypes" : declaration)}}
            {{function}}
            """);
        var modules = new List<Trulic.Compiler.Ast.ModuleDecl> { owner };
        if (imported)
            modules.Add(TrulicParser.Parse($$"""
                module Test.BuiltInTypes
                {{declaration}}
                """));
        return modules;
    }

    private static List<Trulic.Compiler.Ast.ModuleDecl> BuiltInInstanceOwnerModules(
        bool imported,
        bool nested)
    {
        const string declaration = """
            shape HostLocal { Hour: Integer }
            shape Instant { LocalDateTime: HostLocal }
            """;
        var function = nested
            ? """
              shape Envelope { Moment: Instant }
              pure Read(e: Envelope): Integer { return e.Moment.LocalDateTime.Hour; }
              """
            : "pure Read(i: Instant): Integer { return i.LocalDateTime.Hour; }";
        return BuiltInOwnerModules(imported, declaration, function);
    }

    private static void AssertEmits(
        IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> modules,
        string assemblyPrefix)
    {
        var emitted = modules.SelectMany(module => CSharpEmitter.Emit(module, modules)).ToList();
        Assert.NotEmpty(emitted);
        var compilation = CSharpCompilation.Create(
            assemblyPrefix + "_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var emitResult = compilation.Emit(peStream);
        Assert.True(emitResult.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                emitResult.Diagnostics
                    .Where(diagnostic => diagnostic.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(diagnostic => $"  {diagnostic.Location}: {diagnostic.GetMessage()}")));
    }
}
