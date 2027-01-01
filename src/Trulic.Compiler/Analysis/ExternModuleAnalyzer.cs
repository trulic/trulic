using System.Collections.Generic;
using Trulic.Compiler.Analysis.ExternPolicy;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using Trulic.Runtime;

namespace Trulic.Compiler.Analysis;

public static class ExternModuleAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ParsedModule module) =>
        module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax
            ? Analyze(syntax)
            : [];

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleSyntax module)
    {
        var diagnostics = new List<Diagnostic>();
        var moduleName = module.Name ?? "";

        if (ExternPolicyFunctions.MisplacedImplementation(module.IsExtern, module.ImplPaths.Count > 0))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ImplClauseOnNonExternModule,
                $"module '{moduleName}' has an 'impl' clause but is not an 'extern module'. " +
                "The 'impl' clause binds an extern module to its host C# implementation; " +
                "remove it, or declare the module 'extern module'.",
                DiagnosticSeverity.Error,
                module.Location));
        }

        foreach (var decl in module.Declarations)
        {
            if (!module.IsExtern && decl is not FunctionDeclarationSyntax) continue;
            var kind = decl switch
            {
                FunctionDeclarationSyntax { FunctionKind: FunctionKind.Extern } => "extern",
                FunctionDeclarationSyntax { FunctionKind: FunctionKind.Pure } => "pure",
                FunctionDeclarationSyntax => "contextual",
                ErrorDeclarationSyntax => "error",
                UnionDeclarationSyntax => "union",
                EnumDeclarationSyntax => "enum",
                ShapeDeclarationSyntax => "shape",
                EntityDeclarationSyntax => "entity",
                TraitDeclarationSyntax => "trait",
                TypeAliasDeclarationSyntax => "type alias",
                TagDeclarationSyntax => "tag",
                ConstDeclarationSyntax => "constant",
                ProjectionDeclarationSyntax => "projection",
                _ => null,
            };
            if (kind is null) continue;
            switch (ExternPolicyFunctions.PlacementOf(module.IsExtern, kind,
                        decl is FunctionDeclarationSyntax { ReturnType.Name: "Result" }))
            {
                case Placement.InspectExtern:
                    Inspect((FunctionDeclarationSyntax)decl, diagnostics);
                    break;
                case Placement.NonExternMember:
                    diagnostics.Add(NonExternMember(decl.Name ?? "", kind,
                        decl is FunctionDeclarationSyntax ? "function" : "declaration", decl.Location));
                    break;
                case Placement.OutsideExtern:
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.ExternOutsideExternModule,
                        $"'extern' declaration '{decl.Name}' is only allowed in an 'extern module'. " +
                        "To use host primitives, import an extern module from the stdlib or a trusted library; " +
                        "do not declare new externs in application code.",
                        DiagnosticSeverity.Error,
                        decl.Location));
                    break;
                case Placement.ReservedReturn:
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.ResultReturnOnNonExtern,
                        $"function '{decl.Name}' declares a 'Result<...>' return type, which is reserved for extern declarations. " +
                        "Express failure with a 'rejects' clause instead; the compiler wraps the return in Result automatically.",
                        DiagnosticSeverity.Error,
                        decl.Location));
                    break;
            }
        }
        return diagnostics;
    }

    private static void Inspect(FunctionDeclarationSyntax fn, List<Diagnostic> diagnostics)
    {
        var fnName = fn.Name ?? "";
        foreach (var claim in fn.ForallBlocks)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ForallClaimOnExtern,
                $"extern '{fnName}' cannot carry a 'verify … forall' claim ('{claim.Name ?? ""}'): an extern's body is " +
                "opaque to Z3 and to the sampler, so the claim can never be answered. Use 'verify' rows, which " +
                "execute against the bundled implementation.",
                DiagnosticSeverity.Error,
                claim.Location));
        }
        var issues = ExternPolicyFunctions.Inspect(fn.Checks.Count > 0,
            fn.ReturnType is { Name: "Result", TypeArgs.Count: 2 }, fn.Visibility == Visibility.Public,
            fn.VerifyBlocks.Count > 0, fn.Because is { } reason ? Option.Some(reason) : Option.None<string>());
        if (issues.InvalidChecks)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ExternCheckRequiresResultReturn,
                $"extern '{fnName}' has 'check' clauses but no 'Result<T, E>' return type: a check rejects into the " +
                "extern's declared error type, which only exists on the Result form. Declare the return as " +
                "'Result<T, E>' with the error type the checks reject into.",
                DiagnosticSeverity.Error,
                fn.Checks[0].Location));
        }
        if (issues.MissingVectors)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ExternMissingTestVectors,
                $"public extern '{fnName}' has no 'verify' test vectors: its bundled implementation ships unconstrained. " +
                "Add a 'verify' block with known-answer vectors (escalate to an error via trulic.json if required).",
                DiagnosticSeverity.Warning,
                fn.Location));
        }
        if (issues.MissingReason)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ExternMissingJustification,
                (fn.Because is null
                    ? $"public extern '{fnName}' has no 'because' clause: "
                    : $"public extern '{fnName}' has an empty 'because' clause: ")
                + "nothing records what the domain relies on in its host implementation, or why that is believed. "
                + (fn.Because is null ? "Add 'because \"…\"' after the signature " : "Write the reason in 'because \"…\"' ")
                + "(escalate to an error, or silence it, via trulic.json).",
                DiagnosticSeverity.Warning,
                fn.Location));
        }
    }

    private static Diagnostic NonExternMember(string name, string kindLabel, string noun, SourceLocation location) =>
        new(
            DiagnosticCodes.ExternModuleHasNonExternMember,
            $"'extern module' may contain only extern declarations, error types, and unions; " +
            $"'{name}' is a {kindLabel} {noun}.",
            DiagnosticSeverity.Error,
            location);
}
