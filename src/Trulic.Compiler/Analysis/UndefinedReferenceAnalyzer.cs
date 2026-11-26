using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Parsing;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// #391 — diagnoses undefined function and value references (TRULIC2002)
/// during semantic analysis, and unknown member calls that are neither
/// intrinsics nor UFCS-resolvable functions. Previously a typo'd name passed
/// analysis and only failed as a Roslyn error inside generated
/// C#; TRULIC2002 existed but was emitted solely by the LSP move refactor.
/// Every diagnostic carries a Damerau-Levenshtein "did you mean?" suggestion
/// when a plausible candidate exists (reusing the parser's
/// <see cref="Suggestions"/> catalog).
///
/// Scope model, deliberately conservative (a false "undefined" on valid code
/// is worse than a missed typo):
/// <list type="bullet">
///   <item>Bare <see cref="IdentifierExpr"/> value references and call targets
///   are validated in full. For a <see cref="QualifiedIdentifierExpr"/> only
///   the HEAD is validated (#636) — the segments after it are a type, a
///   variant, or a member, each resolved by its own machinery — and only
///   against "matches nothing at all", never "is not a value": a legal head
///   can be a binding, a field, a type, a function, a variant, or an import
///   spelling.</item>
///   <item>This analyzer validates member names in call position. Property-style
///   access belongs to <see cref="MemberSurfaceAnalyzer"/>.</item>
///   <item>Verify rows, <c>example</c> values and <c>@Tag(…)</c> arguments are
///   walked in full — bare names included — through
///   <see cref="Binding.ExpressionRootEnumerator.EmittedNonExecutableValueRoots"/>,
///   because every one of those positions is lowered through the same
///   <c>ExpressionEmitter</c> as a function body (#616, #600). Their value
///   scope comes from the root and its predicate subject; enclosing parameters
///   and unrelated fields do not bind there. Predicate fields follow
///   <see cref="Binding.SubjectMemberBindings.FieldNames"/>, also consumed by
///   the manifest. Types, functions and import spellings remain visible.
///   Function <c>verify … forall</c> rows use the same scope-aware walk, with
///   only their bindings in scope. Transition claims retain their
///   qualified-head-only walk. A transition row's synthesized HEAD is withheld by
///   its own owner, <see cref="VerifyAssertion.TransitionHead"/>, which
///   this walk never sees.</item>
///   <item>A transition arrow's target payload is walked in the arrow's scope,
///   beside the guards and the <c>with</c> updates; the target's NAME belongs
///   to the state owners (#979, see <see cref="WalkTransitionTarget"/>).</item>
///   <item>A statement reaching the expression walk — the shape
///   <c>ParseMatchArmBody</c> gives a plain expression arm — routes to the
///   statement walk, so an expression-shaped arm body is checked like a
///   block-bodied one (#594).</item>
/// </list>
/// </summary>
public static class UndefinedReferenceAnalyzer
{
    /// <summary>
    /// The <c>StringComparison</c> value a host call passes, such as
    /// <c>OrdinalIgnoreCase</c> in <c>a.Equals(b, StringComparison.OrdinalIgnoreCase)</c>,
    /// or empty. <see cref="IntrinsicCallPolicy.IntrinsicCallPolicyFunctions.HostSpelling"/> reads it.
    /// </summary>
    private static string ComparisonOf(IReadOnlyList<AstNode> arguments) =>
        arguments.OfType<QualifiedIdentifierExpr>()
            .Where(argument => argument.Parts.Count == 2
                               && string.Equals(argument.Parts[0], "StringComparison", StringComparison.Ordinal))
            .Select(argument => argument.Parts[1])
            .FirstOrDefault() ?? "";

    /// <summary>Single-module entry point (tests and single-file tooling).
    /// With no import closure in hand, a visible alias's chain can only be
    /// followed as far as this module's own table — the owner's walk declines
    /// at the first foreign hop, exactly as it does everywhere else.</summary>
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, SymbolTable symbols) =>
        Analyze(module, symbols, [module]);

    /// <summary>The tree as written carries no handling form, so this entry
    /// point rewrites the module to learn which matches are one, as the
    /// pipeline does.</summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl> allModules) =>
        Analyze(module, symbols, allModules,
            RejectionSites.HandlingFormsByLocation(UfcsRewriter.RewriteModule(
                module, symbols, allModules: allModules,
                moduleLookup: UfcsRewriter.BuildModuleLookup(allModules),
                calleeEmits: UfcsRewriter.BuildCalleeEmits(allModules))));

    /// <param name="handlingForms">The handling forms of the rewritten module
    /// (<see cref="RejectionSites.HandlingFormsByLocation"/>): this analyzer
    /// reads the tree as written, which carries none, and the binding arm of
    /// one binds a name.</param>
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl> allModules,
        IReadOnlyDictionary<SourceLocation, RejectionHandling>? handlingForms)
    {
        var diagnostics = new List<Diagnostic>();

        // NO blanket extern exemption. What an extern module delegates to the
        // host is the BODY, which is absent from the AST entirely — so a
        // bodyless, checkless declaration already contributes nothing
        // (`AnalyzeFunction` returns immediately). Everything else an extern
        // module carries is ordinary Trulic that an emitter lowers: its
        // `verify` rows are expected rather than merely legal (a vector-less
        // `public extern` warns, TRULIC3014) and `ManifestEmitter` lowers them
        // through the same emitter as any other row, and a `check` clause
        // guards the emitted wrapper. Exempting the module wholesale would let
        // an unresolvable head in either position reach Roslyn as a raw CS0103.
        var context = new Context(
            module, symbols, UfcsRewriter.BuildModuleLookup(allModules), diagnostics,
            CodeGen.EmitContext.Build(allModules))
        {
            HandlingForms = handlingForms,
        };

        var analysis = ModuleAnalysis.BuildWithoutCallReturnTypes(module, allModules);
        context.Analysis = analysis;
        RefuseBareBuiltInCalls(module, analysis, context);
        RefuseUnansweredQualifiedCalls(module, analysis, context);
        RefuseTwoReadingsInClaims(module, analysis, context);
        RefuseVariantAndWrapperMember(module, analysis, context);
        RefuseTwoExampleRoots(module, analysis, context);
        RefuseEnumHolders(module, analysis, context);

        // Lowered rows and metadata have their own scope, not the enclosing
        // function's parameters or the module's unrelated value bindings.
        context.PreciseValueScope = true;
        foreach (var root in Binding.ExpressionRootEnumerator.EmittedNonExecutableValueRoots(module))
        {
            var scope = Scope(root.Scope.Keys);
            scope.UnionWith(Binding.SubjectMemberBindings.FieldNames(root.PredicateSubject, analysis));
            Walk(root.Node, scope, context);
        }
        context.PreciseValueScope = false;

        // A function claim reads only its bindings. The ordinary walk threads
        // lambda and match-arm binders, so a same-named inner binder remains
        // local rather than looking like an omitted parameter.
        context.PreciseValueScope = true;
        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            foreach (var block in fn.ForallBlocks)
            {
                context.OmittedClaimParameters = new HashSet<string>(fn.Params
                    .Where(p => !block.Bindings.Any(b => string.Equals(b.Name, p.Name, StringComparison.Ordinal)))
                    .Select(p => p.Name), StringComparer.Ordinal);
                context.Claim = block;
                foreach (var root in Binding.ExpressionRootEnumerator.FunctionClaimValueRoots(block, fn))
                {
                    var scope = Scope(root.Scope.Keys);
                    scope.UnionWith(Binding.SubjectMemberBindings.FieldNames(root.PredicateSubject, analysis));
                    Walk(root.Node, scope, context);
                }
            }
        }
        context.OmittedClaimParameters.Clear();
        context.Claim = null;
        context.PreciseValueScope = false;

        // Transition claims keep their existing owner and typing diagnostic.
        foreach (var root in Binding.ExpressionRootEnumerator.TransitionClaimValueRoots(module))
            CheckQualifiedHeadsUnder(root.Node, Scope(root.Scope.Keys), context);

        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl func:
                    AnalyzeFunction(func, context);
                    break;
                case ShapeDecl shape:
                    AnalyzeStructure(
                        shape.Name, shape.TraitImpls, shape.Fields, shape.Checks,
                        shape.Transitions, context);
                    break;
                case EntityDecl entity:
                    AnalyzeStructure(
                        entity.Name, entity.TraitImpls, entity.Fields, entity.Checks,
                        entity.Transitions, context);
                    break;
                case UnionDecl { Transitions: { } unionTransitions } union:
                    AnalyzeStructure(union.Name, [], [], [], unionTransitions, context);
                    break;
                case TypeAliasDecl alias:
                    // Alias checks bind the aliased value as `value`.
                    foreach (var check in alias.Checks)
                        WalkCheck(check, Scope(["value"]), context);
                    break;
            }
        }

        return diagnostics;
    }

    /// <summary>
    /// Refuses a bare call whose head resolves only to a built-in type marker.
    /// Qualified constructors are owned by <see cref="BuiltInConstructorAnalyzer"/>.
    /// Bare string-literal scalar constructors are owned by
    /// <see cref="ScalarLiteralConstructors"/>. Every other bare built-in type
    /// is not callable. The binder supplies per-site lexical scope, and its
    /// evaluated-site walk excludes call-shaped patterns.
    /// </summary>
    private static void RefuseBareBuiltInCalls(
        ModuleDecl module,
        ModuleAnalysis analysis,
        Context context)
    {
        var roots = Binding.ExpressionRootEnumerator.EmittedRoots(module, analysis.BuiltOver)
            .Concat(Binding.ExpressionRootEnumerator.ClaimRoots(module));
        foreach (var root in roots)
        foreach (var site in Binding.BoundSites.CollectEvaluated(
                     root,
                     analysis,
                     static node => node is CallExpr { Target: IdentifierExpr }))
        {
            var call = (CallExpr)site.Node;
            var target = (IdentifierExpr)call.Target;
            if (site.Binders.Contains(target.Name)
                || context.IsFunction(target.Name)
                || context.VariantNames.Contains(target.Name)
                || context.Analysis?.Typed.SymbolOf(target) is Binding.Symbol.Variant
                || ScalarLiteralConstructors.Classify(call, analysis) is not null)
                continue;

            if (context.Symbols.ResolveType(target.Name, includeErrorTypes: true)?.Declaration
                is not BuiltInMarker)
                continue;

            context.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UndefinedSymbol,
                $"'{target.Name}' is a built-in type, not a function or constructor",
                DiagnosticSeverity.Error,
                target.Location));
        }
    }

    /// <summary>
    /// Refuses a call written on a qualified name that nothing answers (#1036).
    /// <list type="bullet">
    ///   <item>A VALUE head (<c>Blobby.FromHex(…)</c>) is a member call, judged
    ///   as <see cref="CheckMemberCall"/> judges one. A value of the built-in
    ///   type named like it keeps the static reading
    ///   (<see cref="Binding.BuiltInHeadedQualifiedNames"/>), and so does a
    ///   value whose declared type declares a variant of that name. When a
    ///   function that takes the value first answers such a call too
    ///   (<see cref="Binding.ColorColorCalls"/>), <c>TRULIC2130</c> refuses it. A
    ///   transition entry parameter that TRULIC2104 reports
    ///   (<see cref="TransitionAnalyzer.CapturingParameters(ModuleDecl, ModuleAnalysis)"/>) is
    ///   that rule's alone. Any other value that shadows a union is refused
    ///   here.</item>
    ///   <item>A MODULE qualifier (an import spelling or this module's own path)
    ///   followed by one name is a function call. The call must name a function
    ///   <see cref="ModuleAnalysis.NamesAFunction"/> admits under that
    ///   spelling, which reads the import's selective list. A visible alias is
    ///   also callable through the binder's alias-call plan (#692). A call
    ///   that names only another module's private function is TRULIC2176's
    ///   (<see cref="ModuleAnalysis.NamesOnlyAPrivateFunction"/>).</item>
    /// </list>
    /// The argument count is <see cref="CallArityAnalyzer"/>'s.
    /// </summary>
    private static void RefuseUnansweredQualifiedCalls(
        ModuleDecl module, ModuleAnalysis analysis, Context context)
    {
        var builtInHeads = Binding.BuiltInHeadedQualifiedNames.Collect(module, analysis);
        var qualifiers = UfcsRewriter.ModuleQualifiers(module);
        var captured = new HashSet<(string, string)>(
            TransitionAnalyzer.CapturingParameters(module, analysis).Select(p => (p.Name, p.Type.Name)));
        foreach (var root in Binding.ExpressionRootEnumerator.EmittedRoots(module, analysis.BuiltOver))
        foreach (var site in Binding.BoundSites.CollectEvaluated(
                     root,
                     analysis,
                     static node => node is CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: >= 2 } }))
        {
            var target = (QualifiedIdentifierExpr)((CallExpr)site.Node).Target;
            var head = target.Parts[0];
            var member = target.Parts[^1];
            if (site.Binders.Contains(head))
            {
                if (TwoReadings(site, analysis) is { } ambiguity)
                {
                    context.Diagnostics.Add(ambiguity);
                    continue;
                }
                var typed = site.Scope.TryGetValue(head, out var type);
                if (builtInHeads.Contains(new(target.Location, target.End, head))
                    || typed && analysis.VisibleUnionDeclaresVariant(type!, member)
                    || Binding.ValueHeadedQualifiedNames.IsColorColorVariant(
                        target.Parts, Binding.ValueHeadedQualifiedNames.HeadType(site, head), analysis)
                    || Binding.ColorColorCalls.VariantAndWrapperMember(
                        target.Parts, Binding.ValueHeadedQualifiedNames.HeadType(site, head), analysis)
                    || typed && root.Scope.TryGetValue(head, out var entryType)
                        && entryType == type && captured.Contains((head, type!)))
                    continue;
                CheckMemberCall(
                    member, target.Location, MemberSpellings.NameLocation(target, target.Parts.Count - 1), context,
                    ((CallExpr)site.Node).Arguments);
                continue;
            }

            var qualifier = string.Join(".", target.Parts.Take(target.Parts.Count - 1));
            if (!qualifiers.Contains(qualifier)
                || context.IsTypeName(head)
                || analysis.NamesAFunction(target)
                || analysis.NamesOnlyAPrivateFunction(target)
                || analysis.AliasCall(target, site.Binders) is not null)
                continue;

            context.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UndefinedSymbol,
                $"'{string.Join(".", target.Parts)}' names no function: '{qualifier}' is a module "
                    + $"qualifier, and the module it names declares no function '{member}' this module "
                    + "can see, or the import's list does not name it. A variant is written after its "
                    + "union.",
                DiagnosticSeverity.Error,
                target.Location));
        }
    }

    /// <summary>
    /// TRULIC2130 in a <c>verify … forall</c> row. The UFCS rewrite
    /// reads <see cref="Binding.ColorColorCalls"/> there too, so the refusal
    /// reaches the claims through their bound expression roots.
    /// </summary>
    private static void RefuseTwoReadingsInClaims(
        ModuleDecl module, ModuleAnalysis analysis, Context context)
    {
        foreach (var root in Binding.ExpressionRootEnumerator.ClaimValueRoots(module))
        foreach (var site in Binding.BoundSites.CollectEvaluated(
                     root,
                     analysis,
                     static node => node is CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: 2 } }))
        {
            if (TwoReadings(site, analysis) is { } ambiguity)
                context.Diagnostics.Add(ambiguity);
        }
    }

    /// <summary>
    /// TRULIC2130 for a path on a value whose type wraps the union it is named
    /// like, where the value's type answers the member too (#1127):
    /// <c>Status.Value</c> over <c>Status: Option&lt;Status&gt;</c> with a
    /// variant <c>Value</c>. Read in bodies and in claim rows alike; a pattern
    /// is not an evaluated position, and there the qualifier names the union.
    /// </summary>
    private static void RefuseVariantAndWrapperMember(
        ModuleDecl module, ModuleAnalysis analysis, Context context)
    {
        var reported = new HashSet<SourceLocation>();
        foreach (var root in Binding.ExpressionRootEnumerator.EmittedRoots(module, analysis.BuiltOver)
                     .Concat(Binding.ExpressionRootEnumerator.ClaimValueRoots(module)))
        foreach (var site in Binding.BoundSites.CollectEvaluated(
                     root,
                     analysis,
                     static node => node is QualifiedIdentifierExpr { Parts.Count: 2 }
                         or CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: 2 } }))
        {
            var path = site.Node as QualifiedIdentifierExpr
                       ?? (QualifiedIdentifierExpr)((CallExpr)site.Node).Target;
            var (head, member) = (path.Parts[0], path.Parts[1]);
            if (!site.Binders.Contains(head)) continue;
            var headType = Binding.ValueHeadedQualifiedNames.HeadType(site, head);
            if (!Binding.ColorColorCalls.VariantAndWrapperMember(path.Parts, headType, analysis)
                || !reported.Add(path.Location))
                continue;
            context.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ColorColorCallAmbiguity,
                $"'{head}.{member}' has two readings: the variant '{member}' of '{head}', and the "
                    + $"member '{member}' of the value '{head}' of type '{headType!.Format()}'. Rename "
                    + $"the value: then '{head}.{member}' reads the variant, and the new name reads "
                    + "the member.",
                DiagnosticSeverity.Error,
                path.Location));
        }
    }

    /// <summary>
    /// TRULIC2130 for a path whose root names an example in two ways (#1153):
    /// <c>Wrap.Holder.Sample.S</c> with a type <c>Wrap</c> that declares an
    /// example <c>Holder</c>, under <c>import Probe.Lib as Wrap</c> whose
    /// <c>Holder</c> declares an example <c>Sample</c>.
    /// <see cref="ModuleAnalysis.ExampleRootReadings"/> owns the readings. Read
    /// in every root, in a value, a <c>match</c> arm and a <c>table</c> row; a
    /// head bound at the site is a value and roots no example. The binder walk
    /// selects a table row's patterns itself, and not a match arm's.
    /// </summary>
    private static void RefuseTwoExampleRoots(
        ModuleDecl module, ModuleAnalysis analysis, Context context)
    {
        var reported = new HashSet<SourceLocation>();
        foreach (var root in Binding.ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        foreach (var site in Binding.BoundSites.Collect(
                     root, analysis, static node => node is QualifiedIdentifierExpr { Parts.Count: >= 3 }
                         or MatchExpr))
        foreach (var path in site.Node is QualifiedIdentifierExpr qualified
                     ? Enumerable.Repeat(qualified, 1)
                     : AstWalk.PatternChildren(site.Node).SelectMany(QualifiedNamesIn))
        {
            if (site.Binders.Contains(path.Parts[0])
                || analysis.ExampleRootReadings(path.Parts) is not { Count: >= 2 } readings
                || !reported.Add(path.Location))
                continue;
            var described = readings.Select(reading =>
            {
                var spelled = string.Join(".", path.Parts.Take(reading.Length));
                var (type, example) = (path.Parts[reading.Length - 2], path.Parts[reading.Length - 1]);
                return reading.Qualifier is null
                    ? $"'{spelled}' is the example '{example}' of the type '{type}'"
                    : $"'{spelled}' is the example '{example}' of the type '{type}' in the module "
                        + $"'{reading.DeclaringModule}'";
            });
            var renames = readings.Select(reading =>
                reading.Qualifier is null ? $"the type '{path.Parts[0]}'"
                : analysis.AliasAloneSupplies(reading.Qualifier, reading.DeclaringModule!)
                    ? $"the import alias '{reading.Qualifier}'"
                : $"the type '{path.Parts[reading.Length - 2]}' in the module '{reading.DeclaringModule}'");
            context.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ColorColorCallAmbiguity,
                $"'{string.Join(".", path.Parts)}' has {CountWord(readings.Count)} readings: "
                    + $"{Series(described.ToList(), ", and ")}. Rename {Series(renames.ToList(), " or ")}.",
                DiagnosticSeverity.Error,
                path.Location));
        }
    }

    /// <summary>
    /// TRULIC2002 for an enum member written through a <c>Variants</c>
    /// holder, <c>Color.Variants.Red</c>: an enum holds no <c>Variants</c>
    /// (<see cref="ModuleAnalysis.EnumReadThroughAHolder"/>). Read in every
    /// root: an evaluated path whose head no value at its site binds, and every
    /// path in a <c>match</c> arm or a <c>table</c> row, where no value heads a
    /// qualified pattern, each read against the slot it matches
    /// (<see cref="Binding.TypedModule.PatternSlotOf"/>). A comparison's operand
    /// is a value, read as an evaluated path is. Where the enum declares a
    /// member <c>Variants</c>, a pattern through it reads a member of that
    /// value: TRULIC2123, as the value does. So does any pattern that reads a
    /// member off a case (<see cref="RefuseMemberACaseLacks"/>).
    /// </summary>
    private static void RefuseEnumHolders(ModuleDecl module, ModuleAnalysis analysis, Context context)
    {
        var reported = new HashSet<SourceLocation>();
        var roots = Binding.ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver).ToList();
        foreach (var root in roots)
        foreach (var site in Binding.BoundSites.Collect(root, analysis, static node => node is MatchExpr or TableExpr))
        {
            var cases = site.Node is MatchExpr match
                ? match.Arms.Select(arm => (arm.Pattern, Subject: analysis.Typed.TypeOf(match.Subject)))
                : ((TableExpr)site.Node).Rows.SelectMany(row => row.Patterns.Select((pattern, column) =>
                    (pattern, Subject: column < ((TableExpr)site.Node).InputVars.Count
                        ? analysis.Typed.TypeOf(((TableExpr)site.Node).InputVars[column])
                        : null)));
            foreach (var (pattern, subject) in cases)
            {
                var head = Binding.ExpressionTypes.CaseOf(pattern) is CallExpr call ? call.Target : Binding.ExpressionTypes.CaseOf(pattern);
                foreach (var (path, operand) in PatternPaths(pattern, operand: false))
                {
                    // A comparison's operand is a value: a value at the site heads it.
                    if (operand)
                    {
                        if (!site.Binders.Contains(path.Parts[0]))
                            RefuseEnumHolder(path, subject: null, inPattern: false, analysis, context, reported);
                        // A comparison's operand is a value: its member is the
                        // one the binder refused it for, as in a body.
                        RefuseMemberACaseLacks(path, analysis.Typed.CaseMemberLackOf(path.Location), context, reported);
                        continue;
                    }
                    // A case of a union this module does not import names
                    // the module that declares it, as in a value (#1365).
                    if (!site.Binders.Contains(path.Parts[0]) && analysis.Typed.SymbolOf(path) is null
                        && ImportSuggestions.IsUnimportedPatternHead(path.Parts[0], analysis)
                        && ImportSuggestions.Undefined(
                            DiagnosticCodes.UndefinedSymbol, $"Qualified name '{string.Join(".", path.Parts)}'", path.Parts[0],
                            ImportSuggestions.NameKind.Type, context.Module, context.ModuleLookup.Values, path.Location) is { } unimported
                        && reported.Add(path.Location))
                    {
                        context.Diagnostics.Add(unimported);
                        continue;
                    }
                    var slot = analysis.Typed.PatternSlotOf(path) ?? (ReferenceEquals(path, head) ? subject : null);
                    RefuseEnumHolder(path, slot, inPattern: true, analysis, context, reported);
                    if (analysis.Typed.SymbolOf(path) is not Binding.Symbol.Variant)
                        RefuseMemberACaseLacks(path, analysis.CaseMemberReadOf(path.Parts)?.Lacks, context, reported);
                }
            }
        }
        foreach (var root in roots)
        foreach (var site in Binding.BoundSites.CollectEvaluated(
                     root, analysis, static node => node is QualifiedIdentifierExpr { Parts.Count: >= 3 }))
        {
            var path = (QualifiedIdentifierExpr)site.Node;
            if (!site.Binders.Contains(path.Parts[0]))
            {
                RefuseEnumHolder(path, subject: null, inPattern: false, analysis, context, reported);
                RefuseRejectionHolder(path, analysis, context, reported);
                // A value's member is the one the binder refused it for.
                RefuseMemberACaseLacks(path, analysis.Typed.CaseMemberLackOf(path.Location), context, reported);
            }
        }
    }

    /// <summary>TRULIC2123 for a path that reads a member off a case, which
    /// the case's value does not carry (<c>Color.Red.Nope</c>,
    /// <c>Color.Red.Text.Nope</c>, <c>LColor.Red.Value.Text</c>), at that
    /// member, in a value and in a pattern alike
    /// (<see cref="ModuleAnalysis.CaseMemberReadOf"/>). A pattern's case is
    /// read with the module qualifier first; a value's member is the one the
    /// binder refused the value for (<see cref="Binding.TypedModule.CaseMemberLackOf"/>). The member rule adds none where this one stands
    /// (<see cref="MemberSurfaceAnalyzer"/>).</summary>
    private static void RefuseMemberACaseLacks(
        QualifiedIdentifierExpr path, int? lacks, Context context, HashSet<SourceLocation> reported)
    {
        if (lacks is not { } member || !reported.Add(path.Location))
            return;
        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndeclaredMember,
            $"Member '{path.Parts[member]}' is not declared for this value",
            DiagnosticSeverity.Error,
            MemberSpellings.NameLocation(path, member)));
    }

    /// <summary>TRULIC2002 for an alias's or a record's inline rejection
    /// written through a <c>Variants</c> holder as a value,
    /// <c>Code.Variants.Low</c>, as for an enum's member
    /// (<see cref="ModuleAnalysis.RejectionReadThroughAHolder"/>). A pattern
    /// reads the holder (<c>Code.Variants.Low =&gt;</c>), as the host holds it.</summary>
    private static void RefuseRejectionHolder(
        QualifiedIdentifierExpr path, ModuleAnalysis analysis, Context context, HashSet<SourceLocation> reported)
    {
        // A rejection a `reject`, a check or a row names is the rejection
        // rules' (TRULIC2001), the one mistake.
        if (analysis.Typed.IsRejectionHead(path.Location)
            || analysis.RejectionReadThroughAHolder(path.Parts) is not { } holder || !reported.Add(path.Location))
            return;
        var written = string.Join(".", path.Parts);
        var remedy = string.Join(".", path.Parts.Where((_, index) => index != holder.Holder));
        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndefinedSymbol,
            $"Qualified name '{written}' is not defined: the {holder.Kind} '{holder.Owner}' holds no 'Variants'",
            DiagnosticSeverity.Error,
            path.Location)
        {
            Help = $"Write '{remedy}'.",
        });
    }

    private static void RefuseEnumHolder(
        QualifiedIdentifierExpr path, BoundType? subject, bool inPattern, ModuleAnalysis analysis, Context context,
        HashSet<SourceLocation> reported)
    {
        if (analysis.EnumReadThroughAHolder(path.Parts, subject) is not { } holder
            // A value through a member named `Variants` is the member rule's (TRULIC2123).
            || holder.MemberNamedVariants && !inPattern
            || !reported.Add(path.Location))
            return;
        if (holder.MemberNamedVariants)
        {
            context.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UndeclaredMember,
                $"Member '{path.Parts[holder.Holder + 1]}' is not declared for this value",
                DiagnosticSeverity.Error,
                MemberSpellings.NameLocation(path, holder.Holder + 1)));
            return;
        }
        var written = string.Join(".", path.Parts);
        var remedy = string.Join(".", path.Parts.Where((_, index) => index != holder.Holder));
        var named = holder.Enum.DeclaringModule is { } declaring ? $"{declaring}.{holder.Enum.Name}" : holder.Enum.Name;
        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndefinedSymbol,
            $"Qualified name '{written}' is not defined: the enum '{named}' holds no 'Variants'",
            DiagnosticSeverity.Error,
            path.Location)
        {
            Help = $"Write '{remedy}'.",
        });
    }

    /// <summary>The number of readings in words. A root of a path has one
    /// bare reading and at most one for each segment after the head.</summary>
    private static string CountWord(int count) => count switch
    {
        2 => "two",
        3 => "three",
        4 => "four",
        5 => "five",
        _ => count.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary><c>A, B</c> then <paramref name="last"/> and the last item:
    /// <c>A, B, and C</c> or <c>A, B or C</c>.</summary>
    private static string Series(List<string> items, string last) =>
        items.Count == 1
            ? items[0]
            : string.Join(", ", items.Take(items.Count - 1)) + last + items[items.Count - 1];

    /// <summary>The qualified names under a pattern, at any depth, each with
    /// whether it sits in a comparison's operand (<c>&gt; Limits.Max</c>,
    /// a <see cref="BinaryExpr"/> over the synthetic <c>_</c>).</summary>
    private static IEnumerable<(QualifiedIdentifierExpr Path, bool Operand)> PatternPaths(AstNode node, bool operand)
    {
        var inOperand = operand || node is BinaryExpr;
        if (node is QualifiedIdentifierExpr qualified)
            yield return (qualified, inOperand);
        foreach (var child in AstWalk.Children(node))
        foreach (var path in PatternPaths(child, inOperand))
            yield return path;
    }

    /// <summary>The qualified names under a pattern, at any depth.</summary>
    private static IEnumerable<QualifiedIdentifierExpr> QualifiedNamesIn(AstNode node) =>
        (node is QualifiedIdentifierExpr qualified
                ? Enumerable.Repeat(qualified, 1)
                : Enumerable.Empty<QualifiedIdentifierExpr>())
            .Concat(AstWalk.Children(node).SelectMany(QualifiedNamesIn));

    /// <summary>TRULIC2130 for a call site whose value head has two readings,
    /// or null. The fix names the function's own count: the value alone, or
    /// the value and more.</summary>
    private static Diagnostic? TwoReadings(Binding.BoundSite site, ModuleAnalysis analysis)
    {
        var target = (QualifiedIdentifierExpr)((CallExpr)site.Node).Target;
        var (head, member) = (target.Parts[0], target.Parts[^1]);
        if (!site.Binders.Contains(head)) return null;
        var reading = Binding.ColorColorCalls.TwoReadings(
            target, site.Types.TryGetValue(head, out var headType) ? headType : null, analysis);
        if (reading == Binding.ColorColorCalls.StaticMember.None) return null;

        var staticReading = reading switch
        {
            Binding.ColorColorCalls.StaticMember.Constructor => $"the built-in constructor '{head}.{member}'",
            Binding.ColorColorCalls.StaticMember.Value => $"the built-in value '{head}.{member}'",
            _ => $"the variant '{member}' of '{head}'",
        };
        var takesMore = analysis.CallParameterSlots(new IdentifierExpr(member, target.Location)) is { Count: > 1 };
        var arguments = takesMore ? $"{head}, …" : head;
        return new Diagnostic(
            DiagnosticCodes.ColorColorCallAmbiguity,
            $"'{head}.{member}' has two readings: {staticReading}, and the function '{member}' "
                + $"called with the value '{head}' first. Write '{member}({arguments})' to call the "
                + "function, or rename the value to read the type's member.",
            DiagnosticSeverity.Error,
            target.Location);
    }

    private sealed record Context(
        ModuleDecl Module,
        SymbolTable Symbols,
        IReadOnlyDictionary<string, ModuleDecl> ModuleLookup,
        List<Diagnostic> Diagnostics,
        CodeGen.EmitContext EmitContext)
    {
        /// <summary>
        /// What resolves on <c>self</c> inside the transition arrow being
        /// walked, from <see cref="UfcsRewriter.MembersResolvingOn"/> — null
        /// everywhere else, where <c>self</c> is an ordinary name the scope
        /// answers for. Set on the context rather than threaded because every
        /// walk already carries it, and a `self.` path can sit at any depth.
        /// </summary>
        public IReadOnlyDictionary<string, UfcsRewriter.ReceiverMember>? SelfMembers { get; set; }

        /// <summary>The rewritten module's handling forms, by location.</summary>
        public IReadOnlyDictionary<SourceLocation, RejectionHandling>? HandlingForms { get; init; }

        /// <summary>The host members this arrow withholds because a parameter or
        /// a capability shares their name — kept so the refusal can say which of
        /// the four causes it is, rather than giving them one text.</summary>
        public HashSet<string> WithheldSelfMembers { get; set; } = new(StringComparer.Ordinal);

        /// <summary>The host the receiver denotes, for the refusal's text.</summary>
        public string SelfHostName { get; set; } = "";

        private HashSet<string>? _variantNames;
        private List<string>? _functionNames;
        private HashSet<string>? _qualifiedHeads;
        private HashSet<string>? _declarationHeads;
        private Dictionary<string, List<(string Alias, string? Module)>>? _hiddenBaseHeads;
        private HashSet<string>? _moduleHeads;

        public bool PreciseValueScope { get; set; }

        /// <summary>
        /// The union names the alias walk admits as heads (<c>Status</c> under
        /// <c>import Lib { LStatus }</c> over <c>type LStatus: Status</c>), each
        /// with every visible alias that renames a union of that name and the
        /// module declaring it. A case value may not be spelled through such a
        /// name alone: it names no declaration visible here
        /// (§"Union-qualified variant values").
        /// </summary>
        public IReadOnlyDictionary<string, List<(string Alias, string? Module)>> HiddenBaseHeads =>
            _hiddenBaseHeads ??= CollectHiddenBaseHeads(Symbols, ModuleLookup, Module.Name);

        /// <summary>The heads that name a module: each import's spellings and
        /// this module's own path.</summary>
        public HashSet<string> ModuleHeads => _moduleHeads ??= new HashSet<string>(
            Module.Imports.SelectMany(ImportBindings.QualifiersOf).Select(q => q.Split('.')[0])
                .Append(Module.Name.Split('.')[0]),
            StringComparer.Ordinal);

        /// <summary>The analysis whose typed table resolves each name: a call
        /// target it binds to a variant constructs that case (#1374), whether or
        /// not its name is visible here.</summary>
        public ModuleAnalysis? Analysis { get; set; }

        public HashSet<string> OmittedClaimParameters { get; set; } = new(StringComparer.Ordinal);

        public ForallBlock? Claim { get; set; }

        /// <summary>Variant names of every visible union/error declaration —
        /// bare variant constructor calls (e.g. an alias check's
        /// <c>InvalidUserId(...)</c>) resolve against these.</summary>
        public HashSet<string> VariantNames => _variantNames ??= CollectVariantNames(Symbols);

        public List<string> FunctionNames => _functionNames ??=
            Symbols.AllFunctions.Select(f => f.Name).Distinct(StringComparer.Ordinal).ToList();

        public bool IsFunction(string name) => Symbols.ResolveFunction(name) is not null;

        public bool IsTypeName(string name) =>
            Symbols.ResolveType(name, includeErrorTypes: true) is not null;

        /// <summary>
        /// Whether <paramref name="head"/> — the first segment of a dotted name
        /// — denotes ANYTHING at all. The question is deliberately "matches
        /// nothing", not "is not a value": <c>Status.Draft</c>,
        /// <c>Contact.Email.Length</c>, <c>L.SharedError.Boom</c> and
        /// <c>Probe.Lib.Ev.Tick</c> are all legal and root at four different
        /// kinds of name.
        /// </summary>
        public bool IsDefinedHead(string head) =>
            QualifiedHeads.Contains(head)
            || IsTypeName(head)
            || IsFunction(head)
            || VariantNames.Contains(head);

        /// <summary>The static half of the legal-head set (the dynamic half —
        /// types, functions, variants — resolves through the symbol table).
        /// Public on the context because the suggestion pool must be the
        /// ADMISSION set: a candidate the resolver would accept is offerable,
        /// and a second hand-kept pool is a second thing to drift (#641).</summary>
        public HashSet<string> QualifiedHeads =>
            PreciseValueScope
                ? _declarationHeads ??= CollectQualifiedHeads(Module, Symbols, ModuleLookup, includeValueBindings: false)
                : _qualifiedHeads ??= CollectQualifiedHeads(Module, Symbols, ModuleLookup, includeValueBindings: true);

        /// <summary>
        /// Names a dotted path's head may denote beyond what the symbol table
        /// resolves. Every source here is deliberately OVER-approximate, and
        /// that is the safe direction for a refusal: a name wrongly admitted
        /// only means this analyzer stays quiet and the reference fails later
        /// at the host compiler exactly as it does today, while a name wrongly
        /// omitted is a false "not defined" on a valid program, which a
        /// non-overridable band-2 error gives the author no way out of.
        /// <list type="bullet">
        ///   <item><see cref="Binding.BoundNames"/> — every value name the
        ///   module BINDS anywhere: fields, parameters, <c>let</c>s, lambda
        ///   parameters, match-arm and table-row payload bindings, <c>value</c>,
        ///   <c>state</c> and fact bindings. Module-wide rather than
        ///   per-position, and its bias ("bound" when unsure) is this
        ///   consumer's safe direction too.</item>
        ///   <item>Fields of every shape / entity / trait the symbol table can
        ///   see. A verify row's predicate roots on the SUBJECT'S RESULT, whose
        ///   type may be declared in a module this one merely imports — a name
        ///   the binder never reports, because the module binds nothing by
        ///   it.</item>
        ///   <item>Every spelling that names an import: its <c>as</c> alias, the
        ///   module path's last segment, and the head of the full dotted path,
        ///   so <c>L.Tick</c>, <c>Ev.Tick</c> and <c>Probe.Lib.Ev.Tick</c> all
        ///   resolve.</item>
        ///   <item>The head of the module's OWN path — a module may name its own
        ///   declarations fully qualified (<c>Probe.M.Marker.Same</c> inside
        ///   <c>module Probe.M</c>), which emits as a namespace-qualified
        ///   reference and compiles.</item>
        ///   <item>The subject keywords a row or a body can root on.</item>
        /// </list>
        /// <para>
        /// Everything else a head can be — a declared or imported type, a
        /// function, a tag, a union or error variant, a built-in —
        /// resolves through the symbol table in <see cref="IsDefinedHead"/>, and
        /// is deliberately NOT copied here: a second index of the same names is
        /// a second thing to drift.
        /// </para>
        /// </summary>
        private static Dictionary<string, List<(string Alias, string? Module)>> CollectHiddenBaseHeads(
            SymbolTable symbols, IReadOnlyDictionary<string, ModuleDecl> moduleLookup, string moduleName)
        {
            var heads = new Dictionary<string, List<(string, string?)>>(StringComparer.Ordinal);
            foreach (var entry in symbols.AllTypes)
            {
                if (entry.Declaration is not TypeAliasDecl
                    || VariantDomains.DomainThroughAliases(entry.Name, symbols, moduleLookup, moduleName, out _) is not { } domain)
                    continue;
                if (!heads.TryGetValue(domain.Name, out var aliases))
                    heads[domain.Name] = aliases = [];
                aliases.Add((entry.Name, domain.DeclaringModule));
            }
            return heads;
        }

        private static HashSet<string> CollectQualifiedHeads(
            ModuleDecl module, SymbolTable symbols, IReadOnlyDictionary<string, ModuleDecl> moduleLookup,
            bool includeValueBindings)
        {
            // `self` (ADR field access), `it` (the verify subject), `value` (an
            // alias check), `state` (a claim's state binding) and the wildcard.
            var heads = new HashSet<string>(StringComparer.Ordinal);

            if (includeValueBindings)
            {
                heads.UnionWith(["self", "it", "value", "state", "_"]);
                heads.UnionWith(Binding.BoundNames.OfModule(module, moduleLookup.Values));
            }

            // Fields of every shape / entity / trait the symbol table can see.
            // A verify row's predicate roots on the SUBJECT'S RESULT
            // (`Items.contains(x)`, `Total.Amount > 30.00`), whose type may be
            // declared in a module this one merely imports — a name the binder
            // never sees, because it binds nothing here.
            foreach (var entry in includeValueBindings ? symbols.AllTypes : [])
            {
                var fields = entry.Declaration switch
                {
                    ShapeDecl s => s.Fields,
                    EntityDecl e => e.Fields,
                    TraitDecl t => t.Fields,
                    _ => null,
                };
                if (fields is null)
                    continue;
                foreach (var field in fields)
                    heads.Add(field.Name);
            }

            // A visible alias's base chain is spellable even when the import
            // filter never named it. `import A.Lib { SA }` over `type SA: Status`
            // makes `SA` visible, and `Status` is then an INTERNAL property of
            // `SA` that the consumer's import list has no vote on (#639) — the
            // emitted file resolves it through the `using` for the declaring
            // module, so a pattern or example path rooted at `Status` compiles.
            // A case value is spelled through the visible alias, `SA.Draft`, as
            // the `620-selective-alias-hidden-base` probe does.
            //
            // Deliberately NOT a chain walk of its own — the chain's END comes
            // from the alias OWNER (`VariantDomains.DomainThroughAliases`),
            // whose walk owns termination and continues each hop in the scope
            // of the module that DECLARED the alias (#620). One hop off each
            // visible alias is NOT the whole answer: under `import A.Lib { Public }`
            // over `type Public: Mid; type Mid: Status`, the hidden `Mid` has
            // no `AllTypes` entry here, so a table-local hop never reaches the
            // terminal `Status` — while the emitted `using` resolves
            // `Status.Draft` exactly as in the one-hop probe
            // (`636-hidden-alias-chain-head` pins the shape).
            //
            // A hop's spellable names are EVERY COMPONENT of its TypeRef, not
            // its head: `type Mid: List<Foo>` imported alone puts no `Foo` in
            // this table and its head is the built-in `List`, yet the emitted
            // `using` is namespace-wide, so `Foo.Low` lowers and compiles.
            // The components come from the ONE recursion the
            // emitter already walks for the same chain — `ResolveType`'s
            // structural descent through type arguments — driven here as a
            // pure traversal: the visitor collects each user-typed component
            // and returns null, which leaves the spelling untouched, so the
            // admission set and the emitted conversions can never disagree
            // about which names a hop mentions.
            //
            // Widening this set only ever DECLINES the diagnostic, so an
            // over-approximation costs a missed refusal while an
            // under-approximation is a false, non-overridable error on legal code.
            foreach (var entry in symbols.AllTypes)
            {
                if (entry.Declaration is not TypeAliasDecl alias)
                    continue;
                Collect(alias.BaseType);
                foreach (var hop in VariantDomains.AliasBaseChain(entry.Name, module, moduleLookup))
                    Collect(hop.Base);
                var domain = VariantDomains.DomainThroughAliases(
                    entry.Name, symbols, moduleLookup, module.Name, out var terminal);
                if (domain is not null)
                    heads.Add(domain.Name);
                else if (terminal is { } ended)
                    heads.Add(ended.Name);
            }

            void Collect(TypeRef type) =>
                CodeGen.CommonEmitter.ResolveType(type, context: null, head =>
                {
                    heads.Add(head);
                    return null;
                });

            // The spellings that name an import come from the ONE owner, so this
            // admission set cannot drift from what the symbol table binds.
            // Projected to HEADS, because a dotted name resolves on its first
            // segment: the full-path spelling `Probe.Lib.Ev.Tick.Beat` roots at
            // `Probe`, and `QualifiedHeadResolutionTests.ImportSpellingHead_IsSilent`
            // pins all three as legal.
            //
            // A head is DELIBERATELY over-approximate, and this is the residual:
            // admitting `Probe` for `import Probe.Lib.Ev` also admits
            // `Probe.Ev.Started`, a truncated path that names nothing. That
            // reference passes analysis and fails the host compiler with
            // CS0234 — measured, identically before and after #714. Narrowing it
            // needs the whole prefix validated as a PAIR, not the head alone;
            // dropping the head instead turns the legal full-path spelling into
            // a false, non-overridable TRULIC2002 (measured: the silence test
            // above goes red), which is the worse direction for a set whose
            // widening only ever DECLINES a diagnostic.
            foreach (var import in module.Imports)
                foreach (var qualifier in ImportBindings.QualifiersOf(import))
                    heads.Add(qualifier.Split('.')[0]);

            heads.Add(module.Name.Split('.')[0]);

            return heads;
        }

        private static HashSet<string> CollectVariantNames(SymbolTable symbols)
        {
            // Via the variant-domain owner (#613): the known-name set must be
            // the EFFECTIVE one — a name-resolution index missing an injected
            // or extern-fault variant answers "undefined" for a name the
            // emitted type really carries.
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in symbols.AllTypes)
            {
                var domain = VariantDomains.DomainOf(entry, symbols);
                if (domain is null)
                    continue;
                foreach (var v in domain.EffectiveVariants)
                    names.Add(v.Name);
            }
            return names;
        }
    }

    private static HashSet<string> Scope(IEnumerable<string> names) =>
        new(names, StringComparer.Ordinal);

    private static void AnalyzeFunction(FunctionDecl func, Context context)
    {
        if (func.Body is null && func.Checks.Count == 0)
            return;

        // Parameters and capability values (`Moment`, `CauseId`) are the
        // function's ambient bindings, visible in checks and the body alike.
        var scope = Scope(func.Params.Select(p => p.Name));
        scope.UnionWith(func.Capabilities);

        foreach (var check in func.Checks)
            WalkCheck(check, scope, context);

        if (func.Body is not null)
            WalkBlock(func.Body, scope, context);
    }

    private static void AnalyzeStructure(
        string hostName,
        IReadOnlyList<TypeRef> hostTraits,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks,
        TransitionsBlock? transitions,
        Context context)
    {
        var fieldScope = Scope(fields.Select(f => f.Name));

        foreach (var check in checks)
            WalkCheck(check, fieldScope, context);

        if (transitions is null)
            return;

        // What resolves on `self` is a question about the HOST TYPE, and the
        // emitter owns it: `UfcsRewriter.MembersResolvingOn` answers with the
        // host's fields and every function the UFCS spelling lowers (#658). It
        // is the same answer for every entry, so it is taken once.
        var hostMembers = UfcsRewriter.MembersResolvingOn(
            TypeRef.Simple(hostName, transitions.Location),
            hostTraits,
            fields,
            context.Symbols.AllFunctions.Select(f => f.Declaration).OfType<FunctionDecl>(),
            context.EmitContext);

        // A block's `init { … }` (#744) is the `Initial` value: it takes no
        // fact, no parameter and no capability, and reads no field of a
        // record that does not exist yet. The governed field's state name is
        // the start node, which TransitionAnalyzer resolves against the
        // field's union and refuses as TRULIC2006, so it is not walked here.
        context.SelfMembers = null;
        foreach (var assignment in transitions.InitRecord ?? [])
        {
            if (transitions.TargetField is { } governed
                && assignment.Path is [var field] && field == governed
                && assignment.Value is IdentifierExpr or QualifiedIdentifierExpr)
                continue;
            Walk(assignment.Value, Scope([]), context);
        }

        // A command sees its parameters and the block's capabilities; a fact
        // (#744) sees the name it binds its variant to, in the block's
        // `Apply`, which takes no capability.
        var members = transitions.Entries
            .Select(entry => (Entry: entry, Names: entry.Params.Select(p => p.Name).Concat(transitions.Capabilities).ToList()))
            .Concat(transitions.Handles.SelectMany(group => group.Facts)
                .Select(fact => (Entry: fact, Names: fact.Binding is { } binding ? [binding] : new List<string>())));
        foreach (var (entry, names) in members)
        {
            // Every arrow position sees the host's fields and the names above.
            var scope = Scope(fieldScope);
            scope.UnionWith(names);

            // The walk KEEPS the owner's answer rather than rewriting `self.X`
            // to a bare `X` for the scope to resolve again: the scope answers
            // for a different name when a transition parameter shares a field's
            // name, and the two then disagree about which one the arrow reads.
            //
            // A member a parameter or a capability shadows is withheld, and this
            // walk is not the reason. `self.Count` names the field and lowers to
            // it, but the typing owner
            // (`Binding.ExpressionTypes.PeelValueAccess`) still peels the
            // receiver to a bare name and resolves it through the scope the
            // parameter won, so admitting the spelling ships a program the
            // equality rule refuses with the parameter's type
            // (`probes/994-transition-self-path-shadowed-by-a-parameter`).
            //
            // A real `self` binding makes `self` an ordinary name the scope
            // already answers for, and the walk stands aside.
            Dictionary<string, UfcsRewriter.ReceiverMember>? selfMembers = null;
            var withheld = Scope([]);
            if (!scope.Contains("self"))
            {
                selfMembers = new Dictionary<string, UfcsRewriter.ReceiverMember>(
                    hostMembers, StringComparer.Ordinal);
                foreach (var shadowing in names)
                {
                    if (selfMembers.Remove(shadowing))
                        withheld.Add(shadowing);
                }
            }

            context.SelfMembers = selfMembers;
            context.WithheldSelfMembers = withheld;
            context.SelfHostName = hostName;

            foreach (var arrow in entry.Arrows)
            {
                // The names the fact's head and the arrow's source bind
                // (#744, #1241 D16) are in scope on the arrow alone.
                var arrowScope = scope;
                if (TransitionPatterns.BindersAt(entry, arrow) is { Count: > 0 } binders)
                {
                    arrowScope = Scope(scope);
                    arrowScope.UnionWith(binders.Select(binder => binder.Name));
                }
                if (arrow.Guard is { } guard)
                    Walk(guard, Scope(arrowScope), context);
                foreach (var check in arrow.Checks)
                    WalkCheck(check, arrowScope, context);
                foreach (var update in arrow.WithUpdates)
                    Walk(update.Value, arrowScope, context);
                if (!arrow.Inherited && arrow.TargetVariant is { } target)
                    WalkTransitionTarget(target, arrowScope, context);
            }
            if (entry.OtherwiseRejects is { } otherwise)
                WalkRejection(otherwise, Scope(scope), context);

            context.SelfMembers = null;
        }
    }

    /// <summary>
    /// A transition arrow's target payload. The arguments are ordinary value
    /// references that <see cref="Binding.CodeRootEnumerator"/> roots as
    /// <c>CodeRootKind.TransitionTarget</c> and the emitter lowers into the entry
    /// method; the target's NAME is a state, answered by #463's TRULIC2006 and by
    /// <see cref="TransitionGraphAnalyzer"/>'s TRULIC2066, so validating it here
    /// would report one typo in two vocabularies.
    /// <para>
    /// Only the call form and a case's record literal carry a payload: a bare
    /// or dotted name enters its variant with no payload. A target that is no
    /// state's spelling is a value, walked whole (below).
    /// <c>probes/979-transition-target-payload-unresolved</c> records
    /// the defect; <c>TransitionTargetPayloadScopeTests</c> holds both lines.
    /// </para>
    /// </summary>
    private static void WalkTransitionTarget(AstNode target, HashSet<string> scope, Context context)
    {
        // A target that is no state's spelling computes the value it enters,
        // a type case's (#744 with #1241, D8): a call through a receiver, an
        // `if`, a `match`, an arithmetic, an index or a member read. It is
        // code, walked whole as a `with` value is, so a name it reads that
        // the arrow does not hold (a capability the block lacks, or any
        // capability in a fact) is refused here rather than by the host
        // (Codex 4406570139 sweep). A bare capability name is such a value
        // too; any other bare name is a state's or a binder's, which the
        // state rules answer for.
        if (target is IdentifierExpr { Name: var name } && Capabilities.Declared.Contains(name) && !scope.Contains(name)
            || target is not (IdentifierExpr or QualifiedIdentifierExpr or ConstructExpr or CallExpr)
            || target is CallExpr { Target: not (IdentifierExpr or QualifiedIdentifierExpr) })
        {
            Walk(target, scope, context);
            return;
        }
        // A record literal of a case carries its payload as field values
        // (#744, local review N5).
        IEnumerable<AstNode> payload = target switch
        {
            CallExpr call => call.Arguments,
            ConstructExpr construct => construct.Assignments.Select(assignment => assignment.Value),
            _ => [],
        };
        foreach (var value in payload)
            Walk(value, scope, context);
    }

    private static void WalkCheck(CheckClause check, HashSet<string> scope, Context context)
    {
        Walk(check.Condition, Scope(scope), context);
        WalkRejection(check.RejectsExpr, Scope(scope), context);
    }

    /// <summary>
    /// A rejection expression's head names an error form, and Trulic
    /// conventionally allows it bare and undeclared (`rejects
    /// InvalidMoney("…")` with no error declaration appears in the repo's own
    /// examples and stdlib) — so the head is never validated here; only the
    /// payload arguments are ordinary value references. A call on a value
    /// (<c>n.Worse()</c>) names no error form: it is the call it spells, judged
    /// as the same call in a body is.
    /// </summary>
    private static void WalkRejection(AstNode rejects, HashSet<string> scope, Context context)
    {
        switch (rejects)
        {
            case CallExpr { Target: MemberAccessExpr }:
                Walk(rejects, scope, context);
                break;
            case CallExpr call:
                foreach (var argument in call.Arguments)
                    Walk(argument, scope, context);
                break;
            case ConstructExpr construct:
                foreach (var assignment in construct.Assignments)
                    Walk(assignment, scope, context);
                break;
            case IdentifierExpr or QualifiedIdentifierExpr:
                break;
            default:
                Walk(rejects, scope, context);
                break;
        }
    }

    private static void WalkBlock(Block block, HashSet<string> outer, Context context)
    {
        // Copy: let-bindings introduced here must not leak to sibling blocks.
        var scope = Scope(outer);
        foreach (var statement in block.Statements)
            WalkStatement(statement, scope, context);
        if (block.TrailingExpr is not null)
            Walk(block.TrailingExpr, scope, context);
    }

    private static void WalkStatement(AstNode statement, HashSet<string> scope, Context context)
    {
        switch (statement)
        {
            case LetStatement let:
                Walk(let.Value, scope, context);
                scope.Add(let.Name);
                break;
            case ReturnStatement ret:
                Walk(ret.Value, scope, context);
                break;
            case RejectStatement reject:
                // Same convention as check rejections: the head names an
                // error form and may be bare/undeclared.
                WalkRejection(reject.Error, scope, context);
                break;
            case EmitStatement emit:
                Walk(emit.Event, scope, context);
                break;
            case ExprStatement expr:
                Walk(expr.Expression, scope, context);
                break;
            case IfStatement ifs:
                Walk(ifs.Condition, scope, context);
                WalkBlock(ifs.ThenBlock, scope, context);
                if (ifs.ElseBlock is not null)
                    WalkBlock(ifs.ElseBlock, scope, context);
                break;
        }
    }

    private static void Walk(AstNode node, HashSet<string> scope, Context context)
    {
        switch (node)
        {
            case IdentifierExpr id:
                CheckValueReference(id, scope, context);
                break;

            case QualifiedIdentifierExpr qualified:
                // The segments AFTER the head are type-, variant-, member- or
                // example-qualified and are resolved by their own machinery
                // (type checker, extern contracts, verify generation). The head
                // was resolved by nothing at all before #636.
                CheckQualifiedHead(qualified, scope, context, value: true);
                break;

            case CallExpr call:
                WalkCall(call, scope, context);
                break;

            case MemberAccessExpr { Object: IdentifierExpr { Name: "self" } } receiver
                when context.SelfMembers is { } members && !scope.Contains("self"):
                // A value position takes a FIELD of the host. A function is not
                // a value here: the emitted spelling would be a method group.
                //
                // `scope` is asked again because an inner binder can rebind the
                // receiver — a match arm's `Cancelled(self)` makes `self` an
                // ordinary payload binding, and the host's table says nothing
                // about it.
                CheckSelfMember(receiver, UfcsRewriter.ReceiverMember.Field, scope, context);
                break;

            case MemberAccessExpr member:
                // Property-style access: validate only the root value; member
                // names outside call position are not checked (v0.x has no
                // per-type member model).
                Walk(member.Object, scope, context);
                break;

            case Block block:
                WalkBlock(block, scope, context);
                break;

            case LambdaExpr lambda:
            {
                var lambdaScope = Scope(scope);
                lambdaScope.Add(lambda.Parameter);
                Walk(lambda.Body, lambdaScope, context);
                break;
            }

            case MatchExpr match:
                Walk(match.Subject, scope, context);
                foreach (var arm in match.Arms)
                {
                    // Payload bindings (`Ok(score)`) are visible in guard and
                    // body; a bare identifier arm is a variant and binds
                    // nothing (#611).
                    var armScope = Scope(scope);
                    AddPayloadBindings(arm.Pattern, armScope);
                    AddRefusedCaseSpellings(arm.Pattern, armScope, context);
                    if (RejectionSites.ValueBinding(
                            RejectionSites.HandlingOf(match, context.HandlingForms), arm.Pattern) is { } value)
                        armScope.Add(value.Name);
                    if (arm.Guard is not null)
                        Walk(arm.Guard, armScope, context);
                    Walk(arm.Body, armScope, context);
                }
                break;

            case TableExpr table:
                foreach (var input in table.InputVars)
                    Walk(input, scope, context);
                foreach (var row in table.Rows)
                {
                    // A row pattern is usually a literal or comparison
                    // predicate over the input — no value reference. But a
                    // column dispatching on a union destructures exactly as a
                    // match arm does, and those payload bindings ARE visible in
                    // the row result (#586). Scope is per ROW and accumulates
                    // across the row's columns, mirroring the emitted tuple
                    // pattern: `(Circle(r), true) => r * 2` binds `r` for that
                    // row only, never for the next one.
                    var rowScope = Scope(scope);
                    foreach (var pattern in row.Patterns)
                    {
                        AddPayloadBindings(pattern, rowScope);
                        AddRefusedCaseSpellings(pattern, rowScope, context);
                    }
                    Walk(row.Result, rowScope, context);
                }
                break;

            case IfExpr ifExpr:
                Walk(ifExpr.Condition, scope, context);
                Walk(ifExpr.ThenBranch, scope, context);
                Walk(ifExpr.ElseBranch, scope, context);
                break;
            case BinaryExpr bin:
                Walk(bin.Left, scope, context);
                Walk(bin.Right, scope, context);
                break;
            case UnaryExpr un:
                Walk(un.Operand, scope, context);
                break;
            case IndexExpr index:
                Walk(index.Collection, scope, context);
                Walk(index.Index, scope, context);
                break;
            case WithExpr with:
                Walk(with.Base, scope, context);
                foreach (var assignment in with.Assignments)
                    Walk(assignment, scope, context);
                break;
            case FieldAssignment fieldAssignment:
                if (fieldAssignment.Key is not null)
                    Walk(fieldAssignment.Key, scope, context);
                Walk(fieldAssignment.Value, scope, context);
                break;
            case IndexedFieldAssignment indexed:
                foreach (var segment in indexed.Segments)
                    if (segment.Index is not null)
                        Walk(segment.Index, scope, context);
                Walk(indexed.Value, scope, context);
                break;
            case ConstructExpr construct:
                // A record literal's owner is a head as a call's is
                // (`Status.Full { N: s }` beside `Status.Full(s)`).
                if (construct.Type.Name.IndexOf('.') > 0
                    && !construct.Type.Name.StartsWith("global::", StringComparison.Ordinal))
                    CheckQualifiedHead(
                        construct.Type.Name.Split('.'), construct.Location, construct.Type, scope, context, value: true, construct: true);
                foreach (var assignment in construct.Assignments)
                    Walk(assignment, scope, context);
                break;
            case ListExpr list:
                foreach (var element in list.Elements)
                    Walk(element, scope, context);
                break;
            case SomeExpr some:
                Walk(some.Value, scope, context);
                break;
            case RoundedExpr rounded:
                Walk(rounded.Operand, scope, context);
                break;

            // A match arm's body is a block OR a statement (`ParseMatchArmBody`),
            // so the fall-through goes to the statement owner rather than to a
            // list of kinds (#594, `probes/594-expression-shaped-arm-body`).
            //
            // `WalkStatement` mutates the scope for one form only — a `let`
            // adds its name — and a `let` reached HERE binds nothing that
            // follows it, so that form alone is handed a copy. Every other node
            // walks the caller's set: this arm is also where every literal
            // lands, and copying a scope per literal costs the whole walk.
            default:
                WalkStatement(node, node is LetStatement ? Scope(scope) : scope, context);
                break;
        }
    }

    private static void WalkCall(CallExpr call, HashSet<string> scope, Context context)
    {
        switch (call.Target)
        {
            case IdentifierExpr target:
                CheckCallTarget(target, scope, context);
                break;

            case MemberAccessExpr { Object: IdentifierExpr { Name: "self" } } receiver
                when context.SelfMembers is { } members && !scope.Contains("self"):
                // A call position takes a function the receiver accepts. A FIELD
                // is not callable, so it is refused here rather than passing on
                // membership alone.
                CheckSelfMember(receiver, UfcsRewriter.ReceiverMember.Function, scope, context);
                foreach (var argument in call.Arguments)
                    Walk(argument, scope, context);
                return;

            case MemberAccessExpr member:
                CheckMemberCall(member, context, call.Arguments);
                Walk(member.Object, scope, context);
                break;

            default:
                Walk(call.Target, scope, context);
                break;
        }

        foreach (var argument in call.Arguments)
            Walk(argument, scope, context);
    }

    /// <summary>
    /// A name after the receiver's dot, judged against what
    /// <see cref="UfcsRewriter.MembersResolvingOn"/> answers for the host type.
    /// The diagnostic names the MEMBER and points at it, because that is the
    /// token the author wrote wrong — reporting on <c>self</c> sends the reader
    /// to a spelling that is correct.
    /// <para>
    /// Four causes reach this refusal and each says its own thing, derived from
    /// the answer rather than from a list: the host carries no such member; it
    /// carries one of the OTHER kind (a field is not callable, a function is not
    /// a value); a visible function exists that the receiver cannot head; or the
    /// member is withheld while a parameter or capability of this transition
    /// shares its name.
    /// </para>
    /// </summary>
    private static void CheckSelfMember(
        MemberAccessExpr receiver,
        UfcsRewriter.ReceiverMember required,
        HashSet<string> scope,
        Context context)
    {
        var members = context.SelfMembers!;
        var name = receiver.MemberName;
        members.TryGetValue(name, out var resolved);
        if (resolved.HasFlag(required))
            return;

        var host = context.SelfHostName;
        string message;
        if (context.WithheldSelfMembers.Contains(name))
        {
            message = $"'{name}' is a member of '{host}', but this transition declares "
                + $"'{name}' of its own, and the receiver cannot reach the member while "
                + "the name is taken";
        }
        else if (resolved != UfcsRewriter.ReceiverMember.None)
        {
            message = required == UfcsRewriter.ReceiverMember.Function
                ? $"'{name}' is a field of '{host}', not a function"
                : $"'{name}' is a function of '{host}', not a value; call it";
        }
        else if (scope.Contains(name))
        {
            // A parameter or a capability of this block. It IS in scope, and the
            // receiver is what makes it unreachable, so the reader is sent to the
            // spelling that works rather than told the name means nothing.
            message = $"'{name}' is in scope here, but it is not a member of '{host}'; "
                + $"write '{name}' without the receiver";
        }
        else if (context.IsFunction(name))
        {
            // Receiver membership comes from the emitted form, including its
            // first parameter type and whether the receiver implements it.
            message = $"'{name}' is a function, but the receiver does not reach it: '{name}' "
                + $"on a '{host}' is not a call its emitted form accepts";
        }
        else
        {
            var suggestion = Suggestions.ClosestKeyword(name, [.. members.Keys]);
            message = suggestion is null
                ? $"'{name}' is not a member of '{host}'"
                : $"'{name}' is not a member of '{host}'; did you mean '{suggestion}'?";
        }

        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndefinedSymbol,
            message,
            DiagnosticSeverity.Error,
            receiver.Location));
    }

    private static void CheckValueReference(IdentifierExpr id, HashSet<string> scope, Context context)
    {
        if (string.Equals(id.Name, TrulicIdentifier.RowBlank, StringComparison.Ordinal))
        {
            // The blank of a suggested row (#1276 Q2): only the author knows
            // what the function should give, so the build stays red until
            // they say.
            context.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UndefinedSymbol,
                $"'{TrulicIdentifier.RowBlank}' is the blank of a suggested row: state the value this row expects",
                DiagnosticSeverity.Error,
                id.Location)
            {
                Label = "the expected value is yours to state",
                Help = "write what the function should give for these inputs, or `rejects` and the error it should reject with; "
                    + "`trulic compile fix` never reads it from the code",
            });
            return;
        }
        if (id.Name == "_" || scope.Contains(id.Name))
            return;
        // A bare name can also legitimately be: a function reference, a union/
        // error variant (bare variant forms appear in transition and match
        // contexts), or a type name (constructor/receiver positions).
        if (context.IsFunction(id.Name) || context.VariantNames.Contains(id.Name) || context.IsTypeName(id.Name))
            return;
        if (RefuseOmittedClaimParameter(id.Name, id.Location, context))
            return;
        if (RefusePrivate(id.Name, id.Location, context))
            return;

        var candidates = new List<string>(scope);
        candidates.AddRange(context.FunctionNames);
        var suggestion = Suggestions.ClosestKeyword(id.Name, candidates);
        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndefinedSymbol,
            suggestion is null
                ? $"Value '{id.Name}' is not defined"
                : $"Value '{id.Name}' is not defined; did you mean '{suggestion}'?",
            DiagnosticSeverity.Error,
            id.Location));
    }

    /// <summary>
    /// Walks <paramref name="node"/> for qualified names and validates each
    /// head, checking nothing else. Used for transition claim rows, whose
    /// bare-name rules belong to transition typing, while a dotted name's head
    /// resolves identically everywhere.
    /// Traversal is <see cref="AstWalk.Children"/>, so a new AST node kind is
    /// reached the moment the binder's walk covers it; interior binders are not
    /// threaded here because the head set already carries every name the module
    /// binds anywhere.
    /// </summary>
    private static void CheckQualifiedHeadsUnder(AstNode node, HashSet<string> scope, Context context)
    {
        if (node is QualifiedIdentifierExpr qualified)
            CheckQualifiedHead(qualified, scope, context);
        foreach (var child in AstWalk.Children(node))
            CheckQualifiedHeadsUnder(child, scope, context);
    }

    /// <summary>
    /// The head of a dotted name — <c>Nonsense</c> in
    /// <c>Nonsense.Marker.Level</c>. A qualified name has no C# counterpart of
    /// its own: it lowers to whatever its head denotes, so a head that denotes
    /// NOTHING is emitted verbatim and fails the host compiler with a raw
    /// CS0103 over generated code (#636).
    /// <para>
    /// The refusal criterion is "matches nothing at all". The segments alone
    /// never say which kind of name a head is — <c>Contact.Email.Length</c>
    /// over a field named <c>Contact</c> is textually identical to the same
    /// path under <c>import Probe.Contact</c> — so every source a legal head
    /// can come from is consulted and any one match is enough.
    /// </para>
    /// </summary>
    private static void CheckQualifiedHead(
        QualifiedIdentifierExpr qualified, HashSet<string> scope, Context context, bool value = false) =>
        CheckQualifiedHead(qualified.Parts, qualified.Location, qualified, scope, context, value);

    /// <summary>As <see cref="CheckQualifiedHead(QualifiedIdentifierExpr, HashSet{string}, Context, bool)"/>,
    /// for a head the parser keeps as a type name (a record literal's
    /// <c>Status.Full</c>); <paramref name="typed"/> is the node the typed
    /// table records the reference at.</summary>
    private static void CheckQualifiedHead(
        IReadOnlyList<string> parts, SourceLocation location, AstNode typed, HashSet<string> scope,
        Context context, bool value, bool construct = false)
    {
        var head = parts[0];
        if (scope.Contains(head))
            return;
        // A private declaration's name keeps its own refusal (TRULIC2176).
        if (value && context.Symbols.PrivateDeclarationSpelled(head) is null
            && RefuseHiddenBaseCase(parts, location, typed, context, construct))
            return;
        if (context.IsDefinedHead(head))
            return;
        if (RefuseOmittedClaimParameter(head, location, context))
            return;
        if (RefusePrivate(head, location, context))
            return;
        var path = string.Join(".", parts);
        if (ImportSuggestions.Undefined(
                DiagnosticCodes.UndefinedSymbol, $"Qualified name '{path}'", head, ImportSuggestions.NameKind.Type,
                context.Module, context.ModuleLookup.Values, location) is { } unimported)
        {
            context.Diagnostics.Add(unimported);
            return;
        }

        // The suggestion pool is the ADMISSION set — the same four sources
        // `IsDefinedHead` consults plus the scope, so a head one letter off a
        // legal spelling (an import alias included) is always offerable, and
        // there is no second pool to drift from the sources above (#641).
        var candidates = new List<string>(scope);
        candidates.AddRange(context.QualifiedHeads);
        candidates.AddRange(context.FunctionNames);
        candidates.AddRange(context.VariantNames);
        candidates.AddRange(context.Symbols.TypeNameCandidates(includeErrorTypes: true));
        var suggestion = Suggestions.ClosestKeyword(head, candidates);
        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndefinedSymbol,
            suggestion is null
                ? $"Qualified name '{path}' is not defined: '{head}' names no binding, "
                  + "field, type, function, variant, or import"
                : $"Qualified name '{path}' is not defined: '{head}' names no binding, "
                  + $"field, type, function, variant, or import; did you mean '{suggestion}'?",
            DiagnosticSeverity.Error,
            location));
    }

    /// <summary>
    /// A case value whose owner is visible only as the hidden base of an
    /// imported alias: <c>Status.Full(s)</c> under <c>import Lib { LStatus }</c>
    /// over <c>type LStatus: Status</c>. A case qualifier names a declaration
    /// visible here (§"Union-qualified variant values"), and <c>Status</c> is
    /// not one: <c>let st: Status</c> is TRULIC2001 under the same import.
    /// Patterns and example paths keep the alias walk's admission.
    /// <para>
    /// The question is one of scope, asked of the owner (an optional
    /// <c>Variants</c> holder after it is the same reference): does it name a
    /// type, function, case or module visible here, or a value in scope at
    /// this position (the caller has asked that)? If the alias walk is the
    /// only source that admits it, the case names nothing, whatever union the
    /// typing pass bound it to. The remedy names the alias only when it
    /// renames this union: the one the typing pass bound, or the only union
    /// of that name an alias renames.
    /// </para>
    /// </summary>
    private static bool RefuseHiddenBaseCase(
        IReadOnlyList<string> parts, SourceLocation location, AstNode typed, Context context, bool construct)
    {
        var head = parts[0];
        if (!(parts.Count == 2 || parts.Count == 3 && parts[1] == "Variants")
            || context.IsTypeName(head)
            || context.IsFunction(head)
            || context.VariantNames.Contains(head)
            || context.ModuleHeads.Contains(head))
            return false;
        // A head the alias walk admits, or any case value (a record literal's
        // owner is never a value): a field of some other record, or a name
        // bound elsewhere in the module, is no value in scope here.
        var hidden = context.HiddenBaseHeads.TryGetValue(head, out var aliases);
        var variant = context.Analysis?.Typed.SymbolOf(typed) as Binding.Symbol.Variant;
        if (!hidden && !construct && variant is null)
            return false;
        aliases ??= [];
        var bound = variant is not null
            ? context.Analysis!.ResolveBaseType(variant.Owner)?.Base.Identity as BoundTypeIdentity.Declared
            : null;
        var caseName = parts[^1];
        // With no bound case, the alias is a remedy only where the union it
        // renames declares the case: `LStatus.Count` names nothing either.
        var renaming = bound is not null
            ? aliases.Where(alias => string.Equals(bound.Name, head, StringComparison.Ordinal)
                                     && string.Equals(alias.Module, bound.ModuleName, StringComparison.Ordinal)).ToList()
            : aliases.Select(alias => alias.Module).Distinct().Count() == 1
              && VariantDomains.DomainThroughAliases(
                  aliases[0].Alias, context.Symbols, context.ModuleLookup, context.Module.Name, out _)
                  ?.Declares(caseName) == true
                ? aliases
                : [];
        var path = string.Join(".", parts);
        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndefinedSymbol,
            renaming.FirstOrDefault() is ({ } alias, var module)
                ? $"Qualified name '{path}' is not defined: '{head}' is not visible here; it is the union the "
                  + $"imported alias '{alias}' renames. Write '{alias}.{caseName}', or import '{head}' from '{module}'"
                : $"Qualified name '{path}' is not defined: '{head}' names no binding, field, type, function, "
                  + "variant, or import visible here",
            DiagnosticSeverity.Error,
            location));
        return true;
    }

    /// <summary>A name that resolves to nothing here because it names a
    /// private declaration of a module this one imports is TRULIC2176, not
    /// an undefined name (#1247).</summary>
    private static bool RefusePrivate(string name, SourceLocation at, Context context)
    {
        if (context.Symbols.PrivateDeclarationSpelled(name) is not { } hidden)
            return false;
        context.Diagnostics.Add(SymbolTable.PrivateReference(hidden, at));
        return true;
    }

    private static void CheckCallTarget(IdentifierExpr target, HashSet<string> scope, Context context)
    {
        // Known function, variant constructor, type constructor, or a scoped
        // binding (shadowing) — all legitimate call targets.
        if (scope.Contains(target.Name)
            || context.IsFunction(target.Name)
            || context.VariantNames.Contains(target.Name)
            || context.Analysis?.Typed.SymbolOf(target) is Binding.Symbol.Variant
            || context.IsTypeName(target.Name))
            return;
        if (RefuseOmittedClaimParameter(target.Name, target.Location, context))
            return;

        // A foreign spelling as a literal constructor head, `DateTime("…")`,
        // is the type-position error (#1246): the author meant the built-in,
        // so the message names the Trulic spelling rather than a near name.
        if (ForeignTypeSpellings.IsForeign(target.Name))
        {
            context.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ForeignTypeSpelling,
                ForeignTypeSpellings.Message(target.Name),
                DiagnosticSeverity.Error,
                target.Location));
            return;
        }
        if (RefusePrivate(target.Name, target.Location, context))
            return;
        if ((ImportSuggestions.Undefined(
                    DiagnosticCodes.UndefinedSymbol, $"Function '{target.Name}'", target.Name,
                    ImportSuggestions.NameKind.Function, context.Module, context.ModuleLookup.Values, target.Location)
                ?? ImportSuggestions.Undefined(
                    DiagnosticCodes.UndefinedSymbol, $"Type '{target.Name}'", target.Name,
                    ImportSuggestions.NameKind.Type, context.Module, context.ModuleLookup.Values, target.Location))
            is { } unimported)
        {
            context.Diagnostics.Add(unimported);
            return;
        }

        var candidates = new List<string>(context.FunctionNames);
        candidates.AddRange(context.VariantNames);
        var suggestion = Suggestions.ClosestKeyword(target.Name, candidates);
        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndefinedSymbol,
            suggestion is null
                ? $"Function '{target.Name}' is not defined"
                : $"Function '{target.Name}' is not defined; did you mean '{suggestion}'?",
            DiagnosticSeverity.Error,
            target.Location));
    }

    private static bool RefuseOmittedClaimParameter(
        string name, SourceLocation location, Context context)
    {
        if (!context.OmittedClaimParameters.Contains(name) || context.Claim is not { } claim)
            return false;
        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ForallParameterNotBound,
            $"Parameter '{name}' is not bound by forall claim '{claim.Name}'",
            DiagnosticSeverity.Error,
            location)
        {
            Label = "the claim does not bind this parameter",
            Help = $"add '{name}' to the `forall` list, or run `trulic compile fix`",
            MissingForallBinding = new MissingForallBinding(claim.Name, name, claim.Location),
        });
        return true;
    }

    private static void CheckMemberCall(MemberAccessExpr member, Context context, IReadOnlyList<AstNode> arguments) =>
        CheckMemberCall(member.MemberName, member.Location, MemberSpellings.NameLocation(member), context, arguments,
            onString: member.Object is IdentifierExpr { Name: "string" });

    /// <param name="callArguments">The arguments the call passes. A value
    /// member's fix cannot drop one, and a <c>StringComparison</c> value among
    /// them selects the host spelling's Trulic member.</param>
    /// <param name="onString">Whether the call is a static call on the host's
    /// <c>string</c>, such as <c>string.Join(",", parts)</c>.</param>
    private static void CheckMemberCall(
        string memberName, SourceLocation location, SourceLocation nameAt, Context context,
        IReadOnlyList<AstNode> callArguments, bool onString = false)
    {
        var arguments = callArguments.Count > 0;
        // Intrinsic member calls and UFCS calls to known functions (which may
        // stay member-shaped when the receiver type can't be inferred) are the
        // two legitimate member-call forms.
        if (IntrinsicMemberCalls.IsReserved(memberName) || context.IsFunction(memberName))
            return;
        if (RefusePrivate(memberName, location, context))
            return;
        // A member renamed by #1249 names its new spelling, and the fix.
        if (MemberSpellings.CurrentOf(memberName) is not null)
        {
            context.Diagnostics.Add(MemberSpellings.OldSpelling(memberName, nameAt));
            return;
        }
        // A time member that takes no argument is a value (`d.Year`), and no
        // function answers the call.
        if (TemporalMembers.All.Any(row => row.Arity == 0 && row.Name == memberName))
        {
            context.Diagnostics.Add(MemberSpellings.CallSpelling(memberName, nameAt, arguments: arguments));
            return;
        }

        string? suggestion;
        var host = IntrinsicCallPolicy.IntrinsicCallPolicyFunctions.HostSpelling(
            memberName, ComparisonOf(callArguments), callArguments.Count, onString);
        if (host is IntrinsicCallPolicy.HostSpellingLookup.Variants.Found synonym)
        {
            suggestion = synonym.Member;
        }
        else if (host is IntrinsicCallPolicy.HostSpellingLookup.Variants.NoTrulicMember)
        {
            suggestion = null;
        }
        else
        {
            var candidates = new List<string>(IntrinsicMemberCalls.All);
            candidates.AddRange(context.FunctionNames);
            suggestion = Suggestions.ClosestKeyword(memberName, candidates);
        }

        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndefinedSymbol,
            suggestion is null
                ? $"Member call '{memberName}' is not a Trulic intrinsic or a known function"
                : $"Member call '{memberName}' is not a Trulic intrinsic or a known function; did you mean '{suggestion}'?",
            DiagnosticSeverity.Error,
            location));
    }

    /// <summary>
    /// Adds the values a <c>match</c> arm or <c>table</c> row pattern binds,
    /// from the binder's single reader,
    /// <see cref="Binding.ExpressionTypes.ArmBoundNames"/>. It covers both
    /// destructuring spellings (#586) and nested payload positions. A bare
    /// identifier pattern is a variant, not a binder (§4.7.6), so it adds
    /// nothing and a reference to it reports (#611).
    /// </summary>
    private static void AddPayloadBindings(AstNode pattern, HashSet<string> scope)
    {
        foreach (var bound in Binding.ExpressionTypes.ArmBoundNames(pattern))
            scope.Add(bound);
    }

    /// <summary>
    /// A PascalCase name where a pattern could bind is a case (#1241, D16),
    /// and one that names no case, type or function is refused at the
    /// pattern (<c>TRULIC2100</c>), whose message names the lowercase binder
    /// the author meant. Its reads in the arm are that one mistake, so they
    /// are taken as bound here rather than each reported again.
    /// </summary>
    private static void AddRefusedCaseSpellings(AstNode pattern, HashSet<string> scope, Context context)
    {
        switch (pattern)
        {
            case IdentifierExpr { Name: not "_" } id
                when !Binding.ExpressionTypes.IsValueName(id.Name)
                     && !context.VariantNames.Contains(id.Name)
                     && !context.IsFunction(id.Name)
                     && !context.IsTypeName(id.Name):
                scope.Add(id.Name);
                break;
            case BindingPattern binding:
                AddRefusedCaseSpellings(binding.Case, scope, context);
                break;
            case SomeExpr some:
                AddRefusedCaseSpellings(some.Value, scope, context);
                break;
            case CallExpr call:
                foreach (var argument in call.Arguments)
                    AddRefusedCaseSpellings(argument, scope, context);
                break;
            case ConstructExpr construct:
                foreach (var assignment in construct.Assignments)
                    AddRefusedCaseSpellings(assignment.Value, scope, context);
                break;
        }
    }
}
