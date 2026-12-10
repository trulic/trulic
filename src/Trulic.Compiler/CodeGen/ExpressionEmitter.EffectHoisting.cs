using System;
using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

internal sealed partial class ExpressionEmitSession
{
    private Dictionary<AstNode, string>? _hoisted;
    private bool _intentsBagInScope;
    private IReadOnlyDictionary<string, string>? _ownEmits;
    private HashSet<string>? _visibleEmits;

    internal void SetIntentsBagInScope(bool inScope) => _intentsBagInScope = inScope;

    internal void SetOwnEmits(IReadOnlyDictionary<string, string>? emits) => _ownEmits = emits;

    private string? HoistedTextOf(AstNode node) =>
        _hoisted is { } hoisted && hoisted.TryGetValue(node, out var text) ? text : null;

    private bool IsEmittingCall(AstNode value)
    {
        if (value is not CallExpr call)
            return false;
        var name = RejectingCalleeName(call);
        if (name is null)
            return false;
        return _visibleEmits?.Contains(name) == true
               || _ownEmits?.ContainsKey(name) == true;
    }

    /// <summary>Writes each call under <paramref name="root"/> that rejects through the body's error type, or emits,
    /// into a temporary of its own, and returns the calls it hoisted; each reads its temporary until released.</summary>
    private List<AstNode> WriteHoistPrelude(IndentedCodeWriter writer, AstNode root, StatementFrame frame, AstNode? exempt)
    {
        var registered = new List<AstNode>();
        Hoist(writer, root, root, frame, exempt, registered, matchSubjectPosition: false);
        return registered;
    }

    private void Hoist(
        IndentedCodeWriter writer, AstNode root, AstNode node, StatementFrame frame, AstNode? exempt,
        List<AstNode> registered, bool matchSubjectPosition)
    {
        foreach (var (child, conditional) in AstWalk.ConditionalEdges(node))
        {
            if (!conditional)
            {
                Hoist(writer, root, child, frame, exempt, registered,
                    matchSubjectPosition: node is MatchExpr { Handling: not null });
            }
        }

        if (node is MatchExpr { Handling: { SubjectEmits: true } } handlingMatch
            && _intentsBagInScope
            && !ReferenceEquals(node, root))
        {
            var matchTemp = $"@__trulic_r{frame.Temps++}";
            string matchText;
            try
            {
                matchText = EmitDecisionValue(handlingMatch);
            }
            catch
            {
                ReleaseHoisted(registered);
                throw;
            }
            writer.WriteRenderedLine($"{EmittedTypeOf(handlingMatch)} {matchTemp} = {matchText};");
            _hoisted ??= new Dictionary<AstNode, string>(
                RejectionSites.ReferenceComparer<AstNode>.Instance);
            _hoisted[handlingMatch] = matchTemp;
            registered.Add(handlingMatch);
            return;
        }

        if (node is not CallExpr call || ReferenceEquals(node, exempt))
            return;
        if (matchSubjectPosition && RejectsOnAnyChannel(call, frame.RejectingFunctions))
            return;
        var rejects = IsSameTypeRejectingCall(call, frame.ErrorType, frame.RejectingFunctions);
        var emits = IsEmittingCall(call) && _intentsBagInScope;
        if (!rejects && !emits)
            return;

        var temp = $"@__trulic_r{frame.Temps++}";
        string text;
        try
        {
            text = Emit(call);
        }
        catch
        {
            ReleaseHoisted(registered);
            throw;
        }
        var type = EmittedTypeOf(call);
        if (emits) type = $"{EmittedTypeNames.DomainOutcome}<{type}>";
        if (rejects) type = $"{EmittedTypeNames.Result}<{type}, {frame.ErrorType}>";
        if (rejects && NeedsChannelConversion) type = "var";
        writer.WriteRenderedLine($"{type} {temp} = {text};");
        var value = temp;
        if (rejects)
        {
            writer.WriteRenderedLine($"if ({temp}.IsError) return {ReturnOperand($"{EmittedTypeNames.Result}.Error<{frame.ReturnType}, {frame.ErrorType}>({PropagatedError(temp + ".Error", frame.ErrorType)})")};");
            value += ".Value";
        }
        if (emits)
        {
            writer.WriteLine($"__intents.AddRange({value}.Intents);");
            value += ".Result";
        }
        _hoisted ??= new Dictionary<AstNode, string>(
            RejectionSites.ReferenceComparer<AstNode>.Instance);
        _hoisted[call] = value;
        registered.Add(call);
    }

    private bool RejectsOnAnyChannel(CallExpr call,
        IReadOnlyDictionary<string, string>? rejectingFunctions)
    {
        if (call.Target is MemberAccessExpr && TemporalRejectsOf(call) is not null)
            return true;
        var name = RejectingCalleeName(call);
        if (name is null)
            return false;
        if (_visibleRejects is not null)
            return _visibleRejects.ContainsKey(name);
        return rejectingFunctions?.ContainsKey(name) == true;
    }

    private void ReleaseHoisted(List<AstNode> registered)
    {
        if (_hoisted is null)
            return;
        foreach (var node in registered)
            _hoisted.Remove(node);
    }

    private bool StatementRulePropagates(AstNode value,
        string? resultErrorType, IReadOnlyDictionary<string, string>? rejectingFunctions) =>
        value is CallExpr call
        && IsSameTypeRejectingCall(call, resultErrorType, rejectingFunctions)
        && !NeedsChannelConversion
        && !(IsEmittingCall(call) && _intentsBagInScope);
}
