using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// One grid for the ways match exhaustiveness can be wrong (#696, #688, and the
/// audit pin under #979). Each cell takes an arm set all the way — analysis,
/// emission, Roslyn, execution — and asserts the invariant the whole corpus
/// rests on: <b>the check and the emitted code agree</b>. A cell where
/// analysis is silent and the emitted <c>switch</c> throws is one
/// direction; a cell where the check warns and no input can reach the throw is
/// the other; a cell that returns the wrong arm's answer is a third the
/// agreement invariant alone cannot see, which is why every cell that executes
/// asserts VALUES rather than only "did it throw".
/// <para>
/// FALLTHROUGH IS AGREEMENT, and <see cref="KnownDisagreements"/> names every
/// cell that disagrees, with the issue that explains it as DATA. The language
/// owns this question — it decides what covers a variant — so a rule that stops
/// firing surfaces as a disagreeing cell rather than as a silent pass
/// (AGENTS.md, "A derived grid may carry its baseline as RULES"). Retirement
/// edits that table and the counts, not a baseline file.
/// </para>
/// <para>
/// Three families, one measurement and one assertion: the SHAPE family varies
/// one arm's shape over a union subject; the CLOSURE family varies what a SET
/// of arms does to one payload field; the SCALAR family carries the shapes no
/// union subject can spell, where #688's cells live.
/// </para>
/// </summary>
public class MatchCoverageAgreementGridTests
{
    public enum SignedZeroSite { Scalar, Product, Option }

    [AxisWithNoOwner("A scalar member pattern either binds every written member or constrains one member.")]
    public enum ScalarMemberCoverageKind { AllBinding, Constrained }

    [AxisWithNoOwner("Scalar member patterns occur at the subject and through each product/constructor route.")]
    public enum ScalarMemberCoveragePosition { Subject, OptionPayload, UnionPayload, ShapeField, Nested }

    [AxisWithNoOwner("A later guarded fallback forces guarded-totality analysis to ask the same coverage owner.")]
    public enum ScalarMemberCoverageGuard { None, GuardedFallback }

    [AxisWithNoOwner("The scalar head either agrees with the position's scalar or names another built-in scalar.")]
    public enum ScalarMemberHeadAgreement { Matching, Mismatching }

    [AxisWithNoOwner("An alias of a generic aggregate can carry each nested pattern family.")]
    public enum AliasGenericNestedPattern { ScalarMember, Aggregate, OptionPayload }

    [AxisWithNoOwner(
        "The product fixture supports the two aggregate declaration families; no compiler enum owns that test vocabulary.")]
    public enum AggregateProductKind { Shape, Entity }

    [AxisWithNoOwner(
        "Direct and union-payload nesting are the two routes this regression introduced; no production enum names fixture routes.")]
    public enum AggregateProductRoute { Direct, Nested }

    [AxisWithNoOwner(
        "The closed generic subject is spelled directly, through one alias, or through an alias chain; no production enum names source spellings.")]
    public enum AggregateSubjectSpelling { Direct, AliasOfGeneric, AliasOfAlias }

    [AxisWithNoOwner(
        "These are authored source spellings for one resolved aggregate; the parser and binder do not expose a spelling enum.")]
    public enum AggregateHeadSpelling
    {
        Declared,
        Alias,
        Bare,
        GenericOmitted,
        GenericExplicit,
    }

    private sealed record AggregateHeadCell(
        string Name, int StartLine, int EndLine, bool Missing, bool Guarded,
        AggregateProductKind Kind, AggregateHeadSpelling HeadSpelling,
        AggregateSubjectSpelling SubjectSpelling, AggregateProductRoute Route);

    private sealed record ScalarMemberCoverageCell(
        string Name, int StartLine, int EndLine, long Expected,
        string Scalar, ScalarMemberCoverageKind Kind,
        ScalarMemberCoveragePosition Position, ScalarMemberCoverageGuard Guard);

    [Fact]
    public void ScalarMemberPatterns_AgreeAcrossKindPositionScalarAndGuard()
    {
        var source = new System.Text.StringBuilder("""
            module Test.ScalarMemberCoverage

            shape Wrapper<T> { Value: T }
            union Slot<T> {
              Full(Value: T)
              Empty
            }

            """.ReplaceLineEndings("\n"));
        var cells = new List<ScalarMemberCoverageCell>();
        foreach (var scalar in ScalarMemberPatterns.Scalars.OrderBy(value => value, StringComparer.Ordinal))
        foreach (var kind in Enum.GetValues<ScalarMemberCoverageKind>())
        foreach (var position in Enum.GetValues<ScalarMemberCoveragePosition>())
        foreach (var guard in Enum.GetValues<ScalarMemberCoverageGuard>())
        {
            var name = $"Cell{scalar}{kind}{position}{guard}";
            var sample = ScalarSamples[scalar];
            var scalarPattern = kind == ScalarMemberCoverageKind.AllBinding
                ? $"{scalar} {{ {ScalarMemberPatterns.MembersOf(scalar)[0]}: bound }}"
                : $"{scalar} {{ Text: \"__never_the_sample__\" }}";
            var guarded = guard == ScalarMemberCoverageGuard.GuardedFallback
                ? "    _ when flag => 3\n"
                : "";
            var fallback = kind == ScalarMemberCoverageKind.Constrained
                ? "    _ => 4\n"
                : "";
            var (parameter, subject, principalPattern, otherArm, principalValue, otherValue) = position switch
            {
                ScalarMemberCoveragePosition.Subject => (
                    $"value: {scalar}", "value", scalarPattern, "", sample, (string?)null),
                ScalarMemberCoveragePosition.OptionPayload => (
                    $"value: Option<{scalar}>", "value", $"Some({scalarPattern})", "    None => 2\n",
                    $"Some({sample})", "None"),
                ScalarMemberCoveragePosition.UnionPayload => (
                    $"value: Slot<{scalar}>", "value", $"Full {{ Value: {scalarPattern} }}", "    Empty => 2\n",
                    $"Slot<{scalar}>.Full({sample})", $"Slot<{scalar}>.Empty"),
                ScalarMemberCoveragePosition.ShapeField => (
                    $"value: Wrapper<{scalar}>", "value", $"Wrapper<{scalar}> {{ Value: {scalarPattern} }}", "",
                    $"Wrapper<{scalar}> {{ Value: {sample} }}", (string?)null),
                _ => (
                    $"value: Option<Wrapper<{scalar}>>", "value",
                    $"Some(Wrapper<{scalar}> {{ Value: {scalarPattern} }})", "    None => 2\n",
                    $"Some(Wrapper<{scalar}> {{ Value: {sample} }})", "None"),
            };
            var firstFalse = kind == ScalarMemberCoverageKind.AllBinding ? 1L : 4L;
            var firstTrue = kind == ScalarMemberCoverageKind.AllBinding
                ? 1L
                : guard == ScalarMemberCoverageGuard.GuardedFallback ? 3L : 4L;
            var expected = firstFalse + firstTrue + (otherValue is null ? 0L : 2L);
            var otherCall = otherValue is null ? "" : $" + {name}({otherValue}, false)";
            var rendered = $$"""
                pure {{name}}({{parameter}}, flag: Boolean): Integer {
                  return match {{subject}} {
                    {{principalPattern}} => 1
                {{otherArm}}{{guarded}}{{fallback}}  };
                }
                pure Run{{name}}(): Integer {
                  return {{name}}({{principalValue}}, false) + {{name}}({{principalValue}}, true){{otherCall}};
                }

                """.ReplaceLineEndings("\n");
            var start = source.ToString().Count(ch => ch == '\n') + 1;
            source.Append(rendered);
            cells.Add(new ScalarMemberCoverageCell(
                name, start, start + rendered.Count(ch => ch == '\n'), expected,
                scalar, kind, position, guard));
        }

        var module = TrulicParser.Parse(source.ToString());
        var analysis = SemanticAnalyzer.Analyze([module]);
        foreach (var cell in cells)
        {
            var falseCoverage = analysis.Diagnostics
                .Where(d => d.Location.Line >= cell.StartLine && d.Location.Line <= cell.EndLine)
                .Where(d => d.Code is DiagnosticCodes.NonExhaustiveValueMatch
                    or DiagnosticCodes.NonExhaustiveVariantMatch
                    or DiagnosticCodes.GuardedArmCannotCloseMatch)
                .ToList();
            Assert.True(falseCoverage.Count == 0,
                $"{cell.Name}: {string.Join(", ", falseCoverage.Select(d => d.Code + " " + d.Message))}");
        }

        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "ScalarMemberCoverage_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.DoesNotContain(compilation.GetDiagnostics(), diagnostic =>
            diagnostic.Severity is Microsoft.CodeAnalysis.DiagnosticSeverity.Warning
                or Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "scalar-member coverage grid");
        var functions = Assembly.Load(pe.ToArray()).GetType(
            "Test.ScalarMemberCoverage.ScalarMemberCoverageFunctions", throwOnError: true)!;
        foreach (var cell in cells)
            Assert.Equal(cell.Expected, functions.GetMethod("Run" + cell.Name)!.Invoke(null, []));

        Assert.Equal(
            ScalarMemberPatterns.Scalars.Count
            * Enum.GetValues<ScalarMemberCoverageKind>().Length
            * Enum.GetValues<ScalarMemberCoveragePosition>().Length
            * Enum.GetValues<ScalarMemberCoverageGuard>().Length,
            cells.Count);
    }

    [Fact]
    public void ScalarMemberPatternHeads_AgreeWithEveryPositionScalar()
    {
        var modules = Enum.GetValues<ScalarMemberHeadAgreement>()
            .SelectMany(agreement => Enum.GetValues<ScalarMemberCoverageGuard>()
                .Select(guard => (agreement, guard)))
            .ToDictionary(
                axes => axes,
                axes => new System.Text.StringBuilder(ScalarHeadModule($"{axes.Item1}{axes.Item2}")));
        var cells = new List<(string Name, int Start, int End, ScalarMemberHeadAgreement Agreement,
            ScalarMemberCoverageKind Kind, ScalarMemberCoverageGuard Guard)>();
        foreach (var scalar in ScalarMemberPatterns.Scalars.OrderBy(value => value, StringComparer.Ordinal))
        foreach (var agreement in Enum.GetValues<ScalarMemberHeadAgreement>())
        foreach (var kind in Enum.GetValues<ScalarMemberCoverageKind>())
        foreach (var position in Enum.GetValues<ScalarMemberCoveragePosition>())
        foreach (var guard in Enum.GetValues<ScalarMemberCoverageGuard>())
        {
            var head = agreement == ScalarMemberHeadAgreement.Matching
                ? scalar
                : scalar == "String" ? "Date" : "String";
            var pattern = kind == ScalarMemberCoverageKind.AllBinding
                ? $"{head} {{ {ScalarMemberPatterns.MembersOf(head)[0]}: bound }}"
                : $"{head} {{ Text: \"__never_the_sample__\" }}";
            var name = $"Cell{scalar}{agreement}{kind}{position}";
            var (parameter, subject, principal, other) = position switch
            {
                ScalarMemberCoveragePosition.Subject => ($"value: {scalar}", "value", pattern, ""),
                ScalarMemberCoveragePosition.OptionPayload =>
                    ($"value: Option<{scalar}>", "value", $"Some({pattern})", "    None => 2\n"),
                ScalarMemberCoveragePosition.UnionPayload =>
                    ($"value: Slot<{scalar}>", "value", $"Full {{ Value: {pattern} }}", "    Empty => 2\n"),
                ScalarMemberCoveragePosition.ShapeField =>
                    ($"value: Wrapper<{scalar}>", "value", $"Wrapper<{scalar}> {{ Value: {pattern} }}", ""),
                _ => ($"value: Option<Wrapper<{scalar}>>", "value",
                    $"Some(Wrapper<{scalar}> {{ Value: {pattern} }})", "    None => 2\n"),
            };
            var fallback = guard == ScalarMemberCoverageGuard.GuardedFallback
                ? "    _ when flag => 4"
                : "    _ => 4";
            var flag = guard == ScalarMemberCoverageGuard.GuardedFallback ? ", flag: Boolean" : "";
            var rendered = $$"""
                pure {{name}}({{parameter}}{{flag}}): Integer {
                  return match {{subject}} {
                    {{principal}} => 1
                {{other}}{{fallback}}
                  };
                }

                """.ReplaceLineEndings("\n");
            var target = modules[(agreement, guard)];
            var start = target.ToString().Count(ch => ch == '\n') + 1;
            target.Append(rendered);
            cells.Add((name, start, start + rendered.Count(ch => ch == '\n'), agreement, kind, guard));
        }

        var matchingModule = TrulicParser.Parse(
            modules[(ScalarMemberHeadAgreement.Matching, ScalarMemberCoverageGuard.None)].ToString());
        var matchingAnalysis = SemanticAnalyzer.Analyze([matchingModule]);
        Assert.DoesNotContain(matchingAnalysis.Diagnostics, diagnostic => diagnostic.Code is
            DiagnosticCodes.DeclaredTypeMismatch or DiagnosticCodes.GuardedArmCannotCloseMatch
                or DiagnosticCodes.NonExhaustiveValueMatch or DiagnosticCodes.NonExhaustiveVariantMatch);
        var emitted = CSharpEmitter.Emit(matchingAnalysis.Modules.Single()).ToList();
        var compilation = CSharpCompilation.Create(
            "ScalarHeadAgreement_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.DoesNotContain(compilation.GetDiagnostics(), diagnostic =>
            diagnostic.Severity is Microsoft.CodeAnalysis.DiagnosticSeverity.Warning
                or Microsoft.CodeAnalysis.DiagnosticSeverity.Error);

        foreach (var axes in modules.Keys)
        {
            var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(modules[axes].ToString())]);
            foreach (var cell in cells.Where(cell => (cell.Agreement, cell.Guard) == axes))
            {
                var diagnostics = analysis.Diagnostics
                    .Where(diagnostic => diagnostic.Location.Line >= cell.Start && diagnostic.Location.Line < cell.End)
                    .Where(diagnostic => diagnostic.Code is DiagnosticCodes.DeclaredTypeMismatch
                        or DiagnosticCodes.GuardedArmCannotCloseMatch)
                    .ToList();
                var expected = cell.Agreement == ScalarMemberHeadAgreement.Mismatching
                    && cell.Guard == ScalarMemberCoverageGuard.None
                        ? DiagnosticCodes.DeclaredTypeMismatch
                        : cell.Guard == ScalarMemberCoverageGuard.GuardedFallback
                            && (cell.Agreement == ScalarMemberHeadAgreement.Mismatching
                                || cell.Kind == ScalarMemberCoverageKind.Constrained)
                                ? DiagnosticCodes.GuardedArmCannotCloseMatch
                                : null;
                if (expected is null)
                    Assert.Empty(diagnostics);
                else
                    Assert.Collection(diagnostics, diagnostic => Assert.Equal(expected, diagnostic.Code));
            }
        }
        Assert.Equal(
            ScalarMemberPatterns.Scalars.Count
            * Enum.GetValues<ScalarMemberHeadAgreement>().Length
            * Enum.GetValues<ScalarMemberCoverageKind>().Length
            * Enum.GetValues<ScalarMemberCoveragePosition>().Length
            * Enum.GetValues<ScalarMemberCoverageGuard>().Length,
            cells.Count);
    }

    [Fact]
    public void AliasOfGenericAggregateHeads_EmitEveryNestedPatternFamily()
    {
        var module = TrulicParser.Parse("""
            module Test.AliasGenericNestedPatterns

            shape Wrapper<T> { Value: T }
            shape Inner<T> { Value: T }
            type ScalarBox: Wrapper<String>
            type AggregateBox: Wrapper<Inner<String>>
            type MaybeString: Option<String>
            type OptionBox: Wrapper<MaybeString>

            pure Scalar(value: ScalarBox): Integer {
              return match value { ScalarBox { Value: String { Length: n } } => n };
            }
            pure Aggregate(value: AggregateBox): Integer {
              return match value {
                AggregateBox { Value: Inner<String> { Value: String { Length: n } } } => n
              };
            }
            pure Optional(value: OptionBox): Integer {
              return match value {
                OptionBox { Value: Some(String { Length: n }) } => n
                OptionBox { Value: None } => 0
              };
            }
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, diagnostic => diagnostic.Code is
            DiagnosticCodes.DeclaredTypeMismatch or DiagnosticCodes.GuardedArmCannotCloseMatch
                or DiagnosticCodes.NonExhaustiveValueMatch or DiagnosticCodes.NonExhaustiveVariantMatch);
        var emitted = CSharpEmitter.Emit(analysis.Modules.Single()).ToList();
        var compilation = CSharpCompilation.Create(
            "AliasGenericNestedPatterns_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.DoesNotContain(compilation.GetDiagnostics(), diagnostic =>
            diagnostic.Severity is Microsoft.CodeAnalysis.DiagnosticSeverity.Warning
                or Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "alias generic nested-pattern grid");
        var assembly = Assembly.Load(pe.ToArray());
        var ns = "Test.AliasGenericNestedPatterns.";
        var wrapper = assembly.GetType(ns + "Wrapper`1", throwOnError: true)!;
        object Alias(string name, object value) =>
            Activator.CreateInstance(assembly.GetType(ns + name, throwOnError: true)!, value)!;
        var functions = assembly.GetType(ns + "AliasGenericNestedPatternsFunctions", throwOnError: true)!;

        var scalarValue = Activator.CreateInstance(wrapper.MakeGenericType(typeof(string)), "abc")!;
        Assert.Equal(3L, functions.GetMethod("Scalar")!.Invoke(null, [Alias("ScalarBox", scalarValue)]));

        var innerType = assembly.GetType(ns + "Inner`1", throwOnError: true)!.MakeGenericType(typeof(string));
        var inner = Activator.CreateInstance(innerType, "xy")!;
        var aggregateValue = Activator.CreateInstance(wrapper.MakeGenericType(innerType), inner)!;
        Assert.Equal(2L, functions.GetMethod("Aggregate")!.Invoke(null, [Alias("AggregateBox", aggregateValue)]));

        var maybe = Alias("MaybeString", Trulic.Runtime.Option.Some("four"));
        var optionValue = Activator.CreateInstance(wrapper.MakeGenericType(maybe.GetType()), maybe)!;
        Assert.Equal(4L, functions.GetMethod("Optional")!.Invoke(null, [Alias("OptionBox", optionValue)]));
        Assert.Equal(3, Enum.GetValues<AliasGenericNestedPattern>().Length);
    }

    private static string ScalarHeadModule(string suffix) => $$"""
        module Test.ScalarHead{{suffix}}

        shape Wrapper<T> { Value: T }
        union Slot<T> {
          Full(Value: T)
          Empty
        }

        """.ReplaceLineEndings("\n");

    [Fact]
    public void AggregateProductHeads_AgreeAcrossEverySpellingGuardAndRoute()
    {
        var source = new System.Text.StringBuilder("""
            module Test.AggregateProductHeads

            shape ShapePt {
              X: Integer
              Y: Boolean
            }
            entity EntityPt(Id) {
              Id: Integer
              X: Integer
              Y: Boolean
            }
            type ShapePoint: ShapePt
            type EntityPoint: EntityPt
            shape GenericShape<T> {
              X: Integer
              Y: T
            }
            entity GenericEntity<T>(Id) {
              Id: Integer
              X: Integer
              Y: T
            }
            type GenericShapeSubject: GenericShape<Boolean>
            type GenericShapeSubjectAlias: GenericShapeSubject
            type GenericEntitySubject: GenericEntity<Boolean>
            type GenericEntitySubjectAlias: GenericEntitySubject
            union ShapeBox { Holds(Value: ShapePt), Empty }
            union EntityBox { Holds(Value: EntityPt), Empty }
            union GenericShapeBox { Holds(Value: GenericShape<Boolean>), Empty }
            union GenericEntityBox { Holds(Value: GenericEntity<Boolean>), Empty }
            union GenericShapeSubjectBox { Holds(Value: GenericShapeSubject), Empty }
            union GenericShapeSubjectAliasBox { Holds(Value: GenericShapeSubjectAlias), Empty }
            union GenericEntitySubjectBox { Holds(Value: GenericEntitySubject), Empty }
            union GenericEntitySubjectAliasBox { Holds(Value: GenericEntitySubjectAlias), Empty }

            """.ReplaceLineEndings("\n"));
        var cells = new List<AggregateHeadCell>();
        foreach (var kind in Enum.GetValues<AggregateProductKind>())
        foreach (var spelling in Enum.GetValues<AggregateHeadSpelling>())
        // AliasOfGeneric is meaningful only for the closed-generic head spellings;
        // the existing non-generic cells retain their direct subject.
        foreach (var subjectSpelling in spelling is AggregateHeadSpelling.GenericOmitted or AggregateHeadSpelling.GenericExplicit
                     ? Enum.GetValues<AggregateSubjectSpelling>()
                     : [AggregateSubjectSpelling.Direct])
        foreach (var guarded in new[] { false, true })
        foreach (var route in Enum.GetValues<AggregateProductRoute>())
        foreach (var missing in new[] { false, true })
        {
            var generic = spelling is AggregateHeadSpelling.GenericOmitted or AggregateHeadSpelling.GenericExplicit;
            var stem = kind == AggregateProductKind.Shape ? "Shape" : "Entity";
            var declared = generic ? "Generic" + stem : stem + "Pt";
            var closed = generic ? declared + "<Boolean>" : declared;
            var subjectType = !generic || subjectSpelling == AggregateSubjectSpelling.Direct
                ? closed
                : "Generic" + stem + "Subject"
                  + (subjectSpelling == AggregateSubjectSpelling.AliasOfAlias ? "Alias" : "");
            var head = spelling switch
            {
                AggregateHeadSpelling.Alias => stem + "Point",
                AggregateHeadSpelling.Bare => "",
                AggregateHeadSpelling.GenericOmitted => declared,
                AggregateHeadSpelling.GenericExplicit => closed,
                _ => declared,
            };
            var box = generic
                ? "Generic" + stem
                  + (subjectSpelling == AggregateSubjectSpelling.Direct ? "" : "Subject"
                    + (subjectSpelling == AggregateSubjectSpelling.AliasOfAlias ? "Alias" : ""))
                  + "Box"
                : stem + "Box";
            var subject = route == AggregateProductRoute.Direct ? "aggregate" : $"{box}.Holds(aggregate)";
            string Pattern(string fields) => head.Length == 0 ? $"{{ {fields} }}" : $"{head} {{ {fields} }}";
            var wrap = route == AggregateProductRoute.Direct
                ? (Func<string, string>)(pattern => pattern)
                : pattern => $"Holds {{ Value: {pattern} }}";
            var name = $"Cell{kind}{spelling}{subjectSpelling}{(guarded ? "Guarded" : "Unguarded")}{route}{(missing ? "Missing" : "Total")}";
            var third = missing ? "> 0" : ">= 0";
            var guard = guarded ? "    _ when flag => 99\n" : "";
            var empty = route == AggregateProductRoute.Nested ? "    Empty => 0\n" : "";
            var rendered = $$"""
                pure {{name}}(aggregate: {{subjectType}}, flag: Boolean): Integer {
                  return match {{subject}} {
                {{guard}}    {{wrap(Pattern("X: < 0, Y: _"))}} => 1
                    {{wrap(Pattern("X: >= 0, Y: true"))}} => 2
                    {{wrap(Pattern($"X: {third}, Y: false"))}} => 3
                {{empty}}  };
                }

                """.ReplaceLineEndings("\n");
            var start = source.ToString().Count(ch => ch == '\n') + 1;
            source.Append(rendered);
            cells.Add(new AggregateHeadCell(
                name, start, start + rendered.Count(ch => ch == '\n'), missing, guarded,
                kind, spelling, subjectSpelling, route));
        }

        var parsed = TrulicParser.Parse(source.ToString());
        var analysis = SemanticAnalyzer.Analyze([parsed]);
        foreach (var cell in cells)
        {
            var codes = analysis.Diagnostics
                .Where(d => d.Location.Line >= cell.StartLine && d.Location.Line <= cell.EndLine)
                .Select(d => d.Code)
                .ToList();
            if (!cell.Missing)
            {
                var unexpected = codes.Where(code => code is
                        DiagnosticCodes.NonExhaustiveValueMatch or
                        DiagnosticCodes.NonExhaustiveVariantMatch or
                        DiagnosticCodes.GuardedArmCannotCloseMatch)
                    .ToList();
                var function = analysis.Modules.Single().Declarations.OfType<FunctionDecl>()
                    .Single(declaration => declaration.Name == cell.Name);
                var rewrittenMatch = Assert.IsType<MatchExpr>(
                    function.Body!.Statements.OfType<ReturnStatement>().Single().Value);
                Assert.True(unexpected.Count == 0,
                    $"{cell.Name}: {string.Join(", ", unexpected)}; "
                    + string.Join(" | ", rewrittenMatch.Arms.Select(arm =>
                        TrulicExpressionFormatter.Format(arm.Pattern))));
            }
            else if (cell.Route == AggregateProductRoute.Nested)
            {
                Assert.Contains(DiagnosticCodes.NonExhaustiveVariantMatch, codes);
            }
            else
            {
                Assert.Contains(
                    cell.Guarded
                        ? DiagnosticCodes.GuardedArmCannotCloseMatch
                        : DiagnosticCodes.NonExhaustiveValueMatch,
                    codes);
            }
        }

        var emitted = CodeGenPipeline.EmitProject(
            analysis.Modules, ["AggregateProductHeads.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "AggregateProductHeads_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "Aggregate product head grid failed to compile");
        var functions = Assembly.Load(pe.ToArray())
            .GetType("Test.AggregateProductHeads.AggregateProductHeadsFunctions")!;
        foreach (var cell in cells)
        {
            var method = functions.GetMethod(cell.Name)!;
            var generic = cell.HeadSpelling is AggregateHeadSpelling.GenericOmitted
                or AggregateHeadSpelling.GenericExplicit;
            var stem = cell.Kind == AggregateProductKind.Shape ? "Shape" : "Entity";
            var declaredName = generic ? "Generic" + stem : stem + "Pt";
            var declared = functions.Assembly.GetTypes().Single(type => type.Name == declaredName
                || type.Name == declaredName + "`1");
            if (generic) declared = declared.MakeGenericType(typeof(bool));
            object aggregate = cell.Kind == AggregateProductKind.Shape
                ? Activator.CreateInstance(declared, 0L, false)!
                : Activator.CreateInstance(declared, 1L, 0L, false)!;
            if (cell.SubjectSpelling != AggregateSubjectSpelling.Direct)
            {
                var alias = functions.Assembly.GetTypes().Single(type =>
                    type.Name == "Generic" + stem + "Subject");
                aggregate = alias.GetMethod("Create")!.Invoke(null, [aggregate])!;
                if (cell.SubjectSpelling == AggregateSubjectSpelling.AliasOfAlias)
                {
                    var aliasOfAlias = functions.Assembly.GetTypes().Single(type =>
                        type.Name == "Generic" + stem + "SubjectAlias");
                    aggregate = aliasOfAlias.GetMethod("Create")!.Invoke(null, [aggregate])!;
                }
            }
            if (cell.Missing)
            {
                var thrown = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, [aggregate, false]));
                Assert.IsType<InvalidOperationException>(thrown.InnerException);
            }
            else
            {
                Assert.Equal(3L, method.Invoke(null, [aggregate, false]));
            }
        }
    }

    [Theory]
    [InlineData(AggregateProductKind.Shape, AggregateProductRoute.Direct, false)]
    [InlineData(AggregateProductKind.Shape, AggregateProductRoute.Direct, true)]
    [InlineData(AggregateProductKind.Shape, AggregateProductRoute.Nested, false)]
    [InlineData(AggregateProductKind.Shape, AggregateProductRoute.Nested, true)]
    [InlineData(AggregateProductKind.Entity, AggregateProductRoute.Direct, false)]
    [InlineData(AggregateProductKind.Entity, AggregateProductRoute.Direct, true)]
    [InlineData(AggregateProductKind.Entity, AggregateProductRoute.Nested, false)]
    [InlineData(AggregateProductKind.Entity, AggregateProductRoute.Nested, true)]
    public void AggregateProducts_AgreeAtDirectAndNestedSites(
        AggregateProductKind kind, AggregateProductRoute route, bool missing)
    {
        var declaration = kind == AggregateProductKind.Shape
            ? "shape Pt {\n  X: Integer\n  Y: Boolean\n}"
            : "entity Pt(Id) {\n  Id: Integer\n  X: Integer\n  Y: Boolean\n}";
        var parameter = route == AggregateProductRoute.Direct ? "p: Pt" : "p: Box";
        var head = route == AggregateProductRoute.Direct ? "Pt" : "Holds { Value: Pt";
        var tail = route == AggregateProductRoute.Direct ? "" : " }";
        var third = missing ? "> 0" : ">= 0";
        var empty = route == AggregateProductRoute.Nested ? "    Empty => 0\n" : "";
        var guarded = route == AggregateProductRoute.Direct ? "    _ when p.X == 5 => 9\n" : "";
        var source = $$"""
            module Test.AggregateProduct
            {{declaration}}
            union Box { Holds(Value: Pt), Empty }
            pure Pick({{parameter}}): Integer {
              return match p {
                {{head}} { X: < 0, Y: _ }{{tail}} => 1
                {{head}} { X: >= 0, Y: true }{{tail}} => 2
                {{head}} { X: {{third}}, Y: false }{{tail}} => 3
            {{empty}}{{guarded}}  };
            }
            """;
        var measured = Measure(
            source,
            "Test.AggregateProduct.AggregateProductFunctions",
            "Pick",
            method =>
            {
                var assembly = method.DeclaringType!.Assembly;
                var point = assembly.GetTypes().Single(type => type.Name == "Pt");
                object Point(long x, bool y) => kind == AggregateProductKind.Shape
                    ? Activator.CreateInstance(point, x, y)!
                    : Activator.CreateInstance(point, 1L, x, y)!;
                object Wrap(object value)
                {
                    if (route == AggregateProductRoute.Direct) return value;
                    var holds = assembly.GetTypes().Single(type => type.Name == "Holds");
                    return Activator.CreateInstance(holds, value)!;
                }
                return DriveScalar(method,
                [
                    Wrap(Point(-1, false)),
                    Wrap(Point(0, true)),
                    Wrap(Point(0, false)),
                    Wrap(Point(1, false)),
                ]);
            });

        var expected = route == AggregateProductRoute.Direct && missing
            ? Verdict.Refused
            : Verdict.Agree;
        AssertVerdict($"aggregate-product/{kind}/{route}/{(missing ? "missing" : "total")}",
            expected, measured, source);
    }

    [Theory]
    [InlineData(SignedZeroSite.Scalar, false)]
    [InlineData(SignedZeroSite.Scalar, true)]
    [InlineData(SignedZeroSite.Product, false)]
    [InlineData(SignedZeroSite.Product, true)]
    [InlineData(SignedZeroSite.Option, false)]
    [InlineData(SignedZeroSite.Option, true)]
    public void SignedZeroEndpoints_PreserveEveryRepresentableCell(
        SignedZeroSite site, bool adjacent)
    {
        var upper = adjacent ? "0.0000000000000000000000000001" : "1.0";
        var source = site switch
        {
            SignedZeroSite.Scalar => $$"""
                module Test.SignedZero
                pure Pick(value: Decimal): Integer {
                  return match value {
                    <= (-0.0) => 1
                    >= {{upper}} => 2
                  };
                }
                """,
            SignedZeroSite.Product => $$"""
                module Test.SignedZero
                union U { P(X: Decimal, Y: Boolean) }
                pure Pick(value: U): Integer {
                  return match value {
                    P { X: <= (-0.0), Y: _ } => 1
                    P { X: >= {{upper}}, Y: _ } => 2
                  };
                }
                """,
            _ => $$"""
                module Test.SignedZero
                pure Pick(value: Option<Decimal>): Integer {
                  return match value {
                    Some(<= (-0.0)) => 1
                    Some(>= {{upper}}) => 2
                    None => 0
                    {{(adjacent ? "" : "_ => 3")}}
                  };
                }
                """,
        };
        var measured = Measure(
            source,
            "Test.SignedZero.SignedZeroFunctions",
            "Pick",
            method =>
            {
                IReadOnlyList<object> values = site switch
                {
                    SignedZeroSite.Scalar => [-1m, 0m, 0.5m, 1m],
                    SignedZeroSite.Product =>
                    [
                        Activator.CreateInstance(method.DeclaringType!.Assembly.GetTypes()
                            .Single(type => type.Name == "P"), -1m, true)!,
                        Activator.CreateInstance(method.DeclaringType!.Assembly.GetTypes()
                            .Single(type => type.Name == "P"), 0.5m, false)!,
                        Activator.CreateInstance(method.DeclaringType!.Assembly.GetTypes()
                            .Single(type => type.Name == "P"), 1m, true)!,
                    ],
                    _ =>
                    [
                        Trulic.Runtime.Option.None<decimal>(),
                        Trulic.Runtime.Option.Some(-1m),
                        Trulic.Runtime.Option.Some(0.5m),
                        Trulic.Runtime.Option.Some(1m),
                    ],
                };
                return DriveScalar(method, values);
            });

        AssertVerdict($"decimal-signed-zero/{site}/{(adjacent ? "adjacent" : "gap")}",
            Verdict.Agree, measured, source);
    }

    /// <summary>How the check side and the run-time side line up for one cell.</summary>
    public enum Verdict
    {
        /// <summary>The emitted code compiles, answers correctly, and the check warns exactly when an input throws.</summary>
        Agree,

        /// <summary>Analysis refused the program, so nothing was emitted and nothing runs.</summary>
        Refused,

        /// <summary>The check is silent and an input reaches the synthesised throw.</summary>
        SilentButThrows,

        /// <summary>The check warns and no input reaches the throw.</summary>
        WarnsButTotal,

        /// <summary>An input takes an arm the language does not select for it.</summary>
        WrongAnswer,

        /// <summary>Roslyn refused the emitted code.</summary>
        EmitRefused,
    }

    /// <summary>
    /// The codes this grid reads as "the check reports this match non-exhaustive
    /// or unreachable". A diagnostic outside this set on a grid fixture fails by
    /// NAME rather than flipping a cell, so an unrelated rule added later is a
    /// legible failure instead of a quiet reclassification.
    /// </summary>
    private static readonly string[] CoverageCodes =
    [
        DiagnosticCodes.NonExhaustiveMatch,
        DiagnosticCodes.NonExhaustiveVariantMatch,
        DiagnosticCodes.GuardedArmCannotCloseMatch,
        DiagnosticCodes.NonExhaustiveValueMatch,
        DiagnosticCodes.RedundantVariantMatchArm,
        DiagnosticCodes.UnreachableMatchArm,
    ];

    /// <summary>
    /// What a disagreement COSTS. The verdicts are not peers: some are the
    /// compiler saying too much, and some are the compiler blessing an answer
    /// the language does not give — a wrong <c>Verified</c>.
    /// </summary>
    public enum Cost
    {
        /// <summary>The compiler reports a defect that is not there, or refuses a program.</summary>
        OverReports,

        /// <summary>The compiler is silent, or agrees, over a program that is wrong.</summary>
        Unsound,
    }

    /// <summary>
    /// The cost is a FUNCTION of the verdict, not a column beside it. Carried as
    /// data it would need a biconditional to bite: a row written
    /// <c>(WrongAnswer, OverReports)</c> satisfies an implication in either
    /// direction and still vanishes from the unsound set, which is the state
    /// this axis exists to name.
    /// </summary>
    public static Cost CostOf(Verdict verdict) => verdict switch
    {
        Verdict.WrongAnswer or Verdict.SilentButThrows => Cost.Unsound,
        Verdict.Agree or Verdict.Refused or Verdict.WarnsButTotal or Verdict.EmitRefused =>
            Cost.OverReports,
        _ => throw new ArgumentOutOfRangeException(
            nameof(verdict), verdict, "A verdict with no cost cannot grade itself harmless."),
    };

    /// <summary>
    /// Every cell whose verdict is not <see cref="Verdict.Agree"/> or
    /// <see cref="Verdict.Refused"/>, with the issue that
    /// explains it. A cell absent from here must agree — see
    /// <see cref="EveryKnownDisagreement_NamesACellTheGridGenerates"/> for what
    /// bounds that claim, and <see cref="TheUnsoundCells_AreExactlyThese"/> for
    /// which of them is a wrong answer rather than a spurious one.
    /// </summary>
    private static readonly Dictionary<string, (Verdict Verdict, int Issue)> KnownDisagreements =
        new(StringComparer.Ordinal)
        {
            // A nested union's variant set is declined: the QUALIFIED spelling
            // now lowers to the variant's type pattern, so the closed set is
            // total at run time while TRULIC2077 still asks for a fallback.
            // The missing-value twin agrees.

            // The BARE spelling names the variant (#1134), so it reads as the
            // qualified one: the closed set is total at run time while
            // TRULIC2077 still asks for a fallback, and the missing-value twin
            // agrees.

            // A relational pair partitions the field, but deciding that needs an
            // interval solver rather than a closure form, so the owner declines
            // and TRULIC2077 over-fires. The near-miss twin agrees, which shows
            // the decline is the whole of the gap.

            // The CROSS of two closed fields. The owner credits ONE varying
            // field, because two need the product of their domains, and it
            // computes no product. Same cost as the relational decline.

            // Primitive alias sub-patterns now emit through their base value.
            // The closed relational and cross forms retain the coverage
            // owner's existing inability to credit a complete constrained set.
            // The Option closure now reads through the alias wrapper at emission
            // (#1146), so its closed form is total at run time while TRULIC2077
            // still asks for a fallback, as the Boolean one is.
            // The missing-None form has no entry: it compiles through the alias
            // wrapper and both tiers reject the omitted value.
        };

    /// <summary>
    /// The issues a disagreement may cite. Written down rather than reflected
    /// because no accessor in this tree lists open issues; what the gate can
    /// take is that a cell never cites a number nobody chose.
    /// </summary>
    private static readonly int[] CitableIssues = [688];

    // -----------------------------------------------------------------------
    // The population, and what bounds it
    // -----------------------------------------------------------------------

    /// <summary>
    /// Each family's exact size. A computed baseline absorbs a new cell into an
    /// existing rule and passes, so the count is the only thing that can report
    /// a population moved.
    /// </summary>
    [Fact]
    public void EveryFamily_HasTheSizeItsAxesAdmit()
    {
        var byArity = MatchCoverageGrid.Cells
            .GroupBy(c => c.Variant.Arity)
            .ToDictionary(g => g.Key, g => g.Count());

        // Arity 0: three heads that name the variant (bare, qualified, and
        // with a name that binds it), one field value, three guards.
        Assert.Equal(3 * 1 * 3, byArity[0]);
        // Arity 1: the same three heads plus positional and braced, each with
        // three field patterns, over three guards.
        Assert.Equal((3 * 1 + 2 * 3) * 3, byArity[1]);
        // Arity 2: ADR-0013 drops the positional head.
        Assert.Equal((3 * 1 + 1 * 3) * 3, byArity[2]);
        Assert.Equal(54, MatchCoverageGrid.Cells.Count);

        // Sixteen closure forms, two declared-type routes, both directions.
        Assert.Equal(16 * 2 * 2, MatchCoverageGrid.ClosureCells.Count);

        // Fifteen hand-listed controls retain their constrained-pattern meaning.
        // The total-pattern axis derives two forms from every scalar member
        // pattern owner.
        Assert.Equal(15, ScalarSources.Count);
        Assert.Equal(2 * ScalarMemberPatterns.Scalars.Count, DerivedScalarSources.Length);

        // The type-case family is hand-listed for the same reason.
        Assert.Equal(3, TypeCaseSources.Count);
    }

    /// <summary>
    /// The shape population is bounded by the SUBJECT rather than by this file:
    /// every AST node kind the coverage owner discriminates must appear in a
    /// cell's pattern. A node kind added to <c>MatchArmSubsumption</c> that the
    /// generator cannot spell fails this, instead of disappearing from a grid
    /// that still looks complete.
    /// </summary>
    [Fact]
    public void EveryPatternKindTheCoverageOwnerReads_IsSpelledByACell()
    {
        var owner = typeof(MatchArmSubsumption);

        // TRANSITIVE from the three entry points, not a list of helpers: a gate
        // that names the methods it reads defines its own population.
        // `IlProbe.DispatchedAstTypeNamesFrom` walks every call edge that stays
        // inside the owner, nested types included.
        var read = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in new[] { "CoveredVariants", "ClosedByUnguardedArms", "LiveArms" })
        {
            foreach (var method in owner.GetMethods(BindingFlags.Public | BindingFlags.Static)
                         .Where(m => m.Name == entry))
            {
                read.UnionWith(IlProbe.DispatchedAstTypeNamesFrom(method, owner));
            }
        }

        var spelled = MatchCoverageGrid.Cells
            .Select(c => TrulicParser.Parse(MatchCoverageGrid.Source(c)))
            .Concat(MatchCoverageGrid.ClosureCells
                .Select(c => TrulicParser.Parse(MatchCoverageGrid.Source(c))))
            .Concat(TypeCaseSources.Values.Select(TrulicParser.Parse))
            .Append(TrulicParser.Parse(IntegerBoundarySource))
            .SelectMany(m => PatternsOf(m).Select(p => p.GetType().Name))
            .ToHashSet(StringComparer.Ordinal);

        Assert.Empty(read.Except(spelled).OrderBy(n => n, StringComparer.Ordinal));
    }

    /// <summary>
    /// Every node under every arm pattern, SUB-PATTERNS INCLUDED. The closure
    /// rule discriminates one level down — a `true` literal, a `Some`, a `None`
    /// — so reading the arm's top node alone would leave those kinds outside
    /// the axis while the attribute claims to close it.
    /// </summary>
    private static IEnumerable<AstNode> PatternsOf(ModuleDecl module) =>
        module.Declarations
            .OfType<FunctionDecl>()
            .SelectMany(f => Descend(f.Body))
            .OfType<MatchExpr>()
            .SelectMany(m => m.Arms)
            .SelectMany(a => Descend(a.Pattern));

    private static IEnumerable<AstNode> Descend(AstNode? node)
    {
        if (node is null) yield break;
        yield return node;
        foreach (var child in AstWalk.Children(node))
            foreach (var deep in Descend(child))
                yield return deep;
    }

    // -----------------------------------------------------------------------
    // The shape family
    // -----------------------------------------------------------------------

    public static TheoryData<string> ShapeCells()
    {
        var data = new TheoryData<string>();
        foreach (var cell in MatchCoverageGrid.Cells) data.Add(cell.Id);
        return data;
    }

    [Theory]
    [MemberData(nameof(ShapeCells))]
    public void AShapeCell_AgreesBetweenCheckAndRunTime(string id)
    {
        var cell = MatchCoverageGrid.Cells.Single(c => c.Id == id);
        var source = MatchCoverageGrid.Source(cell);

        // The AXIS decides what to expect, never the measurement. Only a guard
        // with nothing unguarded behind it leaves the match unclosed, and
        // TRULIC2097 is an error, so that is the one shape cell analysis
        // refuses. A cell that stops being emitted therefore fails here rather
        // than passing as "refused, so nothing to compare".
        var expected = cell.Guard == MatchCoverageGrid.GuardForm.Guarded
            ? Verdict.Refused
            : Verdict.Agree;

        var measured = Measure(
            source, "Test.CoverageGrid.CoverageGridFunctions", "Area",
            method => DriveShape(cell, method));
        AssertVerdict("shape/" + id, expected, measured, source);

        // The axis says what the arm set covers; the compiler says what it
        // reported. Both sides are needed: a cell where the emitter dropped the
        // arm would agree with the run time and still be wrong.
        if (measured.Verdict == Verdict.Agree)
            Assert.Equal(!cell.ArmSetCoversTheVariant, measured.CheckReportsNonExhaustive);
    }

    // -----------------------------------------------------------------------
    // The closure family
    // -----------------------------------------------------------------------

    public static TheoryData<string> ClosureCells()
    {
        var data = new TheoryData<string>();
        foreach (var cell in MatchCoverageGrid.ClosureCells) data.Add(cell.Id);
        return data;
    }

    [Theory]
    [MemberData(nameof(ClosureCells))]
    public void AClosureCell_AgreesBetweenCheckAndRunTime(string id)
    {
        var cell = MatchCoverageGrid.ClosureCells.Single(c => c.Id == id);
        var source = MatchCoverageGrid.Source(cell);
        var inputs = MatchCoverageGrid.InputsFor(cell);

        var measured = Measure(
            source, "Test.CoverageClosure.CoverageClosureFunctions", "Pick",
            method => DriveClosure(method, inputs));

        AssertVerdict("closure/" + id, Verdict.Agree, measured, source);

        // The axis says whether the set closes the field; the compiler says
        // whether it reported the variant uncovered.
        if (measured.Verdict == Verdict.Agree)
        {
            Assert.Equal(
                cell.Completeness == MatchCoverageGrid.Completeness.OneValueMissing,
                measured.CheckReportsNonExhaustive);
        }
    }

    // -----------------------------------------------------------------------
    // The scalar family
    // -----------------------------------------------------------------------

    public static TheoryData<string> ScalarCells()
    {
        var data = new TheoryData<string>();
        foreach (var id in ScalarSources.Keys.OrderBy(k => k, StringComparer.Ordinal)) data.Add(id);
        return data;
    }

    private static readonly Dictionary<string, (string Source, object[] Values)> ScalarSources =
        new(StringComparer.Ordinal)
        {
            // A field pattern over a built-in scalar reads a member the
            // language declares on it (§4.7.6, #1249): `Date.Year` is a time
            // component (#1106) and `String.Length` a value member. A pattern
            // whose every field binds matches every value, so the arm is total
            // and no fallback is synthesised (#688). A host-only member
            // (`Uuid { Variant: v }`) is refused at analysis, so it has no
            // cell here.
            ["Date/total-member"] = ("""
                module Test.ScalarCoverage

                pure Kind(d: Date): Integer {
                  return match d {
                    Date { Year: y } => 1
                  };
                }
                """, [new DateOnly(2026, 1, 20), new DateOnly(1, 1, 1)]),

            ["Date/constrained-member"] = ("""
                module Test.ScalarCoverage

                pure Kind(d: Date): Integer {
                  return match d {
                    Date { Year: 2026 } => 1
                  };
                }
                """, [new DateOnly(2026, 1, 20), new DateOnly(1, 1, 1)]),

            ["String/total-member"] = ("""
                module Test.ScalarCoverage

                pure Kind(s: String): Integer {
                  return match s {
                    String { Length: n } => 1
                  };
                }
                """, ["", "ab"]),

            ["String/constrained-member"] = ("""
                module Test.ScalarCoverage

                pure Kind(s: String): Integer {
                  return match s {
                    String { Length: 0 } => 1
                  };
                }
                """, ["", "ab"]),

            ["Integer/closed-intervals"] = ("""
                module Test.ScalarCoverage
                pure Kind(n: Integer): Integer {
                  return match n {
                    > 0 => 1
                    <= 0 => 2
                  };
                }
                """, [long.MinValue, -1L, 0L, 1L, long.MaxValue]),

            ["Integer/zero-gap"] = ("""
                module Test.ScalarCoverage
                pure Kind(n: Integer): Integer {
                  return match n {
                    > 0 => 1
                    < 0 => 2
                  };
                }
                """, [-1L, 0L, 1L]),

            ["Integer/upper-bound"] = ("""
                module Test.ScalarCoverage
                pure Kind(n: Integer): Integer {
                  return match n {
                    <= 9223372036854775807 => 1
                  };
                }
                """, [long.MinValue, 0L, long.MaxValue]),

            // The same two shapes over the dense numeric domains: Decimal up to
            // its host range, Rational with no bound, so a value past every
            // Decimal and a value with no decimal form both reach an arm.
            ["Decimal/closed-intervals"] = ("""
                module Test.ScalarCoverage
                pure Kind(n: Decimal): Integer {
                  return match n {
                    > 0.0 => 1
                    <= 0.0 => 2
                  };
                }
                """, [decimal.MinValue, -1m, 0m, 1m, decimal.MaxValue]),

            ["Decimal/zero-gap"] = ("""
                module Test.ScalarCoverage
                pure Kind(n: Decimal): Integer {
                  return match n {
                    > 0.0 => 1
                    < 0.0 => 2
                  };
                }
                """, [-1m, 0m, 1m]),

            ["Rational/closed-intervals"] = ("""
                module Test.ScalarCoverage
                pure Kind(n: Rational): Integer {
                  return match n {
                    > 0 => 1
                    <= 0 => 2
                  };
                }
                """, [
                    new Trulic.Runtime.Rational(-System.Numerics.BigInteger.Pow(10, 40)),
                    new Trulic.Runtime.Rational(-1, 3),
                    new Trulic.Runtime.Rational(0),
                    new Trulic.Runtime.Rational(1, 3),
                    new Trulic.Runtime.Rational(System.Numerics.BigInteger.Pow(10, 40)),
                ]),

            ["Rational/zero-gap"] = ("""
                module Test.ScalarCoverage
                pure Kind(n: Rational): Integer {
                  return match n {
                    > 0 => 1
                    < 0 => 2
                  };
                }
                """, [
                    new Trulic.Runtime.Rational(-1, 3),
                    new Trulic.Runtime.Rational(0),
                    new Trulic.Runtime.Rational(1, 3),
                ]),

            // The 29-digit boundary has no Decimal form; rounded to one, it
            // would meet the second arm and hide the values between them.
            ["Rational/exact-boundary"] = ("""
                module Test.ScalarCoverage
                pure Kind(n: Rational): Integer {
                  return match n {
                    <= 0.12345678901234567890123456789 => 1
                    > 0.1234567890123456789012345679 => 2
                  };
                }
                """, [
                    new Trulic.Runtime.Rational(0),
                    Trulic.Runtime.Rational.ParseExact("0.123456789012345678901234567895"),
                    new Trulic.Runtime.Rational(1),
                ]),

            // The largest Decimal is a Rational like any other, not an end.
            ["Rational/past-every-decimal"] = ("""
                module Test.ScalarCoverage
                pure Kind(n: Rational): Integer {
                  return match n {
                    <= 79228162514264337593543950335 => 1
                  };
                }
                """, [
                    new Trulic.Runtime.Rational(0),
                    new Trulic.Runtime.Rational(System.Numerics.BigInteger.Pow(10, 40)),
                ]),

            ["String/open-literals"] = ("""
                module Test.ScalarCoverage
                pure Kind(s: String): Integer {
                  return match s {
                    "<open>" => 1
                    "<OPEN>" => 2
                    _ => 3
                  };
                }
                """, ["<open>", "<OPEN>", "other"]),

            ["OptionBoolean/recursive-emission"] = ("""
                module Test.ScalarCoverage
                pure Kind(value: Option<Boolean>): Integer {
                  return match value {
                    Some(true) => 1
                    Some(false) => 2
                    None => 3
                  };
                }
                """, [
                    Trulic.Runtime.Option.Some(true),
                    Trulic.Runtime.Option.Some(false),
                    Trulic.Runtime.Option.None<bool>(),
                ]),
        };

    private sealed record DerivedScalarSource(string Id, string Source);

    internal static readonly IReadOnlyDictionary<string, string> ScalarSamples =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Boolean"] = "true",
            ["Bytes"] = "Bytes.FromHex(\"0102\")",
            ["CalendarDuration"] = "CalendarDuration.Months(1)",
            ["Date"] = "\"2026-01-31\"",
            ["Decimal"] = "1.5",
            ["Duration"] = "\"PT1H\"",
            ["Instant"] = "\"2026-01-01T00:00:00Z\"",
            ["Integer"] = "42",
            ["Rational"] = "1.5",
            ["LocalDateTime"] = "\"2026-01-31T09:30:00\"",
            ["String"] = "\"value\"",
            ["Time"] = "\"12:34:56\"",
            ["Uuid"] = "\"6f9619ff-8b86-d011-b42d-00cf4fc964ff\"",
            ["Zone"] = "Zone.Utc",
        };

    private static readonly DerivedScalarSource[] DerivedScalarSources =
        ScalarMemberPatterns.Scalars
            .OrderBy(scalar => scalar, StringComparer.Ordinal)
            .SelectMany(scalar => new[]
            {
                DerivedScalar(scalar, "empty", $"{scalar} {{ }}"),
                DerivedScalar(scalar, "one-binding",
                    $"{scalar} {{ {ScalarMemberPatterns.MembersOf(scalar)[0]}: bound }}"),
            })
            .ToArray();

    private static DerivedScalarSource DerivedScalar(string scalar, string form, string pattern) =>
        new($"{scalar}/{form}", $$"""
            module Test.ScalarCoverage

            pure Kind(value: {{scalar}}): Integer {
              return match value {
                {{pattern}} => 1
              };
            }

            pure Run(): Integer {
              return Kind({{ScalarSamples[scalar]}});
            }
            """.ReplaceLineEndings("\n"));

    [Theory]
    [MemberData(nameof(ScalarCells))]
    public void AScalarCell_AgreesBetweenCheckAndRunTime(string id)
    {
        var (source, values) = ScalarSources[id];
        var measured = Measure(
            source,
            "Test.ScalarCoverage.ScalarCoverageFunctions",
            "Kind",
            method => DriveScalar(method, values));

        // No scalar cell carries a guard, so none of them is refused at
        // analysis; the expectation comes from the family, not from the run.
        AssertVerdict("scalar/" + id, Verdict.Agree, measured, source);
    }

    public static TheoryData<string> DerivedScalarCells()
    {
        var data = new TheoryData<string>();
        foreach (var cell in DerivedScalarSources) data.Add(cell.Id);
        return data;
    }

    [Theory]
    [MemberData(nameof(DerivedScalarCells))]
    public void EveryScalarTotalMemberPattern_AgreesBetweenCheckAndRunTime(string id)
    {
        Assert.Equal(
            ScalarMemberPatterns.Scalars.OrderBy(scalar => scalar, StringComparer.Ordinal),
            ScalarSamples.Keys.OrderBy(scalar => scalar, StringComparer.Ordinal));
        Assert.All(ScalarMemberPatterns.Scalars,
            scalar => Assert.NotEmpty(ScalarMemberPatterns.MembersOf(scalar)));

        var cell = DerivedScalarSources.Single(candidate => candidate.Id == id);
        var measured = Measure(
            cell.Source,
            "Test.ScalarCoverage.ScalarCoverageFunctions",
            "Run",
            method =>
            {
                var (threw, answer) = Throws(method, []);
                return new Drive(threw, Equals(answer, 1L) ? null : $"answered {answer}, expected 1");
            });

        AssertVerdict("scalar-derived/" + id, Verdict.Agree, measured, cell.Source);
        Assert.False(measured.CheckReportsNonExhaustive, id);
    }

    [Fact]
    public void AFullUnionCover_KeepsTheExplicitWildcardForTheHostNullCase()
    {
        const string source = """
            module Test.ReferenceFallback
            union Shape {
              Rect(Width: Integer, Height: Integer)
              Circle(Radius: Integer)
            }
            pure Pick(value: Shape): Integer {
              return match value {
                Rect { Width: w, Height: h } => 1
                Circle(r) => 2
                _ => 0
              };
            }
            """;
        var measured = Measure(
            source,
            "Test.ReferenceFallback.ReferenceFallbackFunctions",
            "Pick",
            method =>
            {
                var (threw, answer) = Throws(method, [null!]);
                return new Drive(threw, Equals(answer, 0L) ? null : $"null answered {answer}");
            });

        AssertVerdict("reference-fallback/full-cover", Verdict.Agree, measured, source);
    }

    [Theory]
    [InlineData("_", "Option/wildcard")]
    [InlineData("rest", "Option/binder")]
    public void AnOptionCover_ReportsEitherDeadFallbackSpelling(string fallback, string id)
    {
        var source = $$"""
            module Test.OptionFallback
            pure Pick(value: Option<Boolean>): Integer {
              return match value {
                Some(true) => 1
                Some(false) => 2
                None => 3
                {{fallback}} => 4
              };
            }
            """;
        var measured = Measure(
            source,
            "Test.OptionFallback.OptionFallbackFunctions",
            "Pick",
            method => DriveScalar(method, [
                Trulic.Runtime.Option.Some(true),
                Trulic.Runtime.Option.Some(false),
                Trulic.Runtime.Option.None<bool>(),
            ]));

        AssertVerdict("explicit-fallback/" + id, Verdict.WarnsButTotal, measured, source);
    }

    [Fact]
    public void AnOptionClosingPrefix_DropsALaterSomeBinder()
    {
        const string source = """
            module Test.OptionPrefix
            pure Pick(value: Option<Boolean>): Integer {
              return match value {
                None => 0
                Some(true) => 1
                Some(false) => 2
                Some(rest) => 3
              };
            }
            """;
        var measured = Measure(
            source,
            "Test.OptionPrefix.OptionPrefixFunctions",
            "Pick",
            method => DriveScalar(method, [
                Trulic.Runtime.Option.None<bool>(),
                Trulic.Runtime.Option.Some(true),
                Trulic.Runtime.Option.Some(false),
            ]));

        AssertVerdict("option-prefix/dead-some", Verdict.WarnsButTotal, measured, source);
    }

    [Theory]
    [InlineData("> 0.0 => 1\n    >= 0.0 => 2\n    < 0.0 => 3\n    1.0 => 4", "_")]
    [InlineData(">= 0.0 => 1\n    > 0.0 => 2\n    < 0.0 => 3\n    1.0 => 4", "rest")]
    [InlineData("< 0.5 => 1\n    > 0.5 => 2\n    0.5 => 3", "_")]
    [InlineData("> 0.5 => 1\n    < 0.5 => 2\n    0.5 => 3", "rest")]
    public void DecimalEndpointOrder_CrossesTheFallbackSpelling(string prefix, string fallback)
    {
        var source = $$"""
            module Test.DecimalFallback
            pure Pick(value: Decimal): Integer {
              return match value {
                {{prefix}}
                {{fallback}} => 5
              };
            }
            """;
        var measured = Measure(
            source,
            "Test.DecimalFallback.DecimalFallbackFunctions",
            "Pick",
            method => DriveScalar(method, [decimal.MinValue, -1m, 0m, 0.5m, 1m, decimal.MaxValue]));

        AssertVerdict("decimal-order/" + fallback, Verdict.WarnsButTotal, measured, source);
    }

    [Theory]
    [InlineData("<= 0.0 => 1\n    >= 0.0000000000000000000000000001 => 2", "")]
    [InlineData(">= 0.0000000000000000000000000001 => 2\n    <= 0.0 => 1", "")]
    [InlineData("<= 0.5 => 1\n    >= 0.5000000000000000000000000001 => 2", "")]
    [InlineData(">= 0.5000000000000000000000000001 => 2\n    <= 0.5 => 1", "")]
    [InlineData("<= 0.0 => 1\n    >= 0.0000000000000000000000000001 => 2", "_")]
    [InlineData(">= 0.0000000000000000000000000001 => 2\n    <= 0.0 => 1", "rest")]
    public void AdjacentDecimalEndpoints_CompileWithoutAHostGap(string prefix, string fallback)
    {
        var fallbackArm = fallback.Length == 0 ? "" : $"    {fallback} => 3\n";
        var source = $$"""
            module Test.DecimalAdjacentEmit
            pure Pick(value: Decimal): Integer {
              return match value {
                {{prefix}}
            {{fallbackArm}}  };
            }
            """;
        var measured = Measure(
            source,
            "Test.DecimalAdjacentEmit.DecimalAdjacentEmitFunctions",
            "Pick",
            method => DriveScalar(method, [decimal.MinValue, 0m, 0.0000000000000000000000000001m,
                0.5m, 0.5000000000000000000000000001m, decimal.MaxValue]));

        AssertVerdict("decimal-adjacent/" + (fallback.Length == 0 ? "plain" : fallback),
            fallback.Length == 0 ? Verdict.Agree : Verdict.WarnsButTotal, measured, source);
    }

    [Fact]
    public void DecimalSuccessorAtANegativePrecisionBoundary_KeepsTheOnlyMatchingArm()
    {
        const string source = """
            module Test.DecimalSuccessor
            pure Pick(value: Decimal): Integer {
              return match value {
                <= (-7.922816251426433759354395034) => 1
                >= (-7.922816251426433759354395033) => 2
                -7.9228162514264337593543950335 => 3
                _ => 4
              };
            }
            """;

        var measured = Measure(
            source,
            "Test.DecimalSuccessor.DecimalSuccessorFunctions",
            "Pick",
            method =>
            {
                var cells = new[]
                {
                    (-7.922816251426433759354395034m, 1L),
                    (-7.922816251426433759354395033m, 2L),
                    (-7.9228162514264337593543950335m, 3L),
                };
                foreach (var (input, expected) in cells)
                {
                    var actual = method.Invoke(null, [input]);
                    if (!Equals(actual, expected))
                        return new Drive(false, $"{input} answered {actual}, expected {expected}");
                }
                return new Drive(false, null);
            });

        AssertVerdict("Decimal/negative-successor", Verdict.Agree, measured, source);
    }

    [Fact]
    public void AHandlingMatch_KeepsTheFallbackDespiteNumericSuccessArms()
    {
        const string source = """
            module Test.HandlingFallback
            error Problem { Bad }
            pure Risky(n: Integer): Integer
              rejects Problem
              check n != 0 rejects Problem.Bad
              verify "outcomes" {
                (1) == 1
                (0) rejects Problem.Bad
              }
            {
              return n;
            }
            pure Pick(n: Integer): Integer {
              return match Risky(n) {
                Bad => 0
                > 0 => 1
                <= 0 => 2
              };
            }
            """;
        var module = TrulicParser.Parse(source);
        var emitted = string.Concat(CSharpEmitter.Emit(module).Select(file => file.SourceText));
        Assert.Contains("Non-exhaustive match", emitted, StringComparison.Ordinal);

        var measured = Measure(
            source,
            "Test.HandlingFallback.HandlingFallbackFunctions",
            "Pick",
            method => DriveScalar(method, [-1L, 0L, 1L]));
        AssertVerdict("handling-fallback/numeric-arms", Verdict.WarnsButTotal, measured, source);
    }

    // -----------------------------------------------------------------------
    // The type-case family
    // -----------------------------------------------------------------------

    public static TheoryData<string> TypeCaseCells()
    {
        var data = new TheoryData<string>();
        foreach (var id in TypeCaseSources.Keys.OrderBy(k => k, StringComparer.Ordinal)) data.Add(id);
        return data;
    }

    /// <summary>
    /// A union that lists types as its cases, matched by a container case
    /// written with its type arguments, <c>List&lt;Integer&gt; xs</c>, which the
    /// parser reads as a <c>TypeCasePattern</c> (#1241, D8b, review B1). The
    /// subject is driven with a value of each case: an <c>Integer</c> and a
    /// list of one element.
    /// </summary>
    private static readonly Dictionary<string, string> TypeCaseSources =
        new(StringComparer.Ordinal)
        {
            ["container/total"] = """
                module Test.TypeCaseCoverage

                union Amount(Integer, List<Integer>)

                pure Kind(a: Amount): Integer {
                  return match a {
                    Integer n => 1
                    List<Integer> xs => 2
                  };
                }
                """,

            ["container/missing"] = """
                module Test.TypeCaseCoverage

                union Amount(Integer, List<Integer>)

                pure Kind(a: Amount): Integer {
                  return match a {
                    Integer n => 1
                  };
                }
                """,

            ["container/guarded"] = """
                module Test.TypeCaseCoverage

                union Amount(Integer, List<Integer>)

                pure Kind(a: Amount): Integer {
                  return match a {
                    Integer n => 1
                    List<Integer> xs when xs.Length > 1 => 2
                  };
                }
                """,
        };

    private const string IntegerBoundarySource = """
        module Test.IntegerBoundaryCoverage

        pure Pick(n: Integer): Integer {
          return match n {
            >= (-9223372036854775808) => 1
          };
        }
        """;

    [Fact]
    public void AnIntegerBoundaryWithUnaryMinus_ClosesAndCompiles()
    {
        var measured = Measure(
            IntegerBoundarySource,
            "Test.IntegerBoundaryCoverage.IntegerBoundaryCoverageFunctions",
            "Pick",
            method => DriveScalar(method, [long.MinValue, 0L, long.MaxValue]));

        AssertVerdict("integer-boundary/unary-minus", Verdict.Agree, measured, IntegerBoundarySource);
    }

    [Theory]
    [MemberData(nameof(TypeCaseCells))]
    public void ATypeCaseCell_AgreesBetweenCheckAndRunTime(string id)
    {
        var source = TypeCaseSources[id];
        var refused = id == "container/guarded";
        var measured = Measure(
            source,
            "Test.TypeCaseCoverage.TypeCaseCoverageFunctions",
            "Kind",
            method =>
            {
                var amount = method.GetParameters()[0].ParameterType;
                var values = new object[]
                {
                    Activator.CreateInstance(amount, 5L)!,
                    Activator.CreateInstance(amount, Trulic.Runtime.TrulicList.Of(1L))!,
                };
                return DriveScalar(method, values);
            });

        // A guarded arm alone cannot close its case, so the guarded cell is
        // refused at analysis (TRULIC2097), as the shape family's are; the
        // other two agree, the missing case reported and thrown alike.
        AssertVerdict("type-case/" + id, refused ? Verdict.Refused : Verdict.Agree, measured, source);
        Assert.Equal(id != "container/total", measured.CheckReportsNonExhaustive);
    }

    // -----------------------------------------------------------------------
    // The baseline's own gates
    // -----------------------------------------------------------------------

    /// <summary>
    /// Every disagreement names a cell some family generates, and cites an
    /// issue. Without the first half a cell deleted from a family leaves its
    /// entry standing and the evidence silently stops being measured — the
    /// vacuous shape #688 part 1 itself indicts.
    /// </summary>
    [Fact]
    public void EveryKnownDisagreement_NamesACellTheGridGenerates()
    {
        var generated = MatchCoverageGrid.Cells.Select(c => "shape/" + c.Id)
            .Concat(MatchCoverageGrid.ClosureCells.Select(c => "closure/" + c.Id))
            .Concat(ScalarSources.Keys.Select(k => "scalar/" + k))
            .ToHashSet(StringComparer.Ordinal);

        Assert.Empty(KnownDisagreements.Keys.Where(k => !generated.Contains(k))
            .OrderBy(k => k, StringComparer.Ordinal));
        Assert.All(KnownDisagreements,
            entry => Assert.Contains(entry.Value.Issue, CitableIssues));
        Assert.Empty(KnownDisagreements);
    }

    /// <summary>
    /// Which cells are UNSOUND, named rather than counted. A wrong
    /// <c>Verified</c> is not the same kind of thing as a spurious warning, and
    /// a dictionary sorted by key cannot say so — this asserts the unsound set
    /// exactly, so a new one is a decision somebody makes on purpose.
    /// </summary>
    [Fact]
    public void TheUnsoundCells_AreExactlyThese()
    {
        Assert.Equal(
            Array.Empty<string>(),
            KnownDisagreements.Where(e => CostOf(e.Value.Verdict) == Cost.Unsound)
                .Select(e => e.Key).OrderBy(k => k, StringComparer.Ordinal));

        // The WHOLE mapping, verdict by verdict, so the function cannot drift
        // under the set above. Written out rather than read from the enum's
        // member set: `Enum.GetValues<Verdict>()` would make this type an axis
        // site, and `EnumAxisOwnershipTests` groups sites by enum NAME, which
        // another test class in this assembly also uses for a `Verdict`.
        Assert.Equal(Cost.Unsound, CostOf(Verdict.WrongAnswer));
        Assert.Equal(Cost.Unsound, CostOf(Verdict.SilentButThrows));
        Assert.Equal(Cost.OverReports, CostOf(Verdict.WarnsButTotal));
        Assert.Equal(Cost.OverReports, CostOf(Verdict.EmitRefused));
        Assert.Equal(Cost.OverReports, CostOf(Verdict.Agree));
        Assert.Equal(Cost.OverReports, CostOf(Verdict.Refused));
    }

    /// <summary>
    /// The credited closure forms are exactly the domains the owner names, each
    /// with one decision predicate and cells in every direction. The grid's
    /// completeness claim is otherwise prose: a domain added to
    /// <c>MatchArmSubsumption.PayloadFieldDomain</c> would be credited by the
    /// compiler and measured by nothing.
    /// </summary>
    [Fact]
    public void EveryClosureFormThisTypeNames_HasAPredicateAndCells()
    {
        var routes = Enum.GetValues<MatchCoverageGrid.FieldRoute>();
        var completeness = Enum.GetValues<MatchCoverageGrid.Completeness>();
        foreach (var kind in Enum.GetValues<MatchArmSubsumption.CoverageKind>())
        {
            var forms = Enum.GetValues<MatchCoverageGrid.ClosureForm>()
                .Where(form => MatchCoverageGrid.DomainKindOf(form) == kind).ToList();
            Assert.NotEmpty(forms);
            Assert.All(forms, form => Assert.Equal(
                routes.Length * completeness.Length,
                MatchCoverageGrid.ClosureCells.Count(cell => cell.Form == form)));
        }
    }

    // -----------------------------------------------------------------------
    // The harness
    // -----------------------------------------------------------------------

    private sealed record Measurement(
        Verdict Verdict,
        bool CheckReportsNonExhaustive,
        string Detail);

    /// <summary>What driving the emitted function produced.</summary>
    private sealed record Drive(bool Throws, string? WrongAnswer);

    private static void AssertVerdict(string key, Verdict fromTheAxis, Measurement measured, string source)
    {
        var expected = KnownDisagreements.TryGetValue(key, out var known) ? known.Verdict : fromTheAxis;

        Assert.True(
            expected == measured.Verdict,
            $"{key}: expected {expected}, measured {measured.Verdict}.\n{measured.Detail}\n{source}");
    }

    private static Measurement Measure(
        string source,
        string typeName,
        string methodName,
        Func<MethodInfo, Drive> drive)
    {
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);

        // A grid fixture carries no `verify` block, so TRULIC3001 is
        // unavoidable and is the ONE code waived — named, not waived by severity.
        var reported = analysis.Diagnostics
            .Where(d => d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

        var unexpected = reported.Select(d => d.Code).Where(c => !CoverageCodes.Contains(c)).Distinct().ToList();
        Assert.True(unexpected.Count == 0,
            "A code outside the coverage set reached a grid fixture: " + string.Join(", ", unexpected)
            + "\n" + source);

        var nonExhaustive = reported.Count > 0;

        // Drive the raw emitter even for rejected variant gaps to compare its
        // fallback with the coverage verdict; production generation still gates.
        Assert.All(reported.Where(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch),
            d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        if (reported.Any(d => d.Severity == DiagnosticSeverity.Error
                              && d.Code != DiagnosticCodes.NonExhaustiveVariantMatch))
            return new Measurement(Verdict.Refused, nonExhaustive,
                "Analysis refused: " + string.Join(", ", reported.Select(d => d.Code)));

        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "CoverageGrid_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        if (!result.Success || result.Diagnostics.Any(d =>
                d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Warning))
        {
            var ids = result.Diagnostics
                .Where(d => d.Severity is Microsoft.CodeAnalysis.DiagnosticSeverity.Error
                    or Microsoft.CodeAnalysis.DiagnosticSeverity.Warning)
                .Select(d => d.Id).Distinct().OrderBy(i => i, StringComparer.Ordinal);
            return new Measurement(Verdict.EmitRefused, nonExhaustive,
                "Roslyn refused: " + string.Join(" ", ids));
        }

        var assembly = Assembly.Load(peStream.ToArray());
        var functions = assembly.GetType(typeName)
            ?? throw new InvalidOperationException($"{typeName} was not emitted.");
        var method = functions.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{methodName} was not emitted.");

        var driven = drive(method);

        // A wrong answer outranks the agreement reading: check and run time can
        // agree that nothing throws while the program computes the wrong thing.
        if (driven.WrongAnswer is not null)
            return new Measurement(Verdict.WrongAnswer, nonExhaustive, driven.WrongAnswer);

        var verdict = (nonExhaustive, driven.Throws) switch
        {
            (true, true) or (false, false) => Verdict.Agree,
            (false, true) => Verdict.SilentButThrows,
            _ => Verdict.WarnsButTotal,
        };
        return new Measurement(verdict, nonExhaustive,
            $"check={nonExhaustive} throws={driven.Throws}");
    }

    /// <summary>
    /// The shape family drives every value TWICE — with a guard input that
    /// makes the guard true and one that makes it false. Without the false
    /// drive no cell ever reaches "the guard did not fire and nothing else
    /// matched", which is the state TRULIC2097 exists to prevent, and the
    /// fifteen guard cells would read the same if the emitter dropped guards.
    /// </summary>
    private static Drive DriveShape(MatchCoverageGrid.Cell cell, MethodInfo method)
    {
        var assembly = method.DeclaringType!.Assembly;
        var threw = false;
        foreach (var (description, variantName, payload) in MatchCoverageGrid.ValuePopulation)
        {
            var variantType = assembly.GetTypes().Single(t => t.Name == variantName);
            var value = Activator.CreateInstance(variantType, payload.Cast<object>().ToArray());
            foreach (var guardInput in new[] { "y", "n" })
            {
                var (caught, answer) = Throws(method, [value!, guardInput]);
                var expected = cell.Answer(variantName, payload, guardInput == "y");

                // "Did it throw" cannot express a head that binds to the wrong
                // variant, so the ANSWER is compared too — and a throw is right
                // only where the language leaves the value uncovered.
                if (caught)
                {
                    threw = true;
                    if (expected is { } covered)
                        return new Drive(threw, $"{description}/k={guardInput} threw, the language says {covered}");
                    continue;
                }

                if (expected is { } says && !Equals(answer, says))
                    return new Drive(threw, $"{description}/k={guardInput} answered {answer}, the language says {says}");
                if (expected is null)
                    return new Drive(threw, $"{description}/k={guardInput} answered {answer}, the language covers it with no arm");
            }
        }

        return new Drive(threw, null);
    }

    /// <summary>
    /// The closure family asserts the ANSWER, not only whether the program
    /// threw. A nested variant name lowered as a binder answers the wrong arm
    /// and never throws, so "did it throw" cannot express the state.
    /// </summary>
    private static Drive DriveClosure(MethodInfo method, IReadOnlyList<MatchCoverageGrid.ClosureInput> inputs)
    {
        var assembly = method.DeclaringType!.Assembly;
        var threw = false;
        foreach (var input in inputs)
        {
            var value = ClosurePayload(assembly, input);
            var (caught, answer) = Throws(method, [value]);
            if (caught)
            {
                threw = true;

                // Only the value the language leaves uncovered may throw. A
                // retained arm's own input reaching the synthesised fallback is
                // the regression this family exists to catch.
                if (input.Answer is { } covered)
                    return new Drive(threw, $"{input.Description} threw, the language says {covered}");
                continue;
            }
            if (input.Answer is { } expected && !Equals(answer, expected))
                return new Drive(threw, $"{input.Description} answered {answer}, the language says {expected}");
            if (input.Answer is null)
                return new Drive(threw, $"{input.Description} answered {answer}, the language covers it with no arm");
        }
        return new Drive(threw, null);
    }

    private static object ClosurePayload(Assembly assembly, MatchCoverageGrid.ClosureInput input)
    {
        var variantType = assembly.GetTypes().Single(t => t.Name == input.VariantName);
        if (input.First.Length == 0) return Singleton(variantType);
        var parameters = variantType.GetConstructors()[0].GetParameters();
        return Activator.CreateInstance(
            variantType,
            Fit(assembly, input.First, parameters[0].ParameterType),
            Fit(assembly, input.Second, parameters[1].ParameterType))!;
    }

    /// <summary>
    /// One payload value, wrapped when the declared field is an ALIAS. A refined
    /// alias lowers to its own record struct, so the value the field takes is
    /// not the value the closure form is about — which is the whole of why a
    /// sub-pattern over an alias does not compile.
    /// </summary>
    private static object Fit(Assembly assembly, string spelling, Type declared)
    {
        if (spelling.StartsWith("tree-", StringComparison.Ordinal))
        {
            var tree = TreeValue(assembly, spelling);
            if (declared.IsInstanceOfType(tree)) return tree;
            var payload = declared.GetConstructors().Single().GetParameters().Single().ParameterType;
            return Activator.CreateInstance(declared, Fit(assembly, spelling, payload))!;
        }
        if (spelling.StartsWith("some", StringComparison.Ordinal) || spelling == "none")
            return OptionValue(declared, spelling);
        if (spelling.StartsWith("holds-", StringComparison.Ordinal) || spelling == "box-empty")
        {
            var holds = declared.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(method => method.Name == "Holds");
            if (holds is not null)
                return spelling == "box-empty"
                    ? Singleton(declared)
                    : holds.Invoke(null, [Fit(
                        assembly,
                        spelling == "holds-true" ? "true" : "false",
                        holds.GetParameters().Single().ParameterType)])!;
            var payload = declared.GetConstructors().Single().GetParameters().Single().ParameterType;
            return Activator.CreateInstance(declared, Fit(assembly, spelling, payload))!;
        }
        var raw = PayloadValue(assembly, spelling);
        if (declared.IsInstanceOfType(raw)) return raw;
        var parameter = declared.GetConstructors().Single().GetParameters().Single().ParameterType;
        return Activator.CreateInstance(declared, Fit(assembly, spelling, parameter))!;
    }

    private static object TreeValue(Assembly assembly, string spelling)
    {
        var leaf = Singleton(assembly.GetTypes().Single(type => type.Name == "Leaf"));
        if (spelling == "tree-leaf") return leaf;
        var node = assembly.GetTypes().Single(type => type.Name == "Node");
        var left = spelling == "tree-node-node"
            ? Activator.CreateInstance(node, leaf, leaf)!
            : leaf;
        return Activator.CreateInstance(node, left, leaf)!;
    }

    private static object OptionValue(Type declared, string spelling)
    {
        if (!declared.IsGenericType || declared.GetGenericTypeDefinition() != typeof(Trulic.Runtime.Option<>))
        {
            var parameter = declared.GetConstructors().Single().GetParameters().Single().ParameterType;
            return Activator.CreateInstance(declared, OptionValue(parameter, spelling))!;
        }
        var payload = declared.GetGenericArguments()[0];
        var factory = declared.Assembly.GetType("Trulic.Runtime.Option")!;
        if (spelling == "none")
            return factory.GetMethod("None")!.MakeGenericMethod(payload).Invoke(null, null)!;
        var inner = spelling == "some-some"
            ? OptionValue(payload, "some")
            : spelling == "some-none"
                ? OptionValue(payload, "none")
                : payload == typeof(long) ? 5L : Activator.CreateInstance(payload)!;
        return factory.GetMethod("Some")!.MakeGenericMethod(payload).Invoke(null, [inner])!;
    }

    private static object PayloadValue(Assembly assembly, string spelling)
    {
        return spelling switch
        {
            "true" => true,
            "false" => false,
            "some" => Trulic.Runtime.Option.Some(5L),
            "some-some" => Trulic.Runtime.Option.Some(Trulic.Runtime.Option.Some(5L)),
            "some-none" => Trulic.Runtime.Option.Some(Trulic.Runtime.Option.None<long>()),
            "none" => Trulic.Runtime.Option.None<long>(),
            "X" or "Y" or "B" => Singleton(assembly.GetTypes().Single(t => t.Name == spelling)),
            "A" => Activator.CreateInstance(assembly.GetTypes().Single(t => t.Name == spelling), 0L)!,
            "open-lower" => "<open>",
            "open-upper" => "<OPEN>",
            "open-other" => "other",
            "rational-third" => new Trulic.Runtime.Rational(1, 3),
            "rational-negative-third" => new Trulic.Runtime.Rational(-1, 3),
            _ when spelling.Contains('.', StringComparison.Ordinal) =>
                decimal.Parse(spelling, System.Globalization.CultureInfo.InvariantCulture),
            _ => long.Parse(spelling, System.Globalization.CultureInfo.InvariantCulture),
        };
    }

    /// <summary>The instance of a payload-free variant: a singleton, never a
    /// constructor — the emitter gives such a variant no parameterless one.</summary>
    private static object Singleton(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(p => type.IsAssignableFrom(p.PropertyType)).Select(p => p.GetValue(null)).FirstOrDefault()
        ?? type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => type.IsAssignableFrom(f.FieldType)).Select(f => f.GetValue(null)).FirstOrDefault()
        ?? Activator.CreateInstance(type)!;

    private static Drive DriveScalar(MethodInfo method, IReadOnlyList<object> values)
    {
        var threw = false;
        foreach (var value in values) threw |= Throws(method, [value]).Threw;
        return new Drive(threw, null);
    }

    private static (bool Threw, object? Answer) Throws(MethodInfo method, object[] args)
    {
        try
        {
            return (false, method.Invoke(null, args));
        }
        catch (TargetInvocationException ex)
            when (ex.InnerException is InvalidOperationException { Message: "Non-exhaustive match" })
        {
            return (true, null);
        }
    }
}
