namespace Trulic.Compiler.Diagnostics;

public static class DiagnosticCodes
{
    // Syntax errors (TRULIC1xxx)
    public const string UnexpectedToken = "TRULIC1001";
    public const string UnterminatedString = "TRULIC1002";
    public const string InvalidLiteral = "TRULIC1003";
    public const string ExpectedDeclaration = "TRULIC1004";
    // TRULIC1005 retired with the tag claims of verify rows (TRULIC2221).
    public const string UnexpectedCharacter = "TRULIC1006";

    public const string InvalidStringEscape = "TRULIC1007";

    public const string DoubleUnderscoreIdentifier = "TRULIC1008";

    public const string UnterminatedBlockComment = "TRULIC1009";

    public const string NamespaceClauseRemoved = "TRULIC1010";

    public const string EnumMemberPayload = "TRULIC1011";

    public const string AmbiguousRoundedOperand = "TRULIC1012";

    public const string RoundedDivisionByOne = "TRULIC1013";

    public const string ReservedTransitionForm = "TRULIC1014";

    public const string VerificationOutOfPlace = "TRULIC1015";

    public const string NestsTooDeep = "TRULIC1016";

    public const string TextDirectionCharacter = "TRULIC1017";

    public const string UnreadableText = "TRULIC1018";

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
    public const string UntakenOutcome = "TRULIC3005";

    // v0.2 — Property-based verification: `verify … forall` claims (#200, #268, #922)
    public const string ProofRefusedNonExactOperation = "TRULIC3006";

    public const string ProofUndischarged = "TRULIC3007";

    public const string ForallSamplingRefused = "TRULIC3008";

    public const string ForallBindingUnresolved = "TRULIC3009";

    public const string VerifyFailed = "TRULIC3010";

    public const string ImpureExternImplementation = "TRULIC3011";

    public const string ExternImplFileNotFound = "TRULIC3012";

    public const string ProofTaintedByExtern = "TRULIC3013";

    public const string ExternMissingTestVectors = "TRULIC3014";

    public const string ProofDischargeTimedOut = "TRULIC3015";

    public const string ProofRefusedDefectReachable = "TRULIC3016";

    public const string IndistinguishableMutationVariant = "TRULIC3017";

    public const string ProofAssumptionEvidence = "TRULIC3018";

    public const string ExternMissingJustification = "TRULIC3019";

    public const string UnprovenLanding = "TRULIC3020";

    public const string LandingSoundnessAlarm = "TRULIC3021";

    public const string UnreachableOutcome = "TRULIC3022";

    public const string ComplexityCeilingExceeded = "TRULIC3023";

    public const string ToolchainDisagreement = "TRULIC3024";

    public const string EmptyClaimDomain = "TRULIC3025";

    public const string ConfirmedDefect = "TRULIC3026";

    public const string IncompleteDecision = "TRULIC3027";

    public const string StateCannotOccur = "TRULIC3028";

    // v0.3 — Decision table exhaustiveness
    public const string UnreachableTableRow = "TRULIC2013";
    public const string NonExhaustiveTable = "TRULIC2014";

    // v0.3 — Trait field aliasing
    public const string InvalidTraitFieldAlias = "TRULIC2015";
    public const string MissingImplementBlock = "TRULIC2016";

    // v0.3 — User-defined generics
    public const string GenericArityMismatch = "TRULIC2019";

    // v0.4 — Graph claims and graph proving (#744: `never`)

    public const string NeverArrowExists = "TRULIC2020";

    public const string UnreachableState = "TRULIC2021";

    // v0.4 — Tag propagation and taint analysis
    public const string TagPropagationViolation = "TRULIC2023";
    // TRULIC2024 retired with tag capability restrictions.

    // v0.4 — Fulfills enforcement
    public const string FulfillsWithoutVerify = "TRULIC2025";

    public const string NeverEverRouteExists = "TRULIC2026";

    // v0.5 — Rejection composition across function calls
    public const string UnhandledRejection = "TRULIC2027";
    public const string IncompatibleRejection = "TRULIC2028";

    public const string NonExhaustiveProjection = "TRULIC2029";

    public const string NonExhaustiveMatch = "TRULIC2030";

    // Entity identity (TRULIC2031–TRULIC2035)
    public const string EntityAmbiguousIdentity = "TRULIC2031";
    public const string EntityNoIdentityField = "TRULIC2032";
    public const string EntityIdentityFieldNotFound = "TRULIC2033";
    public const string EntityOptionalIdentityField = "TRULIC2034";
    public const string EntityCollectionIdentityField = "TRULIC2035";

    // A field named twice: in a declaration, or in a list of field names (FieldNameAnalyzer, #1353)
    public const string DuplicateFieldName = "TRULIC2036";

    // Mermaid diagram state validation
    public const string UnknownTransitionState = "TRULIC2037";

    // Recursive call graphs — Trulic functions must terminate by construction
    public const string RecursiveCallGraph = "TRULIC2038";

    // ADR-0001: 'extern' declarations restricted to dedicated 'extern module' files
    public const string ExternOutsideExternModule = "TRULIC2039";
    public const string ExternModuleHasNonExternMember = "TRULIC2040";

    public const string ImplClauseOnNonExternModule = "TRULIC2041";

    public const string InvalidBytesLiteral = "TRULIC2042";

    public const string ForallClaimOnExtern = "TRULIC2043";

    public const string ResultReturnOnNonExtern = "TRULIC2044";

    public const string CrossModuleTypeCollision = "TRULIC2045";

    public const string TagDeclassificationViolation = "TRULIC2046";

    public const string UnknownTagReference = "TRULIC2047";

    // TRULIC2048 retired with the tag claims of verify rows (TRULIC2221).

    public const string UnreachableMatchArm = "TRULIC2049";

    public const string NonExpressionMatchArm = "TRULIC2050";

    public const string ExamplesImportRestriction = "TRULIC2051";

    public const string BoundaryParserUnsupportedType = "TRULIC2052";

    public const string DivisionByZeroNotGuarded = "TRULIC2053";

    public const string IntegerCheckOutOfRange = "TRULIC2054";

    public const string MixedTransitionRejectionUnions = "TRULIC2056";

    public const string ReservedVariantsHolderName = "TRULIC2058";

    public const string BuiltInTransitionRejectionType = "TRULIC2059";

    public const string DuplicateModule = "TRULIC2060";

    public const string SelfNamedVariant = "TRULIC2061";

    public const string ExampleMissingField = "TRULIC2062";

    public const string UnsupportedTagFieldType = "TRULIC2063";

    public const string ExternCheckRequiresResultReturn = "TRULIC2064";

    public const string InvalidTransitionTargetField = "TRULIC2065";

    public const string UnrecognizedTransitionTarget = "TRULIC2066";

    public const string PositionalVariantConstruction = "TRULIC2067";

    public const string ColonlessFieldComparison = "TRULIC2068";

    public const string SubjectKeywordOutsideVerify = "TRULIC2069";

    public const string InvalidVariantConstructionField = "TRULIC2070";

    public const string ModuleFileOutsideRoot = "TRULIC2071";

    public const string UnmappableFolderSegment = "TRULIC2072";

    public const string AmbiguousFolderCasing = "TRULIC2073";

    public const string DuplicateCheckLabel = "TRULIC2074";

    public const string InvalidCheckLabelFormat = "TRULIC2075";

    public const string DivisionResultRequiresExactConversion = "TRULIC2076";

    public const string NonExhaustiveVariantMatch = "TRULIC2077";

    public const string TraitAliasShadowsField = "TRULIC2078";

    public const string TraitOperandEquality = "TRULIC2079";

    public const string CrossTraitFieldConflict = "TRULIC2080";

    public const string ImportCycle = "TRULIC2081";

    public const string CrossImportCollision = "TRULIC2082";

    public const string GuardCapabilityAccess = "TRULIC2085";

    public const string RedundantVariantMatchArm = "TRULIC2086";

    public const string LiteralPatternHostCollision = "TRULIC2087";

    public const string TransitionGovernedFieldWrite = "TRULIC2092";

    public const string TypeParamCheckOperation = "TRULIC2089";

    public const string GenericIdentityField = "TRULIC2090";

    public const string GenericFunctionForbidden = "TRULIC2091";

    public const string DistinctAliasMixing = "TRULIC2093";

    public const string AliasBaseComparison = "TRULIC2094";

    public const string ProjectionRejectionWithoutContract = "TRULIC2095";

    public const string PositionalVariantArity = "TRULIC2096";

    public const string GuardedArmCannotCloseMatch = "TRULIC2097";

    public const string ForeignUnionVariantPattern = "TRULIC2098";

    public const string ForeignUnionVariantValue = "TRULIC2099";

    public const string UnknownVariantPattern = "TRULIC2100";

    public const string LiteralPatternTypeMismatch = "TRULIC2101";

    public const string NonExhaustiveValueMatch = "TRULIC2102";

    public const string NonErrorTransitionRejectionType = "TRULIC2103";

    public const string TransitionNameCapturesEmittedType = "TRULIC2104";

    public const string InstantLiteralWithoutOffset = "TRULIC2105";

    public const string ImplicitRendering = "TRULIC2106";

    public const string UndefinedTemporalArithmetic = "TRULIC2107";

    public const string DurationLiteralNotADuration = "TRULIC2108";

    public const string ZonedDateTimeLiteral = "TRULIC2109";

    public const string InvalidBuiltInConstructor = "TRULIC2110";

    public const string TemporalMemberReceiver = "TRULIC2111";

    public const string TemporalMemberArity = "TRULIC2112";

    public const string TemporalMemberArgument = "TRULIC2113";

    public const string ScalarLiteralNamesNoValue = "TRULIC2114";

    public const string ScalarSlotTypeMismatch = "TRULIC2115";

    public const string MismatchedScalarEquality = "TRULIC2116";

    public const string UndefinedScalarArithmetic = "TRULIC2117";

    public const string BytesMemberReceiver = "TRULIC2118";

    public const string CallerLacksCalleeCapability = "TRULIC2119";

    public const string IntrinsicCallTypeMismatch = "TRULIC2120";

    public const string ListLiteralNeedsElementType = "TRULIC2121";

    public const string IntrinsicMemberReceiver = "TRULIC2122";

    public const string UndeclaredMember = "TRULIC2123";

    public const string VariantPatternOverUntypedCallback = "TRULIC2124";

    public const string UnorderableKey = "TRULIC2125";

    public const string NonScalarRelationalOperand = "TRULIC2126";

    public const string AliasCycle = "TRULIC2127";

    public const string FunctionCallArity = "TRULIC2128";

    public const string RecursiveValueLayout = "TRULIC2129";

    public const string ColorColorCallAmbiguity = "TRULIC2130";

    public const string QualifiedPatternOverNonUnion = "TRULIC2131";

    public const string IntrinsicArgumentType = "TRULIC2132";

    public const string BareVariantValueWithoutUnion = "TRULIC2133";

    public const string DuplicateEnumMember = "TRULIC2134";

    public const string DuplicateEnumDiscriminant = "TRULIC2135";

    public const string DuplicateEnumAlias = "TRULIC2136";

    public const string EnumDiscriminantOutOfRange = "TRULIC2137";

    public const string EnumMemberApplied = "TRULIC2138";

    public const string EffectfulCallInConditionalPosition = "TRULIC2139";

    public const string EffectfulCallInCheckClause = "TRULIC2141";

    public const string WholeNumberConstantOutsideSlotRange = "TRULIC2142";

    public const string OptionPayloadOutsideElementRange = "TRULIC2143";

    public const string TraitConformanceNotDeclared = "TRULIC2144";

    public const string GenericTypeArgumentsNotSpelled = "TRULIC2145";

    public const string GenericTypeArgumentMismatch = "TRULIC2146";

    public const string DeclaredTypeMismatch = "TRULIC2147";

    public const string ConstructionThroughAlias = "TRULIC2148";

    public const string NoneNeedsOptionType = "TRULIC2149";

    public const string TagInTypePosition = "TRULIC2150";

    public const string ImplementsNonTrait = "TRULIC2151";

    public const string ConstructionOfNonRecord = "TRULIC2152";

    public const string ConstructionMissingField = "TRULIC2153";

    public const string AliasOverTrait = "TRULIC2154";

    // TRULIC2155 stays spare; see ADR-0044.

    public const string DuplicateVerifyLabel = "TRULIC2156";

    public const string TypeNotInferred = "TRULIC2157";

    public const string PatternOperandNotConstant = "TRULIC2158";

    public const string ForeignTypeSpelling = "TRULIC2159";

    public const string RetiredTransitionSpelling = "TRULIC2160";

    public const string InitDeclaredAndUsed = "TRULIC2161";

    public const string NeverHoldsButRouteExists = "TRULIC2162";

    public const string CreationArrowNotAllowed = "TRULIC2163";

    public const string UngovernedGraphField = "TRULIC2164";

    public const string PascalCaseValueName = "TRULIC2165";

    public const string UnionCaseOverlap = "TRULIC2166";

    public const string TypeParameterUnionCase = "TRULIC2167";

    public const string AmbiguousUnionCase = "TRULIC2168";

    public const string HostMemberName = "TRULIC2169";

    public const string AmbiguousRejection = "TRULIC2170";

    public const string UnknownRejectionChannel = "TRULIC2171";

    public const string RejectionMessageAsPayload = "TRULIC2172";

    public const string SureLandingFailure = "TRULIC2173";

    public const string SourcePatternBindingsDiffer = "TRULIC2174";

    public const string MemberSpelling = "TRULIC2175";

    public const string PrivateDeclarationImported = "TRULIC2176";

    public const string InconsistentVisibility = "TRULIC2177";

    public const string CapabilityLabelCaseMismatch = "TRULIC2178";

    public const string PositionalRowInputAfterLabel = "TRULIC2179";

    public const string MissingRowParameter = "TRULIC2180";

    public const string DuplicateRowInput = "TRULIC2181";

    public const string UnknownRowLabel = "TRULIC2182";

    public const string ExtraPositionalRowInput = "TRULIC2183";

    public const string ForallParameterNotBound = "TRULIC2184";

    public const string BodyEndsWithoutValue = "TRULIC2185";

    public const string UnwrapRefused = "TRULIC2186";

    public const string SubjectMemberOrVariant = "TRULIC2187";

    public const string SelfComparison = "TRULIC2188";

    public const string NotAnEvent = "TRULIC2189";

    public const string BinderSpellsCase = "TRULIC2190";

    public const string TableRowWidthMismatch = "TRULIC2191";

    public const string ReservedTransitionReceiverParameter = "TRULIC2192";

    public const string RecursiveGenericGrowth = "TRULIC2193";

    public const string ReservedEmitNamespace = "TRULIC2194";

    public const string ImportFromUnreferencedProject = "TRULIC2195";

    public const string DeclarationNotExported = "TRULIC2196";

    public const string ReservedSelfBinder = "TRULIC2197";

    public const string BoundaryWireNameCollision = "TRULIC2198";

    public const string ExampleReferencedInProduction = "TRULIC2199";

    public const string GovernedCreationStateNotInitial = "TRULIC2200";

    public const string GovernedCreationNotAllowed = "TRULIC2201";

    public const string UnusedPatternBinder = "TRULIC2202";

    public const string UnusedBinding = "TRULIC2203";

    public const string UnusedParameter = "TRULIC2204";

    public const string RepeatedBinding = "TRULIC2205";

    public const string UnreachableStatement = "TRULIC2206";
    public const string TagAttributeConstant = "TRULIC2207";

    public const string ChosenConstructionRejection = "TRULIC2208";
    public const string VariantsHolderSpelling = "TRULIC2209";

    /// <summary>A module constant reads itself, directly or through other constants and the functions it calls.</summary>
    public const string ConstantCycle = "TRULIC2210";

    /// <summary>The build cannot give a module constant its one value: the initializer reads a capability, calls host
    /// code, lets a rejection escape, or fails when the build evaluates it.</summary>
    public const string ConstantWithoutValue = "TRULIC2211";

    public const string VerificationBeforeBody = "TRULIC2212";

    public const string DirectListRead = "TRULIC2213";

    /// <summary>A function's verify row starts with <c>it(…)</c>, where <c>(…)</c> already applies the subject.</summary>
    public const string RowLeadingSubject = "TRULIC2214";

    /// <summary>An <c>is { … }</c> expectation reads nothing of the result: it has no items, or each item is a
    /// predicate that reads no field, member or application of the subject. A predicate in the braces of an
    /// expected payload that reads no field of the payload is the same defect.</summary>
    public const string PatternChecksNothing = "TRULIC2215";

    /// <summary>An <c>assert</c> law does not apply its subject itself, with <c>it(…)</c> or by name.</summary>
    public const string LawWithoutSubject = "TRULIC2216";

    public const string MissingCapabilityLabel = "TRULIC2217";

    /// <summary>A verify row compares with <c>is v</c> or <c>is not v</c>, the retired spellings of <c>== v</c> and
    /// <c>!= v</c>.</summary>
    public const string RetiredIsComparison = "TRULIC2220";

    /// <summary>A verify row claims <c>tagged [...]</c> or <c>not tagged [...]</c>. A row observes a value, and tag
    /// flow is static information the guide shows.</summary>
    public const string RowTagClaim = "TRULIC2221";

    /// <summary>An expectation writes an entity field beside its identity. The entity compares by identity, so the
    /// row does not check that field.</summary>
    public const string IgnoredEntityField = "TRULIC2222";

    /// <summary>A decision is written with the retired <c>table</c> keyword; a decision over one or more inputs is a
    /// <c>match</c>.</summary>
    public const string RetiredTableKeyword = "TRULIC2225";

    /// <summary>An input of a <c>match</c> over several inputs is not a name or a field path.</summary>
    public const string DecisionInputNotPath = "TRULIC2226";

    public const string DeclaredMethodCall = "TRULIC2230";

    /// <summary>An example reads itself, directly or through other examples.</summary>
    public const string ExampleCycle = "TRULIC2231";

    /// <summary>An import, or a name of its list, that nothing in the module uses.</summary>
    public const string UnusedImport = "TRULIC2232";

    public const string InvalidDecision = "TRULIC2233";

    public const string InvalidDecisionReference = "TRULIC2234";

    public const string ProhibitedTagFlow = "TRULIC2235";
    public const string UncheckedTagFlow = "TRULIC2236";
    public const string InvalidStructuralFold = "TRULIC2237";

    // Config errors (TRULIC4xxx)
    public const string ConfigJsonParseError = "TRULIC4001";
    public const string ConfigUnknownField = "TRULIC4002";
    public const string ConfigTrackerMissingIdPlaceholder = "TRULIC4003";
    public const string ConfigInvalidSeverityValue = "TRULIC4004";
    public const string ConfigUnknownDiagnosticCode = "TRULIC4005";
    public const string ConfigNonOverridableDiagnosticCode = "TRULIC4006";
    public const string FulfillsUnknownTracker = "TRULIC4007";

    public const string ConfigInvalidNamespacePrefix = "TRULIC4008";

    public const string ConfigInvalidModuleNames = "TRULIC4009";

    public const string ConfigInvalidExclude = "TRULIC4010";

    public const string GeneratorNoProjectConfig = "TRULIC4011";

    public const string ConfigDocsWithoutIndex = "TRULIC4012";

    public const string ConfigNestedRoot = "TRULIC4013";

    public const string ConfigNoSources = "TRULIC4014";

    public const string ConfigInvalidReference = "TRULIC4015";

    public const string ConfigReferenceCycle = "TRULIC4016";

    public const string ConfigInvalidProjects = "TRULIC4017";

    public const string ReferenceDoesNotAnalyze = "TRULIC4018";

    public const string SourceOutsideWorkspaceMember = "TRULIC4019";

    public const string ProjectReferenceMismatch = "TRULIC4020";

    public const string WorkspaceTrackerConflict = "TRULIC4021";

    public const string ConfigInvalidBoundary = "TRULIC4022";

    public const string ConfigInvalidLayout = "TRULIC4023";

    public const string LibraryUndeclaredHostSource = "TRULIC4024";

    public const string ExternImplUnrelatedDeclaration = "TRULIC4025";

    public const string OpenBusinessQuestion = "TRULIC4026";

    public const string RestrictedDecision = "TRULIC4027";

    public const string DecisionNeedsReview = "TRULIC4028";

    public const string DecisionUnconfirmed = "TRULIC4029";

    public const string InvalidDecisionReview = "TRULIC4030";

    public const string DecisionApprovalLost = "TRULIC4031";

    public const string RenameBuiltInSymbol = "TRULIC5001";

    public const string RenameOutsideWorkspace = "TRULIC5002";

    public const string RenameInformationalSymbol = "TRULIC5003";

    public const string RenameConflict = "TRULIC5004";

    public const string RenameInvalidName = "TRULIC5005";

    public const string MoveCreatesImportCycle = "TRULIC5006";

    public const string MoveTargetIsExternModule = "TRULIC5007";

    public const string RefactorRequiresFileOperations = "TRULIC5008";

    public const string ExtractInvalidSelection = "TRULIC5009";

    public const string RenameAmbiguousSymbol = "TRULIC5010";

    public const string RefactorWouldDropComment = "TRULIC5011";

    public const string RefactorAddsError = "TRULIC5012";

    public const string IfRejectShouldBePrecondition = "TRULIC6001";

    public const string LetBoundIfRejectShouldBePrecondition = "TRULIC6002";

    public const string CompoundIfRejectShouldBePrecondition = "TRULIC6003";

    public const string IfRejectChainShouldBePreconditions = "TRULIC6004";

    public const string FilenameDoesNotMatchModuleLeaf = "TRULIC6005";

    public const string SameTypedRowInputsShouldBeLabelled = "TRULIC6006";

    public const string CountByFilteredLength = "TRULIC6008";

    public const string GeneratedCodeCompileFailure = "TRULIC0001";

    public const string EncoderInternalFailure = "TRULIC8001";

    // Formatter / tooling diagnostics (TRULIC9xxx)

    public const string FileNotFormatted = "TRULIC9001";

    public const string FormatterWouldDropComment = "TRULIC9002";
}
