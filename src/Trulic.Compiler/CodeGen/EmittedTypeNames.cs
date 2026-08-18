using System.Collections.Generic;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Single source of truth for the names of the top-level C# types the
/// emitters synthesize from Trulic declarations. Both the emitters and the
/// cross-module collision analyzer (TRULIC2045,
/// <c>Analysis.EmitNamespaceCollisionAnalyzer</c>) consume these helpers, so
/// the "what lands in C#" naming rules cannot drift between emission and
/// collision detection.
/// </summary>
public static class EmittedTypeNames
{
    /// <summary>A trait emits as an interface: <c>Billable</c> → <c>IBillable</c>.</summary>
    public static string ForTrait(string traitName) => "I" + traitName;

    /// <summary>
    /// A projection emits as <c>{Name}Projection</c> — suffixed so it can
    /// share a name with its state shape by convention.
    /// </summary>
    public static string ForProjection(string projectionName) => projectionName + "Projection";

    /// <summary>A tag emits as an attribute class: <c>PII</c> → <c>PIIAttribute</c>.</summary>
    public static string ForTag(string tagName) => tagName + "Attribute";

    /// <summary>
    /// The per-module helper class hosting the untyped-input coercion routines
    /// the generated boundary parsers (#269/#270) call. Emitted once per module
    /// that has any parseable type. The parsers themselves are emitted as
    /// <c>static</c> members on each type.
    /// </summary>
    public const string ParseSupportClass = "__TrulicParseSupport";

    /// <summary>
    /// A shape/entity transitions block emits as a static
    /// <c>{Name}Transitions</c> class alongside the shape/entity record.
    /// </summary>
    public static string ForTransitions(string declName) => declName + "Transitions";

    /// <summary>
    /// A module's functions emit into a static <c>{ShortName}Functions</c>
    /// class, where the short name is the module path's last segment.
    /// </summary>
    public static string FunctionsClass(string moduleName) =>
        moduleName.Split('.')[^1] + "Functions";

    /// <summary>
    /// The input-binding facade class accompanying a functions class:
    /// <c>{FunctionsClassName}Facade</c>. Emitted only when the module has a
    /// non-extern function with a typed-alias parameter.
    /// </summary>
    public static string FacadeClass(string functionsClassName) =>
        functionsClassName + "Facade";

    /// <summary>The per-module verification manifest class (ADR-0002).</summary>
    public const string ManifestClass = "__TrulicVerificationManifest";

    /// <summary>
    /// The sub-namespace (under the module's emit namespace) the verification
    /// manifest lands in.
    /// </summary>
    public const string ManifestSubNamespace = "Verification";

    /// <summary>
    /// The C# type name a declaration lands under, or null when it lands under
    /// none. A TRAIT and a TAG land under a DIFFERENT name from the one they
    /// declare. <c>trait Zone</c> emits <c>IZone</c>. So nothing in the module
    /// answers to the C# name <c>Zone</c>. A bare <c>Zone</c> there still
    /// reaches <c>Trulic.Runtime.Zone</c> through the emitted <c>using</c>.
    /// <para>
    /// A declaration kind this switch does not name answers null. A consumer
    /// asking "does this declaration take the C# name" then gets NO. That is
    /// the loud direction: the built-in gate stays on rather than switching
    /// off.
    /// </para>
    /// </summary>
    internal static string? ForDeclaration(Ast.AstNode declaration) => declaration switch
    {
        Ast.ShapeDecl s => s.Name,
        Ast.EntityDecl e => e.Name,
        Ast.UnionDecl u => u.Name,
        Ast.ErrorDecl er => er.Name,
        Ast.TypeAliasDecl a => a.Name,
        Ast.TraitDecl t => ForTrait(t.Name),
        Ast.TagDecl g => ForTag(g.Name),
        Ast.ProjectionDecl p => ForProjection(p.Name),
        _ => null,
    };

    /// <summary>
    /// Every declaration of <paramref name="module"/> that lands in C# under a
    /// name another module can write in a type position — the union / error /
    /// shape / entity / alias / trait declarations, plus a projection, whose
    /// state record carries the projection's own name.
    /// <para>
    /// Functions are excluded: a qualified call resolves upstream, through
    /// <c>UfcsRewriter</c>, against the imported module's functions class.
    /// </para>
    /// <para>
    /// This reads declaration NAMES, never variants — it answers "what type
    /// names does this module export", not "what variants does this union
    /// have", which is <c>VariantDomains</c>' question (#613).
    /// </para>
    /// </summary>
    internal static IEnumerable<string> DeclaredIn(Ast.ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case Ast.TypeAliasDecl t: yield return t.Name; break;
                case Ast.TraitDecl tr: yield return tr.Name; break;
                case Ast.UnionDecl u: yield return u.Name; break;
                case Ast.ErrorDecl e: yield return e.Name; break;
                case Ast.ShapeDecl s: yield return s.Name; break;
                case Ast.EntityDecl en: yield return en.Name; break;
                case Ast.ProjectionDecl p: yield return p.Name; break;
            }
        }
    }
}
