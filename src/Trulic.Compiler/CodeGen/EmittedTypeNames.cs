using System.Collections.Generic;

namespace Trulic.Compiler.CodeGen;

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

    public static string ForTrait(string traitName) => "I" + traitName;

    public static string ForTag(string tagName) => tagName + "Attribute";

    public static string ForEnumBoundary(string enumName) => enumName + "Boundary";

    public const string TrulicEnumAliasAttribute = RuntimeNamespace + "TrulicEnumAliasAttribute";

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
