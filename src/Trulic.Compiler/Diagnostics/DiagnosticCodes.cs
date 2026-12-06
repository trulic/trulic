namespace Trulic.Compiler.Diagnostics;

public static class DiagnosticCodes
{
    // Syntax errors (TRULIC1xxx)
    public const string UnexpectedToken = "TRULIC1001";
    public const string UnterminatedString = "TRULIC1002";
    public const string InvalidLiteral = "TRULIC1003";
    public const string ExpectedDeclaration = "TRULIC1004";
    public const string TagOnComparisonExpectation = "TRULIC1005";
    public const string UnexpectedCharacter = "TRULIC1006";

    /// <summary>
    /// A string literal contains an escape the lexer does not recognize — an
    /// unknown letter after <c>\</c> (only <c>\n \t \r \0 \\ \"</c> and the
    /// numeric escapes <c>\xNN</c> / <c>\uXXXX</c> are defined), or a numeric
    /// escape with too few hex digits. Previously such escapes passed through
    /// silently as a literal backslash, producing a silently-wrong string
    /// (#421); they are now reported at the offending backslash.
    /// </summary>
    public const string InvalidStringEscape = "TRULIC1007";

    /// <summary>
    /// An identifier begins with a double underscore (<c>__foo</c>). A single
    /// leading underscore names a binding (<c>_foo</c>) and a lone <c>_</c> is
    /// the wildcard, but <c>__</c>-prefixed names are reserved.
    /// </summary>
    public const string DoubleUnderscoreIdentifier = "TRULIC1008";

    /// <summary>
    /// A block comment (<c>/* … */</c>) is never closed before end of file, so
    /// it silently swallowed the rest of the source. Unterminated comments are
    /// now reported like unterminated strings (#483).
    /// </summary>
    public const string UnterminatedBlockComment = "TRULIC1009";

    /// <summary>
    /// A source file carries a file-level <c>namespace</c> clause, which has
    /// been removed from the language (ADR-0014). The emit namespace is now a
    /// host-binding concern configured only in <c>trulic.json</c>
    /// (<c>namespace_prefix</c>, ADR-0006) — it never was, and is not, part of
    /// a module's identity. <c>compile fix</c> strips the clause; move its
    /// value to <c>namespace_prefix</c> if the emit placement mattered.
    /// </summary>
    public const string NamespaceClauseRemoved = "TRULIC1010";

    /// <summary>
    /// An <c>enum</c> member carries a payload list (<c>Active(Since: Date)</c>,
    /// #353). An enum is a closed set of named constants that compiles to a C#
    /// <c>enum</c>; a case that carries data is a <c>union</c> variant. The
    /// message names the switch so the author moves the declaration instead of
    /// the emitted shape flipping silently.
    /// </summary>
    public const string EnumMemberPayload = "TRULIC1011";

    /// <summary>
    /// A <c>rounded</c> term is an operand of <c>+</c> or <c>-</c> (#749).
    /// <c>rounded</c> binds at the <c>*</c> <c>/</c> level, so
    /// <c>subtotal + tax rounded HalfUp to 2</c> rounds only <c>tax</c>. The
    /// author parenthesises the part they round.
    /// </summary>
    public const string AmbiguousRoundedOperand = "TRULIC1012";

    /// <summary>
    /// A rounded division by a literal <c>1</c> (#749). The division changes
    /// nothing, so the author rounds the value directly:
    /// <c>x rounded HalfEven to 2</c>.
    /// </summary>
    public const string RoundedDivisionByOne = "TRULIC1013";

    /// <summary>
    /// A <c>transitions</c> form reserved for a later construct (#744): a payload
    /// pattern on a source state (<c>AwaitingHotel(id) =&gt; …</c>), a payload
    /// on an <c>init</c> state, or a record seed (<c>init { … }</c>).
    /// </summary>
    public const string ReservedTransitionForm = "TRULIC1014";

    // Semantic errors (TRULIC2xxx)
    public const string UndefinedType = "TRULIC2001";
    public const string UndefinedSymbol = "TRULIC2002";
    public const string DuplicateDeclaration = "TRULIC2003";
    public const string TypeMismatch = "TRULIC2004";
    public const string TraitNotSatisfied = "TRULIC2005";
    public const string InvalidTransitionState = "TRULIC2006";
    /// <summary>
    /// A row states a rejection its subject cannot produce, because the subject
    /// declares no rejection channel at all: a function with no <c>rejects</c>
    /// clause returns its value and nothing else. The row's claim is not merely
    /// false — no execution can meet it — and the emitted check would read an
    /// error channel the return type does not carry.
    /// </summary>
    public const string UndeclaredRejection = "TRULIC2007";
    /// <summary>
    /// A capability that cannot stand in its <c>using</c> clause: a name that
    /// is not a declared capability, any capability on a function that is not
    /// <c>contextual</c> (only a contextual function's capabilities become
    /// parameters of the emitted method), or a capability the clause names
    /// more than once. A function's clause and a <c>transitions</c> block's
    /// clause are both checked. <see cref="Analysis.TypeChecker"/> raises it.
    /// </summary>
    public const string InvalidCapability = "TRULIC2008";
    public const string UnresolvedImport = "TRULIC2009";
    public const string InvalidFieldAccess = "TRULIC2010";

    // Contract errors (TRULIC3xxx)
    public const string MissingHappyPathVerification = "TRULIC3001";
    public const string MissingRejectionVerification = "TRULIC3002";
    public const string DeadContractMember = "TRULIC3003";
    public const string ClosedRejectionSetViolation = "TRULIC3004";
    /// <summary>
    /// An outcome of a recorded decision that no <c>Verified</c> row takes,
    /// no proven claim reaches and no sampled claim ran (#302): one per
    /// untaken outcome, at its line (<c>OutcomeObligationRule</c>).
    /// </summary>
    public const string UntakenOutcome = "TRULIC3005";

    // v0.2 — Property-based verification: `verify … forall` claims (#200, #268, #922)
    /// <summary>
    /// A <c>verify … forall</c> claim traverses an operation the SMT encoder cannot
    /// soundly discharge under its current encoding — non-exact Decimal
    /// division, any <c>rounded</c> operator, or a transitive call into a
    /// function that does. Per #268, refusal is a deliberate soundness gate,
    /// not a timeout or a missing tier. Z3's refusal sends the claim to the
    /// sampler (#922): a sampled claim keeps this warning beside its
    /// <c>sampled(N)</c> badge, so the reader sees why it is not proven. Emitted by
    /// <c>ProofConjectureDispatcher.Output.Diagnostics</c>
    /// alongside the result row. Default severity is <c>warning</c> across
    /// forall-claim and module-VC contexts per ADR-0002 §Severity;
    /// overridable per #194 via <c>trulic.json</c>.
    /// <para>
    /// A transition's <c>when</c> chain the encoder refuses (#744) reports it
    /// once, on the transition: which arrow an input takes, and whether one is
    /// shadowed, is uncertified.
    /// </para>
    /// </summary>
    public const string ProofRefusedNonExactOperation = "TRULIC3006";

    /// <summary>
    /// A <c>verify … forall</c> claim the discharge engine reached but could not close — the
    /// SMT solver returned <c>unknown</c> or timed out. Distinct from
    /// <c>refused</c> (deliberate decline) and <c>failed</c> (counter-example
    /// produced). Emitted by
    /// <c>ProofConjectureDispatcher.Output.Diagnostics</c>
    /// alongside the result row. Default severity per ADR-0002 §Severity:
    /// <c>error</c> for a forall claim, <c>warning</c> at module-VC scope. An
    /// undischarged claim is not sampled: only a refusal falls back to the
    /// sampler. A sampler that cannot finish leaves Z3's refusal standing, so
    /// that claim is TRULIC3008, not this code.
    /// </summary>
    public const string ProofUndischarged = "TRULIC3007";

    /// <summary>
    /// Z3 refused a <c>verify … forall</c> claim and the sampler could not
    /// answer it either: a binding targets a domain the day-1 generator set
    /// cannot sample from soundly — chiefly raw <c>String</c> without a
    /// recognized constraint (<c>in</c>, <c>matches</c>, <c>Length in</c>;
    /// see #279 for the day-1 generator scope) — no sample reached the
    /// assertions, or the sampler could not finish (a sample raised an
    /// exception naming no defect). Refusal is by design, not a
    /// missing feature. Emitted by
    /// <c>ProofConjectureDispatcher.Output.Diagnostics</c>
    /// alongside the result row. Default severity is <c>warning</c>;
    /// overridable per #194.
    /// </summary>
    public const string ForallSamplingRefused = "TRULIC3008";

    /// <summary>
    /// A <c>verify … forall</c> binding refers to a name that is
    /// not a parameter of the enclosing function, is missing the
    /// <c>:&lt;Type&gt;</c> annotation, and is used nowhere in its rows at a
    /// slot that would type it (#1241, D12).
    /// </summary>
    public const string ForallBindingUnresolved = "TRULIC3009";

    /// <summary>
    /// A hand-written <c>verify</c> row did not pass when executed: its
    /// assertion evaluated false (<c>Failed</c>) or it could not be run
    /// (<c>Unverified</c>, e.g. the surrounding module failed to compile).
    /// Distinct from <see cref="MissingHappyPathVerification"/> (TRULIC3001),
    /// which is a static-analysis finding that a function lacks a happy-path
    /// verify — this code reports the outcome of running one that exists.
    /// Surfaced by the live-verification LSP path; default severity error.
    /// </summary>
    public const string VerifyFailed = "TRULIC3010";

    /// <summary>
    /// ADR-0005 purity gate: the host C# implementation of an <c>extern</c>
    /// function reaches an impure construct — a banned BCL API (filesystem,
    /// network, console, ambient clock/locale, randomness, sync-over-async,
    /// reflection, interop), an <c>unsafe</c>/pointer/<c>stackalloc</c>
    /// construct, or mutable static state. Externs are trusted as pure domain
    /// primitives; impurity must be modelled as a capability (ADR-0001), never
    /// laundered through an extern. Fixed severity <c>error</c> and
    /// <b>not</b> overridable via <c>trulic.json</c> (#194) — it is a
    /// soundness floor, and a severity knob would be suppression by another
    /// name. Emitted by the verify pipeline over the in-memory compilation.
    /// </summary>
    public const string ImpureExternImplementation = "TRULIC3011";

    /// <summary>
    /// ADR-0005: an <c>extern module</c>'s <c>impl "…"</c> clause names a host
    /// C# file the verify pipeline cannot find (resolved relative to the
    /// declaring <c>.trulic</c>). Without the implementation the emitted
    /// partial declarations are unbound, so verification cannot proceed.
    /// </summary>
    public const string ExternImplFileNotFound = "TRULIC3012";

    /// <summary>
    /// A <c>verify … forall</c> claim on a function whose call graph transitively reaches an
    /// <c>extern</c> declaration. The SMT encoder cannot see through any C#
    /// body, so the claim can never be discharged symbolically — the outcome is
    /// <c>Unverified</c> carrying <c>Reason.ExternTaint</c> (the locked
    /// four-state model is preserved; this is not a fifth state). Distinct from
    /// <see cref="ProofRefusedNonExactOperation"/> (TRULIC3006), which is a
    /// widenable "can't-yet" refusal; extern taint is a permanent "can't-ever".
    /// The message names the reached extern and points the author at
    /// <c>verify</c> rows, which execute against the bundled impl. Default severity <c>error</c> (Unverified fails the build);
    /// overridable per #194.
    /// </summary>
    public const string ProofTaintedByExtern = "TRULIC3013";

    /// <summary>
    /// A <c>public extern</c> declaration carries no <c>verify</c> blocks. The
    /// exported surface of an extern module should publish test vectors that
    /// pin its bundled implementation to known-answer values; a vector-less
    /// public extern ships unconstrained. Bare (library-internal) externs are
    /// exempt — the obligation applies to the exported surface. Default
    /// severity <c>warning</c>; escalatable to error via <c>trulic.json</c>.
    /// </summary>
    public const string ExternMissingTestVectors = "TRULIC3014";

    /// <summary>
    /// A <c>verify … forall</c> discharge aborted under Z3's
    /// resource / time bound rather than being decided — a transient,
    /// load-dependent <c>Unverified</c> (<c>Reason.TimeoutInDischarge</c>) that
    /// a retry on an idle machine may clear. Reported at <c>warning</c> severity
    /// to distinguish it from a genuinely undischarged claim
    /// (<see cref="ProofUndischarged"/>, TRULIC3007, error): a flaky timeout
    /// should not read as a hard "the encoder cannot decide this" failure.
    /// </summary>
    public const string ProofDischargeTimedOut = "TRULIC3015";

    /// <summary>
    /// A <c>verify … forall</c> claim holds over unbounded ℤ but the discharge engine cannot
    /// establish <em>defect-freedom</em> over the quantified domain: an integer
    /// <c>+ - *</c> intermediate can exceed its runtime width (arithmetic
    /// overflow), a divisor can be zero, or an index can fall out of bounds
    /// (ADR-0009's closed defect list). Because generated code checks these and
    /// <em>throws</em>, a bare <c>Verified</c> would over-claim — the runtime
    /// traps for large inputs the claim silently accepted. The engine
    /// <c>Refuses</c> (widenable "can't-yet") carrying
    /// <c>Reason.DefectFreedomUnproven</c>, and the message points the author at
    /// bounding the input with a <c>where</c> clause or <c>check</c> precondition.
    /// The refusal sends the claim to the sampler (#922), and a sampled claim
    /// keeps this warning. When Z3 finds an input where the defect happens and
    /// the run meets that defect there, the claim fails with that input instead
    /// (#1261), so this code covers a defect Z3 cannot show at such an input.
    /// Distinct from <see cref="ProofRefusedNonExactOperation"/> (TRULIC3006, a
    /// non-exact Decimal operation). Default severity <c>warning</c>;
    /// overridable per #194.
    /// </summary>
    public const string ProofRefusedDefectReachable = "TRULIC3016";

    /// <summary>
    /// The mutation step of <c>trulic compile</c> (ADR-0019) derived a
    /// variant of a public declaration's logic that no valid oracle row
    /// separated from the original — an <em>indistinguishable variant</em>,
    /// concrete evidence that the declaration's verification surface
    /// under-constrains its logic. The message renders the edit as a
    /// source-level diff (before → after, with its span) plus the oracle rows
    /// that ran and passed. Raised as an error, so a new survivor fails the
    /// build (#922); overridable per the band-3 rules in
    /// <c>ConfigSeverityPolicy.trulic</c> as the project's escape hatch — an
    /// under-constraint finding is an obligation signal, not a soundness
    /// floor.
    /// </summary>
    public const string IndistinguishableMutationVariant = "TRULIC3017";

    /// <summary>
    /// A forall claim Z3 proved has per-obligation unsat-core evidence. The diagnostic
    /// reports contradictory assumptions or assumptions absent from that core.
    /// Default severity <c>info</c>; overridable per #899.
    /// </summary>
    public const string ProofAssumptionEvidence = "TRULIC3018";

    /// <summary>
    /// A <c>public extern</c> declaration carries no <c>because "…"</c> clause
    /// (#1046). An extern is where trust enters the program, and the clause
    /// records which property of the host implementation the domain relies on
    /// and why it is believed; the trust report and the ExternTaint message
    /// quote it. Bare (library-internal) externs are exempt, as for
    /// <see cref="ExternMissingTestVectors"/>. Default severity <c>warning</c>;
    /// overridable per the band-3 rules in <c>ConfigSeverityPolicy.trulic</c>.
    /// </summary>
    public const string ExternMissingJustification = "TRULIC3019";

    /// <summary>
    /// A landing can fail its alias's check, and the function neither declares
    /// that rejection nor handles it (#751). The proof gate in
    /// <c>trulic compile</c> and the editor asks Z3 to prove the check from the
    /// facts a landing may assume; the message gives Z3's counterexample, or
    /// says which construct Z3 does not read. Locked: a project config cannot
    /// lower it, because a landing it lets through throws at run time.
    /// </summary>
    public const string UnprovenLanding = "TRULIC3020";

    /// <summary>
    /// A landing the proof gate proved threw its alias's validation exception
    /// in a verify row or in the sampler (#751). The run-time check stays at
    /// every proven landing, so a throw means the proof was wrong: a soundness
    /// alarm in the toolchain, not a finding about the program. Locked.
    /// </summary>
    public const string LandingSoundnessAlarm = "TRULIC3021";

    /// <summary>
    /// Z3 proves a decision outcome of a function body unreachable (#1276): an
    /// <c>if</c> side, a match arm or a guard leaf's side that no legal input
    /// takes, given the function's <c>check</c>s, its parameters' alias checks
    /// and the conditions on the outcome's path. Dead code is a bug, so the
    /// default severity is <c>error</c>; overridable per the band-3 rules in
    /// <c>ConfigSeverityPolicy.trulic</c>. Where removing the outcome still
    /// compiles, <c>trulic compile fix</c> removes it. An outcome Z3 cannot
    /// decide is never reported. A match arm an earlier arm shadows by its
    /// pattern alone is <see cref="UnreachableMatchArm"/>'s.
    /// </summary>
    public const string UnreachableOutcome = "TRULIC3022";

    public const string ComplexityCeilingExceeded = "TRULIC3023";

    /// <summary>
    /// The sampler's interpreter contradicts Z3 (#1049). On a forall claim,
    /// Z3's counterexample holds when run, or a sample fails a claim Z3
    /// proved. On a mutation variant, the two functions agree at the input Z3
    /// chose to tell them apart, or a sample tells apart a variant Z3 proved
    /// equivalent. The toolchain is at fault, not the program. Locked, as
    /// <see cref="LandingSoundnessAlarm"/> is.
    /// </summary>
    public const string ToolchainDisagreement = "TRULIC3024";

    /// <summary>
    /// A proven forall claim whose domain holds no input (#1049): no sample
    /// ran in it (none reached it, or the sampler cannot draw a binding), and
    /// Z3 finds no input that satisfies the <c>where</c>
    /// clause, the bindings' checks and a row's preconditions together. The
    /// claim holds vacuously. An error that <c>trulic.json</c> can lower, as
    /// <see cref="UnreachableOutcome"/> is.
    /// </summary>
    public const string EmptyClaimDomain = "TRULIC3025";

    // v0.3 — Decision table exhaustiveness
    public const string UnreachableTableRow = "TRULIC2013";
    public const string NonExhaustiveTable = "TRULIC2014";

    // v0.3 — Trait field aliasing
    public const string InvalidTraitFieldAlias = "TRULIC2015";
    public const string MissingImplementBlock = "TRULIC2016";

    // TRULIC2017/2018 (physical-unit diagnostics) were retired with the units
    // feature (ADR-0017); the numbers are burned, never reused.

    // v0.3 — User-defined generics
    public const string GenericArityMismatch = "TRULIC2019";

    // v0.4 — Graph claims and graph proving (#744: `never`)

    /// <summary>
    /// A <c>never A =&gt; B</c> claim is false: an arrow goes from <c>A</c> to
    /// <c>B</c>.
    /// </summary>
    public const string NeverArrowExists = "TRULIC2020";

    /// <summary>
    /// A state that no arrow can reach: with <c>init</c>, a state no route from
    /// the entry enters; without it, a state that is neither a source nor a
    /// target of an arrow.
    /// </summary>
    public const string UnreachableState = "TRULIC2021";

    // TRULIC2022 (the dead-end heuristic) was retired by #744: a state that
    // arrows enter and never leave is terminal, inferred from the graph. The
    // number is burned, never reused.

    // v0.4 — Tag propagation and taint analysis
    public const string TagPropagationViolation = "TRULIC2023";
    public const string TagBlockingViolation = "TRULIC2024";

    // v0.4 — Fulfills enforcement
    public const string FulfillsWithoutVerify = "TRULIC2025";

    /// <summary>
    /// A <c>never ever A =&gt; B</c> claim is false: a route of arrows reaches
    /// <c>B</c> from <c>A</c>. The message prints the route (#744).
    /// </summary>
    public const string NeverEverRouteExists = "TRULIC2026";

    // v0.5 — Rejection composition across function calls
    public const string UnhandledRejection = "TRULIC2027";
    public const string IncompatibleRejection = "TRULIC2028";

    // v0.5 — Projection exhaustiveness; since #744 a `handles` group that
    // leaves a variant of its union, or a state, without a fact.
    public const string NonExhaustiveProjection = "TRULIC2029";

    // v0.5 — Match expression exhaustiveness.
    // TRULIC2030 covers the comparison-**predicate** case only — a `match` that
    // dispatches on `>`/`>=`/`<`/`<=` over an open numeric/string domain and
    // omits the unguarded `_` catch-all. That domain is undecidable to the
    // analyzer, so the code is a warning strict teams may escalate via
    // trulic.json (#396). Variant non-exhaustiveness is decidable and lives
    // under its own non-overridable code (TRULIC2077) so escalation of the
    // predicate case can never silence a missing union case.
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

    // ADR-0005: the `impl "…"` clause binds an extern module to its host C#
    // implementation; it is meaningless on a non-extern module.
    public const string ImplClauseOnNonExternModule = "TRULIC2041";

    // A `Bytes.FromHex("…")` compile-time constructor was given a literal that
    // is not valid even-length hexadecimal.
    public const string InvalidBytesLiteral = "TRULIC2042";

    // A `verify … forall` claim was attached to an extern declaration. An
    // extern's body is opaque to Z3 and to the sampler; its executable
    // obligations are `verify` rows.
    public const string ForallClaimOnExtern = "TRULIC2043";

    // A non-extern function declares a `Result<T,E>` return type. Result
    // returns are the extern form: the host implementation constructs the
    // Result. A Trulic body has no Ok/Error constructor syntax, so a
    // non-extern function with this return type can never produce a value —
    // failure paths are expressed with a `rejects` clause, which the compiler
    // wraps in Result automatically.
    public const string ResultReturnOnNonExtern = "TRULIC2044";

    /// <summary>
    /// Two (or more) modules share a resolved emit namespace (#306, ADR-0006)
    /// and emit identically-named C# types into it — shapes, entities,
    /// unions, errors, traits, tags, or the synthesized
    /// <c>&lt;ShortName&gt;Functions</c> class. Co-locating modules in one
    /// namespace is allowed; colliding type names are not, because the
    /// failure would otherwise surface as CS0101 in generated code with no
    /// back-reference to the responsible <c>.trulic</c> sources. One
    /// diagnostic is emitted per colliding declaration so every involved
    /// source location is pointed at.
    /// </summary>
    public const string CrossModuleTypeCollision = "TRULIC2045";

    /// <summary>
    /// A bodied function's return-type tag annotations (#117) are a checked
    /// declassification contract: on every return path, the inferred
    /// propagating tags of the returned expression must be a subset of the
    /// declared tags. One diagnostic per offending return path. Extern
    /// functions are exempt — their declared return tags are the trusted
    /// output of the host implementation.
    /// </summary>
    public const string TagDeclassificationViolation = "TRULIC2046";

    /// <summary>
    /// A <c>@Tag</c> application — on a parameter, field, return type,
    /// shape/entity declaration, or verify <c>tagged [...]</c> list — names no
    /// declared or imported tag (#117). Without this warning a typo'd tag
    /// silently disables taint tracking, which would let the TRULIC2046
    /// contract be defeated by a misspelling.
    /// </summary>
    public const string UnknownTagReference = "TRULIC2047";

    /// <summary>
    /// A positive <c>tagged [@X]</c> verify assertion that can never hold
    /// (#117): <c>@X</c> is a propagating tag that cannot flow to the
    /// function's output under the taint analysis. Negative
    /// <c>not tagged [...]</c> assertions are never flagged — the analysis
    /// over-approximates (proves absence, not presence).
    /// </summary>
    public const string TagAssertionImpossible = "TRULIC2048";

    /// <summary>
    /// A <c>match</c> arm is unreachable because an earlier unguarded wildcard
    /// (<c>_ =&gt; …</c>) already matches every value (#289). Mirrors the
    /// decision-table shadowing rule (<see cref="UnreachableTableRow"/>): once a
    /// catch-all has fired, no later arm can be reached, so the dead arm is
    /// almost certainly a mis-ordering. A guarded wildcard (<c>_ when c</c>) does
    /// not shadow — it can fail to fire — so it never triggers this warning.
    /// The same rule reads a transition's guarded chain (#744): an arrow after
    /// an unguarded arrow of the same source state, and an <c>otherwise</c>
    /// every chain closes before, are never taken.
    /// </summary>
    public const string UnreachableMatchArm = "TRULIC2049";

    /// <summary>
    /// A <c>match</c> used in expression position has a non-expression arm body
    /// — a brace block, or a bare <c>return</c>/<c>reject</c>/<c>if</c>/<c>let</c>/
    /// <c>emit</c>. Such bodies only lower where the match is a statement (its
    /// own control flow); in expression position the code generator cannot lower
    /// them, so they are rejected here with a source location instead of failing
    /// closed in codegen. The fix is to give every arm an expression body, or to
    /// hoist the match into statement position.
    /// </summary>
    public const string NonExpressionMatchArm = "TRULIC2050";

    /// <summary>
    /// A module outside the <c>Examples.*</c> namespace imports from an
    /// <c>Examples.*</c> module (#277). Examples are teaching artifacts with no
    /// stability guarantee; depending on them turns a pattern adopters should
    /// copy into a hidden dependency that breaks without warning. In-example
    /// imports (one <c>Examples.*</c> module importing another) are exempt — the
    /// rule keys on the importing module's declared namespace, not on disk
    /// path, so it holds for in-memory, generated, and unsaved sources alike.
    /// Unlike other semantic codes this one is overridable via
    /// <c>trulic.json</c>: the example/stdlib boundary is structural, not a
    /// soundness floor, and adopters who deliberately vendor an example as
    /// their own code may downgrade it.
    /// </summary>
    public const string ExamplesImportRestriction = "TRULIC2051";

    /// <summary>
    /// A generic argument in a field, alias base or union type case has no
    /// element parser. For example, the generated parser for
    /// <c>Page&lt;List&lt;Order&gt;&gt;</c> cannot supply one for <c>List&lt;Order&gt;</c>.
    /// </summary>
    public const string BoundaryParserUnsupportedType = "TRULIC2052";

    /// <summary>
    /// A divisor in a function body is not provably non-zero (#355). Trulic does
    /// not make <c>/</c> implicitly fallible; the author guards the divisor with
    /// a <c>check d != 0 rejects E</c> precondition, an enclosing <c>if</c>, or an
    /// early-return guard before dividing (or uses a non-zero literal). An
    /// unguarded divisor would throw <c>DivideByZeroException</c> at runtime,
    /// outside the Result contract, so it is rejected at compile time.
    /// </summary>
    public const string DivisionByZeroNotGuarded = "TRULIC2053";

    /// <summary>
    /// An emitted comparison uses a bounded-integer operand with a literal that
    /// the host integer cannot represent (#1172), or a <c>check</c> contains a
    /// representable comparison that is dead for its operand's range (#372).
    /// The former is an error at the literal. The latter remains advisory.
    /// forall rows keep the unbounded-integer model from ADR-0008.
    /// </summary>
    public const string IntegerCheckOutOfRange = "TRULIC2054";

    // TRULIC2055 stays spare. It was the row form of "this type carries no
    // ordering" (#404), raised by a rule that answered the question a second
    // time beside the two tables that own it. A row is lowered to the
    // comparison it states now, so the row and its `where` twin report ONE
    // code: TRULIC2117 for a governed scalar pair, TRULIC2107 for a temporal
    // one (#908). A retired code is never reused.

    /// <summary>
    /// A transition block's arrows <c>reject</c> more than one distinct domain
    /// error union (#415). A block's channel carries <c>NotAllowed</c> beside
    /// the members of one error union <c>U</c>, so all of its rejections must
    /// name members of the same union. The fix is to merge the rejection
    /// members into one error union, or split the transitions.
    /// </summary>
    public const string MixedTransitionRejectionUnions = "TRULIC2056";

    // TRULIC2057 (a declared member that clashed with the injected fallback
    // member) was retired by #744: the block owns `NotAllowed`, so nothing is
    // injected into an author's error union. The number is never reused.

    /// <summary>
    /// A union or error declares a variant named <c>Variants</c> (#402).
    /// Codegen nests each variant's backing record inside a
    /// <c>static class Variants</c> holder and emits a same-named public factory
    /// member per variant, so a variant literally named <c>Variants</c> would
    /// collide with that holder — producing a duplicate member/type name in the
    /// generated C#. The name is reserved: rename the variant.
    /// <para>
    /// The same code covers the other names a <c>transitions</c> block
    /// generates on its type (#744): <c>Name</c> and <c>Parse</c> on a status
    /// column, and <c>Command</c>, the nested command union, as a union's
    /// variant or a shape's or entity's field.
    /// </para>
    /// </summary>
    public const string ReservedVariantsHolderName = "TRULIC2058";

    /// <summary>
    /// A transition arrow rejects a built-in error type (<c>ExternFault</c>)
    /// (#415), as an owner or as the type of a value it rejects with. The
    /// members a block's channel carries beside <c>NotAllowed</c> come from one
    /// declared <c>error</c>; a built-in error type is not one. Reject a
    /// declared error union instead.
    /// </summary>
    public const string BuiltInTransitionRejectionType = "TRULIC2059";

    /// <summary>
    /// Two or more modules under analysis share the same declared name. Module
    /// names are the identity every downstream pass keys on — symbol tables,
    /// import resolution, and the emit namespace — so a duplicate silently
    /// shadows one module's symbols and misroutes its diagnostics. Reported on
    /// each colliding <c>module</c> declaration so both files point the author
    /// at the clash; rename one.
    /// </summary>
    public const string DuplicateModule = "TRULIC2060";

    /// <summary>
    /// A union or error declares a variant with the same name as the union
    /// itself (#502). The variant's backing record and static factory member
    /// would collide with the enclosing generated type (CS0509/CS0542), so the
    /// name is unavailable: rename the variant or the union.
    /// </summary>
    public const string SelfNamedVariant = "TRULIC2061";

    /// <summary>
    /// An <c>example</c> block omits one or more declared fields (#502).
    /// Examples lower to a call of the record's full positional constructor,
    /// so a partial example is uncompilable in the generated C# — every field
    /// must be assigned.
    /// </summary>
    public const string ExampleMissingField = "TRULIC2062";

    /// <summary>
    /// A tag declares a field whose type cannot be a C# attribute argument
    /// (#502). Tags lower to attributes, and attribute arguments are limited
    /// to compile-time constants — <c>String</c>, <c>Integer</c> and
    /// <c>Boolean</c> work; <c>Decimal</c>, <c>Uuid</c>,
    /// <c>LocalDateTime</c>, lists, and other types do not (CS0181).
    /// </summary>
    public const string UnsupportedTagFieldType = "TRULIC2063";

    /// <summary>
    /// An extern function carries <c>check ... rejects ...</c> clauses but does
    /// not declare a <c>Result&lt;T, E&gt;</c> return type. A check guard runs
    /// in the generated wrapper and constructs a variant of the extern's
    /// declared error type <c>E</c>; with a bare return the effective error is
    /// the synthetic <c>ExternFault</c>, which has no user variants, so the
    /// rejection could never be constructed. Declare the extern as
    /// <c>Result&lt;T, E&gt;</c> with the error type the checks reject into.
    /// </summary>
    public const string ExternCheckRequiresResultReturn = "TRULIC2064";

    /// <summary>
    /// A <c>transitions on &lt;field&gt;</c> clause names a field that does not
    /// exist on the declaring shape/entity, or whose type is not a directly
    /// declared union (#463). Codegen derives the emitted variant qualifier
    /// from the field's declared type name, so a missing field, a primitive
    /// field, or a union reached only through a type alias would all emit
    /// uncompilable C# — surface the error in Trulic terms instead.
    /// </summary>
    public const string InvalidTransitionTargetField = "TRULIC2065";

    /// <summary>
    /// A transition arrow's target is not a recognizable variant reference — it
    /// is neither a bare variant name (<c>Confirmed</c>), a qualified name
    /// (<c>Status.Confirmed</c>), nor a payload-carrying variant call
    /// (<c>Cancelled(reason)</c>). The transition graph cannot place such a
    /// target, so never-claim and unreachable-state analysis would
    /// silently skip it (#494). Reported instead of dropping the edge, which
    /// would void the graph's guarantees without a word.
    /// </summary>
    public const string UnrecognizedTransitionTarget = "TRULIC2066";

    /// <summary>
    /// A union / error variant with two or more payload fields is constructed
    /// (or destructured in a <c>match</c> pattern) positionally
    /// (<c>TooManyItems(count, max)</c>) rather than by named record
    /// (<c>TooManyItems { Count: count, Max: max }</c>) — ADR-0013. Two
    /// same-typed fields can be silently swapped in the positional form,
    /// reintroducing the argument-order bug class named fields exist to remove.
    /// Named construction is required at arity ≥ 2 (positional stays legal at
    /// 0–1 fields, where nothing can be misordered). <c>compile fix</c> rewrites
    /// the positional form to the named record using the declared field order.
    /// </summary>
    public const string PositionalVariantConstruction = "TRULIC2067";

    /// <summary>
    /// An <c>is { … }</c> verify expectation asserts a single field with a
    /// colon-less comparison (<c>Total &gt; 30.00</c>) rather than the colon
    /// field binder (<c>Total: &gt; 30.00</c>) — ADR-0012. The colon binder is
    /// the single, uniform field-expectation surface; a whole-subject predicate
    /// (<c>Items.contains(x)</c>) stays bare. <c>compile fix</c> inserts the
    /// colon.
    /// </summary>
    public const string ColonlessFieldComparison = "TRULIC2068";

    /// <summary>
    /// The subject keyword <c>it</c> (ADR-0012) appears outside a verify subject
    /// row — in a function body, a <c>check</c>, a field
    /// default, a transition arrow or fact, or a transitions verify row (whose
    /// subject is named explicitly, not <c>it</c>).
    /// <c>it</c> only denotes the attached function's subject inside its own
    /// verify rows; anywhere else it is an unresolved
    /// reference (and would otherwise reach codegen as an internal error).
    /// </summary>
    public const string SubjectKeywordOutsideVerify = "TRULIC2069";

    /// <summary>
    /// A named-record variant construction (ADR-0013) assigns a field the variant
    /// does not declare (a typo or a surplus field), or omits a declared one.
    /// Codegen lowers the named record to the positional factory by declared
    /// field order, so an unknown assignment would be silently dropped and a
    /// missing one would misalign — surface it instead.
    /// <para>
    /// THE TOTALITY HALF APPLIES TO A CONSTRUCTION, NOT TO AN EXPECTATION. A
    /// <c>rejects</c> value and an <c>emits</c> event build no value: each
    /// states which fields must match, so an omitted field is not a missing one
    /// and only the surplus half fires there. The reference states the rule for
    /// authors at §3.5.1 and applies it at §6.1.3 and §7.5;
    /// <see cref="Analysis.RejectionRowAnalyzer"/> raises the surplus half for a
    /// rejection, against the channel the subject returns.
    /// </para>
    /// </summary>
    public const string InvalidVariantConstructionField = "TRULIC2070";

    /// <summary>
    /// Under folder-derived module names (<c>module_names.mode: "folders"</c>,
    /// ADR-0014) a <c>.trulic</c> file lies outside the configured
    /// <c>root</c>, so no folder path relative to the root can supply its
    /// name prefix. Move the file under <c>root</c> or widen <c>root</c>.
    /// </summary>
    public const string ModuleFileOutsideRoot = "TRULIC2071";

    /// <summary>
    /// Under folder-derived module names a folder segment between <c>root</c>
    /// and the file cannot map to a name segment: after the sole
    /// <c>-</c> → <c>_</c> mapping it is empty or is not a legal identifier
    /// (ADR-0014 maps segments verbatim, with no case normalization). Rename
    /// the folder to a legal identifier.
    /// </summary>
    public const string UnmappableFolderSegment = "TRULIC2072";

    /// <summary>
    /// Under folder-derived module names two sibling folders differ only by
    /// letter case or by separator-vs-underscore, so a case-insensitive
    /// filesystem could silently merge what a case-sensitive one keeps
    /// distinct. Refused on every OS (ADR-0014) so derived identity is
    /// portable; rename one sibling to differ by more than case/separators.
    /// </summary>
    public const string AmbiguousFolderCasing = "TRULIC2073";

    /// <summary>
    /// Two or more <c>check</c> clauses in the same containing declaration (a
    /// type alias, shape/entity, function, or transitions block) carry the same
    /// optional label (#210). A label is a stable identity used by doc anchors,
    /// cross-references, and diagnostics, so a duplicate would make the address
    /// ambiguous. Reported on each colliding clause so every location is named;
    /// rename one. Labels are optional — omitting them is never a diagnostic.
    /// </summary>
    public const string DuplicateCheckLabel = "TRULIC2074";

    /// <summary>
    /// A <c>check</c> label (#210) is not a legal identifier fragment: it must
    /// match <c>[a-zA-Z][a-zA-Z0-9_-]*</c> and be 1–48 characters. Labels double
    /// as documentation anchor fragments and localization keys, so an arbitrary
    /// string (spaces, punctuation, leading digit) would not survive the round
    /// trip. Names the offending label.
    /// </summary>
    public const string InvalidCheckLabelFormat = "TRULIC2075";

    /// <summary>
    /// A Rational division result flows into an Integer slot without an
    /// explicit exact conversion. Rounding selects a Rational grid point;
    /// <c>.toIntegerExact()</c> separately checks the Integer representation.
    /// </summary>
    public const string DivisionResultRequiresExactConversion = "TRULIC2076";

    /// <summary>
    /// A `match` on a union subject does not cover one of its variants (#396).
    /// Variant coverage is decidable — the union enumerates its cases — so this
    /// is a soundness-adjacent semantic diagnostic that stays band-2
    /// non-overridable: unlike the predicate-domain case (TRULIC2030), it can
    /// never be legitimately silenced. Emitted at Error severity; the
    /// message names the union and the uncovered variant.
    /// <para>
    /// Coverage is <see cref="Analysis.MatchArmSubsumption.CoveredVariants"/>'s
    /// question, over the arm SET rather than one arm. Reference §4.7.6 states
    /// the rule per pattern shape and per closure form.
    /// </para>
    /// </summary>
    public const string NonExhaustiveVariantMatch = "TRULIC2077";

    /// <summary>
    /// An <c>implement</c> block maps a trait field to a source path while the
    /// declaration also has a direct field of the trait field's own name (#397
    /// case 2). The explicit mapping takes precedence — codegen emits the trait's
    /// view from the alias, not the same-named direct field — so the shadowing is
    /// flagged to keep it deliberate. Default severity <c>warning</c>: the code is
    /// well-defined (the alias wins), but a reader seeing both a <c>Total</c>
    /// field and <c>implement … { Total = GrandTotal }</c> should be told which
    /// one the trait sees.
    /// </summary>
    public const string TraitAliasShadowsField = "TRULIC2078";

    /// <summary>
    /// A <c>==</c> / <c>!=</c> comparison has a trait-typed operand (#397 case 4).
    /// A trait lowers to a bare C# interface with no declared equality, so the
    /// comparison would silently degrade to reference equality — a third equality,
    /// neither the entity's identity nor structural. Forbidden with a located
    /// diagnostic (the #404 fail-closed pattern): composition must never
    /// introduce an equality the author did not declare. Compare the implementing
    /// declaration (a shape or entity) instead, whose <c>Equals</c> remains
    /// available host-side.
    /// </summary>
    public const string TraitOperandEquality = "TRULIC2079";

    /// <summary>
    /// Two traits a shape/entity implements both require a field of the same
    /// name at structurally incompatible types (#397 case 1). A trait is a pure
    /// structural view, so a single underlying field cannot satisfy both
    /// requirements at once — checking each trait in isolation would ping-pong
    /// the author between the two type demands with no exit. Reported once at the
    /// declaration site, naming both traits, the field, and the two types, and
    /// pointing at the resolution: map one requirement onto a distinct field with
    /// an <c>implement</c> block. The per-trait <c>TraitNotSatisfied</c> that the
    /// same field would otherwise raise is suppressed, so the conflict is the
    /// single, actionable diagnostic.
    /// </summary>
    public const string CrossTraitFieldConflict = "TRULIC2080";

    /// <summary>
    /// The module import graph contains a cycle (#401). A module may not import
    /// itself, directly (<c>import Self</c>) or transitively (A → B → A). The
    /// import graph is a DAG: acyclicity is an established language value — the
    /// call graph is already acyclic (<see cref="RecursiveCallGraph"/>,
    /// TRULIC2038) — and import resolution, emit ordering, and the incremental
    /// driver's closure partitioning all assume it. The message names the full
    /// cycle path (<c>A → B → A</c>) so the author can break it at any edge; one
    /// diagnostic is emitted per module in the cycle, located at that module's
    /// offending <c>import</c>, so every participating file is pointed at.
    /// </summary>
    public const string ImportCycle = "TRULIC2081";

    /// <summary>
    /// A single module imports the same name from two different modules (#401) —
    /// e.g. both <c>A</c> and <c>B</c> export <c>Status</c> and the importer
    /// pulls both. First-import-wins silent shadowing contradicts the
    /// explicit-contracts philosophy, so the collision is a hard error naming
    /// both exporting modules. The sanctioned resolution is a selective import
    /// (<c>import A { … }</c> / <c>import B { … }</c>) so each visible name has
    /// exactly one source, or renaming the declaration at its source. One
    /// diagnostic is emitted per colliding name, located at the later import.
    /// </summary>
    public const string CrossImportCollision = "TRULIC2082";

    /// <summary>
    /// A capability (<c>Moment</c>, <c>CauseId</c>) is accessed inside a
    /// <c>match</c> arm's <c>when</c> guard (#377). Guards are ordinary,
    /// pure-by-construction expressions over already-bound values: keeping them
    /// free of capability access is what makes arm order a specification detail
    /// rather than an observable effect, and keeps guards reorderable and
    /// SMT-friendly. Forbid-all for v1 — there is no constant-capability
    /// carve-out (a narrower <c>Moment</c>-in-guard relaxation is a fast-follow
    /// keyed off #369's constant-vs-derived capability classification; relaxing
    /// later is non-breaking, tightening later would not be). Fail closed with a
    /// located diagnostic (the #404 pattern), naming the capability: bind it in a
    /// <c>let</c> before the match (<c>let now = Moment;</c>) and reference the
    /// binding in the guard. The guidance is scope-agnostic — the analyzer also
    /// runs for shape/entity transition guards, which have no function body.
    /// Band-2 non-overridable.
    /// </summary>
    public const string GuardCapabilityAccess = "TRULIC2085";

    /// <summary>
    /// A <c>match</c> arm names a union variant already matched by an earlier
    /// unguarded arm (#377) — a redundant duplicate that can never fire. Variant
    /// identity is decidable, so this is reported with certainty and codegen
    /// drops the dead arm rather than emitting the C# duplicate the host rejects.
    /// A warning (the reachability tier, matching the "no dead members"
    /// philosophy) and a deliberately overridable band-2 code:
    /// strict teams escalate it to an error via <c>trulic.json</c> (the #396
    /// severity mechanism). Guarded duplicates are exempt — a guarded arm never
    /// subsumes, so two arms on the same variant with distinct guards are not
    /// redundant. TRULIC2049 still covers arms shadowed by a wildcard; this is
    /// the variant-duplicate case. Duplicate literal arms are handled by
    /// TRULIC2087 (fail-closed); this code is variant-only.
    /// </summary>
    public const string RedundantVariantMatchArm = "TRULIC2086";

    /// <summary>
    /// Two <c>match</c> arms carry literal patterns (<c>Decimal</c> or
    /// <c>String</c>) that denote the same value, so the later arm is a
    /// duplicate that can never match (#377). The equality rules are decided
    /// and value-based: Decimal equality is scale-insignificant (#373 —
    /// <c>1.0</c> and <c>1.00</c> are the <em>same</em> pattern) and String
    /// equality is ordinal (#375) — the same answer code-point order gives,
    /// since the two units agree on equality (ADR-0032). The emitted constant patterns would also
    /// collide in the host compiler (Roslyn rejects the second as unreachable,
    /// CS8510), so the duplicate is refused at analysis with a located error
    /// (the #404 fail-closed pattern) rather than shipped as uncompilable C#.
    /// Band-2 non-overridable. Only an earlier <b>unguarded</b> literal
    /// subsumes; guarded value-equal literals coexist and are exempt.
    /// </summary>
    public const string LiteralPatternHostCollision = "TRULIC2087";

    // Codes TRULIC2083/2084 and 2088 stay spare (2085–2087 taken by #377 above;
    // 2089–2091 by #399 below).

    /// <summary>
    /// A <c>with</c> update assigns a field named in a <c>transitions on</c>
    /// block outside that block (#365) — directly (<c>o with { Status: … }</c>)
    /// or through a deep path (<c>o with { Items[0].Status: … }</c>). Such a
    /// write bypasses the transition graph entirely: edges a <c>never</c> claim rules out,
    /// documented as hard constraints, become trivially re-enterable. Transition
    /// arrows are the only sanctioned mutation path for a governed field;
    /// construction (<c>Order { Status: … }</c>) stays legal because it creates
    /// initial state rather than traversing an edge. Hard error, band-2
    /// non-overridable — a severity knob would void the graph's guarantee.
    /// </summary>
    public const string TransitionGovernedFieldWrite = "TRULIC2092";

    /// <summary>
    /// A <c>check</c> on a generic <c>shape</c>/<c>entity</c> applies a
    /// type-specific operation to a value whose declared type is one of the
    /// declaration's type parameters (#399 case 1). Generic envelopes are
    /// "data, not logic" (§3.9.1): a value of type parameter <c>T</c> is
    /// <em>opaque</em> in a check — parametricity permits only type-agnostic
    /// operations (equality <c>==</c>/<c>!=</c>, and container operations such
    /// as <c>.Length</c> whose <em>result</em> is <c>T</c>-free). Ordering
    /// (<c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>,
    /// <c>&gt;=</c>), arithmetic (<c>+</c>, <c>-</c>, <c>*</c>, <c>/</c>,
    /// <c>%</c>), member access, and indexing on a <c>T</c> value assume a
    /// capability <c>T</c> is not known to have, so they are rejected here.
    /// This is the load-bearing rule that lets a generic envelope's check
    /// discharge its verification obligation once per declaration (case 4),
    /// with <c>T</c> encoded as a single uninterpreted sort. The message names
    /// the type parameter, the operation, and the offending sub-expression. No
    /// constraint system (<c>T: Comparable</c>) exists in v1; loosening later
    /// is non-breaking.
    /// </summary>
    public const string TypeParamCheckOperation = "TRULIC2089";

    /// <summary>
    /// An entity's identity field has a generic (type-argument-bearing) type —
    /// e.g. <c>Id: Wrapper&lt;Uuid&gt;</c> (#399 case 3). Identity must stay a
    /// scalar or an alias key: an envelope's equality is one the SMT tier
    /// refuses to expand (§3.7.5) and it has no host persistence story for a
    /// composite wrapper key. Rejected alongside the
    /// existing optional (TRULIC2034) and collection (TRULIC2035) identity
    /// restrictions, naming the entity, the field, and its type. Loosening
    /// later (composite keys, #273) is non-breaking.
    /// </summary>
    public const string GenericIdentityField = "TRULIC2090";

    /// <summary>
    /// A function signature declares its own type parameters —
    /// <c>pure Process&lt;T&gt;(…)</c> (#399 case 5). Type parameters are
    /// introduced <em>only</em> by <c>shape</c> / <c>union</c> / <c>entity</c>
    /// declarations (data); a function signature may mention only concrete
    /// instantiations. Generic functions are not allowed per §3.9.1's
    /// data-not-logic rule. Emitted as a dedicated construct-aware parse
    /// diagnostic — naming the function and pointing at the rule — replacing
    /// the misleading "expected `(`" the type-parameter <c>&lt;</c> otherwise
    /// produced.
    /// </summary>
    public const string GenericFunctionForbidden = "TRULIC2091";

    /// <summary>
    /// <c>==</c>/<c>!=</c> — or a call argument against its declared parameter
    /// — mixes two DISTINCT constrained aliases (#374): <c>userId ==
    /// orderId</c> where both alias <c>Integer</c>, or passing an
    /// <c>OrderId</c> where a <c>UserId</c> parameter is declared. Constrained
    /// aliases are nominal (§3.3): both operands would silently widen to the
    /// shared base and compare raw values, defeating the distinction the
    /// aliases exist to create. Chain-related aliases (<c>type A: B</c> vs
    /// <c>B</c>) are NOT siblings — <c>A</c> widens to <c>B</c> — and an
    /// unresolvable operand type stays silent (honest refusal; the full
    /// expression-level type checker remains future work). Hard error, band-2
    /// non-overridable: a severity knob would re-open the sibling-<c>==</c>
    /// hole. The fix is an explicit unwrap (<c>.Value</c>) when the raw values
    /// are really meant to be compared.
    /// </summary>
    public const string DistinctAliasMixing = "TRULIC2093";

    /// <summary>
    /// <c>==</c>/<c>!=</c> compares a constrained alias with its own base type
    /// (#374): <c>email == someString</c>, or against a base-typed literal
    /// (<c>email == "junk"</c>). The base operand has not passed the alias's
    /// validation, and post-#371 the emitted base→alias conversion THROWS on an
    /// invalid base value — so what looks like a <c>false</c>-yielding
    /// comparison is a host defect at the comparison site. Alias→base widening
    /// stays implicit and legal everywhere else (arguments, <c>let</c>); only
    /// the equality mix is refused. Hard error, band-2 non-overridable. The fix
    /// is an explicit unwrap (<c>email.Value == s</c>) or widening the alias
    /// through a base-annotated <c>let</c> first.
    /// </summary>
    public const string AliasBaseComparison = "TRULIC2094";

    /// <summary>
    /// A rejection written bare where no channel is declared: a fact's
    /// <c>check</c>, and a command's <c>check</c> or <c>otherwise rejects</c>,
    /// since a transitions block's channel is the one its checks name (#744;
    /// #370 for the retired <c>projection</c>). Every bare form is refused,
    /// whatever it names. A fact is refused only through its own
    /// <c>check … rejects U.Member</c>, which names the union its group
    /// rejects into: <c>Replay</c>'s result is then
    /// <c>Result&lt;State, U&gt;</c> and short-circuits on the first refusal,
    /// and with no union named the fold has no defined result. A function's
    /// check, a <c>reject</c> and an extern's check name the member of the
    /// one channel that carries it instead (language reference §4.2). The fix
    /// is to name the owner, or to drop the check. Hard error, band-2
    /// non-overridable.
    /// </summary>
    public const string ProjectionRejectionWithoutContract = "TRULIC2095";

    /// <summary>
    /// A union / error variant is applied positionally with the wrong number of
    /// arguments — <c>Circle(a, b)</c> against <c>Circle(Radius: Integer)</c>,
    /// <c>Point(x)</c> against a unit variant, or <c>Shape.Circle()</c> in value
    /// position (#586). Positional application is legal only at 0–1 payload
    /// fields (arity ≥ 2 is TRULIC2067's named-record rule), so this is the code
    /// that owns argument count wherever the positional form is sanctioned. It
    /// applies equally to construction and to a <c>match</c> / <c>table</c>
    /// pattern that destructures the payload — one is the mirror of the other.
    /// <para>
    /// Without it the mismatch reached codegen, where no lowering can invent or
    /// drop a payload field, and the author saw only a raw Roslyn error
    /// (CS0246 / CS1501) over generated C# they never wrote. Hard error, band-2
    /// non-overridable: a severity knob would ship uncompilable host code. The
    /// message names the variant, its declared payload fields, and the argument
    /// count written.
    /// </para>
    /// <para>
    /// Band-2 membership is by numeric range, not by an explicit list — only
    /// the four deliberately-overridable band-2 codes are named in
    /// <c>ConfigSeverityPolicy.trulic</c>, and everything else in the band
    /// falls through its <c>(2, _) =&gt; false</c> row. So this code is
    /// non-overridable without any policy change.
    /// </para>
    /// </summary>
    public const string PositionalVariantArity = "TRULIC2096";

    /// <summary>
    /// A <c>match</c> carries a guarded arm and nothing else closes it (#587).
    /// A guard is an arbitrary runtime predicate, so a guarded arm — including a
    /// guarded wildcard <c>_ when p</c> — can fail to fire: when every guard is
    /// false no arm matches and the emitted C# <c>switch</c> falls through to
    /// the synthesised
    /// <c>throw new InvalidOperationException("Non-exhaustive match")</c> arm,
    /// an unhandled defect with no Trulic diagnostic. Only <b>unguarded</b> arms
    /// can close a match: an unguarded wildcard, an unguarded total arm per
    /// union variant, or both Boolean literals on a Boolean subject. The fix is
    /// an unguarded catch-all after the guarded arms. Hard error, band-2
    /// non-overridable — totality is the "no unhandled defects" floor, not a
    /// style preference. The message names the match subject and the offending
    /// guarded arm; the location is the arm.
    /// <para>
    /// Distinct from TRULIC2077, which names <i>which</i> union variant is
    /// uncovered and stays an advisory warning: TRULIC2097 is the totality
    /// verdict and fires for primitive subjects too, where no variant list
    /// exists to enumerate. A subject the guard-cover proof models is left to
    /// that proof (#605); see <c>TransitionAnalyzer.LeftToGuardCoverProof</c>.
    /// </para>
    /// <para>
    /// A transition's chain over a listed state closes the same way (#744):
    /// on an unguarded arrow, or on the transition's <c>otherwise rejects</c>.
    /// A chain whose every arrow is guarded and that has no <c>otherwise</c>
    /// is this error, at the chain's last arrow.
    /// </para>
    /// <para>
    /// Band-2 membership is by numeric range, not by an explicit list — only
    /// the four deliberately-overridable band-2 codes are named in
    /// <c>ConfigSeverityPolicy.trulic</c>, and everything else in the band
    /// falls through its <c>(2, _) =&gt; false</c> row. So this code is
    /// non-overridable without any policy change.
    /// </para>
    /// </summary>
    public const string GuardedArmCannotCloseMatch = "TRULIC2097";

    /// <summary>
    /// A <c>match</c> arm — or a <c>table</c> row pattern — names a variant of a
    /// union OTHER than the subject's (#597): <c>Other.Bumped(a)</c> matched
    /// against an <c>Ev</c> subject. The pattern can never match, so the branch
    /// is dead: the verification tier typed the arm's bindings from the foreign
    /// union and returned a green <c>Verified</c> for an obligation no execution
    /// can exercise, and codegen then failed with a raw Roslyn CS8121 over C#
    /// the author never wrote. Reported here instead, naming the variant, the
    /// union it belongs to, and the subject's union — the same shape
    /// <see cref="ClosedRejectionSetViolation"/> (TRULIC3004) uses.
    /// <para>
    /// SCOPE: only where the subject's union is POSITIVELY determined from its
    /// declared type (the #587/#598 rule). A computed subject, a call result, or
    /// an alias-typed one is skipped, never guessed at from the arm names.
    /// A pattern naming a variant that exists NOWHERE is a different defect
    /// (#592) and stays silent here, as does a qualifier that resolves to a
    /// shape / alias / unknown name rather than to a union.
    /// </para>
    /// <para>
    /// The transition-arrow analogue — an arrow target qualified with a union
    /// other than the governed field's — is reported by
    /// <see cref="InvalidTransitionState"/> (TRULIC2006), which already owns
    /// "this arrow names a variant the governed union does not have".
    /// </para>
    /// <para>
    /// Hard error, band-2 non-overridable: membership is by numeric range, and
    /// only the four deliberately-overridable band-2 codes are named in
    /// <c>ConfigSeverityPolicy.trulic</c> — everything else in the band falls
    /// through its <c>(2, _) =&gt; false</c> row. A severity knob would let a
    /// vacuous <c>Verified</c> be reinstated.
    /// </para>
    /// </summary>
    public const string ForeignUnionVariantPattern = "TRULIC2098";

    /// <summary>
    /// A variant of one union is used as a VALUE where another union's type is
    /// required (#612): <c>d with { S: Other.Active }</c> against a
    /// <c>Status</c>-typed field, <c>return Other.Draft</c> from a
    /// <c>Status</c>-returning function (explicit, or implicit via any
    /// returning trailing expression — body, if-statement branch, or
    /// statement-match arm block), an annotated <c>let</c>, a construction
    /// field, a call argument against a union-typed parameter, a variant
    /// payload field, a transition arrow's own <c>with { … }</c> update, a
    /// verification input (function verify arguments, transition verify entry
    /// arguments), or an <c>example</c> field — including a value that flows there
    /// through match / if / table results, and an ELEMENT of a typed
    /// container in any of those positions (a <c>List&lt;T&gt;</c> literal
    /// element, an <c>Option&lt;T&gt;</c> <c>Some</c> value), which the
    /// emitter coerces to the declared element type. An error
    /// union's variant in a plain-union position is the same refusal. A variant
    /// value only fits its own union — the program cannot build — but the
    /// mismatch would otherwise surface as a raw
    /// Roslyn CS0029/CS1503 over generated C# the author never wrote. Reported
    /// here instead, naming the variant, the union it belongs to, and the
    /// required union — the same shape <see cref="ClosedRejectionSetViolation"/>
    /// (TRULIC3004), <see cref="ForeignUnionVariantPattern"/> (TRULIC2098), and
    /// <see cref="InvalidTransitionState"/> (TRULIC2006) use.
    /// <para>
    /// SCOPE: both sides must be POSITIVELY determined (the #598 rule). The
    /// value must be a union-qualified variant reference whose qualifier
    /// resolves DIRECTLY to a union declaring the variant; the target's
    /// declared type must resolve to a union — through alias chains, container
    /// element types, generic instantiation, and every segment of a field path
    /// — resolved in the module that DECLARED that type (a callee's parameter,
    /// an imported shape's field), so a name a selective import hides is still
    /// read in the vocabulary it was written in. The two sides are compared by
    /// DECLARING MODULE AND NAME, so a consumer's own <c>Status</c> is not the
    /// dependency's <c>Status</c>; and any SYMBOL two visible declarations claim
    /// — a type, a callee, a module alias, a transition entry — is declined
    /// outright, because taking the first would state ownership that was never
    /// determined (and, for a callee, would make the verdict depend on import
    /// order). What is skipped, never guessed
    /// at: a value whose own type would have to be INFERRED (a call result, an
    /// indexer read, a computed expression), a bare variant name, an
    /// alias-QUALIFIED value (<c>SA.Draft</c> denotes nothing — #629), a
    /// variant the named union does not declare (#592), and a target that
    /// resolves to no union. One case refuses an owner that has no such case:
    /// a bare owner that names a shape, entity, trait or alias over no union,
    /// or a union or enum that does not declare the case, visible here, beside
    /// a required union that does declare it (`Status.Full` at an imported
    /// `Status` slot beside a local `shape Status` or `union Status { A B }`). The
    /// pattern-position twin is TRULIC2098; the transition-arrow twin is
    /// TRULIC2006.
    /// </para>
    /// <para>
    /// Hard error, band-2 non-overridable: membership is by numeric range, and
    /// only the four deliberately-overridable band-2 codes are named in
    /// <c>ConfigSeverityPolicy.trulic</c> — everything else in the band falls
    /// through its <c>(2, _) =&gt; false</c> row. A severity knob would ship
    /// uncompilable host code.
    /// </para>
    /// </summary>
    public const string ForeignUnionVariantValue = "TRULIC2099";

    /// <summary>
    /// A <c>match</c> arm — or a <c>table</c> row pattern — names a variant no
    /// union declares (#592): a typo, a renamed variant, or a name that is not
    /// a variant at all. The arm can never match, and codegen lowered the name
    /// verbatim, so the author saw only a raw Roslyn error over generated C#
    /// they never wrote (CS0103 bare, CS0246 + CS0103 positional, CS0117 when
    /// the pattern was union-qualified). Reported here instead, naming the
    /// pattern and the union it answers to — the same shape
    /// <see cref="ForeignUnionVariantPattern"/> (TRULIC2098) uses.
    /// <para>
    /// SCOPE: the sibling of TRULIC2098 and positively determined by the same
    /// rule. The subject's union must resolve from its declared type (alias
    /// chains followed), and the union the pattern ANSWERS TO must be
    /// determined: its own qualifier when it carries one, the subject's union
    /// when it is bare. A bare name some OTHER visible union declares is
    /// TRULIC2098's, not this code's — the two partition the space, so exactly
    /// one fires. What is skipped: a qualifier that resolves to no union (a
    /// shape, an alias, a module path), and a subject whose union does not
    /// positively type.
    /// </para>
    /// <para>
    /// One subject that does not positively type is NOT skipped, and that is
    /// the boundary with <see cref="VariantPatternOverUntypedCallback"/>
    /// (TRULIC2124): a callback lambda parameter the call could not type has no
    /// Trulic type that anything further out can give it, so a variant pattern
    /// over it answers to no union and is refused there. Every other untypeable
    /// subject stays this code's documented silence.
    /// </para>
    /// <para>
    /// Hard error, band-2 non-overridable: membership is by numeric range, and
    /// only the four deliberately-overridable band-2 codes are named in
    /// <c>ConfigSeverityPolicy.trulic</c> — everything else in the band falls
    /// through its <c>(2, _) =&gt; false</c> row. A severity knob would ship
    /// uncompilable host code.
    /// </para>
    /// </summary>
    public const string UnknownVariantPattern = "TRULIC2100";

    /// <summary>
    /// A <c>match</c> arm's LITERAL pattern belongs to a different scalar class
    /// than the subject (#642) — <c>match n { true =&gt; … }</c> over an
    /// <c>Integer</c>. The arm can never match, and its only other report is a
    /// Roslyn conversion error (CS0029) over generated C# the author never
    /// wrote, which does not name the arm. A literal at a position no literal
    /// spells, a union, an enum, an error, an <c>Option</c>, a list or a map,
    /// is the same refusal (#1374).
    /// <para>
    /// Both sides are positively determined and reduce to a scalar class through
    /// the dogfooded <c>MatchPatternPolicy</c> table, which declines whenever
    /// either is outside its closed vocabulary — so widening that vocabulary can
    /// only turn a decline into an answer. It also fires when the classes agree
    /// but the host type cannot hold the value (<c>9223372036854775808</c> over
    /// an <c>Integer</c>).
    /// </para>
    /// <para>
    /// <c>Date</c>, <c>Time</c>, <c>LocalDateTime</c>, <c>Uuid</c> and <c>Bytes</c>
    /// are NOT declines: they classify as <c>Opaque</c> and every literal over
    /// one is refused, with advice naming a guard or a wildcard — a relational
    /// pattern over such a subject is itself CS9135.
    /// </para>
    /// <para>
    /// Hard error, band-2 non-overridable: membership is by numeric range, and
    /// only the four deliberately-overridable band-2 codes are named in
    /// <c>ConfigSeverityPolicy.trulic</c>. A severity knob would ship
    /// uncompilable host code.
    /// </para>
    /// </summary>
    public const string LiteralPatternTypeMismatch = "TRULIC2101";

    /// <summary>
    /// A <c>match</c> that nothing closes and that no other rule reported (#599):
    /// an unguarded literal match over an open domain
    /// (<c>match n { 1 =&gt; …  2 =&gt; … }</c>), or a Boolean subject missing one
    /// of its two values. An uncovered value reaches the fallback the emitter
    /// synthesises and throws
    /// <c>InvalidOperationException("Non-exhaustive match")</c> at run time.
    /// <para>
    /// WARNING, band-2 OVERRIDABLE, shaped like TRULIC2030 rather than
    /// TRULIC2097: an author may know the domain is narrowed by an upstream
    /// <c>check</c>, which Trulic cannot express, so the <c>_</c> arm this asks
    /// for can be genuinely dead code.
    /// </para>
    /// <para>
    /// A RESIDUAL: it fires only for a match <b>no other diagnostic reported at
    /// all</b> — measured from the diagnostic list, never enumerated as codes,
    /// so a rule added later joins the suppression without an edit here.
    /// </para>
    /// </summary>
    public const string NonExhaustiveValueMatch = "TRULIC2102";

    /// <summary>
    /// A transition rejects a type that RESOLVES to something other than a
    /// declared <c>error</c> — a <c>union</c>, a <c>shape</c>, an
    /// <c>entity</c>, or a refined alias. The block's helpers share one typed
    /// channel, <c>NotAllowed</c> beside the members of one declared
    /// <c>error</c> <c>U</c> (TRULIC2056, #744), and a rejection is a member
    /// of that error, so every other kind names no member the channel holds.
    /// <para>
    /// A GENERIC union is the same break twice over. Nothing supplies its type
    /// arguments — a rejection target carries none
    /// (<c>Bad&lt;Integer&gt;.Other</c> does not parse), a nullary variant has
    /// no payload to infer them from, and the host declaration's own type
    /// parameters do not bind the union's, so a NON-generic host breaks too.
    /// The emitter could only spell the bare name and produce the CS0305 that
    /// #628 fixed for the declaring type. An <c>error</c> cannot carry type
    /// parameters (pinned by
    /// <c>CheckHostScopeTests.OnlyShapesEntitiesAndUnions_CarryTypeParameters</c>),
    /// so requiring one closes the generic case as well.
    /// </para>
    /// <para>
    /// A rejection that reads a value (a field's or a parameter's member, or a
    /// bare value name, language reference "Qualified names") rejects with the
    /// value's type, so a value of a type that is no declared error is this
    /// code too, located at the rejection rather than the block
    /// (<c>TypeChecker.ValueRejection</c>).
    /// </para>
    /// <para>
    /// The sibling of <see cref="BuiltInTransitionRejectionType"/>, which keeps
    /// the built-in types (<c>ExternFault</c>) it already names.
    /// </para>
    /// <para>
    /// An UNRESOLVED target is not reported here. This code's message is a
    /// claim about the target — that it resolves to something other than an
    /// <c>error</c> — and only a positive resolution supports it. Measured: a
    /// module analysed WITHOUT its imports, which the language server does
    /// constantly, would draw this on a correctly declared <c>error</c> in the
    /// module next door and tell the author to re-declare it. A target that
    /// truly names nothing still emits broken C# and nothing reports it; that
    /// gap wants an unresolved-reference diagnostic rather than this claim.
    /// </para>
    /// </summary>
    public const string NonErrorTransitionRejectionType = "TRULIC2103";

    /// <summary>
    /// A transition entry PARAMETER, or a type parameter of the declaring
    /// shape or entity, takes a name the emitted entry method reads members
    /// off: the target field's declared type name, spelled
    /// <c>{Union}.Variants.{X}</c> for each arrow, and the block's rejection
    /// channel, spelled <c>{Error}.{Variant}</c> inside the block's
    /// <c>TransitionRejection</c>. A same-named local or type
    /// parameter captures it, and the member lookup lands on the wrong thing
    /// (CS1061, or CS0704 for a type parameter).
    /// <para>
    /// The MESSAGE names where the block takes each name from, never what the
    /// name is. The claimant may be shadowing it — a type parameter called
    /// <c>Status</c> is exactly what <c>Stage: Status</c> resolves to — so
    /// calling it "the state union" would assert something false about the
    /// program being reported. For the same reason the remedy promises only
    /// that a renamed type parameter stops capturing the name, not that a type
    /// of that name exists to take its place.
    /// </para>
    /// <para>
    /// The reverse of the collision the emitter RENAMES: there, a value name
    /// claims a type parameter, and moving the type parameter behind
    /// <c>__</c> is meaning-preserving. Here neither side can move. An entry
    /// parameter's name is the emitted host API, and the guard bodies
    /// reference it by source spelling; a type parameter that takes a type's
    /// name has already SHADOWED that type in Trulic, so re-spelling it would
    /// silently pick the other meaning.
    /// </para>
    /// <para>
    /// A parameter DECLARED WITH the captured type is exempt. C# §12.8.7.1,
    /// the "Color Color" rule, keeps <c>Name.StaticMember</c> resolving
    /// against the type, so <c>Close(DoorState: DoorState)</c> compiles — the
    /// rule reads the parameter's declared TYPE, not its name alone. An alias
    /// of that type does not qualify: it emits as its own C# type, which
    /// carries no member. A TYPE PARAMETER never qualifies, because C# hides
    /// the type outright (CS0704).
    /// </para>
    /// <para>
    /// SCOPE: the two names the EMITTER ITSELF injects. The declaring type is
    /// excluded by measurement — it is spelled solely as a type argument and a
    /// parameter type, where a same-named local does not capture it, which the
    /// <c>declaring type</c> control cell in
    /// <c>CheckHostScopeTests.CapturedTypeNameCells</c> pins. <c>self</c> and
    /// the capability references are lower-case initial and cannot name a
    /// type. A match arm binder is renamed before it reaches this scope.
    /// </para>
    /// <para>
    /// NOT COVERED: a type name the AUTHOR spells inside a guard or a
    /// <c>with</c> value, which the emitter lowers verbatim into the same
    /// scope — <c>Close(Tier: Integer) { … check Level == Tier.Gold … }</c>
    /// still reaches CS1061. That gap is not transition-specific (the same
    /// spelling breaks in a <c>pure</c> function body) and is tracked
    /// separately.
    /// </para>
    /// </summary>
    public const string TransitionNameCapturesEmittedType = "TRULIC2104";

    /// <summary>
    /// A string literal in an <c>Instant</c> position does not carry its own
    /// offset (#724). The literal lowers to <c>DateTimeOffset.Parse</c>, whose
    /// <c>DateTimeStyles</c> default reads the MACHINE's zone for offset-less
    /// text, so a literal in a <c>verify</c> row or an <c>example</c> denoted a
    /// different instant on a different machine — the tool that promises a
    /// machine-independent answer producing a machine-dependent one.
    /// <para>
    /// The accepted set is <c>HostInstantFormats</c>, the same closed table the
    /// boundary parser matches, so a text the boundary refuses cannot compile
    /// as a literal either. The message separates the two failures: a
    /// well-formed text whose zone is the one missing part, and a text that
    /// names no instant at all.
    /// </para>
    /// <para>
    /// Hard error, band-2 non-overridable. A severity knob here would change
    /// the instant a verified rule computes, which is the soundness floor the
    /// ADR "Host instants must carry their own offset" states.
    /// </para>
    /// </summary>
    public const string InstantLiteralWithoutOffset = "TRULIC2105";

    /// <summary>
    /// A <c>+</c> concatenates a <c>String</c> with an operand of another type
    /// (#724). The emitted <c>checked(a + b)</c> resolves to an implicit
    /// <c>ToString()</c> under the ambient culture, so one value produces
    /// different text on different machines: measured over seven cultures, one
    /// instant renders seven ways in three calendars, a <c>Decimal</c> five
    /// ways and an <c>Integer</c> four.
    /// <para>
    /// The rule is over the MECHANISM — an implicit rendering picks a format
    /// the domain never chose — not over the culture-sensitive types, so it
    /// also refuses <c>Boolean</c>, <c>Uuid</c> and <c>Bytes</c>, whose fixed
    /// renderings (<c>"True"</c>, <c>"System.Byte[]"</c>) are equally unchosen.
    /// Both operands must type positively; an operand the binder cannot type
    /// declines.
    /// </para>
    /// <para>
    /// Hard error, band-2 non-overridable. The same soundness floor: an
    /// overridable severity would let a verified <c>pure</c> function keep a
    /// machine-dependent result.
    /// </para>
    /// </summary>
    public const string ImplicitRendering = "TRULIC2106";

    /// <summary>
    /// An arithmetic or ordering operator over a temporal operand that the
    /// language does not define (#675, #793).
    /// <para>
    /// <see cref="Trulic.Compiler.Analysis.Binding.ExpressionTypes.ClassifyTemporalArithmetic"/>
    /// owns which combinations are defined. An instant takes a window added or
    /// subtracted. A window takes a window added or subtracted. Two instants
    /// subtract to a window. A window takes a whole count as a factor. Two
    /// operands of one temporal name order, the three civil names included,
    /// and ordering is all the civil three define. Everything else is refused
    /// here rather than left to the host. C# converts a <c>decimal</c> to a
    /// <c>double</c> implicitly, and <c>TimeSpan</c> defines
    /// <c>operator *(TimeSpan, double)</c>, so <c>Duration * Decimal</c>
    /// COMPILES and loses precision. A civil pair is sharper still:
    /// <c>TimeOnly - TimeOnly</c> yields a <c>TimeSpan</c> the language never
    /// named. The rest reach the author as a raw CS0019 or CS0023.
    /// </para>
    /// <para>
    /// Hard error, band-2 non-overridable. A knob here would either restore the
    /// silent precision loss or leave a CS error with no Trulic explanation.
    /// </para>
    /// </summary>
    public const string UndefinedTemporalArithmetic = "TRULIC2107";

    /// <summary>
    /// A string literal in a <c>Duration</c> position is outside the accepted
    /// texts (#675).
    /// <para>
    /// Two spellings are accepted, and a leading <c>P</c> separates them. One
    /// is an ISO 8601 duration (<c>P180D</c>, <c>PT1H30M</c>). The other is
    /// .NET <c>TimeSpan</c> text (<c>180.00:00:00</c>). A year or month
    /// designator is refused separately, because no <c>TimeSpan</c> denotes a
    /// calendar span. A text with no <c>:</c> is refused too: <c>TimeSpan.Parse("5")</c>
    /// reads 5 as five days.
    /// </para>
    /// <para>
    /// The accepted set is <c>TrulicDuration</c>, the same one the boundary
    /// parser calls. A text the boundary refuses cannot compile as a literal.
    /// Hard error, band-2 non-overridable: the literal lowers to
    /// <c>TrulicDuration.Parse</c>, so the alternative is an unconditional throw.
    /// </para>
    /// </summary>
    public const string DurationLiteralNotADuration = "TRULIC2108";

    /// <summary>
    /// A string literal in a <c>LocalDateTime</c> position is outside the accepted
    /// zoneless texts (ADR-0029).
    /// <para>
    /// A <c>LocalDateTime</c> is a <c>Date</c> and a <c>Time</c>, and it holds no
    /// zone. It lowers to <c>System.DateTime</c> with
    /// <c>DateTimeKind.Unspecified</c>.
    /// </para>
    /// <para>
    /// The message separates the two failures, the way TRULIC2105 does for the
    /// mirror rule. A literal that STATES A ZONE states a part the value drops.
    /// The author would then read one instant in the source and get another in
    /// the store. That remedy names <c>Instant</c>, the type that keeps the
    /// offset. A text that names no date and time is outside the accepted
    /// formats. That remedy names the shape to write.
    /// </para>
    /// <para>
    /// The accepted set is the zoneless half of <c>HostInstantFormats</c>, the
    /// same closed table the boundary parser matches. Hard error, band-2
    /// non-overridable: the alternative is a silent truncation.
    /// </para>
    /// </summary>
    public const string ZonedDateTimeLiteral = "TRULIC2109";

    /// <summary>
    /// A built-in scalar's constructor is written in a form the language does
    /// not define (#795, #798, ADR-0029).
    /// <para>
    /// Three forms carry the whole <c>Zone</c> surface. <c>Zone.Utc</c> is a
    /// value, so it takes no parentheses. <c>Zone.FixedOffset(hours, minutes)</c>
    /// is total and machine-independent. <c>Zone.Of("Europe/Stockholm")</c>
    /// names a zone of the bundled release, and it takes a string LITERAL.
    /// </para>
    /// <para>
    /// Three carry the whole <c>CalendarDuration</c> surface, and each takes
    /// ordinary expressions: <c>CalendarDuration.Of(years, months, days)</c>,
    /// <c>CalendarDuration.Months(n)</c> and <c>CalendarDuration.Days(n)</c>.
    /// </para>
    /// <para>
    /// The literal is checked against the bundled release at compile time, so a
    /// misspelt zone fails the build with a location rather than throwing at
    /// run time. The message names the release, because the answer depends on
    /// it: the version is recorded in the verification manifest for the same
    /// reason.
    /// </para>
    /// </summary>
    public const string InvalidBuiltInConstructor = "TRULIC2110";

    /// <summary>
    /// A call-spelled time member is written on a receiver the table has no row
    /// for (#795, #796, ADR-0029).
    /// <para>
    /// <c>.in(zone)</c> takes a point on the timeline and gives it a civil label
    /// in one zone. A <c>Date</c>, a <c>Time</c> and a <c>LocalDateTime</c> carry no
    /// zone already, so a projection over one names nothing.
    /// <c>.daysUntil(date)</c> counts calendar days, so only a <c>Date</c>
    /// carries it.
    /// </para>
    /// <para>
    /// Reported only where the receiver's type RESOLVES. An unresolvable
    /// receiver is left alone, because declining only un-types while refusing
    /// states a fault that may not be there.
    /// </para>
    /// </summary>
    public const string TemporalMemberReceiver = "TRULIC2111";

    /// <summary>
    /// A call-spelled time member is written with the wrong number of arguments
    /// (#795, #796, ADR-0029).
    /// <para>
    /// Every call name the time table carries is a reserved intrinsic member
    /// name, so the unknown-member diagnostic never sees it. Nothing else stands
    /// between a wrong argument count and the emitter.
    /// </para>
    /// <para>
    /// Reported whatever the receiver is, because an argument count is
    /// syntactic: it is known even where the receiver's type is not. So this
    /// fires on a receiver TRULIC2111 declines to judge.
    /// </para>
    /// </summary>
    public const string TemporalMemberArity = "TRULIC2112";

    /// <summary>
    /// A call-spelled time member is given an argument of the wrong type (#796,
    /// ADR-0029).
    /// <para>
    /// The row's C# names a host member of the argument. <c>at.in(5)</c> would
    /// lower to a projection off a number, which is a program that passes
    /// analysis and fails at Roslyn.
    /// </para>
    /// <para>
    /// Reported only where the argument's type RESOLVES, for the reason
    /// TRULIC2111 declines an unresolvable receiver.
    /// </para>
    /// </summary>
    public const string TemporalMemberArgument = "TRULIC2113";

    /// <summary>
    /// A string literal written for a <c>Date</c>, a <c>Time</c> or a
    /// <c>Uuid</c> names no value of that type (#854).
    /// <para>
    /// Those three lower to <c>DateOnly.Parse</c>, <c>TimeOnly.Parse</c> and
    /// <c>new Guid(…)</c>, none of which returns a wrong value — each THROWS.
    /// So the fault is not a value nobody wrote, as it is for TRULIC2105,
    /// TRULIC2108 and TRULIC2109; it is an unconditional throw out of a
    /// function that declares no rejection, from a program analysis
    /// passed. One code for the three, because the failure is the same at each:
    /// the text denotes nothing.
    /// </para>
    /// <para>
    /// The <c>Uuid</c> arm asks <c>Guid.TryParse</c>, which is exactly the
    /// emitted parse. The two civil arms UNDER-approximate: the compiler
    /// targets netstandard2.0, where <c>DateOnly</c> and <c>TimeOnly</c> do not
    /// exist, so they ask <c>System.DateTime.TryParse</c> — a strict superset,
    /// measured by
    /// <c>CivilLiteralTextTests.TheAcceptedSet_IsASupersetOfTheParseTheEmittedCodeRuns</c>.
    /// A text it rejects parses as neither, so the rule cannot over-fire; a
    /// text it accepts is declined even where the narrower parse throws, and
    /// <c>CivilLiteralTextTests.TheResidualGap</c> names each such text.
    /// </para>
    /// <para>
    /// Hard error, band-2 non-overridable: the alternative is a program that
    /// compiles and throws.
    /// </para>
    /// </summary>
    public const string ScalarLiteralNamesNoValue = "TRULIC2114";

    /// <summary>
    /// A value of one built-in scalar is written where a slot of a DIFFERENT
    /// built-in scalar is declared, and the language defines no conversion
    /// between them (#835).
    /// <para>
    /// A scalar slot asked no compatibility question at all, so an unaccepted
    /// pair reached the host compiler: <c>CS0029</c> at an assignment,
    /// <c>CS1503</c> at an argument, <c>CS0266</c> where the host converts only
    /// explicitly. Each names a C# type the source never spelled.
    /// </para>
    /// <para>
    /// One pair reached NO diagnostic, and it is the reason this rule is a
    /// soundness floor rather than a message improvement. A <c>LocalDateTime</c> in
    /// an <c>Instant</c> slot COMPILED: the host defines an implicit
    /// <c>System.DateTime</c>-to-<c>DateTimeOffset</c> conversion that reads
    /// <c>TimeZoneInfo.Local</c>, so the value silently gained the machine's
    /// offset and its ticks moved. The conversion ADR-0029 designs is
    /// <c>LocalDateTime.at(Zone)</c>, which takes a zone and may reject, and #797
    /// landed it in <see cref="Analysis.TemporalMembers"/> — so the remedy now
    /// names it and its two total alternatives. #831 took <c>LocalDateTime</c> off
    /// the SMT <c>IntSort</c> family for the same reason the host conversion is
    /// refused here, and that stands: a STATED zone is what makes the
    /// conversion honest, not the conversion existing.
    /// </para>
    /// <para>
    /// The rule answers only where BOTH sides resolve to a built-in scalar the
    /// ABI maps (<c>ConversionLattice.Governs</c>). Anything else — a shape, a
    /// union, a generic, a name with no ABI row — declines, because over-fire
    /// is the expensive failure for a non-overridable error. A bare literal
    /// declines too: it TARGET-TYPES to the slot, so its own type is not the
    /// question, and TRULIC2114 and TRULIC2076 own what its text may say.
    /// </para>
    /// <para>
    /// A slot of a type only a capability has (<c>Collation</c>) is the one
    /// exception: no Trulic value has that type, so the slot takes only a
    /// literal text, or an <c>if</c> or <c>match</c> whose every result is one,
    /// and any other value there is this code, except <c>None</c>, which stays
    /// TRULIC2157.
    /// </para>
    /// <para>
    /// The same refusal answers an <c>if</c>, <c>match</c> or <c>table</c>
    /// that NO slot types (#1216) whose built-in results the host joins to
    /// no one type: two scalar kinds (<c>1</c> beside <c>"s"</c>, a literal
    /// here, since no slot target-types it), or a <c>List</c> or
    /// <c>Option</c> of two such kinds, at the first result that disagrees.
    /// Two numbers join as before, as do a <c>LocalDateTime</c> and an
    /// <c>Instant</c> as whole values; otherwise the results join only at a
    /// type every result lands at, layer by layer, as the emitter lands it
    /// (the typing pass's join, <c>TypedModule.JoinAt</c>, which both read): a builder lands
    /// its parts, and a stored container converts element by element, so two
    /// stored containers of different numbers join at the wider. An alias over a built-in joins its
    /// base. The declared pairs are TRULIC2147 and TRULIC2146.
    /// </para>
    /// <para>
    /// A built-in value that is not an option at an <c>Option</c> slot is the
    /// same refusal (#1241): nothing wraps it in <c>Some</c>.
    /// </para>
    /// <para>
    /// Hard error, band-2 non-overridable.
    /// </para>
    /// </summary>
    public const string ScalarSlotTypeMismatch = "TRULIC2115";

    /// <summary>
    /// <c>==</c> / <c>!=</c> over two different governed scalars (#789),
    /// incompatible container elements or <c>Result</c> payloads, two
    /// containers of different kinds at any depth (#1440), or <c>None</c>
    /// outside an <c>Option</c> position. Scalar policy:
    /// <see cref="Analysis.Binding.ConversionLattice.EqualityAccepts"/> (identical bases
    /// only). Hard error, band-2 non-overridable.
    /// </summary>
    public const string MismatchedScalarEquality = "TRULIC2116";

    /// <summary>
    /// An arithmetic or ordering operator over two governed scalars that the
    /// language does not define, where neither operand is temporal (#882).
    /// <para>
    /// <see cref="Trulic.Compiler.Analysis.Binding.ExpressionTypes.ClassifyScalarArithmetic"/>
    /// owns the table. The numeric scalars carry <c>+</c>, <c>-</c>, <c>*</c>,
    /// <c>/</c> and ordering, across widths. A <c>String</c> carries <c>+</c>
    /// with another <c>String</c> and code-point ordering (§3.1.2), and nothing
    /// else. Every other governed name — <c>Boolean</c>, <c>Bytes</c>,
    /// <c>DayOfWeek</c>, <c>Uuid</c>, <c>Zone</c> — carries equality alone,
    /// which <see cref="MismatchedScalarEquality"/> governs. The rest is refused
    /// here rather than left to the host: <c>Decimal / Uuid</c> reached the
    /// author as CS0019 naming <c>Guid</c>, a type nothing in the source
    /// spells, and <c>Uuid &lt; Uuid</c> COMPILED because the host defines an
    /// ordering the language never did.
    /// </para>
    /// <para>
    /// A temporal operand is <see cref="UndefinedTemporalArithmetic"/>'s
    /// question, <c>String + T</c> is <see cref="ImplicitRendering"/>'s and
    /// equality is <see cref="MismatchedScalarEquality"/>'s, so one fault keeps
    /// one cause. Both operands must resolve to a governed name; anything else
    /// declines, because over-fire is the expensive failure for a
    /// non-overridable error.
    /// </para>
    /// <para>
    /// Hard error, band-2 non-overridable. A knob would leave a CS error with
    /// no Trulic explanation, or an ordering over identifiers the language
    /// never defined.
    /// </para>
    /// </summary>
    public const string UndefinedScalarArithmetic = "TRULIC2117";

    /// <summary>
    /// An intrinsic member written on a <c>Bytes</c> receiver that a byte
    /// string does not carry, or one it carries at an arity it does not take.
    /// <para>
    /// <see cref="Analysis.BytesMembers"/> owns the table, and the refusal is
    /// derived from it: the reserved vocabulary minus the members a byte
    /// string carries, minus the projections the language gives every value,
    /// minus the call-spelled time members. A byte string is a binary VALUE,
    /// so it answers <c>Length</c>, <c>get</c>, <c>contains</c>, <c>take</c>,
    /// <c>drop</c> and <c>Reverse</c>, and nothing that treats it as a
    /// sequence to work through.
    /// </para>
    /// <para>
    /// A time member on a byte string is
    /// <see cref="TemporalMemberReceiver"/>'s, not this code's: that rule
    /// names the types the member DOES live on, which this one cannot, and one
    /// mistake earns one report.
    /// </para>
    /// <para>
    /// An argument of the wrong TYPE is not this code's either: the member
    /// table states an <c>Integer</c> slot and the numeric narrowing rule
    /// reports what fills it. Which receivers this code reaches, and which it
    /// declines to, is stated by <see cref="Analysis.BytesReceiverAnalyzer"/>.
    /// </para>
    /// <para>
    /// Hard error, band-2 non-overridable. A knob would leave the author a
    /// host error naming a C# type the source never spells — CS1929 for
    /// <c>.map</c>, and CS0029 for a <c>.take</c> that compiled into a list.
    /// </para>
    /// </summary>
    public const string BytesMemberReceiver = "TRULIC2118";

    /// <summary>
    /// A function or transition block calls a contextual function without all
    /// required capabilities. <see cref="Analysis.CallCapabilityAnalyzer"/>
    /// defines the checked scopes; <see cref="Analysis.ModuleAnalysis.CallCallee"/>
    /// resolves the callee. This is a non-overridable error.
    /// </summary>
    public const string CallerLacksCalleeCapability = "TRULIC2119";

    /// <summary>An intrinsic call has the wrong receiver, arity, or call form.
    /// A member with argument types per receiver kind takes its arity from the
    /// same policy row (<c>IntrinsicCallPolicy.ArgumentsOf</c>). A wrong
    /// argument type is <see cref="IntrinsicArgumentType"/>.</summary>
    public const string IntrinsicCallTypeMismatch = "TRULIC2120";

    /// <summary>An untargeted list literal has no element type: its known
    /// elements have incompatible owned types, or it is empty in a position
    /// nothing types — the value of an unannotated <c>let</c>, the seed of a
    /// <c>fold</c> no declared type reaches (#784). The remedy for the empty
    /// literal is the typed spelling <c>List&lt;T&gt; { }</c>.</summary>
    public const string ListLiteralNeedsElementType = "TRULIC2121";

    /// <summary>
    /// An intrinsic member written on a receiver whose TYPE does not carry it —
    /// <c>add</c> on a <c>Map</c>, <c>Keys</c> on a <c>String</c>, any
    /// collection member on a scalar (#810).
    /// <para>
    /// <see cref="Analysis.IntrinsicReceivers"/> owns the receiver axis of the
    /// intrinsic vocabulary, composed from the three tables that state it: the
    /// collection and string rows, <see cref="Analysis.BytesMembers"/>'s rows,
    /// and <see cref="Analysis.TemporalMembers"/>'s. Every name is reserved for
    /// every receiver, so without this rule the member reaches the host and the
    /// author gets CS1929 or a C# type the source never spells.
    /// </para>
    /// <para>
    /// Two neighbouring codes keep their cells. A call-spelled time member is
    /// <see cref="TemporalMemberReceiver"/>'s on every receiver, and a member on
    /// a <c>Bytes</c> receiver is <see cref="BytesMemberReceiver"/>'s; each says
    /// what this one cannot, and one mistake earns one report. A member the
    /// receiver's kind carries, refused for arity, argument type, call form or
    /// element equality, is <see cref="IntrinsicCallTypeMismatch"/>'s. Which
    /// receivers this code reaches, and which it declines to judge, is stated
    /// by <see cref="Analysis.IntrinsicReceiverAnalyzer"/>.
    /// </para>
    /// <para>
    /// Hard error, band-2 non-overridable. A knob would leave the author a host
    /// error naming a C# type the source never spells, which is the failure the
    /// rule exists to replace.
    /// </para>
    /// </summary>
    public const string IntrinsicMemberReceiver = "TRULIC2122";

    /// <summary>
    /// A value member is not a declared field, intrinsic, or resolved function.
    /// A field pattern (<c>String { Length: n }</c>) that names a field its
    /// subject does not declare is the same mistake, reported by the typing
    /// pass at the field: a built-in scalar declares none, and its host member
    /// answers otherwise than Trulic does (#1241, §3.15.2).
    /// </summary>
    public const string UndeclaredMember = "TRULIC2123";

    /// <summary>
    /// A <c>match</c> arm names a union VARIANT while its subject is a CALLBACK
    /// lambda parameter the call could not type: the call's receiver has no
    /// Trulic type, so the parameter has none either, and a variant name
    /// written against it answers to no union at all. A callback over a typed
    /// <c>Map</c> receives an <c>Entry&lt;K, V&gt;</c> (#1103), which declares
    /// no variants, so a variant arm there is
    /// <see cref="UnknownVariantPattern"/> (TRULIC2100).
    /// <para>
    /// The sibling of <see cref="UnknownVariantPattern"/> (TRULIC2100), and the
    /// two state their boundary once: there the pattern answers to a type that
    /// does not declare the variant; here it answers to no type. Both lowered
    /// the name VERBATIM and both reached Roslyn as CS0103, which is the raw
    /// host error each replaces with a located Trulic one.
    /// </para>
    /// <para>
    /// Fires only on a CALLBACK binder (<c>BoundSite.UntypedCallbacks</c>),
    /// never on a name that is merely untyped: a <c>let</c> over an untypeable
    /// initializer is a gap something further out may close. The grammar
    /// closes the question rather than the
    /// walk merely declining to open it: a lambda body is an EXPRESSION — a
    /// block-bodied lambda does not parse (TRULIC1001) and a block-bodied arm
    /// in expression position is refused (TRULIC2050) — so no <c>let</c> can
    /// occur inside a lambda body at all, and none can shadow a name already in
    /// the set. Silent too where the arms name no variant — a
    /// wildcard, a literal, a comparison — because such a match over an opaque
    /// subject lowers.
    /// </para>
    /// <para>
    /// Hard error, band-2 non-overridable, for TRULIC2100's reason: a severity
    /// knob would ship uncompilable host code.
    /// </para>
    /// </summary>
    public const string VariantPatternOverUntypedCallback = "TRULIC2124";

    /// <summary>A map or sort key type has no total deterministic ordering.</summary>
    public const string UnorderableKey = "TRULIC2125";

    /// <summary>A relational operator has an aggregate or container operand.</summary>
    public const string NonScalarRelationalOperand = "TRULIC2126";

    /// <summary>A type alias chain returns to an alias it has passed; see
    /// <see cref="Analysis.AliasCycleAnalyzer"/>.</summary>
    public const string AliasCycle = "TRULIC2127";

    /// <summary>
    /// A call names a declared function and passes another number of arguments
    /// than the function declares (#1036). A receiver written before the name
    /// is the first argument. A subject application in a function's verify row
    /// takes the count the row's inputs take (the parameters, then up to one
    /// value for each capability), and a bare <c>it</c> over a function that
    /// takes arguments is refused. Without this rule the call reached the host as
    /// CS1501 or CS7036 over generated code. Hard error, band-2
    /// non-overridable: a severity knob would ship uncompilable host code.
    /// </summary>
    public const string FunctionCallArity = "TRULIC2128";

    /// <summary>An alias contains itself through inline value-type storage; see
    /// <see cref="Analysis.RecursiveValueLayoutAnalyzer"/>.</summary>
    public const string RecursiveValueLayout = "TRULIC2129";

    /// <summary>
    /// A call on a Color Color value (<c>Bytes: Bytes</c>) has two readings: a
    /// static member of the value's type and a function that takes the value
    /// first (#1088). A path on a value whose type wraps the union it is named
    /// like has two readings when that type answers the member too: a variant
    /// and the member (<c>Status.Value</c> over <c>Status: Option&lt;Status&gt;</c>,
    /// #1127). <see cref="Analysis.Binding.ColorColorCalls"/> owns the
    /// answer. A path whose root names an example through a type and through
    /// an import spelling of the same name has two readings too
    /// (<c>Wrap.Holder.Sample.S</c>, #1153);
    /// <see cref="Analysis.ModuleAnalysis.ExampleRootReadings"/> owns that
    /// answer. Hard error, band-2 non-overridable: no severity knob picks a
    /// reading.
    /// </summary>
    public const string ColorColorCallAmbiguity = "TRULIC2130";

    /// <summary>
    /// A qualified name in a pattern position whose type has no variants, such
    /// as <c>Holder.Sample.Count</c> over an <c>Integer</c>: it names a value or
    /// a variant of another union, and neither can match. A qualified case
    /// with a payload, such as <c>E.Bad(w)</c>, and a member path rooted
    /// at a parameter or a <c>let</c>, such as <c>h.Count</c>, are refused the same
    /// way. The same code refuses a value path at a union or enum position
    /// (#1108, #1130).
    /// </summary>
    public const string QualifiedPatternOverNonUnion = "TRULIC2131";

    /// <summary>
    /// An argument of an intrinsic call does not fit the type the intrinsic
    /// takes on that receiver kind (#1082). The dogfooded
    /// <c>IntrinsicCallPolicy.ArgumentsOf</c>, keyed by receiver kind and
    /// member, owns the argument types. Hard error, band-2 non-overridable:
    /// the host refuses the call (CS1503).
    /// </summary>
    public const string IntrinsicArgumentType = "TRULIC2132";

    /// <summary>
    /// A variant written without its union in a value position that gives no
    /// single union, such as an un-annotated <c>let</c> or an <c>Integer</c>
    /// position. The emitted C# would name nothing. Hard error, band-2
    /// non-overridable: no severity knob gives the value a union.
    /// </summary>
    public const string BareVariantValueWithoutUnion = "TRULIC2133";

    /// <summary>An <c>enum</c> declares the same member name twice (#353).</summary>
    public const string DuplicateEnumMember = "TRULIC2134";

    /// <summary>
    /// Two <c>enum</c> members resolve to the same discriminant (#353), written
    /// or implied by the host numbering that continues from the previous
    /// member. A C# enum admits the collision and makes the two members one
    /// value, which breaks the closed set.
    /// </summary>
    public const string DuplicateEnumDiscriminant = "TRULIC2135";

    /// <summary>
    /// An <c>enum</c> alias repeats another member's alias or name (#353). The
    /// boundary parser accepts both spellings, so a shared one would make
    /// <c>Parse</c> ambiguous.
    /// </summary>
    public const string DuplicateEnumAlias = "TRULIC2136";

    /// <summary>
    /// An <c>enum</c> member's discriminant, written or implied by the host
    /// numbering, lies outside the emitted C# <c>enum</c>'s <c>int</c> range
    /// (#353). Analysis-clean input must emit compilable C#.
    /// </summary>
    public const string EnumDiscriminantOutOfRange = "TRULIC2137";

    /// <summary>
    /// An <c>enum</c> member is applied as a constructor, <c>Channel.Web()</c>
    /// or <c>Channel.Web { }</c> (#353). A member is a constant with no payload,
    /// so the only spelling of the value is <c>Channel.Web</c>; the emitted C#
    /// would otherwise invoke an enum field (CS1955).
    /// </summary>
    public const string EnumMemberApplied = "TRULIC2138";

    /// <summary>
    /// A rejecting or emitting call in a position an expression evaluates only
    /// on some paths — an if-expression branch, a match-expression arm or
    /// guard, the right operand of <c>&amp;&amp;</c> / <c>||</c>, a lambda body,
    /// a decision-table row (#694). The call-site lowering hoists an effectful
    /// call ahead of its statement, and a hoist ahead of the test would run the
    /// call when the program says it must not; so the position is refused,
    /// rather than reaching the host compiler as a spliced wrapper (#707) or
    /// compiling with its intents dropped (#669). The remedy is the statement
    /// form of <c>if</c> / <c>match</c>, whose blocks hoist on their own, or a
    /// <c>let</c> before the expression, which runs the call on every path.
    /// </summary>
    public const string EffectfulCallInConditionalPosition = "TRULIC2139";

    // TRULIC2140 (an emitting call in a projection handler, #694) was retired
    // by #744 with `projection`: an effectful call in a fact is TRULIC2141.
    // The number is burned, never reused.

    /// <summary>
    /// A <c>check</c> clause calls a function that rejects or emits (#694):
    /// on the function's own channel for a function's <c>check</c>, on any
    /// channel for the <c>check</c> of a type alias, a shape, an entity or a
    /// transition arrow, which carries none. A <c>check</c> is a predicate
    /// the emitter lowers verbatim and the solver reads as one, so the
    /// call-site lowering has no statement to hoist the call ahead of; the
    /// position is refused here rather than reaching the host compiler as
    /// its wrapper. The other positions lowered as values with no channel
    /// take the same code: a transition's <c>with</c> and target payload, a
    /// fact, a block's <c>init</c>, a <c>verify</c> row and an <c>example</c>
    /// value (language reference §4.3).
    /// </summary>
    public const string EffectfulCallInCheckClause = "TRULIC2141";

    /// <summary>
    /// A whole-number constant, folded exactly, past the 64-bit range an
    /// <c>Integer</c> holds (#1035), which needs a <c>Decimal</c>; except a
    /// plain integer literal at an <c>Integer</c> slot, which is TRULIC2054's.
    /// An element of a <c>Bytes</c> literal outside 0..255 is the same
    /// refusal, naming that range (#1246).
    /// </summary>
    public const string WholeNumberConstantOutsideSlotRange = "TRULIC2142";

    /// <summary>
    /// A <c>Some(&lt;constant&gt;)</c> compared with an <c>Option</c> whose
    /// element's host type cannot hold the constant (#1160, after #970):
    /// <c>o == Some(9223372036854775808)</c> over an
    /// <c>Option&lt;Integer&gt;</c>, in a body
    /// comparison or a claim-row expectation. The payload is converted to
    /// the element, which the host refuses (CS1503); the bare
    /// <c>b == 300</c> converts nothing and compares two values.
    /// </summary>
    public const string OptionPayloadOutsideElementRange = "TRULIC2143";

    /// <summary>
    /// A value of a declared type at a trait-typed slot whose type does not
    /// name the trait in its conformance list (#698). Conformance is declared
    /// with <c>:</c>, never inferred from matching members, and the emitter
    /// lowers a trait to an interface only a declaring type implements.
    /// </summary>
    public const string TraitConformanceNotDeclared = "TRULIC2144";

    /// <summary>
    /// An <c>example</c> of a generic shape or entity with no
    /// <c>: Box&lt;Integer&gt;</c> after its name (#700). An example's
    /// annotation that names another type or another arity is the same
    /// refusal. A construction <c>Box { … }</c> infers its type arguments
    /// instead (#1241, D2), and one nothing pins is TRULIC2157. A verify row
    /// of a generic union's own <c>transitions</c> block (#744) runs the
    /// instantiation its values pin (<c>Fill(Empty, 1)</c> is
    /// <c>Box&lt;Integer&gt;</c>); a row nothing pins (<c>Make() rejects
    /// NotAllowed</c>) is this refusal at the row, since the manifest could
    /// not name the instantiation (CS0305/CS0411).
    /// </summary>
    public const string GenericTypeArgumentsNotSpelled = "TRULIC2145";

    /// <summary>
    /// A value of one instance of a generic shape, entity or union at a slot
    /// of another (#700) whose type argument does not convert as a type
    /// argument (#1480): a <c>Box&lt;Integer&gt;</c> where a
    /// <c>Box&lt;String&gt;</c> or a <c>Box&lt;UserId&gt;</c> is required. A
    /// generic type is invariant in the host, so the value reached it as
    /// CS1503; one whose arguments widen is rebuilt at the slot's instance
    /// instead. An equality of two instances, and two results of one branch
    /// no slot types that are two instances, are the same refusal (#1216).
    /// </summary>
    public const string GenericTypeArgumentMismatch = "TRULIC2146";

    /// <summary>
    /// A value of one declared type at a slot of another (#1198): a shape,
    /// entity, union, enum, error or trait value where a different shape,
    /// entity, union, enum or error is required, directly, as a <c>fold</c>
    /// step against its seed, or inside an <c>Option</c> or a <c>List</c> on
    /// both sides at any depth, and <c>==</c> between two such values. A declared type converts to no other, so the value reached the
    /// host as CS1503 or as a failed inference of the equality helper. An
    /// alias over the slot's type, a variant at its own union and a type
    /// parameter are not judged here. Two results of one <c>if</c>,
    /// <c>match</c> or <c>table</c> that no slot types (an unannotated
    /// <c>let</c>, an operand of <c>==</c> beside one that types as nothing,
    /// an intrinsic member's receiver, and inside a <c>Some</c>, a list
    /// builder or a <c>map</c> callback there) that are different
    /// declarations are the same refusal (#1216): the host found no type for
    /// the branch (CS0173). A declared value at a built-in slot, a built-in
    /// value at a declared slot, and <c>==</c> between the two are the same
    /// refusal (#1241), as is a declared value that is not an option at an
    /// <c>Option</c> slot; the host saw CS0029 or CS1503. A destructuring head
    /// of a shape or an entity at a pattern position of another record, or of
    /// a number, a text, an <c>Option</c> or a list (#1374), is the same
    /// refusal; the host saw CS8121.
    /// </summary>
    public const string DeclaredTypeMismatch = "TRULIC2147";

    /// <summary>
    /// A construction <c>Alias { … }</c> through an alias over a shape or an
    /// entity (#1205). The host built the alias wrapper with the base's
    /// fields and failed. The alias call <c>Alias(Base { … })</c> builds the
    /// base and converts it.
    /// </summary>
    public const string ConstructionThroughAlias = "TRULIC2148";

    /// <summary>
    /// A <c>None</c> in a position nothing types: the value of an unannotated
    /// <c>let</c>, or the seed of a <c>fold</c> no declared <c>Option</c> type
    /// reaches (#1213). The <c>Option</c> sibling of
    /// <see cref="ListLiteralNeedsElementType"/>.
    /// </summary>
    public const string NoneNeedsOptionType = "TRULIC2149";

    /// <summary>
    /// A <c>tag</c> in a type position (#822): a field, a parameter, a return,
    /// a type argument or any other position that names a type. A tag marks a
    /// field or a parameter and has no values, so the host had no type to
    /// emit (CS0246).
    /// </summary>
    public const string TagInTypePosition = "TRULIC2150";

    /// <summary>
    /// A shape or an entity that implements a name that is not a <c>trait</c>
    /// (#1037). Only a trait emits an interface, so the host refused the
    /// emitted base type (CS0509).
    /// </summary>
    public const string ImplementsNonTrait = "TRULIC2151";

    /// <summary>
    /// A construction <c>T { … }</c> of a union, an enum, an error, a trait
    /// or an alias over one (#1037), or of a built-in other than a list or
    /// a map literal (#1229). The host had no record
    /// constructor that takes the named fields (CS0144, CS1739).
    /// </summary>
    public const string ConstructionOfNonRecord = "TRULIC2152";

    /// <summary>
    /// A construction of a shape or an entity that leaves a field
    /// unassigned (#1037). It lowers to the record's positional
    /// constructor, so the host refused the call (CS7036).
    /// </summary>
    public const string ConstructionMissingField = "TRULIC2153";

    /// <summary>
    /// An alias whose base is a <c>trait</c> (#1037). The alias emits a
    /// conversion to its base, and the host refuses a conversion to an
    /// interface (CS0552).
    /// </summary>
    public const string AliasOverTrait = "TRULIC2154";

    // TRULIC2155 stays spare; see ADR-0044.

    /// <summary>
    /// Two or more <c>verify</c> labels name the same verification entry
    /// (#922). Either one declaration carries one label twice — a function
    /// (with or without <c>forall</c>), a type alias, a shape's or entity's
    /// transitions — or different labels collapse to one
    /// entry name under <c>VerifyEntryNaming</c> (<c>a-b</c> and <c>a b</c>
    /// on two forall claims), possibly on two declarations of one module.
    /// Two blocks with one entry name would make a report, the proof cache,
    /// the editor's state store and the mutation step merge or drop one of
    /// them. Reported on each colliding block, naming the other
    /// label, so every location is named; rename one. Modeled on
    /// <see cref="DuplicateCheckLabel"/>.
    /// </summary>
    public const string DuplicateVerifyLabel = "TRULIC2156";

    /// <summary>
    /// The typing pass cannot give a value a type, or a name a meaning
    /// (#1241). Every value of an accepted program has one type in the typed
    /// table, so a hole is an error at the node rather than a gap a later
    /// phase guesses around. Reported once for each cause: a node whose own
    /// part is already a hole, or a root holding another rule's error, adds
    /// none.
    /// </summary>
    public const string TypeNotInferred = "TRULIC2157";

    /// <summary>
    /// A comparison or arithmetic pattern compares the subject with a value
    /// that is not a constant: a parameter, a <c>let</c>, a member path or a
    /// call (#880). The host matches a constant only, so such a pattern
    /// reached Roslyn as CS9135. Read the subject in a guard instead:
    /// <c>w when w &gt; limits.Heavy =&gt; …</c> is written <c>_ when …</c> today.
    /// </summary>
    public const string PatternOperandNotConstant = "TRULIC2158";

    /// <summary>
    /// A known foreign spelling of a built-in in a type position (#1246,
    /// ADR-0038): <c>Int32</c>, <c>long</c>, <c>DateTime</c>, <c>Guid</c>,
    /// <c>double</c> and the rest of the table in
    /// <c>TypeSpellingPolicy.trulic</c>. Each built-in has exactly one
    /// spelling, and the message names the Trulic type to write.
    /// <c>trulic compile fix</c> renames <c>DateTime</c> to
    /// <c>LocalDateTime</c>; a width spelling gets no fix, because the bound a
    /// <c>check</c> clause states is the author's.
    /// </summary>
    public const string ForeignTypeSpelling = "TRULIC2159";

    /// <summary>
    /// A retired <c>transitions</c> spelling (#744): the keyword <c>never</c>
    /// replaces, empty parentheses on a parameterless transition
    /// (<c>Ship()</c>), an empty <c>with { }</c>, or a fact's head
    /// <c>Captured(c)</c> that bound the whole value before a head was a
    /// pattern (#1241, D16) and that the pattern reading fails or reads
    /// otherwise. <c>compile fix</c> rewrites each one.
    /// </summary>
    public const string RetiredTransitionSpelling = "TRULIC2160";

    /// <summary>
    /// A <c>transitions</c> block both declares <c>init State</c> and uses
    /// <c>init</c> as the source of a creation arrow (#744). The entry is one
    /// or the other.
    /// </summary>
    public const string InitDeclaredAndUsed = "TRULIC2161";

    /// <summary>
    /// A <c>never A =&gt; B</c> claim holds, but a route of arrows still reaches
    /// <c>B</c> from <c>A</c> (#744). A hint: <c>never ever</c> states the
    /// route claim.
    /// </summary>
    public const string NeverHoldsButRouteExists = "TRULIC2162";

    /// <summary>
    /// A transition that enters its target from <c>init</c> (a creation arrow)
    /// on a shape or an entity, or a transition that mixes a creation arrow
    /// with arrows from states (#744). Only a union block creates its state:
    /// a shape's other fields have no value to start from. A creation
    /// transition holds one arrow or a guarded chain; two creation arrows
    /// with no <c>when</c> guard, of which only the first is ever taken, are
    /// this error too, and so is <c>init =&gt; unchanged</c>.
    /// </summary>
    public const string CreationArrowNotAllowed = "TRULIC2163";

    /// <summary>
    /// A shape's or an entity's field holds a union that declares its graph in
    /// its own <c>transitions</c> block, and no <c>transitions on Field</c>
    /// block governs the field (#744). A hint: without one, a <c>with</c>
    /// update can set the field to any state (TRULIC2092 guards only a
    /// governed field). A block that names no transition governs the field
    /// with every transition of the union. Silent once another shape
    /// decorates the union, since a union is decorated once, for a union
    /// whose graph a shape declares, and for a field that holds the union
    /// inside another type (<c>Option&lt;X&gt;</c>, <c>List&lt;X&gt;</c>). An Info
    /// diagnostic: the editor shows it, and <c>trulic compile</c>, which
    /// prints no Info diagnostics, does not.
    /// </summary>
    public const string UngovernedGraphField = "TRULIC2164";

    /// <summary>
    /// A value name spelled PascalCase: a parameter of a function or of a
    /// transition entry, a lambda parameter, an arm binding or a
    /// <c>forall</c> binding (#1241, D16). A value name starts lowercase or
    /// with <c>_</c>, because a PascalCase name is a type or a case, and a
    /// pattern tells a binding from a case by that alone. The message names
    /// the rename; <c>trulic compile fix</c> applies it to the declaration
    /// and every read of it, and the editor offers it as a quick fix.
    /// </summary>
    public const string PascalCaseValueName = "TRULIC2165";

    /// <summary>
    /// Two cases of one union that a value could fill alike (#1241, D8b): a
    /// type listed twice, a type case beside an inline case of its name, two
    /// cases one instantiation of the union's parameters could make one type
    /// (<c>union Pair&lt;T&gt;(List&lt;T&gt;, List&lt;Cents&gt;)</c>), or two
    /// cases one of which is a subtype of the other: a shape or entity beside
    /// a trait it declares (<c>union Pay(Card, Totalled)</c> with
    /// <c>shape Card : Totalled</c>), and two traits one shape or entity of
    /// the compilation declares both of. A match reads the case by the type
    /// of the value held, so such a value could not tell its case. The
    /// declaration is refused where it lists the second; a shape that
    /// declares two trait cases of a union whose module cannot see it is
    /// refused at the shape, at the second trait. An alias beside its base is
    /// no overlap: each value fills the case of its own type
    /// (<c>union Exact(Cents, Integer)</c> is legal), and neither is a trait
    /// beside a type that does not declare it.
    /// </summary>
    public const string UnionCaseOverlap = "TRULIC2166";

    /// <summary>
    /// A bare type parameter listed as a case of a union
    /// (<c>union Loaded&lt;T&gt;(T, Failure)</c>, #1241, D8b): an
    /// instantiation could make it any other case, so the cases would no
    /// longer be told apart. A container over the parameter
    /// (<c>List&lt;T&gt;</c>) is a case like any other.
    /// </summary>
    public const string TypeParameterUnionCase = "TRULIC2167";

    /// <summary>
    /// A value at a union slot that converts in one step to two of its type
    /// cases, none of which is its own type (#1241, D8b). Nothing picks one,
    /// so the use is refused and the message names each case; write the
    /// case: <c>Id.Decimal(n)</c>.
    /// </summary>
    public const string AmbiguousUnionCase = "TRULIC2168";

    /// <summary>
    /// A declaration named after a member of the C# type it emits as, or a
    /// member named after its own declaration (#1241). On the host a member
    /// may not share its enclosing type's name (CS0542), and a member the
    /// type inherits from <c>object</c> hides the type where the generated
    /// code names it (CS0119). Each emitted kind keeps its table beside its
    /// emitter: <see cref="CodeGen.ShapeEmitter.ReservedNames"/>,
    /// <see cref="CodeGen.EntityEmitter.ReservedNames"/>,
    /// <see cref="CodeGen.UnionEmitter.ReservedUnionNames"/>,
    /// <see cref="CodeGen.UnionEmitter.ReservedTypeUnionNames"/>,
    /// <see cref="CodeGen.UnionEmitter.ReservedErrorNames"/>,
    /// <see cref="CodeGen.EnumEmitter.ReservedNames"/> and
    /// <see cref="CodeGen.TypeEmitter.ReservedNames"/>: <c>shape Equals</c>,
    /// <c>union Variants { … }</c> and <c>type Value: Integer</c> are refused at
    /// the declaration. A field of a positional record (a shape's or an
    /// entity's field, a case's payload field, a transition parameter in its
    /// <c>Command</c> record) named after its declaration
    /// (<c>shape Code { Code: String }</c>), after a member its record declares
    /// (the kind's table, or <see cref="CodeGen.CommonEmitter.PositionalRecordMembers"/>
    /// for a case or a command), or after a reserved member of <c>object</c>
    /// (<see cref="CodeGen.CommonEmitter.ReservedObjectMembers"/>) is refused at
    /// the field. An inline case of a union with type cases named after a member
    /// of the struct the union emits as (<c>Value</c>, <c>Case</c>,
    /// <c>TryGet</c>, <c>Equals</c>, <c>Parse</c> and the rest of
    /// <see cref="CodeGen.UnionEmitter.WrapperMemberNames"/>) is refused at
    /// the case: its factory would sit beside that member. A case of a union
    /// or an error, or a transition of a block that generates <c>Command</c>,
    /// emits as a record of its own name, so a name that record declares, and
    /// <c>Clone</c> in a record (<see cref="CodeGen.CommonEmitter.RecordForbiddenMember"/>),
    /// is refused at the case or the transition. Rename the declaration, the
    /// field, the case or the transition.
    /// </summary>
    public const string HostMemberName = "TRULIC2169";

    /// <summary>
    /// A bare rejection name that more than one visible constrained alias
    /// declares inline (#751), in a <c>rejects</c> clause, a verify row, a
    /// <c>reject</c> statement or a match arm. Each alias's name is its own
    /// error, so the author writes the owner: <c>WireId.OutOfRange</c>.
    /// The same code reports a bare name two channels of one clause declare,
    /// and a bare arm of <c>match Band(i)</c> whose name two owners of the
    /// alias's checks declare.
    /// </summary>
    public const string AmbiguousRejection = "TRULIC2170";

    /// <summary>
    /// A channel of a function's <c>rejects</c> clause that names no rejection
    /// (#751): a type with checks as a whole (<c>rejects WireId</c>,
    /// <c>rejects Account</c>), where the clause names one of its rejections
    /// (<c>rejects WireId.OutOfRange</c>), or <c>Owner.Name</c> where the owner
    /// declares no rejection of that name.
    /// </summary>
    public const string UnknownRejectionChannel = "TRULIC2171";

    /// <summary>
    /// A type's own rejection (an alias's, a shape's or an entity's) written
    /// with arguments where a function check, a body reject, a verify row
    /// or a match arm uses the member (#751, #1535). The declaring check
    /// supplies the message. Write the member alone at a use.
    /// </summary>
    public const string RejectionMessageAsPayload = "TRULIC2172";

    /// <summary>
    /// A value fails the check of its type, an alias, a shape or an entity, on
    /// every path that reaches it (#751): a numeric constant the check refuses,
    /// such as <c>let w: WireId = -1;</c>, a list literal whose length it
    /// refuses, or a record built from constants that fail a check
    /// (<c>Account { Balance: -5, Limit: 2 }</c>, in a body, a <c>with</c>, an
    /// example, an <c>init</c> seed, an arrow's <c>with</c> or a row's input).
    /// A declared rejection does not make it valid, because the value never
    /// enters the type; the author writes <c>reject WireId.OutOfRange</c>.
    /// The build and the editor judge it without Z3.
    /// </summary>
    public const string SureLandingFailure = "TRULIC2173";

    /// <summary>
    /// The patterns of an arrow's source list bind different names, or one
    /// name at two types (#744 with #1241, D16):
    /// <c>[Booked(g), Staying(s)] =&gt; …</c>. The guard, the target and the
    /// checks read the names whichever source the arrow left, so each
    /// pattern binds the same names with the same types.
    /// </summary>
    public const string SourcePatternBindingsDiffer = "TRULIC2174";

    /// <summary>
    /// A built-in member spelled the old way, or a value member written as a
    /// call (#1249). A member that takes no argument is a value, spelled
    /// PascalCase without parentheses: <c>s.length</c> and <c>s.Length()</c>
    /// are both written <c>s.Length</c>. <c>trulic compile fix</c> rewrites
    /// either.
    /// </summary>
    public const string MemberSpelling = "TRULIC2175";

    /// <summary>
    /// Another module names a <c>private</c> declaration (#1247): an import
    /// list names it, or a name, a type or a variant written in another module
    /// resolves to it. Only its own module reaches a private declaration; a
    /// whole-module import leaves it out. The message names the declaration
    /// and its module.
    /// </summary>
    public const string PrivateDeclarationImported = "TRULIC2176";

    /// <summary>
    /// A declaration other modules can reach exposes a <c>private</c> type
    /// (#1247), as C# CS0050–CS0053 refuse it: a public function's parameter,
    /// return or <c>rejects</c> type, or a public type's field, case payload,
    /// type case or alias base, names it. The message names both
    /// declarations.
    /// </summary>
    public const string InconsistentVisibility = "TRULIC2177";

    /// <summary>A verify-row capability label differs from its declared spelling only by case.</summary>
    public const string CapabilityLabelCaseMismatch = "TRULIC2178";

    /// <summary>A positional function-row input follows a labelled input.</summary>
    public const string PositionalRowInputAfterLabel = "TRULIC2179";

    /// <summary>A function row does not fill one of its declared parameters.</summary>
    public const string MissingRowParameter = "TRULIC2180";

    /// <summary>A function row fills one parameter or capability more than once.</summary>
    public const string DuplicateRowInput = "TRULIC2181";

    /// <summary>A function-row label names neither a parameter nor a declared capability.</summary>
    public const string UnknownRowLabel = "TRULIC2182";

    /// <summary>A function row writes a positional input past its parameters and capabilities.</summary>
    public const string ExtraPositionalRowInput = "TRULIC2183";

    /// <summary>
    /// A function's <c>verify … forall</c> row or <c>where</c> clause reads an
    /// enclosing parameter that the binding list omits (#1310). A claim reads
    /// only its bindings; add the parameter to the list.
    /// </summary>
    public const string ForallParameterNotBound = "TRULIC2184";

    /// <summary>
    /// A function body has a path that ends with no <c>return</c> and no
    /// <c>reject</c> (#1355): an <c>if</c> without <c>else</c>, an empty block,
    /// a <c>match</c> arm, or a last statement that gives no value. The message
    /// names the path; <c>ExpressionEmitter.FallOff</c> states the rule.
    /// </summary>
    public const string BodyEndsWithoutValue = "TRULIC2185";

    /// <summary>
    /// <c>.Value</c> on an <c>Option</c> that no guard proves holds a value,
    /// or on a <c>Result</c> (#1360). The host member throws on <c>None</c> or
    /// an error, outside the closed defect set (ADR-0009). A guard such as
    /// <c>if (o == None) { return … }</c> makes the read total, and so does a
    /// <c>Some(x)</c> pattern. <c>.Value</c> on an alias reads its base and
    /// stays.
    /// </summary>
    public const string UnwrapRefused = "TRULIC2186";

    /// <summary>
    /// A bare name in an <c>is { … }</c> predicate that reads both a member
    /// of the result and a case of the union its slot asks for, where the
    /// member fills the slot too (#1353): <c>Kind: == Text</c> over a record
    /// with a field <c>Text: Markup</c>, beside a case <c>Markup.Text</c>.
    /// Where only one reading fills the slot, that reading is taken.
    /// </summary>
    public const string SubjectMemberOrVariant = "TRULIC2187";

    /// <summary>
    /// A comparison in an <c>is { … }</c> predicate that reads the same
    /// member of the result on both sides (#1353): <c>Text: == Text</c>,
    /// <c>Length &lt; Length</c>. Its answer never depends on the result, so
    /// the row proves nothing.
    /// </summary>
    public const string SelfComparison = "TRULIC2188";

    /// <summary>
    /// A value that is not an event where Trulic takes one (§7.5, #1374):
    /// an <c>emit</c> whose value is not of a union (a number, a record, a
    /// type case's value written alone, or an error's case), and an
    /// <c>emits</c> expectation of a function's row that is no case of an
    /// event union written through its union. An <c>emit</c> marks the union
    /// of its value as an event union, so any value of a union is an event
    /// there. A call of a function in an expectation stays legal, and its row
    /// is unverified. Hard error, band-2 non-overridable: the host refuses a
    /// value of no event union in the intent list, and the run has nothing
    /// to compare an expectation with.
    /// </summary>
    public const string NotAnEvent = "TRULIC2189";

    /// <summary>
    /// A lowercase name that binds in a pattern and spells a case of its
    /// position when case is ignored (#1364): <c>draft =&gt;</c> over a
    /// <c>Status</c> that declares <c>Draft</c>. The name binds every value
    /// (ADR-0040), so the arm does not test the case. It reads the top of an
    /// arm of <c>match</c> and of a <c>table</c> cell, and a name below it, over
    /// a union, an enum, an error or an <c>Option</c>; at the top of an arm of
    /// the handling form, also the kinds of the callee's error union. Warning,
    /// band-2 non-overridable: a rename or the case's own spelling silences it.
    /// </summary>
    public const string BinderSpellsCase = "TRULIC2190";

    /// <summary>A decision-table row has a different number of cells than the table has columns.</summary>
    public const string TableRowWidthMismatch = "TRULIC2191";

    /// <summary>A state-taking transition declares a parameter named after its receiver.</summary>
    public const string ReservedTransitionReceiverParameter = "TRULIC2192";

    /// <summary>A generic recursion grows a type argument at every level, so
    /// the boundary writer has no end; see
    /// <see cref="Analysis.RecursiveGenericGrowthAnalyzer"/>.</summary>
    public const string RecursiveGenericGrowth = "TRULIC2193";

    // Config errors (TRULIC4xxx)
    public const string ConfigJsonParseError = "TRULIC4001";
    public const string ConfigUnknownField = "TRULIC4002";
    public const string ConfigTrackerMissingIdPlaceholder = "TRULIC4003";
    public const string ConfigInvalidSeverityValue = "TRULIC4004";
    public const string ConfigUnknownDiagnosticCode = "TRULIC4005";
    public const string ConfigNonOverridableDiagnosticCode = "TRULIC4006";
    public const string FulfillsUnknownTracker = "TRULIC4007";

    /// <summary>
    /// The <c>namespace_prefix</c> field in <c>trulic.json</c> is not a valid
    /// dotted identifier: every segment must match
    /// <c>[A-Za-z_][A-Za-z0-9_]*</c> and segments are joined by single dots
    /// (no leading, trailing, or doubled dots). The prefix is prepended to
    /// each module name to form the emit namespace (#306, ADR-0006).
    /// </summary>
    public const string ConfigInvalidNamespacePrefix = "TRULIC4008";

    /// <summary>
    /// The <c>module_names</c> section of <c>trulic.json</c> is malformed
    /// (ADR-0014): <c>mode</c> is missing or is not <c>"declared"</c> /
    /// <c>"folders"</c>, a field has the wrong JSON type, or <c>prefix</c> is
    /// not a valid dotted identifier. <c>module_names</c> selects how a
    /// module's identity is formed, so a malformed value is a hard error
    /// rather than a silent fallback to <c>declared</c>.
    /// </summary>
    public const string ConfigInvalidModuleNames = "TRULIC4009";

    /// <summary>
    /// The <c>exclude</c> list of <c>trulic.json</c> is invalid (#922): it is
    /// not an array of strings, a glob breaks the dialect of
    /// <see cref="Config.SourceGlob"/>, or a glob matches no <c>.trulic</c>
    /// file and no <c>trulic.json</c> under the root. A glob that matches
    /// nothing is stale or misspelled, and the files it was meant to drop would
    /// stay in the system.
    /// </summary>
    public const string ConfigInvalidExclude = "TRULIC4010";

    /// <summary>
    /// The source generator found no <c>trulic.json</c> (#1186): the package
    /// props walk up from the project file and stop at a directory that holds
    /// <c>.git</c>. The build uses the default settings. <c>trulic init</c>
    /// writes a root config; <c>NoWarn</c> silences the warning, which no
    /// <c>trulic.json</c> can do, because there is none.
    /// </summary>
    public const string GeneratorNoProjectConfig = "TRULIC4011";

    /// <summary>
    /// <c>docs.formats</c> in <c>trulic.json</c> names neither
    /// <c>markdown</c> nor <c>html</c> (#922): the build writes no page a reader
    /// opens, only <c>docs.json</c>. A warning, because a project that feeds
    /// the JSON to its own renderer means it; the <c>diagnostics</c> map makes
    /// it an error or silences it.
    /// </summary>
    public const string ConfigDocsWithoutIndex = "TRULIC4012";

    /// <summary>
    /// A second <c>trulic.json</c> lies under the root, and no <c>exclude</c>
    /// glob matches it (#922). A matched one is the root of a separate system
    /// that the parent ignores; an unmatched one would leave it unclear which
    /// settings govern the files around it.
    /// </summary>
    public const string ConfigNestedRoot = "TRULIC4013";

    /// <summary>
    /// The root holds no <c>.trulic</c> file (#922): the scan found none, or
    /// the <c>exclude</c> globs dropped every one. A build over an empty
    /// system would pass without measuring anything.
    /// </summary>
    public const string ConfigNoSources = "TRULIC4014";

    // LSP refactoring refusals (TRULIC5xxx) — emitted by the rename / move /
    // extract engines when an edit cannot be applied safely. A refusal never
    // partial-applies: the workspace edit is withheld entirely and the
    // diagnostic explains why, naming the offending symbol and location.

    /// <summary>The symbol is a built-in type or intrinsic (String, Integer, Option/Result variants, …).</summary>
    public const string RenameBuiltInSymbol = "TRULIC5001";

    /// <summary>The symbol's definition lives outside the workspace root (stdlib or installed library) and is read-only.</summary>
    public const string RenameOutsideWorkspace = "TRULIC5002";

    /// <summary>The symbol is informational (a fulfills spec ID): findable but owned by an external system.</summary>
    public const string RenameInformationalSymbol = "TRULIC5003";

    /// <summary>The new name collides with an existing declaration visible in a scope the rename touches.</summary>
    public const string RenameConflict = "TRULIC5004";

    /// <summary>The new name is not a valid Trulic identifier for this symbol kind.</summary>
    public const string RenameInvalidName = "TRULIC5005";

    /// <summary>A move would create an import cycle between modules.</summary>
    public const string MoveCreatesImportCycle = "TRULIC5006";

    /// <summary>The move target is an extern module, whose body is host-implemented.</summary>
    public const string MoveTargetIsExternModule = "TRULIC5007";

    /// <summary>The operation needs file create/rename support the client did not advertise (resourceOperations).</summary>
    public const string RefactorRequiresFileOperations = "TRULIC5008";

    /// <summary>The selection cannot be extracted (not an expression, crosses declaration boundaries, …).</summary>
    public const string ExtractInvalidSelection = "TRULIC5009";

    /// <summary>
    /// The symbol has more than one declaration with the same name in the same scope
    /// (duplicate-declaration errors mid-edit, or same-named bindings in sibling scopes),
    /// so a rename cannot tell them apart and would silently skip all but one.
    /// </summary>
    public const string RenameAmbiguousSymbol = "TRULIC5010";

    // Refactoring suggestions (TRULIC6xxx) — advisory lints that point existing
    // code at a cleaner form. They do not gate the build by default: default
    // severity is at most `warning`. Every code is overridable via the
    // `diagnostics` section of `trulic.json` (#212), which can silence one or
    // raise it to `error`, and an `error` fails the build like any other. Not
    // every code has a mechanical rewrite: each code's summary says whether
    // `trulic compile fix` applies it.

    /// <summary>
    /// A top-of-function <c>if (cond) { reject E; }</c> guard whose condition
    /// reads only parameters can be expressed as a declarative
    /// <c>check !cond rejects E</c> precondition (#209, #211). Declarative
    /// checks surface in docs, feed structured error-data inference (#69), and
    /// lower to proof <c>requires</c> (#201) — the imperative guard does none of
    /// these. Auto-applicable. Default severity <c>info</c>; the canonical
    /// single-guard shape may rise to <c>warning</c> a release later, never past.
    /// </summary>
    public const string IfRejectShouldBePrecondition = "TRULIC6001";

    /// <summary>
    /// Same as <see cref="IfRejectShouldBePrecondition"/> but the guard is
    /// preceded only by pure <c>let</c> bindings that are used nowhere but the
    /// condition — they inline into the rewritten <c>check</c>. Auto-applicable.
    /// Default severity <c>info</c>. A <c>let</c> that is also read in the
    /// function body below the guard is <b>not</b> hoistable and is left alone
    /// (no diagnostic).
    /// </summary>
    public const string LetBoundIfRejectShouldBePrecondition = "TRULIC6002";

    /// <summary>
    /// A top-of-function guard whose condition is a conjunction
    /// (<c>if (a &amp;&amp; b) { reject E; }</c>). It can become a single
    /// <c>check !(a &amp;&amp; b) rejects E</c> or be split into one check per
    /// conjunct; the mechanical rewrite offers the negated-whole form. Advisory
    /// only (not auto-applied — the split is a judgement call). Default severity
    /// <c>info</c>.
    /// </summary>
    public const string CompoundIfRejectShouldBePrecondition = "TRULIC6003";

    /// <summary>
    /// An <c>if</c>/<c>else if</c> chain at the top of a function where every
    /// branch is a single <c>reject</c> maps to a sequence of <c>check</c>
    /// clauses. Advisory only (not auto-applied — ordering and shared
    /// sub-conditions are a judgement call). Default severity <c>info</c>.
    /// </summary>
    public const string IfRejectChainShouldBePreconditions = "TRULIC6004";

    /// <summary>
    /// Under folder-derived module names (<c>module_names.mode: "folders"</c>,
    /// ADR-0014) a file's declared leaf name differs from its filename stem
    /// (<c>module Orders</c> in <c>invoice.trulic</c>). The declaration is the
    /// truth — the filename is advisory — so this is a lint, not an error.
    /// <c>compile fix</c> is not offered (renaming a file is a workspace
    /// operation); the LSP surfaces a rename-file quick-fix. Default severity
    /// <c>warning</c>; overridable via <c>trulic.json</c>.
    /// </summary>
    public const string FilenameDoesNotMatchModuleLeaf = "TRULIC6005";

    /// <summary>
    /// A function row passes two parameters with the same declared type
    /// positionally. Labels make the specification readable at the call site.
    /// Auto-applicable (<c>trulic compile fix</c> labels the row's inputs).
    /// Default severity <c>warning</c>; overridable via <c>trulic.json</c>.
    /// </summary>
    public const string SameTypedRowInputsShouldBeLabelled = "TRULIC6006";

    /// <summary>
    /// The first match taken by index, <c>xs.filter(p)[0]</c>, throws when the
    /// filtered list is empty; <c>xs.filter(p).Head</c> gives an <c>Option</c>
    /// a <c>match</c> handles (#745). Reported only where <c>filter</c> is the
    /// intrinsic on a <c>List</c> or a <c>Map</c>, and never in a <c>verify</c>
    /// or <c>forall</c> row. Advisory only (not auto-applied: <c>.Head</c>
    /// changes the expression's type to an <c>Option</c>, so the code that
    /// reads it changes too). Default severity <c>info</c>.
    /// </summary>
    public const string FirstMatchByIndex = "TRULIC6007";

    /// <summary>
    /// A count taken as the length of a filtered list,
    /// <c>xs.filter(p).Length</c>, builds the list only to count it;
    /// <c>xs.count(p)</c> counts the matches (#745). Reported where
    /// <see cref="FirstMatchByIndex"/> is. Advisory only (not auto-applied;
    /// no rewrite is offered yet, though the type is unchanged). Default
    /// severity <c>info</c>.
    /// </summary>
    public const string CountByFilteredLength = "TRULIC6008";

    // Tool-internal errors (TRULIC0xxx) — the generated-code channel, distinct
    // from the encoder channel (8xxx). Reported when the C# the compiler emitted
    // for a module fails to compile: a compiler defect surfaced to the user, not
    // a domain error. The LSP routes 0xxx (and 8xxx) as tool-internal because no
    // per-file domain channel publishes them.
    public const string GeneratedCodeCompileFailure = "TRULIC0001";

    // Tool-internal errors (TRULIC8xxx) — ADR-0003.
    // Encoder failure escape hatch. Maps the offending VC to
    // Unverified(EncoderError) without taking the build down.
    public const string EncoderInternalFailure = "TRULIC8001";

    // Formatter / tooling diagnostics (TRULIC9xxx)

    /// <summary>
    /// A source file is not in canonical format: its content differs from what
    /// <c>trulic compile fix</c> would produce (#217). Emitted once per file (not
    /// per divergence) by analysis and any pipeline that runs
    /// analysis. Default severity <c>warning</c>; overridable via
    /// <c>trulic.json</c> (the Trulic repo itself escalates it to <c>error</c>
    /// so its tree stays canonically formatted).
    /// </summary>
    public const string FileNotFormatted = "TRULIC9001";

    /// <summary>
    /// The formatter would drop a comment: re-lexing its own output found fewer
    /// occurrences of a comment than the input carried, so it refuses to write
    /// lossy output (#216 — a formatter must never silently drop a comment).
    /// This is the loud backstop for a comment in a position the trivia
    /// re-attachment cannot place; the file is left untouched. Emitted by
    /// <c>trulic compile fix</c>, not by analysis, so it sits in the formatter/tooling
    /// <c>9xxx</c> range rather than reusing a parser syntax code.
    /// </summary>
    public const string FormatterWouldDropComment = "TRULIC9002";
}
