using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Parsing;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

public static class UndefinedReferenceAnalyzer
{
    private static string ComparisonOf(IReadOnlyList<AstNode> arguments) =>
        arguments.OfType<QualifiedIdentifierExpr>()
            .Where(argument => argument.Parts.Count == 2
                               && string.Equals(argument.Parts[0], "StringComparison", StringComparison.Ordinal))
            .Select(argument => argument.Parts[1])
            .FirstOrDefault() ?? "";

    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, SymbolTable symbols) =>
        Analyze(module, symbols, [module]);

    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl> allModules) =>
        Analyze(module, symbols, allModules, HandlingInHir(module, allModules),
            precomputedAnalysis: null, precomputedEmitContext: null);

    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl> allModules,
        IReadOnlyDictionary<SourceLocation, RejectionHandling>? handlingForms) =>
        Analyze(module, symbols, allModules, handlingForms, precomputedAnalysis: null, precomputedEmitContext: null);

    internal static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl> allModules,
        IReadOnlyDictionary<SourceLocation, RejectionHandling>? handlingForms,
        ModuleAnalysis? precomputedAnalysis,
        Naming.EmitContext? precomputedEmitContext) =>
        Analyze(module, symbols, allModules, match => RejectionSites.HandlingOf(match, handlingForms),
            precomputedAnalysis, precomputedEmitContext);

    /// <summary>The rejection handling of each <c>match</c> of <paramref name="module"/>, read from its Typed HIR,
    /// which is bound on the first match read.</summary>
    private static Func<MatchExpr, RejectionHandling?> HandlingInHir(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        var hir = new Lazy<Hir.BoundModule>(() => Hir.HirBinder.Bind(module, allModules));
        return match => match.Handling ?? hir.Value.HandlingOf(match);
    }

    internal static List<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl> allModules,
        Func<MatchExpr, RejectionHandling?> handlingOf,
        ModuleAnalysis? precomputedAnalysis,
        Naming.EmitContext? precomputedEmitContext)
    {
        var diagnostics = new List<Diagnostic>();

        var context = new Context(
            module, symbols, ModuleVisibility.BuildModuleLookup(allModules), diagnostics,
            precomputedEmitContext ?? Naming.EmitContext.Build(allModules))
        {
            HandlingOf = handlingOf,
        };

        var analysis = precomputedAnalysis ?? ModuleAnalysis.BuildWithoutCallReturnTypes(module, allModules);
        context.Analysis = analysis;
        RefuseBareBuiltInCalls(module, analysis, context);
        RefuseUnansweredQualifiedCalls(module, analysis, context);
        RefuseTwoReadingsInClaims(module, analysis, context);
        RefuseVariantAndWrapperMember(module, analysis, context);
        RefuseTwoExampleRoots(module, analysis, context);
        RefuseEnumHolders(module, analysis, context);

        context.PreciseValueScope = true;
        foreach (var root in Binding.ExpressionRootEnumerator.EmittedNonExecutableValueRoots(module))
        {
            var scope = Scope(root.Scope.Keys);
            scope.UnionWith(Binding.SubjectMemberBindings.FieldNames(root.PredicateSubject, analysis));
            Walk(root.Node, scope, context);
        }
        context.PreciseValueScope = false;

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

    private static void RefuseBareBuiltInCalls(
        ModuleDecl module,
        ModuleAnalysis analysis,
        Context context)
    {
        var roots = Binding.ExpressionRootEnumerator.EmittedRoots(module, analysis.BuiltOver)
            .Concat(Binding.ExpressionRootEnumerator.ClaimRoots(module));
        foreach (var root in roots)
        foreach (var site in HirReader.After.CollectEvaluated(
                     root,
                     analysis,
                     static node => node is CallExpr { Target: IdentifierExpr }))
        {
            var call = (CallExpr)site.Node;
            var target = (IdentifierExpr)call.Target;
            if (site.Binders.Contains(target.Name)
                || context.IsFunction(target.Name)
                || context.VariantNames.Contains(target.Name)
                || context.Analysis?.Facts.SymbolOf(target) is Binding.Symbol.Variant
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

    private static void RefuseUnansweredQualifiedCalls(
        ModuleDecl module, ModuleAnalysis analysis, Context context)
    {
        var builtInHeads = Binding.BuiltInHeadedQualifiedNames.Collect(module, analysis);
        var qualifiers = ImportBindings.ModuleQualifiers(module);
        var captured = new HashSet<(string, string)>(
            TransitionAnalyzer.CapturingParameters(module, analysis).Select(p => (p.Name, p.Type.Name)));
        foreach (var root in Binding.ExpressionRootEnumerator.EmittedRoots(module, analysis.BuiltOver))
        foreach (var site in HirReader.After.CollectEvaluated(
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

    private static void RefuseTwoReadingsInClaims(
        ModuleDecl module, ModuleAnalysis analysis, Context context)
    {
        foreach (var root in Binding.ExpressionRootEnumerator.ClaimValueRoots(module))
        foreach (var site in HirReader.After.CollectEvaluated(
                     root,
                     analysis,
                     static node => node is CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: 2 } }))
        {
            if (TwoReadings(site, analysis) is { } ambiguity)
                context.Diagnostics.Add(ambiguity);
        }
    }

    private static void RefuseVariantAndWrapperMember(
        ModuleDecl module, ModuleAnalysis analysis, Context context)
    {
        var reported = new HashSet<SourceLocation>();
        foreach (var root in Binding.ExpressionRootEnumerator.EmittedRoots(module, analysis.BuiltOver)
                     .Concat(Binding.ExpressionRootEnumerator.ClaimValueRoots(module)))
        foreach (var site in HirReader.After.CollectEvaluated(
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

    private static void RefuseTwoExampleRoots(
        ModuleDecl module, ModuleAnalysis analysis, Context context)
    {
        var reported = new HashSet<SourceLocation>();
        foreach (var root in Binding.ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        foreach (var site in HirReader.After.Collect(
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

    private static void RefuseEnumHolders(ModuleDecl module, ModuleAnalysis analysis, Context context)
    {
        var reported = new HashSet<SourceLocation>();
        var roots = Binding.ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver).ToList();
        foreach (var root in roots)
        foreach (var site in HirReader.After.Collect(root, analysis, static node => node is MatchExpr or TableExpr))
        {
            var cases = site.Node is MatchExpr match
                ? match.Arms.Select(arm => (arm.Pattern, Subject: analysis.Facts.TypeOf(match.Subject)))
                : ((TableExpr)site.Node).Rows.SelectMany(row => row.Patterns.Select((pattern, column) =>
                    (pattern, Subject: column < ((TableExpr)site.Node).InputVars.Count
                        ? analysis.Facts.TypeOf(((TableExpr)site.Node).InputVars[column])
                        : null)));
            foreach (var (pattern, subject) in cases)
            {
                var head = HirReader.CaseOf(pattern) is CallExpr call ? call.Target : HirReader.CaseOf(pattern);
                foreach (var (path, operand) in PatternPaths(pattern, operand: false))
                {
                    // A comparison's operand is a value: a value at the site heads it.
                    if (operand)
                    {
                        if (!site.Binders.Contains(path.Parts[0]))
                            RefuseEnumHolder(path, subject: null, inPattern: false, analysis, context, reported);
                        RefuseMemberACaseLacks(path, analysis.Facts.CaseMemberLackOf(path.Location), context, reported);
                        continue;
                    }
                    var slot = analysis.Facts.PatternSlotOf(path) ?? (ReferenceEquals(path, head) ? subject : null);
                    RefuseEnumHolder(path, slot, inPattern: true, analysis, context, reported);
                    if (analysis.Facts.SymbolOf(path) is not Binding.Symbol.Variant)
                        RefuseMemberACaseLacks(path, analysis.CaseMemberReadOf(path.Parts)?.Lacks, context, reported);
                }
            }
        }
        foreach (var root in roots)
        foreach (var site in HirReader.After.CollectEvaluated(
                     root, analysis, static node => node is QualifiedIdentifierExpr { Parts.Count: >= 3 }))
        {
            var path = (QualifiedIdentifierExpr)site.Node;
            if (!site.Binders.Contains(path.Parts[0]))
            {
                RefuseEnumHolder(path, subject: null, inPattern: false, analysis, context, reported);
                RefuseRejectionHolder(path, analysis, context, reported);
                // A value's member is the one the binder refused it for.
                RefuseMemberACaseLacks(path, analysis.Facts.CaseMemberLackOf(path.Location), context, reported);
            }
        }
    }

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

    private static void RefuseRejectionHolder(
        QualifiedIdentifierExpr path, ModuleAnalysis analysis, Context context, HashSet<SourceLocation> reported)
    {
        if (analysis.Facts.IsRejectionHead(path.Location)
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

    private static string CountWord(int count) => count switch
    {
        2 => "two",
        3 => "three",
        4 => "four",
        5 => "five",
        _ => count.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    private static string Series(List<string> items, string last) =>
        items.Count == 1
            ? items[0]
            : string.Join(", ", items.Take(items.Count - 1)) + last + items[items.Count - 1];

    private static IEnumerable<(QualifiedIdentifierExpr Path, bool Operand)> PatternPaths(AstNode node, bool operand)
    {
        var inOperand = operand || node is BinaryExpr;
        if (node is QualifiedIdentifierExpr qualified)
            yield return (qualified, inOperand);
        foreach (var child in AstWalk.Children(node))
        foreach (var path in PatternPaths(child, inOperand))
            yield return path;
    }

    private static IEnumerable<QualifiedIdentifierExpr> QualifiedNamesIn(AstNode node) =>
        (node is QualifiedIdentifierExpr qualified
                ? Enumerable.Repeat(qualified, 1)
                : Enumerable.Empty<QualifiedIdentifierExpr>())
            .Concat(AstWalk.Children(node).SelectMany(QualifiedNamesIn));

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
        Naming.EmitContext EmitContext)
    {
        public IReadOnlyDictionary<string, ReceiverResolution.ReceiverMember>? SelfMembers { get; set; }

        public Func<MatchExpr, RejectionHandling?> HandlingOf { get; init; } = static match => match.Handling;

        public HashSet<string> WithheldSelfMembers { get; set; } = new(StringComparer.Ordinal);

        public string SelfHostName { get; set; } = "";

        private HashSet<string>? _variantNames;
        private List<string>? _functionNames;
        private HashSet<string>? _qualifiedHeads;
        private HashSet<string>? _declarationHeads;
        private Dictionary<string, List<(string Alias, string? Module)>>? _hiddenBaseHeads;
        private HashSet<string>? _moduleHeads;

        public bool PreciseValueScope { get; set; }

        public IReadOnlyDictionary<string, List<(string Alias, string? Module)>> HiddenBaseHeads =>
            _hiddenBaseHeads ??= CollectHiddenBaseHeads(Symbols, ModuleLookup, Module.Name);

        public HashSet<string> ModuleHeads => _moduleHeads ??= new HashSet<string>(
            Module.Imports.SelectMany(ImportBindings.QualifiersOf).Select(q => q.Split('.')[0])
                .Append(Module.Name.Split('.')[0]),
            StringComparer.Ordinal);

        public ModuleAnalysis? Analysis { get; set; }

        public HashSet<string> OmittedClaimParameters { get; set; } = new(StringComparer.Ordinal);

        public ForallBlock? Claim { get; set; }

        public HashSet<string> VariantNames => _variantNames ??= CollectVariantNames(Symbols);

        public List<string> FunctionNames => _functionNames ??=
            Symbols.AllFunctions.Select(f => f.Name).Distinct(StringComparer.Ordinal).ToList();

        public bool IsFunction(string name) => Symbols.ResolveFunction(name) is not null;

        public bool IsTypeName(string name) =>
            Symbols.ResolveType(name, includeErrorTypes: true) is not null;

        public bool IsDefinedHead(string head) =>
            QualifiedHeads.Contains(head)
            || IsTypeName(head)
            || IsFunction(head)
            || VariantNames.Contains(head);

        public HashSet<string> QualifiedHeads =>
            PreciseValueScope
                ? _declarationHeads ??= CollectQualifiedHeads(Module, Symbols, ModuleLookup, includeValueBindings: false)
                : _qualifiedHeads ??= CollectQualifiedHeads(Module, Symbols, ModuleLookup, includeValueBindings: true);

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
            var heads = new HashSet<string>(StringComparer.Ordinal);

            if (includeValueBindings)
            {
                heads.UnionWith(["self", "it", "value", "state", "_"]);
                heads.UnionWith(Binding.BoundNames.OfModule(module, moduleLookup.Values));
            }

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
                HostTypeMapping.SpellType(type, context: null, head =>
                {
                    heads.Add(head);
                    return null;
                });

            foreach (var import in module.Imports)
                foreach (var qualifier in ImportBindings.QualifiersOf(import))
                    heads.Add(qualifier.Split('.')[0]);

            heads.Add(module.Name.Split('.')[0]);

            return heads;
        }

        private static HashSet<string> CollectVariantNames(SymbolTable symbols)
        {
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

        var hostMembers = ReceiverResolution.MembersResolvingOn(
            TypeRef.Simple(hostName, transitions.Location),
            hostTraits,
            fields,
            context.Symbols.AllFunctions.Select(f => f.Declaration).OfType<FunctionDecl>(),
            context.EmitContext);

        context.SelfMembers = null;
        foreach (var assignment in transitions.InitRecord ?? [])
        {
            if (transitions.TargetField is { } governed
                && assignment.Path is [var field] && field == governed
                && assignment.Value is IdentifierExpr or QualifiedIdentifierExpr)
                continue;
            Walk(assignment.Value, Scope([]), context);
        }

        var members = transitions.Entries
            .Select(entry => (Entry: entry, Names: entry.Params.Select(p => p.Name).Concat(transitions.Capabilities).ToList()))
            .Concat(transitions.Handles.SelectMany(group => group.Facts)
                .Select(fact => (Entry: fact, Names: fact.Binding is { } binding ? [binding] : new List<string>())));
        foreach (var (entry, names) in members)
        {
            // Every arrow position sees the host's fields and the names above.
            var scope = Scope(fieldScope);
            scope.UnionWith(names);

            Dictionary<string, ReceiverResolution.ReceiverMember>? selfMembers = null;
            var withheld = Scope([]);
            if (!scope.Contains("self"))
            {
                selfMembers = new Dictionary<string, ReceiverResolution.ReceiverMember>(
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

    private static void WalkTransitionTarget(AstNode target, HashSet<string> scope, Context context)
    {
        if (target is IdentifierExpr { Name: var name } && Capabilities.Declared.Contains(name) && !scope.Contains(name)
            || target is not (IdentifierExpr or QualifiedIdentifierExpr or ConstructExpr or CallExpr)
            || target is CallExpr { Target: not (IdentifierExpr or QualifiedIdentifierExpr) })
        {
            Walk(target, scope, context);
            return;
        }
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
                CheckQualifiedHead(qualified, scope, context, value: true);
                break;

            case CallExpr call:
                WalkCall(call, scope, context);
                break;

            case MemberAccessExpr { Object: IdentifierExpr { Name: "self" } } receiver
                when context.SelfMembers is { } members && !scope.Contains("self"):
                CheckSelfMember(receiver, ReceiverResolution.ReceiverMember.Field, scope, context);
                break;

            case MemberAccessExpr member:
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
                    var armScope = Scope(scope);
                    AddPayloadBindings(arm.Pattern, armScope);
                    AddRefusedCaseSpellings(arm.Pattern, armScope, context);
                    if (RejectionSites.ValueBinding(
                            context.HandlingOf(match), arm.Pattern) is { } value)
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
                CheckSelfMember(receiver, ReceiverResolution.ReceiverMember.Function, scope, context);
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

    private static void CheckSelfMember(
        MemberAccessExpr receiver,
        ReceiverResolution.ReceiverMember required,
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
        else if (resolved != ReceiverResolution.ReceiverMember.None)
        {
            message = required == ReceiverResolution.ReceiverMember.Function
                ? $"'{name}' is a field of '{host}', not a function"
                : $"'{name}' is a function of '{host}', not a value; call it";
        }
        else if (scope.Contains(name))
        {
            message = $"'{name}' is in scope here, but it is not a member of '{host}'; "
                + $"write '{name}' without the receiver";
        }
        else if (context.IsFunction(name))
        {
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

    internal static Diagnostic SuggestedRowBlank(SourceLocation location) => new(
        DiagnosticCodes.UndefinedSymbol,
        $"'{TrulicIdentifier.RowBlank}' is the blank of a suggested row: state the value this row expects",
        DiagnosticSeverity.Error, location)
    {
        Label = "the expected value is yours to state",
        Help = "write what the function should give for these inputs, or `rejects` and the error it should reject with; "
            + "`trulic compile fix` never reads it from the code",
    };

    private static void CheckValueReference(IdentifierExpr id, HashSet<string> scope, Context context)
    {
        if (string.Equals(id.Name, TrulicIdentifier.RowBlank, StringComparison.Ordinal))
        {
            context.Diagnostics.Add(SuggestedRowBlank(id.Location));
            return;
        }
        if (id.Name == "_" || scope.Contains(id.Name))
            return;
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

    private static void CheckQualifiedHeadsUnder(AstNode node, HashSet<string> scope, Context context)
    {
        if (node is QualifiedIdentifierExpr qualified)
            CheckQualifiedHead(qualified, scope, context);
        foreach (var child in AstWalk.Children(node))
            CheckQualifiedHeadsUnder(child, scope, context);
    }

    private static void CheckQualifiedHead(
        QualifiedIdentifierExpr qualified, HashSet<string> scope, Context context, bool value = false) =>
        CheckQualifiedHead(qualified.Parts, qualified.Location, qualified, scope, context, value);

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
        var hidden = context.HiddenBaseHeads.TryGetValue(head, out var aliases);
        var variant = context.Analysis?.Facts.SymbolOf(typed) as Binding.Symbol.Variant;
        if (!hidden && !construct && variant is null)
            return false;
        aliases ??= [];
        var bound = variant is not null
            ? context.Analysis!.ResolveBaseType(variant.Owner)?.Base.Identity as BoundTypeIdentity.Declared
            : null;
        var caseName = parts[^1];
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

    private static bool RefusePrivate(string name, SourceLocation at, Context context)
    {
        if (context.Symbols.PrivateDeclarationSpelled(name) is not { } hidden)
            return false;
        context.Diagnostics.Add(SymbolTable.PrivateReference(hidden, at));
        return true;
    }

    private static void CheckCallTarget(IdentifierExpr target, HashSet<string> scope, Context context)
    {
        if (scope.Contains(target.Name)
            || context.IsFunction(target.Name)
            || context.VariantNames.Contains(target.Name)
            || context.Analysis?.Facts.SymbolOf(target) is Binding.Symbol.Variant
            || context.IsTypeName(target.Name))
            return;
        if (RefuseOmittedClaimParameter(target.Name, target.Location, context))
            return;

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

    private static void CheckMemberCall(
        string memberName, SourceLocation location, SourceLocation nameAt, Context context,
        IReadOnlyList<AstNode> callArguments, bool onString = false)
    {
        var arguments = callArguments.Count > 0;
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

    private static void AddPayloadBindings(AstNode pattern, HashSet<string> scope)
    {
        foreach (var bound in HirReader.ArmBoundNames(pattern))
            scope.Add(bound);
    }

    private static void AddRefusedCaseSpellings(AstNode pattern, HashSet<string> scope, Context context)
    {
        switch (pattern)
        {
            case IdentifierExpr { Name: not "_" } id
                when !HirReader.IsValueName(id.Name)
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
