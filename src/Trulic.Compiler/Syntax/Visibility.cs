using Trulic.Compiler.Syntax.Views;
using Policy = Trulic.Compiler.Analysis.VisibilityPolicy;

namespace Trulic.Compiler.Syntax;

public enum Visibility
{
    Public,

    Internal,

    Private,
}

public static class VisibilityRules
{
    public static bool IsImportable(this Visibility visibility) => Policy.VisibilityPolicyFunctions.IsImportable(ToPolicy(visibility));

    public static bool IsImportable(DeclarationSyntax declaration) =>
        Of(declaration)?.IsImportable() ?? true;

    public static bool EmitsPublic(this Visibility visibility) => Policy.VisibilityPolicyFunctions.EmitsPublic(ToPolicy(visibility));

    public static string CSharpAccessibility(this Visibility visibility) =>
        Policy.VisibilityPolicyFunctions.CSharpAccessibility(ToPolicy(visibility));

    public static string DocName(this Visibility visibility) =>
        Policy.VisibilityPolicyFunctions.DocName(ToPolicy(visibility));

    private static Policy.DeclarationVisibility ToPolicy(Visibility visibility) => visibility switch
    {
        Visibility.Public => Policy.DeclarationVisibility.Public,
        Visibility.Internal => Policy.DeclarationVisibility.Internal,
        Visibility.Private => Policy.DeclarationVisibility.Private,
        _ => throw new System.ArgumentOutOfRangeException(nameof(visibility), visibility, null),
    };

    public static Visibility? Of(DeclarationSyntax declaration) => declaration switch
    {
        FunctionDeclarationSyntax f => f.Visibility,
        TypeAliasDeclarationSyntax t => t.Visibility,
        ShapeDeclarationSyntax s => s.Visibility,
        EntityDeclarationSyntax e => e.Visibility,
        UnionDeclarationSyntax u => u.Visibility,
        EnumDeclarationSyntax en => en.Visibility,
        ErrorDeclarationSyntax er => er.Visibility,
        TraitDeclarationSyntax tr => tr.Visibility,
        _ => null,
    };
}
