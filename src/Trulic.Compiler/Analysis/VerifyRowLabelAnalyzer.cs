using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>Validates function-row labels and advises labels where positional
/// inputs hide which same-typed parameter each value fills.</summary>
internal static class VerifyRowLabelAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module, TypedModule typed)
    {
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
        {
            foreach (var row in function.VerifyBlocks.SelectMany(block => block.Assertions)
                .Concat(function.ForallBlocks.SelectMany(block => block.Assertions)))
            {
                foreach (var diagnostic in AnalyzeRow(function, row, typed))
                    yield return diagnostic;
            }
        }

        foreach (var transitions in module.Declarations.Select(declaration => declaration switch
        {
            ShapeDecl shape => shape.Transitions,
            EntityDecl entity => entity.Transitions,
            UnionDecl union => union.Transitions,
            _ => null,
        }).Where(block => block is not null))
        {
            foreach (var row in transitions!.VerifyBlocks.SelectMany(block => block.Assertions)
                .Concat(transitions.ForallBlocks.SelectMany(block => block.Assertions)))
            {
                foreach (var named in row.TransitionHead()?.Arguments.OfType<FieldAssignment>() ?? [])
                {
                    if (named.Path is [var label]
                        && !transitions.Capabilities.Contains(label, StringComparer.Ordinal)
                        && transitions.Capabilities.FirstOrDefault(candidate =>
                            string.Equals(candidate, label, StringComparison.OrdinalIgnoreCase)) is { } capability)
                        yield return CapabilityCaseMismatch(label, capability, named.Location);
                }
            }
        }
    }

    private static IEnumerable<Diagnostic> AnalyzeRow(
        FunctionDecl function, VerifyAssertion row, TypedModule typed)
    {
        var filledParameters = new HashSet<int>();
        var filledCapabilities = new HashSet<string>(StringComparer.Ordinal);
        var labelled = false;
        var positional = 0;
        var positionalParameters = new List<(int Parameter, AstNode Input)>();

        foreach (var input in row.Inputs)
        {
            if (input is FieldAssignment { Path: [var label] } named)
            {
                labelled = true;
                var parameter = IndexOf(function.Params, label);
                if (parameter >= 0)
                {
                    if (!filledParameters.Add(parameter))
                        yield return Duplicate(label, named.Location, LabelWidth(named, label));
                    continue;
                }

                if (function.Capabilities.Contains(label, StringComparer.Ordinal))
                {
                    if (!filledCapabilities.Add(label))
                        yield return Duplicate(label, named.Location, LabelWidth(named, label));
                    continue;
                }

                var capability = function.Capabilities.FirstOrDefault(
                    candidate => string.Equals(candidate, label, StringComparison.OrdinalIgnoreCase));
                if (capability is not null)
                {
                    yield return CapabilityCaseMismatch(label, capability, named.Location);
                    continue;
                }

                yield return new Diagnostic(
                    DiagnosticCodes.UnknownRowLabel,
                    $"'{label}' is not a parameter or capability of function '{function.Name}'",
                    DiagnosticSeverity.Error,
                    named.Location)
                {
                    Length = LabelWidth(named, label),
                    Label = "unknown row label",
                };
                continue;
            }

            if (labelled)
            {
                yield return new Diagnostic(
                    DiagnosticCodes.PositionalRowInputAfterLabel,
                    "A positional verify-row input cannot follow a labelled input",
                    DiagnosticSeverity.Error,
                    input.Location)
                {
                    Label = "label this input",
                    Help = "move positional inputs before labels, or label this input",
                };
            }

            if (Typer.PositionalRowSlot(function, positional) is not { } slot)
            {
                yield return new Diagnostic(
                    DiagnosticCodes.ExtraPositionalRowInput,
                    $"Function '{function.Name}' has no positional verify-row slot for this input",
                    DiagnosticSeverity.Error,
                    input.Location)
                {
                    Label = "extra positional row input",
                    Help = "remove this extra input",
                };
            }
            else if (slot.Kind == RowSlotKind.Parameter)
            {
                if (!filledParameters.Add(positional))
                    yield return Duplicate(function.Params[positional].Name, input.Location, InputWidth(input));
                positionalParameters.Add((positional, input));
            }
            else if (slot.Kind == RowSlotKind.Capability)
            {
                if (!filledCapabilities.Add(slot.Name))
                    yield return Duplicate(slot.Name, input.Location, InputWidth(input));
            }
            positional++;
        }

        for (var i = 0; i < function.Params.Count; i++)
        {
            if (filledParameters.Contains(i))
                continue;
            var parameter = function.Params[i];
            yield return new Diagnostic(
                DiagnosticCodes.MissingRowParameter,
                $"Verify row does not supply parameter '{parameter.Name}' of function '{function.Name}'",
                DiagnosticSeverity.Error,
                row.Location)
            {
                Label = $"missing `{parameter.Name}`",
                Help = $"add `{parameter.Name}: value`",
            };
        }

        if (SameTypedPositionalPair(function, positionalParameters) is var (first, second)
            && first >= 0)
        {
            var firstParameter = function.Params[positionalParameters[first].Parameter];
            var secondParameter = function.Params[positionalParameters[second].Parameter];
            yield return new Diagnostic(
                DiagnosticCodes.SameTypedRowInputsShouldBeLabelled,
                $"Parameters '{firstParameter.Name}' and '{secondParameter.Name}' have declared type "
                    + $"'{firstParameter.Type.Format()}' and are passed positionally; name them",
                DiagnosticSeverity.Warning,
                positionalParameters[first].Input.Location)
            {
                Label = "name this input and the suffix",
                Help = "write " + VerifyRowLabelFixPlan.Render(
                    row, positionalParameters[first].Input, typed),
                Found = firstParameter.Name,
            };
        }
    }

    private static (int First, int Second) SameTypedPositionalPair(
        FunctionDecl function, List<(int Parameter, AstNode Input)> inputs)
    {
        for (var i = 0; i < inputs.Count; i++)
        {
            var left = inputs[i];
            if (IsMatchingEcho(function.Params[left.Parameter], left.Input))
                continue;
            for (var j = i + 1; j < inputs.Count; j++)
            {
                var right = inputs[j];
                if (IsMatchingEcho(function.Params[right.Parameter], right.Input))
                    continue;
                if (string.Equals(
                    function.Params[left.Parameter].Type.Format(),
                    function.Params[right.Parameter].Type.Format(),
                    StringComparison.Ordinal))
                    return (i, j);
            }
        }
        return (-1, -1);
    }

    private static bool IsMatchingEcho(ParamDecl parameter, AstNode input) =>
        input is IdentifierExpr identifier
        && string.Equals(identifier.Name, parameter.Name, StringComparison.Ordinal);

    private static int IndexOf(IReadOnlyList<ParamDecl> parameters, string name)
    {
        for (var i = 0; i < parameters.Count; i++)
            if (string.Equals(parameters[i].Name, name, StringComparison.Ordinal))
                return i;
        return -1;
    }

    /// <param name="length">The width of the input as written: a named
    /// input's label, or a positional input itself.</param>
    private static Diagnostic Duplicate(string name, SourceLocation location, int length) => new(
        DiagnosticCodes.DuplicateRowInput,
        $"Verify row supplies '{name}' more than once",
        DiagnosticSeverity.Error,
        location)
    {
        Length = length,
        Label = "duplicate row input",
    };

    /// <summary>A named input's width is its label's as written.</summary>
    private static int LabelWidth(FieldAssignment named, string label) =>
        named.PartSpans is [{ } span] ? Width(span, label) : label.Length;

    /// <summary>A positional input's width is its own as written; one where
    /// it spans lines or no parser wrote it.</summary>
    private static int InputWidth(AstNode input) =>
        input.End is { } end && end.Line == input.Location.Line ? end.Column - input.Location.Column : 1;

    /// <summary>A label's width as written, which is wider than its NFC
    /// value when it is spelled decomposed.</summary>
    private static int Width(NameSpan span, string name) =>
        span.End.Line == span.Start.Line ? span.End.Column - span.Start.Column : name.Length;

    private static Diagnostic CapabilityCaseMismatch(
        string label, string capability, SourceLocation location) => new(
        DiagnosticCodes.CapabilityLabelCaseMismatch,
        $"Capability label '{label}' does not match the declared spelling '{capability}'",
        DiagnosticSeverity.Error,
        location)
    {
        Length = label.Length,
        Label = $"write `{capability}`",
        Help = $"replace `{label}` with `{capability}`",
        Expected = [capability],
        Found = label,
    };
}
