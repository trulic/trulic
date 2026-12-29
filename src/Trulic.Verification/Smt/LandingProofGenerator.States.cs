using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Verification.Smt.Ir;
using Z3Exception = Microsoft.Z3.Z3Exception;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Chain = Trulic.Verification.Smt.TransitionChainGenerator.Chain;

namespace Trulic.Verification.Smt;

internal static partial class LandingProofGenerator
{
    private static bool HoldsCode(BoundTransitionArrow arrow, SyntaxNode code)
    {
        bool Is(BoundNode? node) => node is not null && ReferenceEquals(node.Syntax, code);
        return Is(arrow.Guard) || Is(arrow.Target)
            || arrow.Checks.Any(check => Is(check.Condition) || Is(check.Rejects))
            || arrow.Updates.Any(update => Is(update.Value))
            || arrow.Events.Any(Is);
    }

    private sealed partial class RootProof
    {
        private sealed record Host(
            BoundDecl Declaration, Expr Self, IReadOnlyList<BoolExpr> Facts, Dictionary<string, Expr> Fields,
            IReadOnlyList<(BoundCheck Check, string Why)> Unread);

        private Host? _host;
        private bool _hostRead;
        private IReadOnlyList<(Chain Chain, BoundTransitionArrow? Arrow)>? _reached;
        private readonly Dictionary<(BoundTransitionEntry Entry, string Name), (Expr Term, List<BoolExpr> Facts)?> _chainInputs = new();

        /// <summary>The value whose transitions hold the code of this root; null when the code is of no transition.</summary>
        private Host? HostOf(BoundDecl declaration)
        {
            if (_hostRead)
                return _host;
            _hostRead = true;
            var unread = new List<(BoundCheck Check, string Why)>();
            if (BindNamed("self", declaration.Name, declaration.Location, unread) is not { } self)
                return null;
            var fields = new Dictionary<string, Expr>(StringComparer.Ordinal);
            if (declaration is BoundRecordDecl record)
                foreach (var field in record.Fields)
                    if (TryProject(self.Term, field.Name) is { } value)
                        fields[field.Name] = value;
            return _host = new Host(declaration, self.Term, self.Facts, fields, unread);
        }

        /// <summary>The field of a record, or null for one Z3 has no sort for.</summary>
        private Expr? TryProject(Expr record, string field)
        {
            try
            {
                return _encoder.Project(record, field);
            }
            catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
            {
                return null;
            }
        }

        /// <summary>Each chain that reaches this root's code, with the arrow that holds it; no arrow for the code of an
        /// <c>otherwise</c>.</summary>
        private IReadOnlyList<(Chain Chain, BoundTransitionArrow? Arrow)> Reached(BoundDecl declaration)
        {
            if (_reached is not null)
                return _reached;
            var code = _root.Node.Node;
            var reached = new List<(Chain, BoundTransitionArrow?)>();
            foreach (var chain in TransitionChainGenerator.Chains(_hir, declaration, arrow => HoldsCode(arrow, code), code))
            {
                foreach (var arrow in chain.Arrows)
                    if (HoldsCode(arrow, code))
                        reached.Add((chain, arrow));
                if (chain.Entry.OtherwiseRejects is { } otherwise && ReferenceEquals(otherwise.Syntax, code)
                    && chain.Arrows.All(arrow => arrow.Guard is not null))
                    reached.Add((chain, null));
            }
            return _reached = reached;
        }

        private BoundDecl? TransitionHost() =>
            _root.Node.Node.FirstAncestor(SyntaxKind.TransitionsBlock) is null
                ? null
                : _hir.Declarations.FirstOrDefault(declaration =>
                    declaration is BoundRecordDecl or BoundUnionDecl && declaration.Name == _root.ContextName);

        /// <summary>Adds what holds where an arrow's code runs: the host is a valid value, it is in a state the arrow
        /// leaves, and the arrows above did not take it from there.</summary>
        /// <param name="judged">The fields the judged condition reads.</param>
        private void ReadState(
            BoundSite site, SiteReading reading, IReadOnlyCollection<string> judged, BoundTransitionArrow? only = null)
        {
            if (TransitionHost() is not { } declaration || HostOf(declaration) is not { } host)
                return;
            reading.Facts.AddRange(host.Facts);
            foreach (var (name, field) in host.Fields)
                if (_root.HostFields?.Contains(name) == true)
                    Link(site, reading, name, field, reading.Facts);
            foreach (var (check, why) in host.Unread)
            {
                var read = new HashSet<string>(StringComparer.Ordinal);
                CollectEvaluatedHeads(check.Condition, read);
                if (read.Any(name => host.Fields.ContainsKey(name) && (reading.Env.ContainsKey(name) || judged.Contains(name))))
                    reading.Unread.Add($"the check `{Written(check.Condition, _hir.Protected)}` of the value before ({why})");
            }

            var branches = new List<BoolExpr>();
            foreach (var (chain, arrow) in Reached(declaration))
            {
                if (only is not null && !ReferenceEquals(arrow, only))
                    continue;
                var facts = new List<BoolExpr>();
                var env = ChainEnvironment(chain, host, site, facts);
                AddSource(chain, host, env, facts);
                var above = arrow is null ? chain.Arrows : chain.Arrows.TakeWhile(prior => !ReferenceEquals(prior, arrow));
                foreach (var prior in above)
                    if (prior.Guard is { } guard && !TryRan(guard, ArrowEnvironment(chain, prior, env), holds: false, facts, out var why))
                        reading.Unread.Add($"whether `{Written(guard, _hir.Protected)}` of an arrow above holds ({why})");
                if (arrow is not null)
                    foreach (var (name, term) in ArrowEnvironment(chain, arrow, env))
                        Link(site, reading, name, term, facts);
                branches.Add(facts.Count switch
                {
                    0 => _ctx.MkTrue(),
                    1 => facts[0],
                    _ => _ctx.MkAnd(facts.ToArray()),
                });
            }
            if (branches.Count > 0)
                reading.Facts.Add(branches.Count == 1 ? branches[0] : _ctx.MkOr(branches.ToArray()));
        }

        private void Link(BoundSite site, SiteReading reading, string name, Expr term, List<BoolExpr> facts)
        {
            if (!reading.Env.TryGetValue(name, out var used) || used.Equals(term) || !IsInput(name)
                || site.Lets.ContainsKey(name) || site.BindingInitializers.ContainsKey(name))
                return;
            try
            {
                facts.Add(Equal(used, term));
            }
            catch (EncoderUnknownException ex) when (ex is not EncoderResourceException)
            {
                // Two sorts for one value say nothing about it.
            }
        }

        private Dictionary<string, Expr> ChainEnvironment(Chain chain, Host host, BoundSite site, List<BoolExpr> facts)
        {
            var env = new Dictionary<string, Expr>(StringComparer.Ordinal);
            foreach (var (name, field) in host.Fields)
                env[name] = field;
            foreach (var capability in chain.Block.CapabilitiesInForce)
                if (IsInput(capability) && TypeAt(site, capability) is { } type && TermFor(site, capability, type) is { } bound)
                    env[capability] = bound.Term;
            foreach (var (name, typeName) in chain.Inputs)
            {
                if (name == TransitionChainGenerator.SourceInput)
                {
                    env[name] = host.Self;
                    continue;
                }
                if (host.Fields.ContainsKey(name) && chain.Entry.Parameters.All(p => p.Name != name))
                    continue;
                if (!_chainInputs.TryGetValue((chain.Entry, name), out var input))
                    _chainInputs[(chain.Entry, name)] = input = BindNamed(name, typeName, chain.Entry.Location);
                if (input is not { } known)
                {
                    env.Remove(name);
                    continue;
                }
                env[name] = known.Term;
                facts.AddRange(known.Facts);
            }
            return env;
        }

        private void AddSource(Chain chain, Host host, Dictionary<string, Expr> env, List<BoolExpr> facts)
        {
            if (chain.Source is not (TransitionChains.Init or TransitionChains.Any))
            {
                if (chain.Block.TargetField is { } governed)
                {
                    if (host.Fields.TryGetValue(governed, out var state)
                        && ((BoundRecordDecl)host.Declaration).Fields.FirstOrDefault(f => f.Name == governed) is { } field)
                        AddCase(state, field.Type.BaseTypeName(_hir.Analysis), chain.Source, facts);
                }
                else if (host.Declaration is BoundUnionDecl union)
                {
                    AddCase(host.Self, union.Name, chain.Source, facts);
                }
            }
            foreach (var (input, variant) in chain.Events)
                if (input != TransitionChainGenerator.SourceInput && env.TryGetValue(input, out var term)
                    && chain.Inputs.FirstOrDefault(i => i.Name == input).TypeName is { } typeName)
                    AddCase(term, _hir.Analysis.BaseTypeName(typeName), variant, facts);
        }

        private void AddCase(Expr value, string union, string caseName, List<BoolExpr> facts)
        {
            if (_hir.Analysis.EffectiveVariantsOf(union) is not { } variants || variants.All(v => v.Name != caseName))
                return;
            try
            {
                _encoder.AssertVariantDomain(value, union, variants);
                facts.Add((BoolExpr)_ctx.MkApp(_encoder.RecogniserFor(value, union, caseName), value));
            }
            catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
            {
                // A union Z3 has no cases for is read by no check it proves.
            }
        }

        private Dictionary<string, Expr> ArrowEnvironment(Chain chain, BoundTransitionArrow arrow, Dictionary<string, Expr> env)
        {
            var bindings = chain.BindingsOf(arrow);
            if (bindings.Count == 0)
                return env;
            var own = new Dictionary<string, Expr>(env, StringComparer.Ordinal);
            foreach (var binding in bindings)
            {
                var read = new Dictionary<string, Expr>(StringComparer.Ordinal);
                try
                {
                    if (env.TryGetValue(binding.Input, out var input))
                        _encoder.BindCase(input, binding.Union, binding.Case, binding.Whole, binding.Payload, read);
                }
                catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
                {
                    // A name the pattern binds and Z3 cannot read stays out, so code that reads it is not read.
                }
                foreach (var name in binding.Names)
                {
                    if (read.TryGetValue(name, out var value))
                        own[name] = value;
                    else
                        own.Remove(name);
                }
            }
            return own;
        }

        /// <summary>Adds what a condition says that ran and gave <paramref name="holds"/>: its answer, and that each
        /// operation it ran had a result.</summary>
        private bool TryRan(
            BoundExpr condition, Dictionary<string, Expr> env, bool holds, List<BoolExpr> facts, out string? why)
        {
            var depth = _encoder.PathDepth;
            var mark = _encoder.OverflowObligations.Count;
            var recorded = _encoder.PathFactRecorded;
            var read = new List<BoolExpr>();
            _encoder.PathFactRecorded = read.Add;
            using var selfFields = env.ContainsKey("self") ? null : _encoder.ReadingSelfFieldsAsFields();
            try
            {
                var answer = _encoder.EncodeBool(condition, env);
                for (var i = mark; i < _encoder.OverflowObligations.Count; i++)
                    read.Add(_encoder.InRange(_encoder.OverflowObligations[i]));
                read.Add(holds ? answer : _ctx.MkNot(answer));
                facts.AddRange(read);
                why = null;
                return true;
            }
            catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
            {
                _encoder.TrimPath(depth);
                why = ex.Message;
                return false;
            }
            finally
            {
                _encoder.DropObligationsSince(mark);
                _encoder.PathFactRecorded = recorded;
            }
        }
    }
}
