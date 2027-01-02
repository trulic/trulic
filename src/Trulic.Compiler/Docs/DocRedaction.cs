using System.Collections.Concurrent;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using ProtectedState = Trulic.Compiler.Analysis.TaintAnalyzer.ProtectedResults.ProtectedState;

namespace Trulic.Compiler.Docs;

internal sealed class DocRedaction
{
    public const string Placeholder = "[redacted]";

    public bool ProtectsFlows { get; }

    internal static DocRedaction ForBoundModules(IReadOnlyList<BoundModule> modules) =>
        modules.Count > 0 && modules[0].Analysis.OwnerSet is { } owner && owner.MatchesExactModules(modules)
            ? owner.GetOrAddDocRedaction(() => new DocRedaction(modules))
            : new DocRedaction(modules);

    public DocRedaction(IReadOnlyList<BoundModule> modules)
    {
        Tags = CollectRedactingTagNames(modules);
        Implementations = ProtectedImplementations(modules, Tags);
        ProtectsFlows = modules.Any(m => m.DeclarationsOf<BoundEntityDecl>().Any(e =>
            e.Transitions?.Verify.Any(v => v.Rows.Any(r => r.GivenCount.HasValue)) == true))
            && TransitionFacts.ProtectsFlow(modules.Select(m => m.Analysis.Module), Tags);
        Fields = DocTaggedFields.Of(modules, Tags);
        Results = new TaintAnalyzer.ProtectedResults(modules, Tags, protectedFields: !Fields.IsEmpty);
        if (Results.IsEmpty)
            return;
        foreach (var module in modules)
            foreach (var declaration in module.Declarations)
            {
                if (declaration is BoundFunctionDecl { Checks.Length: > 0 } function)
                {
                    var rows = function.Verify.SelectMany(v => v.Rows).Concat(function.Forall.SelectMany(f => f.Rows));
                    ProtectRejections(rows, function.Checks.Select(check => check.Rejects), Results.FlowOf(module, function.Parameters));
                }
                var block = declaration switch
                {
                    BoundRecordDecl record => record.Transitions,
                    BoundUnionDecl union => union.Transitions,
                    _ => null,
                };
                if (block is not null)
                    ProtectTransitions(module, block, declaration as BoundRecordDecl);
            }
    }

    public string Disclose(BoundModule module, BoundExpr value) =>
        Fields.Disclosed(module, value, call => DocRowDisclosure.ProtectedArguments(call, module, Tags)) ?? Placeholder;

    /// <summary><paramref name="row"/> as a page shows it. <paramref name="function"/> is the function the row
    /// calls, or null for a row of a type alias or a <c>transitions</c> block.</summary>
    public DisclosedRow Disclose(BoundModule module, BoundFunctionDecl? function, BoundVerifyRow row, bool transitionRows) =>
        DocRowDisclosure.Disclose(row, function, transitionRows, module, Tags, Fields, Results);

    /// <summary>The values of <paramref name="row"/>, a row of <paramref name="host"/>, that a page hides when it shows
    /// the row (<see cref="Disclose"/>). Text that quotes the row hides the same values.</summary>
    public HashSet<SyntaxNode>? HiddenIn(BoundModule module, BoundDecl host, BoundVerifyRow row) => Hidden(module, host, row).All;

    private (HashSet<SyntaxNode>? Tagged, HashSet<SyntaxNode>? Shown, HashSet<SyntaxNode>? All, bool NamesProtected) Hidden(
        BoundModule module, BoundDecl host, BoundVerifyRow row)
    {
        var function = row.ObservationIn(module) ?? host as BoundFunctionDecl;
        return DocRowDisclosure.Hidden(row, function,
            transitionRows: function is null && host is BoundRecordDecl or BoundUnionDecl, module, Tags, Fields, Results);
    }

    private readonly Dictionary<(SyntaxNode Row, SyntaxNode Function), HashSet<int>> _commandArguments = [];

    public IReadOnlyCollection<int>? CommandArguments(BoundVerifyRow row, BoundFunctionDecl function) =>
        _commandArguments.TryGetValue((row.Syntax, function.Syntax), out var positions) ? positions : null;

    private void ProtectTransitions(BoundModule module, BoundTransitions block, BoundRecordDecl? record)
    {
        if (block.InitRecord is { } init)
            foreach (var field in init)
                ProtectWrite(field);

        void ProtectWrite(BoundFieldInit field)
        {
            if (Fields.ProtectsWrite(module, field))
                Fields.HideValue(field.Value);
        }

        void ProtectArrow(BoundTransitionArrow arrow, HashSet<string> parameters)
        {
            foreach (var update in arrow.Updates)
                ProtectWrite(update);
            foreach (var value in arrow.Events)
                if (ReadsHidden(module, value, parameters))
                    Fields.HideValue(value);
            if (arrow.Guard is { } guard && ReadsHidden(module, guard, parameters))
                Fields.HideValue(guard);
            foreach (var check in arrow.Checks)
                if (ReadsHidden(module, check.Condition, parameters))
                    Fields.HideValue(check.Condition);
        }

        HashSet<string> Protected(IEnumerable<BoundParameter> parameters) =>
            new(parameters.Where(p => ShouldRedact(p.Tags, Tags)).Select(p => p.Name), StringComparer.Ordinal);

        foreach (var entry in block.Entries.Concat(block.Handles.SelectMany(group => group.Facts)))
        {
            var parameters = Protected(entry.Parameters);
            foreach (var arrow in entry.Arrows)
                ProtectArrow(arrow, parameters);
        }
        foreach (var lent in block.Lent)
        {
            var parameters = Protected(lent.BoundParameters);
            if (lent.Clauses is { } clauses)
                ProtectArrow(clauses, parameters);
        }

        var inputs = Results.FlowOf(module, []);
        ProtectedState? Seed(BoundVerifyRow row)
        {
            var seed = new WrittenResult(Fields.HideValue);
            if (row.IsFactSequence)
            {
                var from = TransitionFacts.FromStateOf(row);
                if (block.InitRecord is { } initial)
                    foreach (var field in initial)
                        if (from is null || field.Path.FirstOrDefault() != block.TargetField)
                            seed.AddWrite(field, inputs);
                if (from is not null)
                    seed.Add(from, inputs, block.TargetField);
            }
            else if (!block.CallsCreation(row)
                && row.Inputs.Length > 0 && HirBinder.Unwrap(row.Inputs[0].Value) is BoundCall { Arguments.Length: > 0 } call)
                seed.Add(call.Arguments[0], inputs);
            return seed.State;
        }

        var rows = block.Verify.SelectMany(v => v.Rows).Concat(block.Forall.SelectMany(f => f.Rows));
        ProtectedState? carried = null;
        foreach (var row in rows)
        {
            if (!row.ContinuesHistory)
                carried = Seed(row);
            if (carried is not null)
                Results.ProtectReceiver(row);
            if (row.Query is not null)
                continue;
            var output = new WrittenResult(value => Fields.HideResult(row, value));
            var called = block.IndexesCalledBy(row);
            if (called.Count > 0 && row.Inputs.Length > 0 && HirBinder.Unwrap(row.Inputs[0].Value) is BoundCall call)
                foreach (var index in called)
                    ProtectCommandRow(module, block, record, index, row, call, carried, output);
            else if (TransitionFacts.SequenceOf(row) is { } sequence)
            {
                var result = Results.FactResult(module, record, block, sequence, TransitionFacts.FromStateOf(row), carried, (arrow, flows) =>
                {
                    if (row.Expectation.Emits is { } events)
                        for (var start = 0; start < events.Length; start++)
                            ProtectEvents(row, arrow, flows, start);
                    ProtectCalls(module, row, arrow, flows);
                    ProtectRejections([row], arrow.Checks.Select(check => check.Rejects), flows);
                });
                output.Include(result.Fields, result.Whole);
            }
            output.Protect(row.Expectation);
            if (row.Expectation.Rejects is null)
                carried = output.State;
        }
    }

    private void ProtectCommandRow(
        BoundModule module, BoundTransitions block, BoundRecordDecl? record, int index, BoundVerifyRow row, BoundCall call,
        ProtectedState? carried, WrittenResult output)
    {
        var parameters = block.Decorating ? block.Lent[index].BoundParameters : block.Entries[index].Parameters;
        var creation = !block.Decorating && block.Entries[index].IsCreation;
        var arrows = block.Decorating
            ? block.Lent[index].Clauses is { } clauses ? [clauses] : []
            : block.Entries[index].Arrows;
        var offset = creation ? 0 : -1;
        var arguments = new Dictionary<string, BoundExpr>(StringComparer.Ordinal);
        for (var i = 0; i < call.Arguments.Length; i++)
        {
            if (DocRowDisclosure.ParameterAt(call, i, parameters, offset) is not { } parameter)
                continue;
            var value = HirBinder.Unwrap(call.Arguments[i]) is BoundFieldInit named ? named.Value : call.Arguments[i];
            arguments[parameter.Name] = value;
            if (ShouldRedact(parameter.Tags, Tags))
                Fields.HideValue(value);
        }
        if (!block.Decorating && block.Entries[index].OtherwiseRejects is { } otherwise)
            ProtectRejections([row], [otherwise], Results.FlowOf(module, parameters, record, arguments, carried));
        var offsets = new HashSet<int>();
        if (block.Decorating && block.Lent[index].UnionEmits && record is not null
            && module.GovernedUnion(record)?.Transitions is { } union)
            foreach (var inherited in union.Entries[block.Lent[index].LentFrom].Arrows)
            {
                ProtectEvents(row, inherited, Results.FlowOf(module, parameters, record, arguments, carried, inherited), 0);
                offsets.Add(inherited.Events.Length);
            }
        if (arrows.Length == 0 && carried is not null)
            output.Include(carried.Fields, carried.Whole);
        foreach (var arrow in arrows)
        {
            output.Retain(carried, arrow, block.TargetField);
            var flows = Results.FlowOf(module, parameters, record, arguments, carried, arrow);
            ProtectRejections([row], arrow.Checks.Select(check => check.Rejects), flows);
            foreach (var start in offsets.DefaultIfEmpty())
                ProtectEvents(row, arrow, flows, start);
            foreach (var update in arrow.Updates)
                output.AddWrite(update, flows);
            if (arrow.Target is { } target)
                output.Add(target, flows, block.TargetField);
            ProtectCalls(module, row, arrow, flows);
        }
    }

    private void ProtectEvents(BoundVerifyRow row, BoundTransitionArrow arrow, Func<BoundExpr, bool> flows, int start)
    {
        foreach (var value in arrow.Events)
        {
            var payload = new WrittenResult(Fields.HideValue);
            payload.Add(value, flows);
            payload.Protect(value);
            if (row.Expectation.Emits is { } expected && start < expected.Length)
                payload.Protect(expected[start]);
            start++;
        }
    }

    private void ProtectCalls(BoundModule module, BoundVerifyRow row, BoundTransitionArrow arrow, Func<BoundExpr, bool> flows)
    {
        foreach (var site in HirWalk.DescendantsAndSelf(arrow).OfType<BoundCall>())
        {
            if (DocRowDisclosure.CalledFunction(site, module) is not { } function)
                continue;
            var arguments = site.AllArguments;
            for (var i = 0; i < arguments.Length; i++)
            {
                if (!flows(arguments[i])) continue;
                var key = (row.Syntax, function.Syntax);
                if (!_commandArguments.TryGetValue(key, out var positions))
                    _commandArguments[key] = positions = [];
                positions.Add(i);
            }
        }
    }

    private void ProtectRejections(IEnumerable<BoundVerifyRow> rows, IEnumerable<BoundExpr> rejections, Func<BoundExpr, bool> flows)
    {
        foreach (var group in rejections.GroupBy(TransitionGraph.ResolveVariantName))
        {
            var result = new WrittenResult(Fields.HideValue);
            foreach (var rejection in group)
                result.Add(rejection, flows);
            foreach (var row in rows)
                if (row.Expectation.Rejects is { } expected && TransitionGraph.ResolveVariantName(expected) == group.Key)
                    result.Protect(expected);
        }
    }

    private sealed class WrittenResult(Action<BoundExpr> hide)
    {
        private readonly HashSet<string> _names = new(StringComparer.Ordinal);
        private bool _whole;

        public void Retain(ProtectedState? input, BoundTransitionArrow arrow, string? governed)
        {
            if (input is null || arrow.Target is not null && governed is null)
                return;
            _whole |= input.Whole;
            foreach (var name in input.Fields)
            {
                if (arrow.Target is not null && name == governed)
                    continue;
                if (!arrow.Updates.Any(update => update.Path is [var field] && field == name))
                    _names.Add(name);
            }
        }

        public ProtectedState? State => _whole || _names.Count > 0 ? new(_names, _whole) : null;

        public void Include(HashSet<string> fields, bool all)
        {
            _names.UnionWith(fields);
            _whole |= all;
        }

        public void AddWrite(BoundFieldInit field, Func<BoundExpr, bool> flows)
        {
            if (field.Path.Length > 0 && flows(field.Value))
                _names.Add(field.Path[0]);
        }

        public void Add(BoundExpr value, Func<BoundExpr, bool> flows, string? governed = null)
        {
            if (governed is not null)
            {
                if (flows(value))
                    _names.Add(governed);
            }
            else if (HirBinder.Unwrap(value) is BoundRecord record)
            {
                foreach (var field in record.Fields)
                    AddWrite(field, flows);
            }
            else
                _whole |= flows(value);
        }

        private void ProtectField(BoundFieldInit field)
        {
            if (_whole || field.Path.Length > 0 && _names.Contains(field.Path[0]))
                hide(field.Value);
        }

        public void Protect(BoundExpr value)
        {
            if (!_whole && _names.Count == 0)
                return;
            switch (HirBinder.Unwrap(value))
            {
                case BoundRecord record:
                    foreach (var field in record.Fields)
                        ProtectField(field);
                    foreach (var item in record.Items)
                        ProtectItem(item);
                    break;
                case BoundCall { Target: BoundVariantSymbol } call:
                    foreach (var argument in call.Arguments)
                        hide(argument);
                    break;
                default:
                    hide(value);
                    break;
            }
        }

        public void Protect(BoundExpectation expected)
        {
            if (!_whole && _names.Count == 0)
                return;
            if (expected.Equality is { } value)
                Protect(value);
            if (expected.Law is { } law)
                hide(law);
            foreach (var item in expected.PatternItems ?? [])
            {
                if (item.Field is { } field)
                    ProtectField(field);
                else if (item.Predicate is { } predicate)
                    hide(predicate);
            }
        }

        /// <summary>Hides a payload item that tests a protected field. An item that names no field may read any of
        /// them.</summary>
        private void ProtectItem(BoundExpectationItem item)
        {
            if (item.Field is { } field)
                ProtectField(field);
            else if (item.Predicate is { } predicate
                && (_whole || item.WrittenSyntax?.Path is not [var head, ..] || _names.Contains(head)))
                hide(predicate);
        }
    }

    public bool HasProtectedImplementation(BoundModule module) =>
        Implementations.Count > 0 && module.DeclarationsOf<BoundFunctionDecl>().Any(f => Implementations.Contains(module.Name + "." + f.Name));

    public HashSet<string> Implementations { get; }

    internal static HashSet<string> ProtectedImplementations(IReadOnlyList<BoundModule> modules,
        IReadOnlyCollection<string>? tags = null)
    {
        tags ??= CollectRedactingTagNames(modules);
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in modules)
            foreach (var function in module.DeclarationsOf<BoundFunctionDecl>())
                if (ShouldRedact(function.Tags, tags) || function.Tags.Any(tag => module.ResolveTag(tag.Name) is null))
                    targets.Add(module.Name + "." + function.Name);
        return targets;
    }
    public HashSet<string> Tags { get; }
    public DocTaggedFields Fields { get; }
    public TaintAnalyzer.ProtectedResults Results { get; }

    public bool HidesCondition(BoundModule module, BoundFunctionDecl? function, BoundCheck check)
    {
        if (Results.IsEmpty)
            return false;
        var parameters = function is null ? [] : DocRowDisclosure.RedactingParameters(function, Tags);
        return ReadsHidden(module, check.Condition, parameters);
    }

    /// <summary>Whether a page hides the filter of <paramref name="claim"/>, a claim of <paramref name="host"/>. A number
    /// that the filter compares with a protected value states that value. So does a number that the filter gives an input
    /// when a row expects the protected value from that input.</summary>
    public bool HidesFilter(BoundModule module, BoundDecl host, BoundForall claim) =>
        !Results.IsEmpty && claim.Where is { } filter
        && (ReadsHidden(module, filter, DocRowDisclosure.ProtectedBinders(
                claim, host as BoundFunctionDecl, transitionRows: host is not BoundFunctionDecl, module, Tags, Fields))
            || claim.Rows.Any(row => Hidden(module, host, row).NamesProtected));

    /// <summary>What <paramref name="given"/>, a field of a named example, takes, as a page shows it. Null when the page
    /// hides the whole value.</summary>
    public string? Disclose(BoundModule module, BoundFieldInit given) =>
        Fields.ProtectsWrite(module, given) ? null
            : Fields.Disclosed(module, given.Value, call => DocRowDisclosure.ProtectedArguments(call, module, Tags), BesideProtected(module, given.Value));

    private IEnumerable<BoundExpr> BesideProtected(BoundModule module, BoundExpr value) =>
        Results.IsEmpty ? [] : DocRowDisclosure.BesideProtected(value, part => ReadsHidden(module, part, []));

    private bool ReadsHidden(BoundModule module, BoundNode expression, HashSet<string> parameters) =>
        Results.AnyRead(module, expression, node =>
            DocRowDisclosure.ReadsHiddenAt(node, parameters, Results, module, Fields)
            || node is BoundFieldReference field && Fields.Protects(module, field));

    /// <summary>Whether <paramref name="code"/> holds or reads a protected value.</summary>
    public bool ProtectsCode(BoundModule module, BoundNode code) =>
        ReadsHidden(module, code, []) || HiddenExpressions(module, code) is { Count: > 0 };

    public HashSet<SyntaxNode>? HiddenExpressions(BoundModule module, BoundNode root)
    {
        var hidden = Fields.CollectRedacted(module, root, call => DocRowDisclosure.ProtectedArguments(call, module, Tags));
        if (hidden is not null) HideCalculations(module, hidden);
        return hidden;
    }

    public static void HideCalculations(BoundModule module, HashSet<SyntaxNode> hidden)
    {
        // A protected argument or field can name a calculation. Follow the binding back to its value.
        var pending = new Stack<SyntaxNode>(hidden);
        while (pending.Count > 0)
        {
            if (module.Node(pending.Pop()) is not { } expression) continue;
            foreach (var read in HirWalk.DescendantsAndSelf(expression))
            {
                var symbol = read is BoundPath path ? path.Head : BoundModule.SymbolOf(read);
                if (symbol is BoundLocalSymbol local && module.Node(local.Declaration) is BoundLet step && hidden.Add(step.Value.Syntax))
                    pending.Push(step.Value.Syntax);
            }
        }
    }

    public HashSet<SyntaxNode>? HiddenValues(BoundModule module, BoundDecl declaration)
    {
        var hidden = ProtectedValues(module, declaration);
        if (declaration is BoundRecordDecl record)
            foreach (var part in record.Examples.SelectMany(example => example.Fields).SelectMany(given => BesideProtected(module, given.Value)))
                (hidden ??= []).Add(part.Syntax);
        return hidden;
    }

    private HashSet<SyntaxNode>? ProtectedValues(BoundModule module, BoundDecl declaration)
    {
        if (Results.IsEmpty)
            return null;
        var hidden = HiddenExpressions(module, declaration);
        if (declaration is BoundConstDecl constant && HidesDefinition(module, constant))
            (hidden ??= []).Add(constant.Value.Syntax);
        foreach (var check in HirWalk.DescendantsAndSelf(declaration).OfType<BoundCheck>())
            if (HidesCondition(module, declaration as BoundFunctionDecl, check))
                (hidden ??= []).Add(check.Condition.Syntax);
        return hidden;
    }

    /// <summary>The parts of the rule of <paramref name="declaration"/> that a page hides (<see cref="RuleDisclosure"/>),
    /// with its <see cref="HiddenValues"/>. Without <paramref name="results"/>, a tag of the return alone hides nothing.</summary>
    public HashSet<SyntaxNode>? HiddenInRule(BoundModule module, BoundDecl declaration, bool results = true)
    {
        var hidden = HiddenValues(module, declaration);
        if (Results.IsEmpty || declaration is not BoundFunctionDecl { Body: not null } function
            || new RuleDisclosure(this, module, function).HideParts(results) is not { } parts)
            return hidden;
        if (hidden is null) return parts;
        hidden.UnionWith(parts);
        return hidden;
    }

    /// <summary>Whether a page hides the whole definition of <paramref name="constant"/>: a read of it discloses a
    /// protected value (<see cref="TaintAnalyzer.ProtectedResults.Contains(BoundDeclarationSymbol)"/>).</summary>
    public bool HidesDefinition(BoundModule module, BoundConstDecl constant) =>
        Results.Contains(new BoundDeclarationSymbol(module.Name, constant.Name));

    private readonly ConcurrentDictionary<SyntaxNode, bool> _protectsEvidence = new(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);

    /// <summary>Whether a protected value can be read from the evidence of <paramref name="declaration"/>: its
    /// inputs, rows and results. A branch that reads a protected value decides which inputs reach an outcome, so an
    /// input that reaches it states the value.</summary>
    public bool ProtectsEvidence(BoundModule module, BoundDecl declaration)
    {
        if (Results.IsEmpty)
            return Protects(declaration);
        if (_protectsEvidence.TryGetValue(declaration.Syntax, out var known))
            return known;
        var result = Protects(declaration) || ProtectedValues(module, declaration) is not null || Decides(module, declaration);
        _protectsEvidence.TryAdd(declaration.Syntax, result);
        return result;
    }

    /// <summary>Whether a business decision about <paramref name="declaration"/> is restricted.</summary>
    public bool Restricts(BoundModule module, BoundDecl declaration) =>
        ProtectsEvidence(module, declaration) || Implementations.Contains(module.Name + "." + declaration.Name)
        || (declaration.Syntax.Tree.Text.IndexOf('@') >= 0
            && declaration.Syntax.DescendantNodesAndSelf().Any(HasProtectedTag));

    public bool HasProtectedTag(SyntaxNode node) => node.ChildNodes(SyntaxKind.TagApplication).Any(n =>
        n.ChildToken(TokenKind.TypeIdentifier) is { } tag && Tags.Contains(TagBindings.Site(n, tag.Value)));

    private readonly ConcurrentDictionary<SyntaxNode, bool> _protectedInputs = new(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);

    // A generated input can reveal a threshold from a callee or a type check, even for an unused comparison.
    public bool ProtectsGeneratedInputs(BoundModule module, BoundDecl declaration)
    {
        if (Implementations.Count == 0 && Results.IsEmpty) return false;
        if (_protectedInputs.TryGetValue(declaration.Syntax, out var known)) return known;
        var seen = new HashSet<SyntaxNode>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        var result = Visit(module, declaration);
        _protectedInputs.TryAdd(declaration.Syntax, result);
        return result;

        bool Visit(BoundModule owner, BoundDecl rule)
        {
            if (!seen.Add(rule.Syntax)) return false;
            if (_protectedInputs.TryGetValue(rule.Syntax, out var cached)) return cached;
            if (rule is BoundFunctionDecl && (Implementations.Contains(owner.Name + "." + rule.Name)
                || ProtectsEvidence(owner, rule))) return true;
            // A shape that decorates a union runs the guards and the checks of the union's transitions.
            if (rule is BoundRecordDecl { Transitions.TargetField: { } state } record
                && record.Fields.FirstOrDefault(field => field.Name == state)?.Type.Type is { } governed
                && owner.Analysis.DeclarationOf(governed) is { } union
                && owner.Declaring(union.Module) is var source && source.Node(union.Declaration) is BoundDecl machine
                && Visit(source, machine)) return true;
            return Reads(owner, rule);
        }

        bool Reads(BoundModule owner, BoundNode root)
        {
            foreach (var node in HirWalk.DescendantsAndSelf(root))
            {
                if (BoundModule.TypeOf(node) is { } type && Input(owner, type)) return true;
                if (node is BoundCheck check && HidesCondition(owner, null, check)) return true;
                // A constant used only as a rejection payload does not select the input.
                if (node is BoundBinary { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" } comparison
                    && ReadsHidden(owner, comparison, [])) return true;
                if (node is BoundCall call && Callee(owner, call) is var (other, callee) && Visit(other, callee))
                    return true;
            }
            return false;
        }

        bool Input(BoundModule owner, BoundType type)
        {
            foreach (var argument in type.TypeArguments)
                if (Input(owner, argument)) return true;
            if (owner.Analysis.DeclarationOf(type) is not { } found) return false;
            var source = owner.Declaring(found.Module);
            if (source.Node(found.Declaration) is not BoundDecl item || !seen.Add(item.Syntax)) return false;
            // Only construction and validation affect the value. The type's own examples and claims run separately.
            return HirWalk.Children(item).Any(child => child is BoundCheck or BoundTypeRef or BoundField or BoundVariant
                && Reads(source, child));
        }
    }

    private readonly ConcurrentDictionary<SyntaxNode, bool> _decides = new(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);

    /// <summary>Whether a protected value decides an outcome of <paramref name="declaration"/>: a decision reads it,
    /// directly or through a <c>let</c>, or the declaration calls a function that a protected value decides. The
    /// result of such a call depends on the value through control flow, which the taint analysis does not follow.</summary>
    private bool Decides(BoundModule module, BoundDecl declaration) =>
        Decides(module, declaration, visiting: null);

    private bool Decides(BoundModule module, BoundDecl declaration, HashSet<SyntaxNode>? visiting)
    {
        if (_decides.TryGetValue(declaration.Syntax, out var known))
            return known;
        // TRULIC2038 rejects a call cycle; this entry ends the walk on a module that still has one.
        visiting ??= new HashSet<SyntaxNode>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
        if (!visiting.Add(declaration.Syntax))
            return false;
        try
        {
            var parameters = declaration is BoundFunctionDecl function ? DocRowDisclosure.RedactingParameters(function, Tags) : [];
            var nodes = HirWalk.DescendantsAndSelf(declaration).ToList();
            var locals = new HashSet<SyntaxNode>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
            var handled = declaration is BoundFunctionDecl rule && nodes.Any(node => node is BoundMatch { Handled: not null } or BoundMatch { IsFold: true })
                ? Results.HandledReads(rule) : null;
            bool ReadsLocal(BoundNode node, BoundMemberAccess? member = null)
            {
                if (node is BoundReference { Symbol: BoundLocalSymbol local } && locals.Contains(local.Declaration.Node))
                    return true;
                if (node is BoundExpr read && handled?.Invoke(read, member) == true)
                    return true;
                foreach (var child in HirWalk.Children(node))
                    if (ReadsLocal(child, node as BoundMemberAccess)) return true;
                return false;
            }
            bool Reads(BoundNode node) => ReadsHidden(module, node, parameters)
                || (locals.Count > 0 || handled is not null) && ReadsLocal(node);
            foreach (var local in nodes.OfType<BoundLet>())
                if (Reads(local.Value))
                    locals.Add(local.Syntax);
            var result = nodes.SelectMany(Decisions).Any(Reads)
                || nodes.OfType<BoundCall>().Any(call => Callee(module, call) is var (owner, callee) && Decides(owner, callee, visiting));
            _decides.TryAdd(declaration.Syntax, result);
            return result;
        }
        finally
        {
            visiting.Remove(declaration.Syntax);
        }
    }

    public bool CallsProtectedDecision(BoundModule module, BoundExpr value)
    {
        if (Results.IsEmpty) return false;
        var inputs = new HashSet<SyntaxNode> { value.Syntax };
        HideCalculations(module, inputs);
        return inputs.Select(syntax => module.Node(syntax)).OfType<BoundNode>()
            .SelectMany(HirWalk.DescendantsAndSelf).OfType<BoundCall>()
            .Any(call => Callee(module, call) is var (owner, callee) && Decides(owner, callee));
    }

    private static (BoundModule Owner, BoundFunctionDecl Function)? Callee(BoundModule module, BoundCall call) =>
        call.Target is BoundDeclarationSymbol symbol && module.Analysis.FunctionIn(symbol.Module, symbol.Name) is { } declared
            && module.Declaring(declared.Module) is var owner && owner.Declaration<BoundFunctionDecl>(declared.Name) is { } function
            ? (owner, function)
            : null;

    private static IEnumerable<BoundNode> Decisions(BoundNode node) => node switch
    {
        BoundCheck check => [check.Condition],
        BoundIf statement => [statement.Condition],
        BoundConditional expression => [expression.Condition],
        BoundMatch match => [match.Subject],
        BoundMatchArm arm => arm.Guard is null ? [arm.Pattern] : [arm.Pattern, arm.Guard],
        BoundTable table => [.. table.Inputs, .. table.Rows.SelectMany(row => row.Patterns)],
        _ => [],
    };

    public bool Protects(BoundDecl declaration) => declaration switch
    {
        BoundFunctionDecl function => Results.Contains(function)
            || function.Parameters.Any(parameter => ShouldRedact(parameter.Tags, Tags)),
        BoundRecordDecl record => record.ProtectedFields().Any(field => ShouldRedact(field.Tags, Tags)),
        _ => false,
    };

    private static HashSet<string> CollectRedactingTagNames(IEnumerable<BoundModule> modules) =>
        TagBindings.RedactingSites(modules.Select(module => module.Syntax));

    public static bool ShouldRedact(IEnumerable<BoundTag> tags, IReadOnlyCollection<string> redactingTagNames) =>
        tags.Any(tag => redactingTagNames.Contains(tag.Site));
}
