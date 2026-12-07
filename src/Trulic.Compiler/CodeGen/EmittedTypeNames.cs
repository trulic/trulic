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
    private const string RuntimeNamespace = "global::Trulic.Runtime.";
    private const string RuntimeVerificationNamespace = RuntimeNamespace + "Verification.";

    public const string TrulicAliasValidatorAttribute = RuntimeNamespace + "TrulicAliasValidatorAttribute";
    public const string AliasValidationException = RuntimeNamespace + "AliasValidationException";
    public const string RecordValidationException = RuntimeNamespace + "RecordValidationException";
    public const string CalendarDuration = RuntimeNamespace + "CalendarDuration";
    public const string CalendarShiftFault = RuntimeNamespace + "CalendarShiftFault";
    public const string Collation = RuntimeNamespace + "Collation";
    public const string DayOfWeek = RuntimeNamespace + "DayOfWeek";
    public const string DaylightSavingFault = RuntimeNamespace + "DaylightSavingFault";
    public const string DomainOutcome = RuntimeNamespace + "DomainOutcome";
    public const string ExternFault = RuntimeNamespace + "ExternFault";
    public const string IDeclaredVariant = RuntimeNamespace + "IDeclaredVariant";
    public const string IDomainEvent = RuntimeNamespace + "IDomainEvent";
    public const string IDomainIntent = RuntimeNamespace + "IDomainIntent";
    public const string IRejectionUnion = RuntimeNamespace + "IRejectionUnion";
    public const string IStringAlias = RuntimeNamespace + "IStringAlias";
    public const string IRechecked = RuntimeNamespace + "IRechecked";
    public const string EntryVerify = RuntimeNamespace + "EntryVerify";
    public const string Landing = RuntimeNamespace + "Landing";
    public const string LandingRejectionException = RuntimeNamespace + "LandingRejectionException";
    public const string Locale = RuntimeNamespace + "Locale";
    public const string NoRejection = RuntimeNamespace + "NoRejection";
    public const string Option = RuntimeNamespace + "Option";
    public const string ParseError = RuntimeNamespace + "ParseError";
    public const string ParseResult = RuntimeNamespace + "ParseResult";
    public const string Draft = RuntimeNamespace + "Draft";
    public const string Result = RuntimeNamespace + "Result";
    public const string TransitionRejection = RuntimeNamespace + "TransitionRejection";
    public const string TrulicBytes = RuntimeNamespace + "TrulicBytes";
    public const string TrulicCase = RuntimeNamespace + "TrulicCase";
    public const string TrulicCalendar = RuntimeNamespace + "TrulicCalendar";
    public const string TrulicCivil = RuntimeNamespace + "TrulicCivil";
    public const string TrulicDuration = RuntimeNamespace + "TrulicDuration";
    public const string TrulicEquality = RuntimeNamespace + "TrulicEquality";
    public const string TrulicList = RuntimeNamespace + "TrulicList";
    public const string TrulicMap = RuntimeNamespace + "TrulicMap";
    public const string Rational = RuntimeNamespace + "Rational";
    public const string TrulicMath = RuntimeNamespace + "TrulicMath";
    public const string TrulicOrdering = RuntimeNamespace + "TrulicOrdering";
    public const string TrulicRender = RuntimeNamespace + "TrulicRender";
    public const string TrulicRounding = RuntimeNamespace + "TrulicRounding";
    public const string TrulicSequence = RuntimeNamespace + "TrulicSequence";
    public const string TrulicString = RuntimeNamespace + "TrulicString";
    public const string TrulicText = RuntimeNamespace + "TrulicText";
    public const string TrulicJson = RuntimeNamespace + "TrulicJson";
    public const string TrulicTagAttribute = RuntimeNamespace + "TrulicTagAttribute";
    public const string ValidationError = RuntimeNamespace + "ValidationError";
    public const string Zone = RuntimeNamespace + "Zone";
    public const string ClaimDescriptor = RuntimeVerificationNamespace + "ClaimDescriptor";
    public const string ClaimKind = RuntimeVerificationNamespace + "ClaimKind";
    public const string VerificationContext = RuntimeVerificationNamespace + "VerificationContext";
    public const string VerificationRunContext = RuntimeVerificationNamespace + "IVerificationRunContext";
    public const string VerifyEntry = RuntimeVerificationNamespace + "VerifyEntry";

    /// <summary>A trait emits as an interface: <c>Billable</c> → <c>IBillable</c>.</summary>
    public static string ForTrait(string traitName) => "I" + traitName;

    /// <summary>A tag emits as an attribute class: <c>PII</c> → <c>PIIAttribute</c>.</summary>
    public static string ForTag(string tagName) => tagName + "Attribute";

    /// <summary>
    /// An enum emits as a C# <c>enum</c> under its own name, and a C# enum
    /// cannot hold members, so its boundary parsers and <c>Format</c> land in
    /// a static companion: <c>SubscriptionState</c> →
    /// <c>SubscriptionStateBoundary</c> (#353).
    /// </summary>
    public static string ForEnumBoundary(string enumName) => enumName + "Boundary";

    /// <summary>
    /// The attribute the emitted enum carries per aliased member, read by the
    /// runtime's text projection so <c>.Text</c> renders the alias.
    /// </summary>
    public const string TrulicEnumAliasAttribute = RuntimeNamespace + "TrulicEnumAliasAttribute";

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
    /// answers to the C# name <c>Zone</c>. A reference bound to the runtime
    /// <c>Zone</c> uses its explicit runtime spelling.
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
        Ast.EnumDecl en => en.Name,
        Ast.ErrorDecl er => er.Name,
        Ast.TypeAliasDecl a => a.Name,
        Ast.TraitDecl t => ForTrait(t.Name),
        Ast.TagDecl g => ForTag(g.Name),
        _ => null,
    };

    /// <summary>
    /// Every declaration of <paramref name="module"/> that lands in C# under a
    /// name another module can write in a type position — the union / error /
    /// shape / entity / alias / trait declarations.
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
                case Ast.EnumDecl en: yield return en.Name; break;
                case Ast.ErrorDecl e: yield return e.Name; break;
                case Ast.ShapeDecl s: yield return s.Name; break;
                case Ast.EntityDecl en: yield return en.Name; break;
            }
        }
    }
}
