# Diagnostic Code Reference

> Generated from `DiagnosticCodes` — do not edit by hand.
> Regenerate after an intentional change: `UPDATE_GOLDENS=1 dotnet test`.
> Codes are append-only; never renumber or reuse. See [diagnostics.md](diagnostics.md) for the range contract.

## 0xxx — Tool-internal — generated-code compile failures

| Code | Name |
| ---- | ---- |
| TRULIC0001 | GeneratedCodeCompileFailure |

## 1xxx — Syntax (lexer, parser, structural token-stream errors)

| Code | Name |
| ---- | ---- |
| TRULIC1001 | UnexpectedToken |
| TRULIC1002 | UnterminatedString |
| TRULIC1003 | InvalidLiteral |
| TRULIC1004 | ExpectedDeclaration |
| TRULIC1005 | TagOnComparisonExpectation |
| TRULIC1006 | UnexpectedCharacter |
| TRULIC1007 | InvalidStringEscape |
| TRULIC1008 | DoubleUnderscoreIdentifier |
| TRULIC1009 | UnterminatedBlockComment |
| TRULIC1010 | NamespaceClauseRemoved |
| TRULIC1011 | EnumMemberPayload |
| TRULIC1012 | AmbiguousRoundedOperand |
| TRULIC1013 | RoundedDivisionByOne |
| TRULIC1014 | ReservedTransitionForm |

## 2xxx — Semantic analysis (types, traits, transitions, entities)

| Code | Name |
| ---- | ---- |
| TRULIC2001 | UndefinedType |
| TRULIC2002 | UndefinedSymbol |
| TRULIC2003 | DuplicateDeclaration |
| TRULIC2004 | TypeMismatch |
| TRULIC2005 | TraitNotSatisfied |
| TRULIC2006 | InvalidTransitionState |
| TRULIC2007 | UndeclaredRejection |
| TRULIC2008 | InvalidCapability |
| TRULIC2009 | UnresolvedImport |
| TRULIC2010 | InvalidFieldAccess |
| TRULIC2013 | UnreachableTableRow |
| TRULIC2014 | NonExhaustiveTable |
| TRULIC2015 | InvalidTraitFieldAlias |
| TRULIC2016 | MissingImplementBlock _(reserved — no emit site yet)_ |
| TRULIC2019 | GenericArityMismatch |
| TRULIC2020 | NeverArrowExists |
| TRULIC2021 | UnreachableState |
| TRULIC2023 | TagPropagationViolation |
| TRULIC2024 | TagBlockingViolation |
| TRULIC2025 | FulfillsWithoutVerify |
| TRULIC2026 | NeverEverRouteExists |
| TRULIC2027 | UnhandledRejection |
| TRULIC2028 | IncompatibleRejection |
| TRULIC2029 | NonExhaustiveProjection |
| TRULIC2030 | NonExhaustiveMatch |
| TRULIC2031 | EntityAmbiguousIdentity |
| TRULIC2032 | EntityNoIdentityField |
| TRULIC2033 | EntityIdentityFieldNotFound |
| TRULIC2034 | EntityOptionalIdentityField |
| TRULIC2035 | EntityCollectionIdentityField |
| TRULIC2036 | DuplicateFieldName |
| TRULIC2037 | UnknownTransitionState |
| TRULIC2038 | RecursiveCallGraph |
| TRULIC2039 | ExternOutsideExternModule |
| TRULIC2040 | ExternModuleHasNonExternMember |
| TRULIC2041 | ImplClauseOnNonExternModule |
| TRULIC2042 | InvalidBytesLiteral |
| TRULIC2043 | ForallClaimOnExtern |
| TRULIC2044 | ResultReturnOnNonExtern |
| TRULIC2045 | CrossModuleTypeCollision |
| TRULIC2046 | TagDeclassificationViolation |
| TRULIC2047 | UnknownTagReference |
| TRULIC2048 | TagAssertionImpossible |
| TRULIC2049 | UnreachableMatchArm |
| TRULIC2050 | NonExpressionMatchArm |
| TRULIC2051 | ExamplesImportRestriction |
| TRULIC2052 | BoundaryParserUnsupportedType |
| TRULIC2053 | DivisionByZeroNotGuarded |
| TRULIC2054 | IntegerCheckOutOfRange |
| TRULIC2056 | MixedTransitionRejectionUnions |
| TRULIC2058 | ReservedVariantsHolderName |
| TRULIC2059 | BuiltInTransitionRejectionType |
| TRULIC2060 | DuplicateModule |
| TRULIC2061 | SelfNamedVariant |
| TRULIC2062 | ExampleMissingField |
| TRULIC2063 | UnsupportedTagFieldType |
| TRULIC2064 | ExternCheckRequiresResultReturn |
| TRULIC2065 | InvalidTransitionTargetField |
| TRULIC2066 | UnrecognizedTransitionTarget |
| TRULIC2067 | PositionalVariantConstruction |
| TRULIC2068 | ColonlessFieldComparison |
| TRULIC2069 | SubjectKeywordOutsideVerify |
| TRULIC2070 | InvalidVariantConstructionField |
| TRULIC2071 | ModuleFileOutsideRoot |
| TRULIC2072 | UnmappableFolderSegment |
| TRULIC2073 | AmbiguousFolderCasing |
| TRULIC2074 | DuplicateCheckLabel |
| TRULIC2075 | InvalidCheckLabelFormat |
| TRULIC2076 | DivisionResultRequiresExactConversion |
| TRULIC2077 | NonExhaustiveVariantMatch |
| TRULIC2078 | TraitAliasShadowsField |
| TRULIC2079 | TraitOperandEquality |
| TRULIC2080 | CrossTraitFieldConflict |
| TRULIC2081 | ImportCycle |
| TRULIC2082 | CrossImportCollision |
| TRULIC2085 | GuardCapabilityAccess |
| TRULIC2086 | RedundantVariantMatchArm |
| TRULIC2087 | LiteralPatternHostCollision |
| TRULIC2089 | TypeParamCheckOperation |
| TRULIC2090 | GenericIdentityField |
| TRULIC2091 | GenericFunctionForbidden |
| TRULIC2092 | TransitionGovernedFieldWrite |
| TRULIC2093 | DistinctAliasMixing |
| TRULIC2094 | AliasBaseComparison |
| TRULIC2095 | ProjectionRejectionWithoutContract |
| TRULIC2096 | PositionalVariantArity |
| TRULIC2097 | GuardedArmCannotCloseMatch |
| TRULIC2098 | ForeignUnionVariantPattern |
| TRULIC2099 | ForeignUnionVariantValue |
| TRULIC2100 | UnknownVariantPattern |
| TRULIC2101 | LiteralPatternTypeMismatch |
| TRULIC2102 | NonExhaustiveValueMatch |
| TRULIC2103 | NonErrorTransitionRejectionType |
| TRULIC2104 | TransitionNameCapturesEmittedType |
| TRULIC2105 | InstantLiteralWithoutOffset |
| TRULIC2106 | ImplicitRendering |
| TRULIC2107 | UndefinedTemporalArithmetic |
| TRULIC2108 | DurationLiteralNotADuration |
| TRULIC2109 | ZonedDateTimeLiteral |
| TRULIC2110 | InvalidBuiltInConstructor |
| TRULIC2111 | TemporalMemberReceiver |
| TRULIC2112 | TemporalMemberArity |
| TRULIC2113 | TemporalMemberArgument |
| TRULIC2114 | ScalarLiteralNamesNoValue |
| TRULIC2115 | ScalarSlotTypeMismatch |
| TRULIC2116 | MismatchedScalarEquality |
| TRULIC2117 | UndefinedScalarArithmetic |
| TRULIC2118 | BytesMemberReceiver |
| TRULIC2119 | CallerLacksCalleeCapability |
| TRULIC2120 | IntrinsicCallTypeMismatch |
| TRULIC2121 | ListLiteralNeedsElementType |
| TRULIC2122 | IntrinsicMemberReceiver |
| TRULIC2123 | UndeclaredMember |
| TRULIC2124 | VariantPatternOverUntypedCallback |
| TRULIC2125 | UnorderableKey |
| TRULIC2126 | NonScalarRelationalOperand |
| TRULIC2127 | AliasCycle |
| TRULIC2128 | FunctionCallArity |
| TRULIC2129 | RecursiveValueLayout |
| TRULIC2130 | ColorColorCallAmbiguity |
| TRULIC2131 | QualifiedPatternOverNonUnion |
| TRULIC2132 | IntrinsicArgumentType |
| TRULIC2133 | BareVariantValueWithoutUnion |
| TRULIC2134 | DuplicateEnumMember |
| TRULIC2135 | DuplicateEnumDiscriminant |
| TRULIC2136 | DuplicateEnumAlias |
| TRULIC2137 | EnumDiscriminantOutOfRange |
| TRULIC2138 | EnumMemberApplied |
| TRULIC2139 | EffectfulCallInConditionalPosition |
| TRULIC2141 | EffectfulCallInCheckClause |
| TRULIC2142 | WholeNumberConstantOutsideSlotRange |
| TRULIC2143 | OptionPayloadOutsideElementRange |
| TRULIC2144 | TraitConformanceNotDeclared |
| TRULIC2145 | GenericTypeArgumentsNotSpelled |
| TRULIC2146 | GenericTypeArgumentMismatch |
| TRULIC2147 | DeclaredTypeMismatch |
| TRULIC2148 | ConstructionThroughAlias |
| TRULIC2149 | NoneNeedsOptionType |
| TRULIC2150 | TagInTypePosition |
| TRULIC2151 | ImplementsNonTrait |
| TRULIC2152 | ConstructionOfNonRecord |
| TRULIC2153 | ConstructionMissingField |
| TRULIC2154 | AliasOverTrait |
| TRULIC2156 | DuplicateVerifyLabel |
| TRULIC2157 | TypeNotInferred |
| TRULIC2158 | PatternOperandNotConstant |
| TRULIC2159 | ForeignTypeSpelling |
| TRULIC2160 | RetiredTransitionSpelling |
| TRULIC2161 | InitDeclaredAndUsed |
| TRULIC2162 | NeverHoldsButRouteExists |
| TRULIC2163 | CreationArrowNotAllowed |
| TRULIC2164 | UngovernedGraphField |
| TRULIC2165 | PascalCaseValueName |
| TRULIC2166 | UnionCaseOverlap |
| TRULIC2167 | TypeParameterUnionCase |
| TRULIC2168 | AmbiguousUnionCase |
| TRULIC2169 | HostMemberName |
| TRULIC2170 | AmbiguousRejection |
| TRULIC2171 | UnknownRejectionChannel |
| TRULIC2172 | RejectionMessageAsPayload |
| TRULIC2173 | SureLandingFailure |
| TRULIC2174 | SourcePatternBindingsDiffer |
| TRULIC2175 | MemberSpelling |
| TRULIC2176 | PrivateDeclarationImported |
| TRULIC2177 | InconsistentVisibility |
| TRULIC2178 | CapabilityLabelCaseMismatch |
| TRULIC2179 | PositionalRowInputAfterLabel |
| TRULIC2180 | MissingRowParameter |
| TRULIC2181 | DuplicateRowInput |
| TRULIC2182 | UnknownRowLabel |
| TRULIC2183 | ExtraPositionalRowInput |
| TRULIC2184 | ForallParameterNotBound |
| TRULIC2185 | BodyEndsWithoutValue |
| TRULIC2186 | UnwrapRefused |
| TRULIC2187 | SubjectMemberOrVariant |
| TRULIC2188 | SelfComparison |
| TRULIC2189 | NotAnEvent |
| TRULIC2190 | BinderSpellsCase |
| TRULIC2191 | TableRowWidthMismatch |
| TRULIC2192 | ReservedTransitionReceiverParameter |
| TRULIC2193 | RecursiveGenericGrowth |
| TRULIC2194 | ReservedEmitNamespace |
| TRULIC2195 | ImportFromUnreferencedProject |
| TRULIC2196 | DeclarationNotExported |
| TRULIC2197 | ReservedSelfBinder |

## 3xxx — Verification & contracts (obligations, `verify … forall`, extern purity)

| Code | Name |
| ---- | ---- |
| TRULIC3001 | MissingHappyPathVerification |
| TRULIC3002 | MissingRejectionVerification |
| TRULIC3003 | DeadContractMember |
| TRULIC3004 | ClosedRejectionSetViolation |
| TRULIC3005 | UntakenOutcome |
| TRULIC3006 | ProofRefusedNonExactOperation |
| TRULIC3007 | ProofUndischarged |
| TRULIC3008 | ForallSamplingRefused |
| TRULIC3009 | ForallBindingUnresolved |
| TRULIC3010 | VerifyFailed |
| TRULIC3011 | ImpureExternImplementation |
| TRULIC3012 | ExternImplFileNotFound |
| TRULIC3013 | ProofTaintedByExtern |
| TRULIC3014 | ExternMissingTestVectors |
| TRULIC3015 | ProofDischargeTimedOut |
| TRULIC3016 | ProofRefusedDefectReachable |
| TRULIC3017 | IndistinguishableMutationVariant |
| TRULIC3018 | ProofAssumptionEvidence |
| TRULIC3019 | ExternMissingJustification |
| TRULIC3020 | UnprovenLanding |
| TRULIC3021 | LandingSoundnessAlarm |
| TRULIC3022 | UnreachableOutcome |
| TRULIC3023 | ComplexityCeilingExceeded |
| TRULIC3024 | ToolchainDisagreement |
| TRULIC3025 | EmptyClaimDomain |

## 4xxx — Configuration (trulic.json)

| Code | Name |
| ---- | ---- |
| TRULIC4001 | ConfigJsonParseError |
| TRULIC4002 | ConfigUnknownField |
| TRULIC4003 | ConfigTrackerMissingIdPlaceholder |
| TRULIC4004 | ConfigInvalidSeverityValue |
| TRULIC4005 | ConfigUnknownDiagnosticCode |
| TRULIC4006 | ConfigNonOverridableDiagnosticCode |
| TRULIC4007 | FulfillsUnknownTracker |
| TRULIC4008 | ConfigInvalidNamespacePrefix |
| TRULIC4009 | ConfigInvalidModuleNames |
| TRULIC4010 | ConfigInvalidExclude |
| TRULIC4011 | GeneratorNoProjectConfig |
| TRULIC4012 | ConfigDocsWithoutIndex |
| TRULIC4013 | ConfigNestedRoot |
| TRULIC4014 | ConfigNoSources |
| TRULIC4015 | ConfigInvalidReference |
| TRULIC4016 | ConfigReferenceCycle |
| TRULIC4017 | ConfigInvalidProjects |
| TRULIC4018 | ReferenceDoesNotAnalyze |
| TRULIC4019 | SourceOutsideWorkspaceMember |
| TRULIC4020 | ProjectReferenceMismatch |
| TRULIC4021 | WorkspaceTrackerConflict |

## 5xxx — Refactoring refusals (rename / move / extract)

| Code | Name |
| ---- | ---- |
| TRULIC5001 | RenameBuiltInSymbol |
| TRULIC5002 | RenameOutsideWorkspace |
| TRULIC5003 | RenameInformationalSymbol |
| TRULIC5004 | RenameConflict |
| TRULIC5005 | RenameInvalidName |
| TRULIC5006 | MoveCreatesImportCycle |
| TRULIC5007 | MoveTargetIsExternModule |
| TRULIC5008 | RefactorRequiresFileOperations |
| TRULIC5009 | ExtractInvalidSelection |
| TRULIC5010 | RenameAmbiguousSymbol |
| TRULIC5011 | RefactorWouldDropComment |

## 6xxx — Refactoring suggestions (lints)

| Code | Name |
| ---- | ---- |
| TRULIC6001 | IfRejectShouldBePrecondition |
| TRULIC6002 | LetBoundIfRejectShouldBePrecondition |
| TRULIC6003 | CompoundIfRejectShouldBePrecondition |
| TRULIC6004 | IfRejectChainShouldBePreconditions |
| TRULIC6005 | FilenameDoesNotMatchModuleLeaf |
| TRULIC6006 | SameTypedRowInputsShouldBeLabelled |
| TRULIC6007 | FirstMatchByIndex |
| TRULIC6008 | CountByFilteredLength |

## 8xxx — Tool-internal errors

| Code | Name |
| ---- | ---- |
| TRULIC8001 | EncoderInternalFailure |

## 9xxx — Formatter / style

| Code | Name |
| ---- | ---- |
| TRULIC9001 | FileNotFormatted |
| TRULIC9002 | FormatterWouldDropComment |
