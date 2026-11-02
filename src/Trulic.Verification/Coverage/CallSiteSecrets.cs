using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Verification.Coverage;

/// <summary>
/// Which arguments of a row's recorded calls hold a redacting value, read
/// at each call's site (review B5): a caller quote on a doc page must not
/// show a value the caller's own page redacts, wherever the value went.
/// <para>A call's argument holds one when it is bound to a parameter of the
/// callee that carries <c>@Secret</c> or another <c>blocks</c> tag, or when
/// the argument's expression at the call site reads such a value: a
/// parameter of the calling function that holds one (it carries the tag, or
/// its own caller passed one), a local bound from such a value (a
/// <c>let</c>, a pattern binding of a match over it, a lambda's parameter
/// over it), a field that carries the tag, or the result of a call whose
/// return type carries it. The caller is the innermost recorded call whose
/// span of the row's path holds the call. Where the site cannot be read (no
/// call of the callee is written in the caller's body, or the caller has no
/// body), every argument holds one as soon as the caller holds any: the
/// rule fails closed.</para>
/// </summary>
internal sealed class CallSiteSecrets
{
    private readonly IReadOnlyList<ModuleDecl> _modules;
    private readonly IReadOnlyCollection<string> _redacting;
    private readonly HashSet<string> _taggedFields = new(StringComparer.Ordinal);
    private readonly HashSet<string> _taggedReturns = new(StringComparer.Ordinal);

    /// <summary>A name no identifier spells: an expression reads a tagged
    /// field or a tagged return.</summary>
    private const string Tagged = "@tagged";

    public CallSiteSecrets(IReadOnlyList<ModuleDecl> modules, IReadOnlyCollection<string> redacting)
    {
        _modules = modules;
        _redacting = redacting;
        foreach (var module in modules)
            foreach (var decl in module.Declarations)
            {
                switch (decl)
                {
                    case FunctionDecl fn when DocRedaction.ShouldRedact(fn.ReturnTags, redacting):
                        _taggedReturns.Add(fn.Name);
                        break;
                    case ShapeDecl shape:
                        AddFields(shape.Fields);
                        break;
                    case EntityDecl entity:
                        AddFields(entity.Fields);
                        break;
                    case UnionDecl union:
                        foreach (var variant in union.Variants) AddFields(variant.Fields);
                        break;
                }
            }
    }

    private void AddFields(IReadOnlyList<FieldDecl> fields)
    {
        foreach (var field in fields)
            if (DocRedaction.ShouldRedact(field.Tags, _redacting))
                _taggedFields.Add(field.Name);
    }

    /// <summary>For each of <paramref name="row"/>'s calls, in its order,
    /// the positions of its arguments that hold a redacting value; null when
    /// every position does.</summary>
    public IReadOnlyList<HashSet<int>?> Of(VerificationResult row)
    {
        var calls = row.Calls ?? [];
        var secret = new List<HashSet<int>?>(calls.Count);
        for (var j = 0; j < calls.Count; j++)
        {
            var declared = Declared(FunctionOf(calls[j].Function));
            var parent = -1;
            for (var i = j - 1; i >= 0 && parent < 0; i--)
                if (TrulicCoverage.Holds(calls[i], calls[j], strict: false))
                    parent = i;
            if (parent < 0)
            {
                // A call the row makes itself: its arguments are the row's
                // inputs, redacted by the callee's tags.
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

    /// <summary>The positions of <paramref name="decl"/>'s parameters that
    /// carry a redacting tag.</summary>
    public HashSet<int> Declared(FunctionDecl? decl)
    {
        var positions = new HashSet<int>();
        if (decl is null) return positions;
        for (var i = 0; i < decl.Params.Count; i++)
            if (DocRedaction.ShouldRedact(decl.Params[i].Tags, _redacting))
                positions.Add(i);
        return positions;
    }

    /// <summary>The argument positions of the calls of <paramref name="callee"/>
    /// written in <paramref name="caller"/>'s body that read a redacting value
    /// when the caller's parameters at <paramref name="held"/> hold one (null:
    /// all of them); null when the sites cannot be read and something is held.</summary>
    private HashSet<int>? AtCallSites(FunctionDecl? caller, HashSet<int>? held, string callee)
    {
        var anyHeld = held is null || held.Count > 0;
        if (caller?.Body is null) return anyHeld ? null : [];
        var flow = new Flow(this);
        for (var i = 0; i < caller.Params.Count; i++)
            if (held is null || held.Contains(i))
                flow.Secret.Add(caller.Params[i].Name);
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
        if (!found) return anyHeld || flow.ReadsTagged(caller.Body) ? null : [];
        return positions;
    }

    private FunctionDecl? FunctionOf(string fqn)
    {
        var dot = fqn.LastIndexOf('.');
        if (dot < 0) return null;
        var module = _modules.FirstOrDefault(m => m.Name == fqn[..dot]);
        return module?.Declarations.OfType<FunctionDecl>().FirstOrDefault(f => f.Name == fqn[(dot + 1)..]);
    }

    /// <summary>What each name of one body is bound from, and which names
    /// hold a redacting value. Names are read by spelling over the whole
    /// body, which only widens what is redacted.</summary>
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
                        foreach (var name in Names(arm.Pattern))
                            Bind(name, subject);
                    break;
                }
                case CallExpr call:
                {
                    Calls.Add(call);
                    var lambdas = call.Arguments.OfType<LambdaExpr>().ToList();
                    if (lambdas.Count > 0)
                    {
                        // A lambda's parameter runs over what the call reads:
                        // its receiver and its other arguments.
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

        /// <summary>Closes <see cref="Secret"/> over the bindings.</summary>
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

        /// <summary>The names <paramref name="node"/> reads, and
        /// <see cref="Tagged"/> when it reads a tagged field or return.</summary>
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
                    case CallExpr { Target: IdentifierExpr callee } when owner._taggedReturns.Contains(callee.Name):
                        names.Add(Tagged);
                        break;
                }
                foreach (var child in AstWalk.Children(n)) Visit(child);
            }
        }

        /// <summary>The names a pattern binds, read as every identifier in it.</summary>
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
