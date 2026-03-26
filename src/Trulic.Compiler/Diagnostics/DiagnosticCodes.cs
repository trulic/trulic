namespace Trulic.Compiler.Diagnostics;

public static class DiagnosticCodes
{
    // Syntax errors (TRULIC1xxx)
    public const string UnexpectedToken = "TRULIC1001";
    public const string UnterminatedString = "TRULIC1002";
    public const string InvalidLiteral = "TRULIC1003";
    public const string ExpectedDeclaration = "TRULIC1004";

    // Semantic errors (TRULIC2xxx)
    public const string UndefinedType = "TRULIC2001";
    public const string UndefinedSymbol = "TRULIC2002";
    public const string DuplicateDeclaration = "TRULIC2003";
    public const string TypeMismatch = "TRULIC2004";
    public const string TraitNotSatisfied = "TRULIC2005";
    public const string InvalidTransitionState = "TRULIC2006";
    public const string UndeclaredRejection = "TRULIC2007";
    public const string InvalidCapability = "TRULIC2008";
    public const string UnresolvedImport = "TRULIC2009";
    public const string InvalidFieldAccess = "TRULIC2010";

    // Contract errors (TRULIC3xxx)
    public const string MissingHappyPathVerification = "TRULIC3001";
    public const string MissingRejectionVerification = "TRULIC3002";
    public const string DeadContractMember = "TRULIC3003";
    public const string ClosedRejectionSetViolation = "TRULIC3004";
    public const string InsufficientHappyPathVerification = "TRULIC3005";

    // Transition warnings (TRULIC2xxx)
    public const string TransitionNotExhaustive = "TRULIC2011";
}
