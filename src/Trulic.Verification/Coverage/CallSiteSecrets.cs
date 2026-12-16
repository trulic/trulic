using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;

namespace Trulic.Verification.Coverage;

internal sealed class CallSiteSecrets
{
    private readonly IReadOnlyList<BoundModule> _modules;
    private readonly IReadOnlyCollection<string> _redacting;
    private readonly DocTaggedFields _taggedFields;
    private readonly HashSet<string> _taggedReturns = new(StringComparer.Ordinal);

    private const string Tagged = "@tagged";

    public CallSiteSecrets(IReadOnlyList<BoundModule> modules, IReadOnlyCollection<string> redacting)
    {
        _modules = modules;
        _redacting = redacting;
        _taggedFields = DocTaggedFields.Of(modules, redacting);
        foreach (var module in modules)
            foreach (var fn in module.DeclarationsOf<BoundFunctionDecl>())
                if (DocRedaction.ShouldRedact(fn.ReturnTags, redacting))
                    _taggedReturns.Add(fn.Name);
    }

    public DocTaggedFields TaggedFields => _taggedFields;

    public IReadOnlyCollection<string> RedactingTagNames => _redacting;

    public IReadOnlyList<HashSet<int>?> Of(VerificationResult row)
    {
        var calls = row.Calls ?? [];
        var secret = new List<HashSet<int>?>(calls.Count);
        for (var j = 0; j < calls.Count; j++)
        {
            var declared = Declared(FunctionOf(calls[j].Function));
            // The call that made this one, as the run recorded it (review B6).
            var parent = calls[j].Parent;
            if (parent < 0 || parent >= j)
            {
                secret.Add(declared);
                continue;
            }
            var atSite = AtCallSites(FunctionOf(calls[parent].Function), secret[parent], calls[j].Function);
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
            if (DocRedaction.ShouldRedact(decl.Parameters[i].Tags, _redacting))
                positions.Add(i);
        return positions;
    }

    private HashSet<int>? AtCallSites(BoundFunctionDecl? caller, HashSet<int>? held, string callee)
    {
        var anyHeld = held is null || held.Count > 0;
        if (caller?.Body is null) return anyHeld ? null : [];
        var flow = new Flow(this);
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

    private BoundFunctionDecl? FunctionOf(string fqn)
    {
        var dot = fqn.LastIndexOf('.');
        if (dot < 0) return null;
        var module = _modules.FirstOrDefault(m => m.Name == fqn[..dot]);
        return module?.Declaration<BoundFunctionDecl>(fqn[(dot + 1)..]);
    }

    private sealed class Flow(CallSiteSecrets owner)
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

            void Visit(BoundNode n)
            {
                if (n is BoundExpr expr)
                    n = HirBinder.Unwrap(expr);
                switch (n)
                {
                    case BoundFieldReference field:
                        names.Add(field.Name);
                        if (field.WrittenWithSelf && owner._taggedFields.Contains(field.Name))
                            names.Add(Tagged);
                        break;
                    case BoundReference reference:
                        names.Add(reference.Name);
                        break;
                    case BoundIt:
                        names.Add("it");
                        break;
                    case BoundMemberAccess member when owner._taggedFields.Contains(member.Member):
                        names.Add(Tagged);
                        break;
                    case BoundCall call when CalleeName(call) is { } callee && owner._taggedReturns.Contains(callee):
                        names.Add(Tagged);
                        break;
                }
                foreach (var child in HirWalk.Children(n)) Visit(child);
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
                    case BoundRecordPatternField { Path.Length: > 0 } field
                        when owner._taggedFields.Contains(field.Path[^1]):
                        names.AddRange(Names(field.Pattern));
                        return;
                    case BoundFieldInit { IsMapEntry: false, Path.Length: > 0 } field
                        when owner._taggedFields.Contains(field.Path[^1]):
                        names.AddRange(Names(field.Value));
                        return;
                    case BoundVariantPattern variant
                        when owner._taggedFields.PositionsOf(variant.Variant) is { } at:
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
