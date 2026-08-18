using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E.InvariantSweep;

/// <summary>
/// Drives the switch in <c>VariantDomains.DeclaredTypeNames</c> through its
/// public route — import binding — rather than reading it by name. The switch
/// is what decides which declaration kinds bind a name in the TYPE namespace,
/// so a name a second module can resolve as <c>Lib.Name</c> is a name the
/// switch yielded.
/// </summary>
internal static class DeclarationKindCorrespondence
{
    /// <summary>
    /// Whether the type-name switch yields <paramref name="declaredName"/> for
    /// a module whose only declaration is <paramref name="declaration"/>.
    /// </summary>
    public static bool BindsAsTypeName(string declaration, string declaredName)
    {
        var library = TrulicParser.Parse($"module Sweep.Lib\n\n{declaration}\n");
        var consumer = TrulicParser.Parse("module Sweep.App\n\nimport Sweep.Lib\n");
        var bindings = ImportBindings.For(
            consumer,
            new Dictionary<string, ModuleDecl>(StringComparer.Ordinal) { ["Sweep.Lib"] = library });
        return bindings.Bind("Lib", declaredName) is not null;
    }

    /// <summary>
    /// AST declaration types the type-name switch must NOT yield, each with the
    /// reason. A probe is given where the kind can stand alone in a module, so
    /// the claim is measured rather than asserted; the rest carry a structural
    /// reason, because they are not module-level declarations at all.
    /// </summary>
    public static IReadOnlyDictionary<Type, (string Reason, string? Probe, string? Name)> NotTypeDeclaring { get; } =
        new Dictionary<Type, (string, string?, string?)>
        {
            [typeof(ModuleDecl)] = ("the module holding the declarations, not one of them", null, null),
            [typeof(ImportDecl)] = ("binds names another module declares, never one of its own", null, null),
            [typeof(FieldDecl)] = ("a member of a declaration, not a declaration", null, null),
            [typeof(ParamDecl)] = ("a member of a function signature, not a declaration", null, null),
            [typeof(FunctionDecl)] = (
                "binds in the FUNCTION namespace",
                "pure Named(): Integer\n  verify \"smoke\" {\n    () == 1\n  }\n{\n  return 1;\n}",
                "Named"),
            [typeof(ProjectionDecl)] = (
                "names a read model whose state shape is declared separately",
                "union Event {\n  Started\n}\n\nprojection Named handles Event {\n  init {\n    Count: 0,\n  }\n\n  when Started(e) {\n    return state;\n  }\n}",
                "Named"),
        };
}
