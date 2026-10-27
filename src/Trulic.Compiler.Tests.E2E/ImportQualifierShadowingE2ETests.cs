using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The over-stripping guard for #593. A dotted name is a <b>member path</b>
/// exactly when its head is a value, and the segments alone do not say which:
/// <c>Contact.Email.length</c> over a field named <c>Contact</c> reads
/// identically to the same text under <c>import Probe.Contact</c>. Stripping
/// the wrong one re-binds the reference — sometimes to something that still
/// compiles, which is strictly worse than the <c>CS0103</c> #593 set out to
/// fix. The strip therefore asks <c>Binding.BoundNames</c> and declines when the
/// head is a name the module binds.
/// <para>
/// Each case is pinned three ways, because compiling is not enough: the
/// emitted text must keep the whole path (a mis-strip is visible even when it
/// compiles), the code must build, and the emitted validator must still be
/// <b>data-dependent</b> — a constant-folded invariant would answer the same
/// for every instance.
/// </para>
/// </summary>
public class ImportQualifierShadowingE2ETests
{
    private const string ContactSource = """
        module Probe.Contact

        shape Email {
          Value: String
        }
        """;

    private const string CfgSource = """
        module Probe.Cfg

        shape Mode {
          M: Integer
        }
        """;

    /// <summary>
    /// Every head here collides with an import spelling: <c>Contact</c> and
    /// <c>Cfg</c> are the short names of the two imported modules, and
    /// <c>Email</c> / <c>Mode</c> are types those modules export — so the
    /// membership check alone would strip all three. The function's parameter
    /// is <c>contact</c>: a value name starts lowercase (#1241, D16), so only a
    /// field can still spell a qualifier, and the function is the control.
    /// </summary>
    private const string AppSource = """
        module Probe.App

        import Probe.Contact
        import Probe.Cfg

        error AppError {
          Blank
          Bad
        }

        shape ContactInfo {
          Email: String
        }

        shape Inner {
          M: Integer
        }

        shape Mid {
          Mode: Inner
        }

        shape Person {
          Contact: ContactInfo

          check Contact.Email.length > 0 rejects AppError.Blank
        }

        shape Doc {
          Cfg: Mid

          check Cfg.Mode.M == 7 rejects AppError.Bad
        }

        pure Reach(contact: ContactInfo): Integer
          verify "reads through the parameter" {
            (ContactInfo { Email: "abcd" }) is 4
          }
        {
          return contact.Email.length;
        }
        """;

    [Fact]
    public void ShadowedQualifier_KeepsTheWholePath_InEmittedText()
    {
        var emitted = EmitAll();

        AssertEmits(emitted, "Person.g.cs", "TrulicString.Length(Contact.Email)");
        AssertEmits(emitted, "Doc.g.cs", "(global::Trulic.Runtime.TrulicEquality.AreEqual<long>(Cfg.Mode.M, 7))");
        AssertEmits(emitted, "AppFunctions.g.cs", "TrulicString.Length(contact.Email)");
    }

    [Fact]
    public void ShadowedQualifier_EmittedCode_Compiles()
    {
        var emitted = EmitAll();
        var compilation = CSharpCompilation.Create(
            "Shadowed_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            RoslynReferences.NrtStrictOptions);

        RoslynCompilationAssert.NoErrors(
            compilation, emitted,
            "A member path whose head collides with an import qualifier emitted invalid C#");
    }

    /// <summary>
    /// The silent case. A mis-stripped path can bind to a static member and
    /// still compile, turning a data-dependent invariant into a constant. Both
    /// validators must therefore answer differently for different instances,
    /// and the function must read through its parameter.
    /// </summary>
    [Fact]
    public void ShadowedQualifier_ValidatorStaysDataDependent()
    {
        var assembly = CompileToAssembly();

        var person = assembly.GetType("Probe.App.Person");
        var contactInfo = assembly.GetType("Probe.App.ContactInfo");
        var doc = assembly.GetType("Probe.App.Doc");
        var mid = assembly.GetType("Probe.App.Mid");
        var inner = assembly.GetType("Probe.App.Inner");
        Assert.NotNull(person);
        Assert.NotNull(contactInfo);
        Assert.NotNull(doc);
        Assert.NotNull(mid);
        Assert.NotNull(inner);

        var personValidate = person!.GetMethod("Validate", BindingFlags.Public | BindingFlags.Instance);
        var docValidate = doc!.GetMethod("Validate", BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(personValidate);
        Assert.NotNull(docValidate);

        object Contact(string email) => Activator.CreateInstance(contactInfo!, email)!;
        object Mid(long m) => Activator.CreateInstance(mid!, Activator.CreateInstance(inner!, m)!)!;
        int Errors(MethodInfo validate, object subject) =>
            ((System.Collections.IEnumerable)validate.Invoke(subject, [])!).Cast<object>().Count();

        Assert.Equal(0, Errors(personValidate!, Activator.CreateInstance(person, Contact("a@b.c"))!));
        Assert.Equal(1, Errors(personValidate!, Activator.CreateInstance(person, Contact(""))!));

        Assert.Equal(0, Errors(docValidate!, Activator.CreateInstance(doc, Mid(7))!));
        Assert.Equal(1, Errors(docValidate!, Activator.CreateInstance(doc, Mid(8))!));

        var reach = assembly.GetType("Probe.App.AppFunctions")!
            .GetMethod("Reach", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(reach);
        Assert.Equal(4L, (long)reach!.Invoke(null, [Contact("abcd")])!);
        Assert.Equal(2L, (long)reach.Invoke(null, [Contact("ab")])!);
    }

    // -----------------------------------------------------------------------

    private static void AssertEmits(
        IReadOnlyList<(string HintName, string SourceText)> emitted, string hint, string expected)
    {
        var file = emitted.FirstOrDefault(e => e.HintName == hint);
        Assert.True(file.SourceText is not null, $"No emitted file named '{hint}'.");
        Assert.True(file.SourceText.Contains(expected, StringComparison.Ordinal),
            $"Expected '{expected}' in {hint}:\n{file.SourceText}");
    }

    private static List<(string HintName, string SourceText)> EmitAll()
    {
        IReadOnlyList<ModuleDecl> modules =
        [
            TrulicParser.Parse(ContactSource),
            TrulicParser.Parse(CfgSource),
            TrulicParser.Parse(AppSource),
        ];

        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Analysis reported errors on code that must stay legal:\n" + string.Join(
                Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = new List<(string HintName, string SourceText)>();
        foreach (var module in modules)
        {
            emitted.AddRange(CSharpEmitter.Emit(module, modules));
            emitted.AddRange(ManifestEmitter.Emit(module, modules));
        }
        Assert.NotEmpty(emitted);
        return emitted;
    }

    private static Assembly CompileToAssembly()
    {
        var emitted = EmitAll();
        var compilation = CSharpCompilation.Create(
            "ShadowedExec_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        Assert.True(result.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                result.Diagnostics
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));

        return Assembly.Load(peStream.ToArray());
    }
}
