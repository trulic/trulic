using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Analysis.Binding;

namespace Trulic.Verification.Coverage;

internal sealed class CallSiteSecrets
{
    private readonly IReadOnlyList<ModuleDecl> _modules;
    private readonly IReadOnlyCollection<string> _redacting;
    private readonly DocTaggedFields _taggedFields;
    private readonly HashSet<string> _taggedReturns = new(StringComparer.Ordinal);

    private const string Tagged = "@tagged";

    public CallSiteSecrets(IReadOnlyList<ModuleDecl> modules, IReadOnlyCollection<string> redacting)
    {
        _modules = modules;
        _redacting = redacting;
        _taggedFields = DocTaggedFields.Of(modules, redacting);
        foreach (var module in modules)
            foreach (var fn in module.Declarations.OfType<FunctionDecl>())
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

    public HashSet<int> Declared(FunctionDecl? decl)
    {
        var positions = new HashSet<int>();
        if (decl is null) return positions;
        for (var i = 0; i < decl.Params.Count; i++)
            if (DocRedaction.ShouldRedact(decl.Params[i].Tags, _redacting))
                positions.Add(i);
        return positions;
    }

    private HashSet<int>? AtCallSites(FunctionDecl? caller, HashSet<int>? held, string callee)
    {
        var anyHeld = held is null || held.Count > 0;
        if (caller?.Body is null) return anyHeld ? null : [];
        var flow = new Flow(this);
        for (var i = 0; i < caller.Params.Count; i++)
            if (held is null || held.Contains(i))
                flow.Secret.Add(caller.Params[i].Name);
        foreach (var check in caller.Checks)
        {
            flow.Walk(check.Condition);
            flow.Walk(check.RejectsExpr);
        }
        flow.Walk(caller.Body);
        flow.Close();
        var name = callee[(callee.LastIndexOf('.') + 1)..];
        var positions = new HashSet<int>();
        var found = false;
        foreach (var call in flow.Calls)
        {
            IReadOnlyList<AstNode> arguments;
            switch (call.Target)
            {
                case IdentifierExpr id when id.Name == name:
                    arguments = call.Arguments;
                    break;
                case QualifiedIdentifierExpr q when q.Parts.Count > 0 && q.Parts[^1] == name:
                    arguments = call.Arguments;
                    break;
                case MemberAccessExpr member when member.MemberName == name:
                    // A receiver-style call: the receiver is the first argument.
                    arguments = [member.Object, .. call.Arguments];
                    break;
                default:
                    continue;
            }
            found = true;
            for (var k = 0; k < arguments.Count; k++)
                if (flow.ReadsSecret(arguments[k]))
                    positions.Add(k);
        }
        if (!found)
            return anyHeld || flow.ReadsTagged(caller.Body)
                || caller.Checks.Any(c => flow.ReadsTagged(c.Condition) || flow.ReadsTagged(c.RejectsExpr)) ? null : [];
        return positions;
    }

    private FunctionDecl? FunctionOf(string fqn)
    {
        var dot = fqn.LastIndexOf('.');
        if (dot < 0) return null;
        var module = _modules.FirstOrDefault(m => m.Name == fqn[..dot]);
        return module?.Declarations.OfType<FunctionDecl>().FirstOrDefault(f => f.Name == fqn[(dot + 1)..]);
    }

    private sealed class Flow(CallSiteSecrets owner)
    {
        private readonly Dictionary<string, HashSet<string>> _boundFrom = new(StringComparer.Ordinal);

        public HashSet<string> Secret { get; } = new(StringComparer.Ordinal);
        public List<CallExpr> Calls { get; } = [];

        public void Walk(AstNode node)
        {
            switch (node)
            {
                case LetStatement let:
                    Bind(let.Name, Reads(let.Value));
                    break;
                case MatchExpr match:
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
                case CallExpr call:
                {
                    Calls.Add(call);
                    var lambdas = call.Arguments.OfType<LambdaExpr>().ToList();
                    if (lambdas.Count > 0)
                    {
                        var over = Reads(call.Target);
                        foreach (var argument in call.Arguments)
                            if (argument is not LambdaExpr) over.UnionWith(Reads(argument));
                        foreach (var lambda in lambdas) Bind(lambda.Parameter, over);
                        Bind("it", over);
                    }
                    break;
                }
            }
            foreach (var child in AstWalk.Children(node)) Walk(child);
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

        public bool ReadsSecret(AstNode expression) => Reads(expression).Overlaps(Secret);

        public bool ReadsTagged(AstNode node) => Reads(node).Contains(Tagged);

        private HashSet<string> Reads(AstNode node)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            Visit(node);
            return names;

            void Visit(AstNode n)
            {
                switch (n)
                {
                    case IdentifierExpr id:
                        names.Add(id.Name);
                        break;
                    case ItExpr:
                        names.Add("it");
                        break;
                    case MemberAccessExpr member when owner._taggedFields.Contains(member.MemberName):
                        names.Add(Tagged);
                        break;
                    case CallExpr call when CalleeName(call.Target) is { } callee && owner._taggedReturns.Contains(callee):
                        names.Add(Tagged);
                        break;
                }
                foreach (var child in AstWalk.Children(n)) Visit(child);
            }
        }

        private static string? CalleeName(AstNode target) => target switch
        {
            IdentifierExpr id => id.Name,
            QualifiedIdentifierExpr q when q.Parts.Count > 0 => q.Parts[^1],
            MemberAccessExpr member => member.MemberName,
            _ => null,
        };

        private List<string> TaggedNames(AstNode pattern)
        {
            var names = new List<string>();
            Visit(pattern);
            return names;

            void Visit(AstNode n)
            {
                switch (n)
                {
                    case FieldAssignment { IsMapEntry: false, Path.Count: > 0 } field
                        when owner._taggedFields.Contains(field.Path[^1]):
                        names.AddRange(Names(field.Value));
                        return;
                    case CallExpr call when CalleeName(call.Target) is { } variant
                        && owner._taggedFields.PositionsOf(variant) is { } at:
                        for (var i = 0; i < call.Arguments.Count; i++)
                        {
                            if (at.Contains(i) && call.Arguments[i] is not FieldAssignment)
                                names.AddRange(Names(call.Arguments[i]));
                            else
                                Visit(call.Arguments[i]);
                        }
                        return;
                }
                foreach (var child in AstWalk.Children(n)) Visit(child);
            }
        }

        private static List<string> Names(AstNode pattern)
        {
            var names = new List<string>();
            Visit(pattern);
            return names;

            void Visit(AstNode n)
            {
                if (n is IdentifierExpr id) names.Add(id.Name);
                foreach (var child in AstWalk.Children(n)) Visit(child);
            }
        }
    }
}
