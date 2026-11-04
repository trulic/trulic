using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>Validates function-row labels and advises labels where positional
/// inputs hide which same-typed parameter each value fills.</summary>
internal static class VerifyRowLabelAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module)
    {
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
        {
            foreach (var row in function.VerifyBlocks.SelectMany(block => block.Assertions)
                .Concat(function.ForallBlocks.SelectMany(block => block.Assertions)))
            {
                foreach (var diagnostic in AnalyzeRow(function, row))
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

    private static IEnumerable<Diagnostic> AnalyzeRow(FunctionDecl function, VerifyAssertion row)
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
                        yield return Duplicate(label, named.Location);
                    continue;
                }

                if (function.Capabilities.Contains(label, StringComparer.Ordinal))
                {
                    if (!filledCapabilities.Add(label))
                        yield return Duplicate(label, named.Location);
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
                    Length = label.Length,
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

            if (positional < function.Params.Count)
            {
                if (!filledParameters.Add(positional))
                    yield return Duplicate(function.Params[positional].Name, input.Location);
                positionalParameters.Add((positional, input));
            }
            else
            {
                var capabilityIndex = positional - function.Params.Count;
                if (capabilityIndex < function.Capabilities.Count)
                {
                    var capability = function.Capabilities[capabilityIndex];
                    if (!filledCapabilities.Add(capability))
                        yield return Duplicate(capability, input.Location);
                }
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
                Help = "write " + LabelledSuffix(function, row, positionalParameters[first].Parameter),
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

    private static string LabelledSuffix(FunctionDecl function, VerifyAssertion row, int firstParameter)
    {
        var rendered = new List<string>(row.Inputs.Count);
        var positional = 0;
        foreach (var input in row.Inputs)
        {
            if (input is FieldAssignment)
            {
                rendered.Add(TrulicExpressionFormatter.Format(input));
                continue;
            }
            var value = TrulicExpressionFormatter.Format(input);
            rendered.Add(positional >= firstParameter && positional < function.Params.Count
                ? $"{function.Params[positional].Name}: {value}"
                : value);
            positional++;
        }
        return "(" + string.Join(", ", rendered) + ")";
    }

    private static int IndexOf(IReadOnlyList<ParamDecl> parameters, string name)
    {
        for (var i = 0; i < parameters.Count; i++)
            if (string.Equals(parameters[i].Name, name, StringComparison.Ordinal))
                return i;
        return -1;
    }

    private static Diagnostic Duplicate(string name, SourceLocation location) => new(
        DiagnosticCodes.DuplicateRowInput,
        $"Verify row supplies '{name}' more than once",
        DiagnosticSeverity.Error,
        location)
    {
        Length = name.Length,
        Label = "duplicate row input",
    };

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
