using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;

namespace Trulic.Verification.Coverage;

internal sealed class CallSiteSecrets
{
    private readonly IReadOnlyList<BoundModule> _modules;
    private readonly DocRedaction _redaction;
    private readonly HashSet<string> _taggedReturns = new(StringComparer.Ordinal);

    private const string Tagged = "@tagged";

    public CallSiteSecrets(IReadOnlyList<BoundModule> modules)
    {
        _modules = modules;
        _redaction = DocRedaction.ForBoundModules(modules);
        foreach (var module in modules)
            foreach (var fn in module.DeclarationsOf<BoundFunctionDecl>())
                if (Results.Contains(fn))
                    _taggedReturns.Add(fn.Name);
    }

    public bool ProtectedTrace(VerificationResult row) =>
        _redaction.Implementations.Count > 0 && (_redaction.Implementations.Contains(row.TargetFunction)
            || row.Calls?.Any(call => _redaction.Implementations.Contains(call.Function)) == true);

    internal bool ProtectsInputs(BoundModule module, BoundFunctionDecl rule) =>
        _redaction.ProtectsGeneratedInputs(module, rule);

    public TaintAnalyzer.ProtectedResults Results => _redaction.Results;

    public DocTaggedFields TaggedFields => _redaction.Fields;

    public IReadOnlyCollection<string> RedactingTagNames => _redaction.Tags;

    public IReadOnlyList<HashSet<int>?> Of(VerificationResult row, BoundVerifyRow? source)
    {
        var calls = row.Calls ?? [];
        var secret = new List<HashSet<int>?>(calls.Count);
        for (var j = 0; j < calls.Count; j++)
        {
            var function = FunctionOf(calls[j].Function, out _);
            if (row.FlowTrace is not null && _redaction.ProtectsFlows)
            {
                secret.Add(null);
                continue;
            }
            var declared = Declared(function);
            if (source is not null && function is not null && _redaction.CommandArguments(source, function) is { } fromCommand)
                declared.UnionWith(fromCommand);
            // The call that made this one, as the run recorded it (review B6).
            var parent = calls[j].Parent;
            if (parent < 0 || parent >= j)
            {
                if (source is not null && (calls[j].Function == row.TargetFunction || source.Query is not null && source.Query == function?.Name)
                    && Results.Arguments(function, source) is { } hidden)
                    declared.UnionWith(hidden);
                secret.Add(declared);
                continue;
            }
            var atSite = AtCallSites(calls[parent].Function, secret[parent], calls[j].Function);
            if (atSite is null)
            {
                secret.Add(null);
                continue;
            }
            atSite.UnionWith(declared);
            secret.Add(atSite);
        }
        return secret;
    }

    public HashSet<int> Declared(BoundFunctionDecl? decl)
    {
        var positions = new HashSet<int>();
        if (decl is null) return positions;
        for (var i = 0; i < decl.Parameters.Length; i++)
            if (DocRedaction.ShouldRedact(decl.Parameters[i].Tags, _redaction.Tags))
                positions.Add(i);
        return positions;
    }

    private HashSet<int>? AtCallSites(string callerName, HashSet<int>? held, string callee)
    {
        var anyHeld = held is null || held.Count > 0;
        var caller = FunctionOf(callerName, out var module);
        if (caller?.Body is null || module is null) return anyHeld ? null : [];
        var flow = new Flow(this, module, Results.HandledReads(caller));
        for (var i = 0; i < caller.Parameters.Length; i++)
            if (held is null || held.Contains(i))
                flow.Secret.Add(caller.Parameters[i].Name);
        foreach (var check in caller.Checks)
        {
            flow.Walk(check.Condition);
            flow.Walk(check.Rejects);
        }
        flow.Walk(caller.Body);
        flow.Close();
        var name = callee[(callee.LastIndexOf('.') + 1)..];
        var positions = new HashSet<int>();
        var found = false;
        foreach (var call in flow.Calls)
        {
            if (CallShape(call) is not { } shape || shape.Name != name)
                continue;
            found = true;
            for (var k = 0; k < shape.Arguments.Count; k++)
                if (flow.ReadsSecret(shape.Arguments[k]))
                    positions.Add(k);
        }
        if (!found)
            return anyHeld || flow.ReadsTagged(caller.Body)
                || caller.Checks.Any(c => flow.ReadsTagged(c.Condition) || flow.ReadsTagged(c.Rejects)) ? null : [];
        return positions;
    }

    private static (string Name, IReadOnlyList<BoundExpr> Arguments)? CallShape(BoundCall call)
    {
        var callee = HirBinder.Unwrap(call.Callee);
        if (call.Receiver is not null)
        {
            var name = call.Target?.Name ?? (callee is BoundMemberAccess m ? m.Member : null);
            return name is null ? null : (name, call.AllArguments);
        }
        return callee switch
        {
            BoundReference reference => (reference.Name, call.Arguments),
            BoundPath { Parts.Length: > 0 } path => (path.Parts[^1], call.Arguments),
            BoundMemberAccess member => (member.Member, [member.Object, .. call.Arguments]),
            _ => null,
        };
    }

    private BoundFunctionDecl? FunctionOf(string fqn, out BoundModule? module)
    {
        var dot = fqn.LastIndexOf('.');
        module = dot < 0 ? null : _modules.FirstOrDefault(m => m.Name == fqn[..dot]);
        return module?.Declaration<BoundFunctionDecl>(fqn[(dot + 1)..]);
    }

    private sealed class Flow(CallSiteSecrets owner, BoundModule module, Func<BoundExpr, BoundMemberAccess?, bool> handledRead)
    {
        private readonly Dictionary<string, HashSet<string>> _boundFrom = new(StringComparer.Ordinal);

        public HashSet<string> Secret { get; } = new(StringComparer.Ordinal);
        public List<BoundCall> Calls { get; } = [];

        public void Walk(BoundNode node)
        {
            if (node is BoundExpr expr)
                node = HirBinder.Unwrap(expr);
            switch (node)
            {
                case BoundLet let:
                    Bind(let.Name, Reads(let.Value));
                    break;
                case BoundMatch match:
                {
                    var subject = Reads(match.Subject);
                    foreach (var arm in match.Arms)
                    {
                        foreach (var name in Names(arm.Pattern))
                            Bind(name, subject);
                        foreach (var name in TaggedNames(arm.Pattern))
                            Bind(name, [Tagged]);
                    }
                    break;
                }
                case BoundCall call:
                {
                    Calls.Add(call);
                    var lambdas = call.Arguments.Select(HirBinder.Unwrap).OfType<BoundLambda>().ToList();
                    if (lambdas.Count > 0)
                    {
                        var over = Reads(call.Callee);
                        foreach (var argument in call.Arguments)
                            if (HirBinder.Unwrap(argument) is not BoundLambda) over.UnionWith(Reads(argument));
                        foreach (var lambda in lambdas)
                            foreach (var parameter in lambda.ParameterNames) Bind(parameter, over);
                        Bind("it", over);
                    }
                    break;
                }
            }
            foreach (var child in HirWalk.Children(node)) Walk(child);
        }

        private void Bind(string name, HashSet<string> from)
        {
            if (!_boundFrom.TryGetValue(name, out var set)) _boundFrom[name] = set = new(StringComparer.Ordinal);
            set.UnionWith(from);
        }

        public void Close()
        {
            Secret.Add(Tagged);
            bool grew;
            do
            {
                grew = false;
                foreach (var (name, from) in _boundFrom)
                    if (!Secret.Contains(name) && from.Overlaps(Secret))
                        grew = Secret.Add(name) || grew;
            }
            while (grew);
        }

        public bool ReadsSecret(BoundNode expression) => Reads(expression).Overlaps(Secret);

        public bool ReadsTagged(BoundNode node) => Reads(node).Contains(Tagged);

        private HashSet<string> Reads(BoundNode node)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            Visit(node);
            return names;

            void Visit(BoundNode n, BoundMemberAccess? memberRead = null)
            {
                if (n is BoundExpr expr)
                    n = HirBinder.Unwrap(expr);
                if (n is BoundExpr read && handledRead(read, memberRead))
                    names.Add(Tagged);
                switch (n)
                {
                    case BoundFieldReference field:
                        names.Add(field.Name);
                        if (field.WrittenWithSelf && owner.TaggedFields.Prints(field.Name))
                            names.Add(Tagged);
                        break;
                    case BoundConstReference { Symbol: BoundDeclarationSymbol constant } when owner.Results.Contains(constant):
                        names.Add(Tagged);
                        break;
                    case BoundPath { Parts.Length: > 0 } path:
                        names.Add(path.Parts[0]);
                        if (owner.TaggedFields.Protects(module, path)) names.Add(Tagged);
                        break;
                    case BoundReference reference:
                        names.Add(reference.Name);
                        break;
                    case BoundIt:
                        names.Add("it");
                        break;
                    case BoundMemberAccess member when owner.TaggedFields.Protects(module, member.Object.Type, member.Member):
                        names.Add(Tagged);
                        break;
                    case BoundCall call when CalleeName(call) is { } callee && owner._taggedReturns.Contains(callee):
                        names.Add(Tagged);
                        break;
                }
                foreach (var child in HirWalk.Children(n)) Visit(child, n as BoundMemberAccess);
            }
        }

        private static string? CalleeName(BoundCall call) =>
            call.Target?.Name ?? HirBinder.Unwrap(call.Callee) switch
            {
                BoundReference reference => reference.Name,
                BoundPath { Parts.Length: > 0 } path => path.Parts[^1],
                BoundMemberAccess member => member.Member,
                _ => null,
            };

        private List<string> TaggedNames(BoundPattern pattern)
        {
            var names = new List<string>();
            Visit(pattern);
            return names;

            void Visit(BoundNode n)
            {
                if (n is BoundExpr expr)
                    n = HirBinder.Unwrap(expr);
                switch (n)
                {
                    case BoundRecordPattern record:
                        foreach (var field in record.Fields)
                            if (owner.TaggedFields.ProtectsRead(module, record, field)) names.AddRange(Names(field.Pattern));
                            else Visit(field.Pattern);
                        return;
                    case BoundFieldInit { IsMapEntry: false, Path.Length: > 0 } field
                        when owner.TaggedFields.Prints(field.Path[^1]):
                        names.AddRange(Names(field.Value));
                        return;
                    case BoundVariantPattern variant
                        when owner._redaction.Fields.PositionsOf(variant.Variant) is { } at:
                        for (var i = 0; i < variant.Payload.Length; i++)
                        {
                            var isNamedField = variant.Payload[i] is BoundValuePattern vp
                                && HirBinder.Unwrap(vp.Value) is BoundFieldInit;
                            if (at.Contains(i) && !isNamedField)
                                names.AddRange(Names(variant.Payload[i]));
                            else
                                Visit(variant.Payload[i]);
                        }
                        return;
                }
                foreach (var child in HirWalk.Children(n)) Visit(child);
            }
        }

        private static List<string> Names(BoundNode pattern)
        {
            var names = new List<string>();
            foreach (var n in HirWalk.DescendantsAndSelf(pattern))
            {
                var current = n is BoundExpr expr ? HirBinder.Unwrap(expr) : n;
                if (current is BoundBinderPattern binder) names.Add(binder.Name);
                else if (current is BoundReference reference) names.Add(reference.Name);
            }
            return names;
        }
    }
}
