using System.Collections.Generic;

namespace Trulic.Compiler.CodeGen;

public static class EmittedTypeNames
{
    private const string RuntimeNamespace = "global::Trulic.Runtime.";
    private const string RuntimeInternalNamespace = RuntimeNamespace + "Internal.";
    private const string RuntimeVerificationNamespace = RuntimeInternalNamespace + "Verification.";

    public const string TrulicAliasValidatorAttribute = RuntimeInternalNamespace + "TrulicAliasValidatorAttribute";
    public const string AliasValidationException = RuntimeNamespace + "AliasValidationException";
    public const string RecordValidationException = RuntimeNamespace + "RecordValidationException";
    public const string CalendarDuration = RuntimeNamespace + "CalendarDuration";
    public const string CalendarShiftFault = RuntimeNamespace + "CalendarShiftFault";
    public const string Collation = RuntimeNamespace + "Collation";
    public const string DayOfWeek = RuntimeNamespace + "DayOfWeek";
    public const string DaylightSavingFault = RuntimeNamespace + "DaylightSavingFault";
    public const string DomainOutcome = RuntimeNamespace + "DomainOutcome";
    public const string ExternFault = RuntimeNamespace + "ExternFault";
    public const string IDeclaredVariant = RuntimeInternalNamespace + "IDeclaredVariant";
    public const string IDomainEvent = RuntimeNamespace + "IDomainEvent";
    public const string IDomainIntent = RuntimeNamespace + "IDomainIntent";
    public const string IRejectionUnion = RuntimeInternalNamespace + "IRejectionUnion";
    public const string IStringAlias = RuntimeInternalNamespace + "IStringAlias";
    public const string IRechecked = RuntimeInternalNamespace + "IRechecked";
    public const string EntryVerify = RuntimeInternalNamespace + "EntryVerify";
    public const string Landing = RuntimeInternalNamespace + "Landing";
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
    public const string TrulicCase = RuntimeInternalNamespace + "TrulicCase";
    public const string TrulicCalendar = RuntimeInternalNamespace + "TrulicCalendar";
    public const string TrulicCivil = RuntimeInternalNamespace + "TrulicCivil";
    public const string TrulicDuration = RuntimeInternalNamespace + "TrulicDuration";
    public const string TrulicEquality = RuntimeInternalNamespace + "TrulicEquality";
    public const string TrulicList = RuntimeNamespace + "TrulicList";
    public const string TrulicMap = RuntimeNamespace + "TrulicMap";
    public const string Rational = RuntimeNamespace + "Rational";
    public const string TrulicMath = RuntimeInternalNamespace + "TrulicMath";
    public const string TrulicOrdering = RuntimeInternalNamespace + "TrulicOrdering";
    public const string TrulicRender = RuntimeInternalNamespace + "TrulicRender";
    public const string TrulicRounding = RuntimeInternalNamespace + "TrulicRounding";
    public const string TrulicSequence = RuntimeInternalNamespace + "TrulicSequence";
    public const string TrulicString = RuntimeInternalNamespace + "TrulicString";
    public const string TrulicText = RuntimeInternalNamespace + "TrulicText";
    public const string TrulicJson = RuntimeInternalNamespace + "TrulicJson";
    public const string TrulicTagAttribute = RuntimeNamespace + "TrulicTagAttribute";
    public const string ValidationError = RuntimeNamespace + "ValidationError";
    public const string Zone = RuntimeNamespace + "Zone";
    public const string ClaimDescriptor = RuntimeVerificationNamespace + "ClaimDescriptor";
    public const string ClaimKind = RuntimeVerificationNamespace + "ClaimKind";
    public const string VerificationContext = RuntimeVerificationNamespace + "VerificationContext";
    public const string VerificationRunContext = RuntimeVerificationNamespace + "IVerificationRunContext";
    public const string VerifyEntry = RuntimeVerificationNamespace + "VerifyEntry";

    public static string ForTrait(string traitName) => "I" + traitName;

    public static string ForTag(string tagName) => tagName + "Attribute";

    public static string ForEnumBoundary(string enumName) => enumName + "Boundary";

    public const string TrulicEnumAliasAttribute = RuntimeInternalNamespace + "TrulicEnumAliasAttribute";

    public const string ParseSupportClass = "__TrulicParseSupport";

    public static string ForTransitions(string declName) => declName + "Transitions";

    public static string FunctionsClass(string moduleName) =>
        moduleName.Split('.')[^1] + "Functions";

    public static string FacadeClass(string functionsClassName) =>
        functionsClassName + "Facade";

    public const string ManifestClass = "__TrulicVerificationManifest";

    public const string ManifestSubNamespace = "Verification";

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
