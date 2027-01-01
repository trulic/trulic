# Diagnostic Code Reference

> Generated from `DiagnosticCodes` — do not edit by hand.
> Regenerate after an intentional change: `UPDATE_GOLDENS=1 dotnet test`.
> Codes are append-only; never renumber or reuse. See [diagnostics.md](diagnostics.md) for the range contract.

## 0xxx — Tool-internal — generated-code compile failures

| Code | Name |
| ---- | ---- |
| <a id="trulic0001"></a>TRULIC0001 | GeneratedCodeCompileFailure |

## 1xxx — Syntax (lexer, parser, structural token-stream errors)

| Code | Name |
| ---- | ---- |
| <a id="trulic1001"></a>TRULIC1001 | UnexpectedToken |
| <a id="trulic1002"></a>TRULIC1002 | UnterminatedString |
| <a id="trulic1003"></a>TRULIC1003 | InvalidLiteral |
| <a id="trulic1004"></a>TRULIC1004 | ExpectedDeclaration |
| <a id="trulic1006"></a>TRULIC1006 | UnexpectedCharacter |
| <a id="trulic1007"></a>TRULIC1007 | InvalidStringEscape |
| <a id="trulic1008"></a>TRULIC1008 | DoubleUnderscoreIdentifier |
| <a id="trulic1009"></a>TRULIC1009 | UnterminatedBlockComment |
| <a id="trulic1010"></a>TRULIC1010 | NamespaceClauseRemoved |
| <a id="trulic1011"></a>TRULIC1011 | EnumMemberPayload |
| <a id="trulic1012"></a>TRULIC1012 | AmbiguousRoundedOperand |
| <a id="trulic1013"></a>TRULIC1013 | RoundedDivisionByOne |
| <a id="trulic1014"></a>TRULIC1014 | ReservedTransitionForm |
| <a id="trulic1015"></a>TRULIC1015 | VerificationOutOfPlace |
| <a id="trulic1016"></a>TRULIC1016 | NestsTooDeep |
| <a id="trulic1017"></a>TRULIC1017 | TextDirectionCharacter |
| <a id="trulic1018"></a>TRULIC1018 | UnreadableText |

## 2xxx — Semantic analysis (types, traits, transitions, entities)

| Code | Name |
| ---- | ---- |
| <a id="trulic2001"></a>TRULIC2001 | UndefinedType |
| <a id="trulic2002"></a>TRULIC2002 | UndefinedSymbol |
| <a id="trulic2003"></a>TRULIC2003 | DuplicateDeclaration |
| <a id="trulic2004"></a>TRULIC2004 | TypeMismatch |
| <a id="trulic2005"></a>TRULIC2005 | TraitNotSatisfied |
| <a id="trulic2006"></a>TRULIC2006 | InvalidTransitionState |
| <a id="trulic2007"></a>TRULIC2007 | UndeclaredRejection |
| <a id="trulic2008"></a>TRULIC2008 | InvalidCapability |
| <a id="trulic2009"></a>TRULIC2009 | UnresolvedImport |
| <a id="trulic2010"></a>TRULIC2010 | InvalidFieldAccess |
| <a id="trulic2013"></a>TRULIC2013 | UnreachableTableRow |
| <a id="trulic2014"></a>TRULIC2014 | NonExhaustiveTable |
| <a id="trulic2015"></a>TRULIC2015 | InvalidTraitFieldAlias |
| <a id="trulic2016"></a>TRULIC2016 | MissingImplementBlock _(reserved — no emit site yet)_ |
| <a id="trulic2019"></a>TRULIC2019 | GenericArityMismatch |
| <a id="trulic2020"></a>TRULIC2020 | NeverArrowExists |
| <a id="trulic2021"></a>TRULIC2021 | UnreachableState |
| <a id="trulic2023"></a>TRULIC2023 | TagPropagationViolation |
| <a id="trulic2025"></a>TRULIC2025 | FulfillsWithoutVerify |
| <a id="trulic2026"></a>TRULIC2026 | NeverEverRouteExists |
| <a id="trulic2027"></a>TRULIC2027 | UnhandledRejection |
| <a id="trulic2028"></a>TRULIC2028 | IncompatibleRejection |
| <a id="trulic2029"></a>TRULIC2029 | NonExhaustiveProjection |
| <a id="trulic2030"></a>TRULIC2030 | NonExhaustiveMatch |
| <a id="trulic2031"></a>TRULIC2031 | EntityAmbiguousIdentity |
| <a id="trulic2032"></a>TRULIC2032 | EntityNoIdentityField |
| <a id="trulic2033"></a>TRULIC2033 | EntityIdentityFieldNotFound |
| <a id="trulic2034"></a>TRULIC2034 | EntityOptionalIdentityField |
| <a id="trulic2035"></a>TRULIC2035 | EntityCollectionIdentityField |
| <a id="trulic2036"></a>TRULIC2036 | DuplicateFieldName |
| <a id="trulic2037"></a>TRULIC2037 | UnknownTransitionState |
| <a id="trulic2038"></a>TRULIC2038 | RecursiveCallGraph |
| <a id="trulic2039"></a>TRULIC2039 | ExternOutsideExternModule |
| <a id="trulic2040"></a>TRULIC2040 | ExternModuleHasNonExternMember |
| <a id="trulic2041"></a>TRULIC2041 | ImplClauseOnNonExternModule |
| <a id="trulic2042"></a>TRULIC2042 | InvalidBytesLiteral |
| <a id="trulic2043"></a>TRULIC2043 | ForallClaimOnExtern |
| <a id="trulic2044"></a>TRULIC2044 | ResultReturnOnNonExtern |
| <a id="trulic2045"></a>TRULIC2045 | CrossModuleTypeCollision |
| <a id="trulic2046"></a>TRULIC2046 | TagDeclassificationViolation |
| <a id="trulic2047"></a>TRULIC2047 | UnknownTagReference |
| <a id="trulic2049"></a>TRULIC2049 | UnreachableMatchArm |
| <a id="trulic2050"></a>TRULIC2050 | NonExpressionMatchArm |
| <a id="trulic2051"></a>TRULIC2051 | ExamplesImportRestriction |
| <a id="trulic2052"></a>TRULIC2052 | BoundaryParserUnsupportedType |
| <a id="trulic2053"></a>TRULIC2053 | DivisionByZeroNotGuarded |
| <a id="trulic2054"></a>TRULIC2054 | IntegerCheckOutOfRange |
| <a id="trulic2056"></a>TRULIC2056 | MixedTransitionRejectionUnions |
| <a id="trulic2058"></a>TRULIC2058 | ReservedVariantsHolderName |
| <a id="trulic2059"></a>TRULIC2059 | BuiltInTransitionRejectionType |
| <a id="trulic2060"></a>TRULIC2060 | DuplicateModule |
| <a id="trulic2061"></a>TRULIC2061 | SelfNamedVariant |
| <a id="trulic2062"></a>TRULIC2062 | ExampleMissingField |
| <a id="trulic2063"></a>TRULIC2063 | UnsupportedTagFieldType |
| <a id="trulic2064"></a>TRULIC2064 | ExternCheckRequiresResultReturn |
| <a id="trulic2065"></a>TRULIC2065 | InvalidTransitionTargetField |
| <a id="trulic2066"></a>TRULIC2066 | UnrecognizedTransitionTarget |
| <a id="trulic2067"></a>TRULIC2067 | PositionalVariantConstruction |
| <a id="trulic2068"></a>TRULIC2068 | ColonlessFieldComparison |
| <a id="trulic2069"></a>TRULIC2069 | SubjectKeywordOutsideVerify |
| <a id="trulic2070"></a>TRULIC2070 | InvalidVariantConstructionField |
| <a id="trulic2071"></a>TRULIC2071 | ModuleFileOutsideRoot |
| <a id="trulic2072"></a>TRULIC2072 | UnmappableFolderSegment |
| <a id="trulic2073"></a>TRULIC2073 | AmbiguousFolderCasing |
| <a id="trulic2074"></a>TRULIC2074 | DuplicateCheckLabel |
| <a id="trulic2075"></a>TRULIC2075 | InvalidCheckLabelFormat |
| <a id="trulic2076"></a>TRULIC2076 | DivisionResultRequiresExactConversion |
| <a id="trulic2077"></a>TRULIC2077 | NonExhaustiveVariantMatch |
| <a id="trulic2078"></a>TRULIC2078 | TraitAliasShadowsField |
| <a id="trulic2079"></a>TRULIC2079 | TraitOperandEquality |
| <a id="trulic2080"></a>TRULIC2080 | CrossTraitFieldConflict |
| <a id="trulic2081"></a>TRULIC2081 | ImportCycle |
| <a id="trulic2082"></a>TRULIC2082 | CrossImportCollision |
| <a id="trulic2085"></a>TRULIC2085 | GuardCapabilityAccess |
| <a id="trulic2086"></a>TRULIC2086 | RedundantVariantMatchArm |
| <a id="trulic2087"></a>TRULIC2087 | LiteralPatternHostCollision |
| <a id="trulic2089"></a>TRULIC2089 | TypeParamCheckOperation |
| <a id="trulic2090"></a>TRULIC2090 | GenericIdentityField |
| <a id="trulic2091"></a>TRULIC2091 | GenericFunctionForbidden |
| <a id="trulic2092"></a>TRULIC2092 | TransitionGovernedFieldWrite |
| <a id="trulic2093"></a>TRULIC2093 | DistinctAliasMixing |
| <a id="trulic2094"></a>TRULIC2094 | AliasBaseComparison |
| <a id="trulic2095"></a>TRULIC2095 | ProjectionRejectionWithoutContract |
| <a id="trulic2096"></a>TRULIC2096 | PositionalVariantArity |
| <a id="trulic2097"></a>TRULIC2097 | GuardedArmCannotCloseMatch |
| <a id="trulic2098"></a>TRULIC2098 | ForeignUnionVariantPattern |
| <a id="trulic2099"></a>TRULIC2099 | ForeignUnionVariantValue |
| <a id="trulic2100"></a>TRULIC2100 | UnknownVariantPattern |
| <a id="trulic2101"></a>TRULIC2101 | LiteralPatternTypeMismatch |
| <a id="trulic2102"></a>TRULIC2102 | NonExhaustiveValueMatch |
| <a id="trulic2103"></a>TRULIC2103 | NonErrorTransitionRejectionType |
| <a id="trulic2104"></a>TRULIC2104 | TransitionNameCapturesEmittedType |
| <a id="trulic2105"></a>TRULIC2105 | InstantLiteralWithoutOffset |
| <a id="trulic2106"></a>TRULIC2106 | ImplicitRendering |
| <a id="trulic2107"></a>TRULIC2107 | UndefinedTemporalArithmetic |
| <a id="trulic2108"></a>TRULIC2108 | DurationLiteralNotADuration |
| <a id="trulic2109"></a>TRULIC2109 | ZonedDateTimeLiteral |
| <a id="trulic2110"></a>TRULIC2110 | InvalidBuiltInConstructor |
| <a id="trulic2111"></a>TRULIC2111 | TemporalMemberReceiver |
| <a id="trulic2112"></a>TRULIC2112 | TemporalMemberArity |
| <a id="trulic2113"></a>TRULIC2113 | TemporalMemberArgument |
| <a id="trulic2114"></a>TRULIC2114 | ScalarLiteralNamesNoValue |
| <a id="trulic2115"></a>TRULIC2115 | ScalarSlotTypeMismatch |
| <a id="trulic2116"></a>TRULIC2116 | MismatchedScalarEquality |
| <a id="trulic2117"></a>TRULIC2117 | UndefinedScalarArithmetic |
| <a id="trulic2118"></a>TRULIC2118 | BytesMemberReceiver |
| <a id="trulic2119"></a>TRULIC2119 | CallerLacksCalleeCapability |
| <a id="trulic2120"></a>TRULIC2120 | IntrinsicCallTypeMismatch |
| <a id="trulic2121"></a>TRULIC2121 | ListLiteralNeedsElementType |
| <a id="trulic2122"></a>TRULIC2122 | IntrinsicMemberReceiver |
| <a id="trulic2123"></a>TRULIC2123 | UndeclaredMember |
| <a id="trulic2124"></a>TRULIC2124 | VariantPatternOverUntypedCallback |
| <a id="trulic2125"></a>TRULIC2125 | UnorderableKey |
| <a id="trulic2126"></a>TRULIC2126 | NonScalarRelationalOperand |
| <a id="trulic2127"></a>TRULIC2127 | AliasCycle |
| <a id="trulic2128"></a>TRULIC2128 | FunctionCallArity |
| <a id="trulic2129"></a>TRULIC2129 | RecursiveValueLayout |
| <a id="trulic2130"></a>TRULIC2130 | ColorColorCallAmbiguity |
| <a id="trulic2131"></a>TRULIC2131 | QualifiedPatternOverNonUnion |
| <a id="trulic2132"></a>TRULIC2132 | IntrinsicArgumentType |
| <a id="trulic2133"></a>TRULIC2133 | BareVariantValueWithoutUnion |
| <a id="trulic2134"></a>TRULIC2134 | DuplicateEnumMember |
| <a id="trulic2135"></a>TRULIC2135 | DuplicateEnumDiscriminant |
| <a id="trulic2136"></a>TRULIC2136 | DuplicateEnumAlias |
| <a id="trulic2137"></a>TRULIC2137 | EnumDiscriminantOutOfRange |
| <a id="trulic2138"></a>TRULIC2138 | EnumMemberApplied |
| <a id="trulic2139"></a>TRULIC2139 | EffectfulCallInConditionalPosition |
| <a id="trulic2141"></a>TRULIC2141 | EffectfulCallInCheckClause |
| <a id="trulic2142"></a>TRULIC2142 | WholeNumberConstantOutsideSlotRange |
| <a id="trulic2143"></a>TRULIC2143 | OptionPayloadOutsideElementRange |
| <a id="trulic2144"></a>TRULIC2144 | TraitConformanceNotDeclared |
| <a id="trulic2145"></a>TRULIC2145 | GenericTypeArgumentsNotSpelled |
| <a id="trulic2146"></a>TRULIC2146 | GenericTypeArgumentMismatch |
| <a id="trulic2147"></a>TRULIC2147 | DeclaredTypeMismatch |
| <a id="trulic2148"></a>TRULIC2148 | ConstructionThroughAlias |
| <a id="trulic2149"></a>TRULIC2149 | NoneNeedsOptionType |
| <a id="trulic2150"></a>TRULIC2150 | TagInTypePosition |
| <a id="trulic2151"></a>TRULIC2151 | ImplementsNonTrait |
| <a id="trulic2152"></a>TRULIC2152 | ConstructionOfNonRecord |
| <a id="trulic2153"></a>TRULIC2153 | ConstructionMissingField |
| <a id="trulic2154"></a>TRULIC2154 | AliasOverTrait |
| <a id="trulic2156"></a>TRULIC2156 | DuplicateVerifyLabel |
| <a id="trulic2157"></a>TRULIC2157 | TypeNotInferred |
| <a id="trulic2158"></a>TRULIC2158 | PatternOperandNotConstant |
| <a id="trulic2159"></a>TRULIC2159 | ForeignTypeSpelling |
| <a id="trulic2160"></a>TRULIC2160 | RetiredTransitionSpelling |
| <a id="trulic2161"></a>TRULIC2161 | InitDeclaredAndUsed |
| <a id="trulic2162"></a>TRULIC2162 | NeverHoldsButRouteExists |
| <a id="trulic2163"></a>TRULIC2163 | CreationArrowNotAllowed |
| <a id="trulic2164"></a>TRULIC2164 | UngovernedGraphField |
| <a id="trulic2165"></a>TRULIC2165 | PascalCaseValueName |
| <a id="trulic2166"></a>TRULIC2166 | UnionCaseOverlap |
| <a id="trulic2167"></a>TRULIC2167 | TypeParameterUnionCase |
| <a id="trulic2168"></a>TRULIC2168 | AmbiguousUnionCase |
| <a id="trulic2169"></a>TRULIC2169 | HostMemberName |
| <a id="trulic2170"></a>TRULIC2170 | AmbiguousRejection |
| <a id="trulic2171"></a>TRULIC2171 | UnknownRejectionChannel |
| <a id="trulic2172"></a>TRULIC2172 | RejectionMessageAsPayload |
| <a id="trulic2173"></a>TRULIC2173 | SureLandingFailure |
| <a id="trulic2174"></a>TRULIC2174 | SourcePatternBindingsDiffer |
| <a id="trulic2175"></a>TRULIC2175 | MemberSpelling |
| <a id="trulic2176"></a>TRULIC2176 | PrivateDeclarationImported |
| <a id="trulic2177"></a>TRULIC2177 | InconsistentVisibility |
| <a id="trulic2178"></a>TRULIC2178 | CapabilityLabelCaseMismatch |
| <a id="trulic2179"></a>TRULIC2179 | PositionalRowInputAfterLabel |
| <a id="trulic2180"></a>TRULIC2180 | MissingRowParameter |
| <a id="trulic2181"></a>TRULIC2181 | DuplicateRowInput |
| <a id="trulic2182"></a>TRULIC2182 | UnknownRowLabel |
| <a id="trulic2183"></a>TRULIC2183 | ExtraPositionalRowInput |
| <a id="trulic2184"></a>TRULIC2184 | ForallParameterNotBound |
| <a id="trulic2185"></a>TRULIC2185 | BodyEndsWithoutValue |
| <a id="trulic2186"></a>TRULIC2186 | UnwrapRefused |
| <a id="trulic2187"></a>TRULIC2187 | SubjectMemberOrVariant |
| <a id="trulic2188"></a>TRULIC2188 | SelfComparison |
| <a id="trulic2189"></a>TRULIC2189 | NotAnEvent |
| <a id="trulic2190"></a>TRULIC2190 | BinderSpellsCase |
| <a id="trulic2191"></a>TRULIC2191 | TableRowWidthMismatch |
| <a id="trulic2192"></a>TRULIC2192 | ReservedTransitionReceiverParameter |
| <a id="trulic2193"></a>TRULIC2193 | RecursiveGenericGrowth |
| <a id="trulic2194"></a>TRULIC2194 | ReservedEmitNamespace |
| <a id="trulic2195"></a>TRULIC2195 | ImportFromUnreferencedProject |
| <a id="trulic2196"></a>TRULIC2196 | DeclarationNotExported |
| <a id="trulic2197"></a>TRULIC2197 | ReservedSelfBinder |
| <a id="trulic2198"></a>TRULIC2198 | BoundaryWireNameCollision |
| <a id="trulic2199"></a>TRULIC2199 | ExampleReferencedInProduction |
| <a id="trulic2200"></a>TRULIC2200 | GovernedCreationStateNotInitial |
| <a id="trulic2201"></a>TRULIC2201 | GovernedCreationNotAllowed |
| <a id="trulic2202"></a>TRULIC2202 | UnusedPatternBinder |
| <a id="trulic2203"></a>TRULIC2203 | UnusedBinding |
| <a id="trulic2204"></a>TRULIC2204 | UnusedParameter |
| <a id="trulic2205"></a>TRULIC2205 | RepeatedBinding |
| <a id="trulic2206"></a>TRULIC2206 | UnreachableStatement |
| <a id="trulic2207"></a>TRULIC2207 | TagAttributeConstant |
| <a id="trulic2208"></a>TRULIC2208 | ChosenConstructionRejection |
| <a id="trulic2209"></a>TRULIC2209 | VariantsHolderSpelling |
| <a id="trulic2210"></a>TRULIC2210 | ConstantCycle |
| <a id="trulic2211"></a>TRULIC2211 | ConstantWithoutValue |
| <a id="trulic2212"></a>TRULIC2212 | VerificationBeforeBody |
| <a id="trulic2213"></a>TRULIC2213 | DirectListRead |
| <a id="trulic2214"></a>TRULIC2214 | RowLeadingSubject |
| <a id="trulic2215"></a>TRULIC2215 | PatternChecksNothing |
| <a id="trulic2216"></a>TRULIC2216 | LawWithoutSubject |
| <a id="trulic2217"></a>TRULIC2217 | MissingCapabilityLabel |
| <a id="trulic2220"></a>TRULIC2220 | RetiredIsComparison |
| <a id="trulic2221"></a>TRULIC2221 | RowTagClaim |
| <a id="trulic2222"></a>TRULIC2222 | IgnoredEntityField |
| <a id="trulic2225"></a>TRULIC2225 | RetiredTableKeyword |
| <a id="trulic2226"></a>TRULIC2226 | DecisionInputNotPath |
| <a id="trulic2230"></a>TRULIC2230 | DeclaredMethodCall |
| <a id="trulic2231"></a>TRULIC2231 | ExampleCycle |
| <a id="trulic2232"></a>TRULIC2232 | UnusedImport |
| <a id="trulic2233"></a>TRULIC2233 | InvalidDecision |
| <a id="trulic2234"></a>TRULIC2234 | InvalidDecisionReference |
| <a id="trulic2235"></a>TRULIC2235 | ProhibitedTagFlow |
| <a id="trulic2236"></a>TRULIC2236 | UncheckedTagFlow |
| <a id="trulic2237"></a>TRULIC2237 | InvalidStructuralFold |

## 3xxx — Verification & contracts (obligations, `verify … forall`, extern purity)

| Code | Name |
| ---- | ---- |
| <a id="trulic3001"></a>TRULIC3001 | MissingHappyPathVerification |
| <a id="trulic3002"></a>TRULIC3002 | MissingRejectionVerification |
| <a id="trulic3003"></a>TRULIC3003 | DeadContractMember |
| <a id="trulic3004"></a>TRULIC3004 | ClosedRejectionSetViolation |
| <a id="trulic3005"></a>TRULIC3005 | UntakenOutcome |
| <a id="trulic3006"></a>TRULIC3006 | ProofRefusedNonExactOperation |
| <a id="trulic3007"></a>TRULIC3007 | ProofUndischarged |
| <a id="trulic3008"></a>TRULIC3008 | ForallSamplingRefused |
| <a id="trulic3009"></a>TRULIC3009 | ForallBindingUnresolved |
| <a id="trulic3010"></a>TRULIC3010 | VerifyFailed |
| <a id="trulic3011"></a>TRULIC3011 | ImpureExternImplementation |
| <a id="trulic3012"></a>TRULIC3012 | ExternImplFileNotFound |
| <a id="trulic3013"></a>TRULIC3013 | ProofTaintedByExtern |
| <a id="trulic3014"></a>TRULIC3014 | ExternMissingTestVectors |
| <a id="trulic3015"></a>TRULIC3015 | ProofDischargeTimedOut |
| <a id="trulic3016"></a>TRULIC3016 | ProofRefusedDefectReachable |
| <a id="trulic3017"></a>[TRULIC3017](explanations/TRULIC3017.md) | IndistinguishableMutationVariant |
| <a id="trulic3018"></a>TRULIC3018 | ProofAssumptionEvidence |
| <a id="trulic3019"></a>TRULIC3019 | ExternMissingJustification |
| <a id="trulic3020"></a>[TRULIC3020](explanations/TRULIC3020.md) | UnprovenLanding |
| <a id="trulic3021"></a>TRULIC3021 | LandingSoundnessAlarm |
| <a id="trulic3022"></a>TRULIC3022 | UnreachableOutcome |
| <a id="trulic3023"></a>TRULIC3023 | ComplexityCeilingExceeded |
| <a id="trulic3024"></a>TRULIC3024 | ToolchainDisagreement |
| <a id="trulic3025"></a>TRULIC3025 | EmptyClaimDomain |
| <a id="trulic3026"></a>TRULIC3026 | ConfirmedDefect |
| <a id="trulic3027"></a>TRULIC3027 | IncompleteDecision |
| <a id="trulic3028"></a>[TRULIC3028](explanations/TRULIC3028.md) | StateCannotOccur |

## 4xxx — Configuration (trulic.json)

| Code | Name |
| ---- | ---- |
| <a id="trulic4001"></a>TRULIC4001 | ConfigJsonParseError |
| <a id="trulic4002"></a>TRULIC4002 | ConfigUnknownField |
| <a id="trulic4003"></a>TRULIC4003 | ConfigTrackerMissingIdPlaceholder |
| <a id="trulic4004"></a>TRULIC4004 | ConfigInvalidSeverityValue |
| <a id="trulic4005"></a>TRULIC4005 | ConfigUnknownDiagnosticCode |
| <a id="trulic4006"></a>TRULIC4006 | ConfigNonOverridableDiagnosticCode |
| <a id="trulic4007"></a>TRULIC4007 | FulfillsUnknownTracker |
| <a id="trulic4008"></a>TRULIC4008 | ConfigInvalidNamespacePrefix |
| <a id="trulic4009"></a>TRULIC4009 | ConfigInvalidModuleNames |
| <a id="trulic4010"></a>TRULIC4010 | ConfigInvalidExclude |
| <a id="trulic4011"></a>TRULIC4011 | GeneratorNoProjectConfig |
| <a id="trulic4012"></a>TRULIC4012 | ConfigDocsWithoutIndex |
| <a id="trulic4013"></a>TRULIC4013 | ConfigNestedRoot |
| <a id="trulic4014"></a>TRULIC4014 | ConfigNoSources |
| <a id="trulic4015"></a>TRULIC4015 | ConfigInvalidReference |
| <a id="trulic4016"></a>TRULIC4016 | ConfigReferenceCycle |
| <a id="trulic4017"></a>TRULIC4017 | ConfigInvalidProjects |
| <a id="trulic4018"></a>TRULIC4018 | ReferenceDoesNotAnalyze |
| <a id="trulic4019"></a>TRULIC4019 | SourceOutsideWorkspaceMember |
| <a id="trulic4020"></a>TRULIC4020 | ProjectReferenceMismatch |
| <a id="trulic4021"></a>TRULIC4021 | WorkspaceTrackerConflict |
| <a id="trulic4022"></a>TRULIC4022 | ConfigInvalidBoundary |
| <a id="trulic4023"></a>TRULIC4023 | ConfigInvalidLayout |
| <a id="trulic4024"></a>TRULIC4024 | LibraryUndeclaredHostSource |
| <a id="trulic4025"></a>TRULIC4025 | ExternImplUnrelatedDeclaration |
| <a id="trulic4026"></a>TRULIC4026 | OpenBusinessQuestion |
| <a id="trulic4027"></a>TRULIC4027 | RestrictedDecision |
| <a id="trulic4028"></a>TRULIC4028 | DecisionNeedsReview |
| <a id="trulic4029"></a>TRULIC4029 | DecisionUnconfirmed |
| <a id="trulic4030"></a>TRULIC4030 | InvalidDecisionReview |
| <a id="trulic4031"></a>TRULIC4031 | DecisionApprovalLost |

## 5xxx — Refactoring refusals (rename / move / extract)

| Code | Name |
| ---- | ---- |
| <a id="trulic5001"></a>TRULIC5001 | RenameBuiltInSymbol |
| <a id="trulic5002"></a>TRULIC5002 | RenameOutsideWorkspace |
| <a id="trulic5003"></a>TRULIC5003 | RenameInformationalSymbol |
| <a id="trulic5004"></a>TRULIC5004 | RenameConflict |
| <a id="trulic5005"></a>TRULIC5005 | RenameInvalidName |
| <a id="trulic5006"></a>TRULIC5006 | MoveCreatesImportCycle |
| <a id="trulic5007"></a>TRULIC5007 | MoveTargetIsExternModule |
| <a id="trulic5008"></a>TRULIC5008 | RefactorRequiresFileOperations |
| <a id="trulic5009"></a>TRULIC5009 | ExtractInvalidSelection |
| <a id="trulic5010"></a>TRULIC5010 | RenameAmbiguousSymbol |
| <a id="trulic5011"></a>TRULIC5011 | RefactorWouldDropComment |
| <a id="trulic5012"></a>TRULIC5012 | RefactorAddsError |

## 6xxx — Refactoring suggestions (lints)

| Code | Name |
| ---- | ---- |
| <a id="trulic6001"></a>TRULIC6001 | IfRejectShouldBePrecondition |
| <a id="trulic6002"></a>TRULIC6002 | LetBoundIfRejectShouldBePrecondition |
| <a id="trulic6003"></a>TRULIC6003 | CompoundIfRejectShouldBePrecondition |
| <a id="trulic6004"></a>TRULIC6004 | IfRejectChainShouldBePreconditions |
| <a id="trulic6005"></a>TRULIC6005 | FilenameDoesNotMatchModuleLeaf |
| <a id="trulic6006"></a>TRULIC6006 | SameTypedRowInputsShouldBeLabelled |
| <a id="trulic6008"></a>TRULIC6008 | CountByFilteredLength |

## 8xxx — Tool-internal errors

| Code | Name |
| ---- | ---- |
| <a id="trulic8001"></a>TRULIC8001 | EncoderInternalFailure |

## 9xxx — Formatter / style

| Code | Name |
| ---- | ---- |
| <a id="trulic9001"></a>TRULIC9001 | FileNotFormatted |
| <a id="trulic9002"></a>TRULIC9002 | FormatterWouldDropComment |
