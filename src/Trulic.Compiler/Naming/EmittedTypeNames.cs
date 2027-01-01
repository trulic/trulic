using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Naming;

public static class EmittedTypeNames
{
    private const string RuntimeNamespace = "global::Trulic.Runtime.";
    private const string RuntimeInternalNamespace = RuntimeNamespace + "Internal.";
    private const string RuntimeVerificationNamespace = RuntimeInternalNamespace + "Verification.";

    public const string TrulicAliasValidatorAttribute = RuntimeInternalNamespace + "TrulicAliasValidatorAttribute";
    public const string TrulicAliasDefaultAttribute = RuntimeInternalNamespace + "TrulicAliasDefaultAttribute";
    public const string TrulicAliasDefaultKind = RuntimeInternalNamespace + "TrulicAliasDefaultKind";
    public const string TrulicRuleAttribute = RuntimeInternalNamespace + "TrulicRuleAttribute";
    public const string TrulicEntryStatesAttribute = RuntimeInternalNamespace + "TrulicEntryStatesAttribute";
    public const string TrulicGeneratedAttribute = RuntimeInternalNamespace + "TrulicGeneratedAttribute";
    public const string AliasValidationException = RuntimeNamespace + "AliasValidationException";
    public const string RecordValidationException = RuntimeNamespace + "RecordValidationException";
    public const string CalendarDuration = RuntimeNamespace + "CalendarDuration";
    public const string CalendarShiftFault = RuntimeNamespace + "CalendarShiftFault";
    public const string Collation = RuntimeNamespace + "Collation";
    public const string DayOfWeek = RuntimeNamespace + "DayOfWeek";
    public const string DaylightSavingFault = RuntimeNamespace + "DaylightSavingFault";
    public const string DomainOutcome = RuntimeNamespace + "DomainOutcome";
    public const string DomainRestorer = RuntimeNamespace + "DomainRestorer";
    public const string FieldUpdate = RuntimeNamespace + "FieldUpdate";
    public const string RestorationToken = RuntimeInternalNamespace + "RestorationToken";
    public const string ExternFault = RuntimeNamespace + "ExternFault";
    public const string IDeclaredVariant = RuntimeInternalNamespace + "IDeclaredVariant";
    public const string IDomainEvent = RuntimeNamespace + "IDomainEvent";
    public const string IDomainIntent = RuntimeNamespace + "IDomainIntent";
    public const string IRejectionUnion = RuntimeInternalNamespace + "IRejectionUnion";
    public const string IStringAlias = RuntimeInternalNamespace + "IStringAlias";
    public const string IRechecked = RuntimeInternalNamespace + "IRechecked";
    public const string HostInput = RuntimeInternalNamespace + "HostInput";
    public const string IHostInput = RuntimeInternalNamespace + "IHostInput";
    public const string EntryVerify = RuntimeInternalNamespace + "EntryVerify";
    public const string Landing = RuntimeInternalNamespace + "Landing";
    public const string LandingRejectionException = RuntimeNamespace + "LandingRejectionException";
    public const string Locale = RuntimeNamespace + "Locale";
    public const string NoRejection = RuntimeNamespace + "NoRejection";
    public const string Option = RuntimeNamespace + "Option";
    public const string ParseError = RuntimeNamespace + "ParseError";
    public const string ParseResult = RuntimeNamespace + "ParseResult";
    public const string Input = RuntimeNamespace + "Input";
    public const string Result = RuntimeNamespace + "Result";
    public const string TransitionRejection = RuntimeNamespace + "TransitionRejection";
    public const string TrulicBytes = RuntimeNamespace + "TrulicBytes";
    public const string TrulicCase = RuntimeInternalNamespace + "TrulicCase";
    public const string TrulicCalendar = RuntimeInternalNamespace + "TrulicCalendar";
    public const string TrulicCivil = RuntimeInternalNamespace + "TrulicCivil";
    public const string TrulicDuration = RuntimeInternalNamespace + "TrulicDuration";
    public const string TrulicEquality = RuntimeInternalNamespace + "TrulicEquality";
    public const string TrulicList = RuntimeNamespace + "TrulicList";
    public const string TrulicSet = RuntimeNamespace + "TrulicSet";
    public const string TrulicMap = RuntimeNamespace + "TrulicMap";
    public const string Rational = RuntimeNamespace + "Rational";
    public const string TrulicMath = RuntimeInternalNamespace + "TrulicMath";
    public const string TrulicOrdering = RuntimeInternalNamespace + "TrulicOrdering";
    public const string TrulicRender = RuntimeInternalNamespace + "TrulicRender";
    public const string TrulicRounding = RuntimeNamespace + "TrulicRounding";
    public const string TrulicSequence = RuntimeInternalNamespace + "TrulicSequence";
    public const string TrulicString = RuntimeInternalNamespace + "TrulicString";
    public const string TrulicTree = RuntimeInternalNamespace + "TrulicTree";
    public const string TrulicText = RuntimeInternalNamespace + "TrulicText";
    public const string TrulicJson = RuntimeInternalNamespace + "TrulicJson";
    public const string TrulicTagAttribute = RuntimeNamespace + "TrulicTagAttribute";
    public const string ValidationError = RuntimeNamespace + "ValidationError";
    public const string Zone = RuntimeNamespace + "Zone";
    public const string ClaimDescriptor = RuntimeVerificationNamespace + "ClaimDescriptor";
    public const string ClaimKind = RuntimeVerificationNamespace + "ClaimKind";
    public const string VerificationContext = RuntimeVerificationNamespace + "VerificationContext";
    public const string VerificationRunContext = RuntimeVerificationNamespace + "IVerificationRunContext";
    public const string VerificationToken = RuntimeVerificationNamespace + "VerificationToken";
    public const string VerifyEntry = RuntimeVerificationNamespace + "VerifyEntry";

    public static string ExampleMethod(string ownerName, string exampleName) =>
        $"__Example_{ownerName.Length}_{ownerName}_{exampleName.Length}_{exampleName}";

    /// <summary>Turns a union case name (including generic type-case spellings such as <c>Box&lt;Integer&gt;</c>)
    /// into a valid C# method-name suffix.</summary>
    public static string SafeCaseMethodSuffix(string caseName)
    {
        var simple = true;
        foreach (var ch in caseName)
        {
            if (!(char.IsLetterOrDigit(ch) || ch == '_'))
            {
                simple = false;
                break;
            }
        }
        if (simple)
            return caseName;

        var sb = new System.Text.StringBuilder(caseName.Length + 6);
        uint hash = 2166136261u;
        foreach (var ch in caseName)
        {
            hash = unchecked((hash ^ ch) * 16777619u);
            sb.Append(char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_');
        }
        sb.Append('_');
        sb.Append((hash & 0xFFFFu).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    public static string ForTrait(string traitName) => "I" + traitName;

    public static string ForTag(string tagName) => tagName + "Attribute";

    public static string ForEnumBoundary(string enumName) => enumName + "Boundary";

    public const string TrulicEnumAliasAttribute = RuntimeInternalNamespace + "TrulicEnumAliasAttribute";

    public const string ParseSupportClass = "__TrulicParseSupport";

    public static string ForTransitions(string declName) => declName + "Transitions";

    public static string FunctionsClass(string moduleName) =>
        moduleName.Split('.')[^1] + "Functions";

    public const string ManifestClass = "__TrulicVerificationManifest";

    public const string ManifestSubNamespace = "Verification";

    internal static string? ForDeclaration(DeclarationSyntax declaration) => declaration switch
    {
        ShapeDeclarationSyntax s => s.Name,
        EntityDeclarationSyntax e => e.Name,
        UnionDeclarationSyntax u => u.Name,
        EnumDeclarationSyntax en => en.Name,
        ErrorDeclarationSyntax er => er.Name,
        TypeAliasDeclarationSyntax a => a.Name,
        TraitDeclarationSyntax t => t.Name is { } name ? ForTrait(name) : null,
        TagDeclarationSyntax g => g.Name is { } name ? ForTag(name) : null,
        _ => null,
    };
}
