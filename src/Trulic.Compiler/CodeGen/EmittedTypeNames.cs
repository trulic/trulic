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
    /// A constrained alias / shape / entity / union emits an accumulating
    /// boundary parser as a static <c>{Name}Parser</c> class exposing
    /// <c>Parse</c> / <c>ParseDraft</c> (#269, #270).
    /// </summary>
    public static string ForParser(string declName) => declName + "Parser";

    /// <summary>
    /// The per-module helper class hosting the untyped-input coercion routines
    /// the generated parsers call. Emitted once per module that has any
    /// parseable type.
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
}
