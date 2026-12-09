using System;
using System.Collections.Generic;
using System.Text;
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

    private List<AstNode> EmitHoistPrelude(
        StringBuilder sb, AstNode root, string indent,
        string? resultReturnType, string? resultErrorType,
        IReadOnlyDictionary<string, string>? rejectingFunctions,
        ref int tempCounter, AstNode? exempt)
    {
        var registered = new List<AstNode>();
        Hoist(sb, root, root, indent, resultReturnType, resultErrorType, rejectingFunctions,
            ref tempCounter, exempt, registered, matchSubjectPosition: false);
        return registered;
    }

    private void Hoist(
        StringBuilder sb, AstNode root, AstNode node, string indent,
        string? resultReturnType, string? resultErrorType,
        IReadOnlyDictionary<string, string>? rejectingFunctions,
        ref int tempCounter, AstNode? exempt, List<AstNode> registered, bool matchSubjectPosition)
    {
        foreach (var (child, conditional) in AstWalk.ConditionalEdges(node))
        {
            if (!conditional)
            {
                Hoist(sb, root, child, indent, resultReturnType, resultErrorType, rejectingFunctions,
                    ref tempCounter, exempt, registered, matchSubjectPosition: node is MatchExpr { Handling: not null });
            }
        }

        if (node is MatchExpr { Handling: { SubjectEmits: true } } handlingMatch
            && _intentsBagInScope
            && !ReferenceEquals(node, root))
        {
            var matchTemp = $"@__trulic_r{tempCounter++}";
            string matchText;
            try
            {
                matchText = EmitMatch(handlingMatch);
            }
            catch
            {
                ReleaseHoisted(registered);
                throw;
            }
            sb.AppendLine($"{indent}{EmittedTypeOf(handlingMatch)} {matchTemp} = {matchText};");
            _hoisted ??= new Dictionary<AstNode, string>(
                RejectionSites.ReferenceComparer<AstNode>.Instance);
            _hoisted[handlingMatch] = matchTemp;
            registered.Add(handlingMatch);
            return;
        }

        if (node is not CallExpr call || ReferenceEquals(node, exempt))
            return;
        if (matchSubjectPosition && RejectsOnAnyChannel(call, rejectingFunctions))
            return;
        var rejects = IsSameTypeRejectingCall(call, resultErrorType, rejectingFunctions);
        var emits = IsEmittingCall(call) && _intentsBagInScope;
        if (!rejects && !emits)
            return;

        var temp = $"@__trulic_r{tempCounter++}";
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
        if (rejects) type = $"{EmittedTypeNames.Result}<{type}, {resultErrorType}>";
        if (rejects && NeedsChannelConversion) type = "var";
        sb.AppendLine($"{indent}{type} {temp} = {text};");
        var value = temp;
        if (rejects)
        {
            sb.AppendLine($"{indent}if ({temp}.IsError) return {ReturnOperand($"{EmittedTypeNames.Result}.Error<{resultReturnType}, {resultErrorType}>({PropagatedError(temp + ".Error", resultErrorType)})")};");
            value += ".Value";
        }
        if (emits)
        {
            sb.AppendLine($"{indent}__intents.AddRange({value}.Intents);");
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
