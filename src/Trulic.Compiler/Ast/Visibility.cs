using Policy = Trulic.Compiler.Analysis.VisibilityPolicy;

namespace Trulic.Compiler.Ast;

/// <summary>
/// Who can reach a declaration (#1247, ADR-0005). Two questions follow from
/// it: whether another module may import it (<see cref="VisibilityRules.IsImportable(Visibility)"/>),
/// and whether the host can call or name its emitted C#
/// (<see cref="VisibilityRules.EmitsPublic"/>).
/// </summary>
public enum Visibility
{
    /// <summary>The default: other modules import it, and the host calls or
    /// names it. Also a <c>public extern</c>.</summary>
    Public,

    /// <summary>A bare <c>extern</c>: other modules of the library import it,
    /// and the host does not call it.</summary>
    Internal,

    /// <summary>Written <c>private</c>: only its own module reaches it, and
    /// the host does not call or name it.</summary>
    Private,
}

/// <summary>The rules each <see cref="Visibility"/> value states.</summary>
public static class VisibilityRules
{
    /// <summary>True when a module other than the declaring one may import
    /// the declaration.</summary>
    public static bool IsImportable(this Visibility visibility) => Policy.VisibilityPolicyFunctions.IsImportable(ToPolicy(visibility));

    /// <summary>True when a module other than the declaring one may import
    /// <paramref name="declaration"/>. A declaration kind with no visibility
    /// modifier is importable.</summary>
    public static bool IsImportable(AstNode declaration) =>
        Of(declaration)?.IsImportable() ?? true;

    /// <summary>True when the emitted C# is <c>public</c>; otherwise it is
    /// <c>internal</c>.</summary>
    public static bool EmitsPublic(this Visibility visibility) => Policy.VisibilityPolicyFunctions.EmitsPublic(ToPolicy(visibility));

    /// <summary>The C# accessibility keyword the declaration emits with.</summary>
    public static string CSharpAccessibility(this Visibility visibility) =>
        Policy.VisibilityPolicyFunctions.CSharpAccessibility(ToPolicy(visibility));

    /// <summary>The word the documentation artifact and the pages use:
    /// <c>public</c>, <c>internal</c> or <c>private</c>.</summary>
    public static string DocName(this Visibility visibility) =>
        Policy.VisibilityPolicyFunctions.DocName(ToPolicy(visibility));

    private static Policy.DeclarationVisibility ToPolicy(Visibility visibility) => visibility switch
    {
        Visibility.Public => Policy.DeclarationVisibility.Public,
        Visibility.Internal => Policy.DeclarationVisibility.Internal,
        Visibility.Private => Policy.DeclarationVisibility.Private,
        _ => throw new System.ArgumentOutOfRangeException(nameof(visibility), visibility, null),
    };

    /// <summary>The visibility of a top-level declaration, or null for a
    /// node that carries none (a tag, a projection).</summary>
    public static Visibility? Of(AstNode declaration) => declaration switch
    {
        FunctionDecl f => f.Visibility,
        TypeAliasDecl t => t.Visibility,
        ShapeDecl s => s.Visibility,
        EntityDecl e => e.Visibility,
        UnionDecl u => u.Visibility,
        EnumDecl en => en.Visibility,
        ErrorDecl er => er.Visibility,
        TraitDecl tr => tr.Visibility,
        _ => null,
    };
}
