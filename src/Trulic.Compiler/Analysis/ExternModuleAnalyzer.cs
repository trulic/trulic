using System.Collections.Generic;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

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

        if (!module.IsExtern && module.ImplPaths.Count > 0)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ImplClauseOnNonExternModule,
                $"module '{moduleName}' has an 'impl' clause but is not an 'extern module'. " +
                "The 'impl' clause binds an extern module to its host C# implementation; " +
                "remove it, or declare the module 'extern module'.",
                DiagnosticSeverity.Error,
                module.Location));
        }

        if (module.IsExtern)
        {
            foreach (var decl in module.Declarations)
            {
                switch (decl)
                {
                    case FunctionDeclarationSyntax fn when fn.FunctionKind == FunctionKind.Extern:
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
                        if (fn.Checks.Count > 0
                            && fn.ReturnType is not { Name: "Result", TypeArgs.Count: 2 })
                        {
                            diagnostics.Add(new Diagnostic(
                                DiagnosticCodes.ExternCheckRequiresResultReturn,
                                $"extern '{fnName}' has 'check' clauses but no 'Result<T, E>' return type: a check rejects into the " +
                                "extern's declared error type, which only exists on the Result form. Declare the return as " +
                                "'Result<T, E>' with the error type the checks reject into.",
                                DiagnosticSeverity.Error,
                                fn.Checks[0].Location));
                        }
                        if (fn.Visibility == Visibility.Public && fn.VerifyBlocks.Count == 0)
                        {
                            diagnostics.Add(new Diagnostic(
                                DiagnosticCodes.ExternMissingTestVectors,
                                $"public extern '{fnName}' has no 'verify' test vectors: its bundled implementation ships unconstrained. " +
                                "Add a 'verify' block with known-answer vectors (escalate to an error via trulic.json if required).",
                                DiagnosticSeverity.Warning,
                                fn.Location));
                        }
                        // A blank reason records nothing, so it is no reason.
                        if (fn.Visibility == Visibility.Public && string.IsNullOrWhiteSpace(fn.Because))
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
                        break;
                    case ErrorDeclarationSyntax:
                    case UnionDeclarationSyntax:
                    case EnumDeclarationSyntax:
                        break;
                    case FunctionDeclarationSyntax fn:
                        diagnostics.Add(NonExternMember(
                            fn.Name ?? "",
                            fn.FunctionKind == FunctionKind.Pure ? "pure" : "contextual",
                            "function",
                            fn.Location));
                        break;
                    case ShapeDeclarationSyntax shape:
                        diagnostics.Add(NonExternMember(shape.Name ?? "", "shape", "declaration", shape.Location));
                        break;
                    case EntityDeclarationSyntax entity:
                        diagnostics.Add(NonExternMember(entity.Name ?? "", "entity", "declaration", entity.Location));
                        break;
                    case TraitDeclarationSyntax trait:
                        diagnostics.Add(NonExternMember(trait.Name ?? "", "trait", "declaration", trait.Location));
                        break;
                    case TypeAliasDeclarationSyntax alias:
                        diagnostics.Add(NonExternMember(alias.Name ?? "", "type alias", "declaration", alias.Location));
                        break;
                    case TagDeclarationSyntax tag:
                        diagnostics.Add(NonExternMember(tag.Name ?? "", "tag", "declaration", tag.Location));
                        break;
                    case ConstDeclarationSyntax constant:
                        diagnostics.Add(NonExternMember(constant.Name ?? "", "constant", "declaration", constant.Location));
                        break;
                    case ProjectionDeclarationSyntax projection:
                        diagnostics.Add(NonExternMember(projection.Name ?? "", "projection", "declaration", projection.Location));
                        break;
                }
            }
        }
        else
        {
            foreach (var decl in module.Declarations)
            {
                if (decl is not FunctionDeclarationSyntax fn) continue;
                var fnName = fn.Name ?? "";

                if (fn.FunctionKind == FunctionKind.Extern)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.ExternOutsideExternModule,
                        $"'extern' declaration '{fnName}' is only allowed in an 'extern module'. " +
                        "To use host primitives, import an extern module from the stdlib or a trusted library; " +
                        "do not declare new externs in application code.",
                        DiagnosticSeverity.Error,
                        fn.Location));
                }
                else if (fn.ReturnType is { Name: "Result" })
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.ResultReturnOnNonExtern,
                        $"function '{fnName}' declares a 'Result<...>' return type, which is reserved for extern declarations. " +
                        "Express failure with a 'rejects' clause instead; the compiler wraps the return in Result automatically.",
                        DiagnosticSeverity.Error,
                        fn.Location));
                }
            }
        }

        return diagnostics;
    }

    private static Diagnostic NonExternMember(string name, string kindLabel, string noun, SourceLocation location) =>
        new(
            DiagnosticCodes.ExternModuleHasNonExternMember,
            $"'extern module' may contain only extern declarations, error types, and unions; " +
            $"'{name}' is a {kindLabel} {noun}.",
            DiagnosticSeverity.Error,
            location);
}
