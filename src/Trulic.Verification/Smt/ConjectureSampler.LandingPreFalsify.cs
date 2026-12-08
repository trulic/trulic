using System;
using System.Collections.Generic;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    // Sound pre-falsifier for prove-only landing checks: if any concrete verify-row input satisfies all
    // parameter domain checks and function preconditions yet throws an unhandled owed landing in this body,
    // the landing VC cannot verify.
    internal static bool TryPreFalsifyLanding(
        FunctionDecl function,
        FunctionDecl verifySource,
        ModuleAnalysis analysis,
        IReadOnlyList<(CheckedType Type, AstNode Node)> owedLandings)
    {
        if (function.Body is null
            || function.Kind == FunctionKind.Extern
            || function.Capabilities.Count > 0
            || verifySource.VerifyBlocks.Count == 0
            || owedLandings.Count == 0)
        {
            return false;
        }

        var emptyEnv = new Dictionary<string, object>(0, StringComparer.Ordinal);
        var handlingForms = RejectionSites.HandlingFormsByLocation(analysis.Module);
        var analysisCache = new Dictionary<string, ModuleAnalysis>(StringComparer.Ordinal)
        {
            [analysis.Module.Name] = analysis,
        };
        var checkInterpCache = new Dictionary<string, Interpreter>(StringComparer.Ordinal);
        var rowInterp = new Interpreter(function, analysis.FunctionsByName, handlingForms: null, analysis);
        var fnInterp = new Interpreter(function, analysis.FunctionsByName, handlingForms, analysis);

        foreach (var block in verifySource.VerifyBlocks)
        {
            foreach (var assertion in block.Assertions)
            {
                if (assertion.Inputs.Count != function.Params.Count)
                    continue;

                var callEnv = new Dictionary<string, object>(function.Params.Count, StringComparer.Ordinal);
                var inputsValid = true;
                for (var i = 0; i < assertion.Inputs.Count; i++)
                {
                    var input = assertion.Inputs[i];
                    ParamDecl? param;
                    AstNode expr;
                    if (input is FieldAssignment named)
                    {
                        if (named.Path.Count != 1 || named.Key is not null)
                        {
                            inputsValid = false;
                            break;
                        }
                        param = null;
                        for (var p = 0; p < function.Params.Count; p++)
                        {
                            if (string.Equals(function.Params[p].Name, named.Path[0], StringComparison.Ordinal))
                            {
                                param = function.Params[p];
                                break;
                            }
                        }
                        if (param is null)
                        {
                            inputsValid = false;
                            break;
                        }
                        expr = named.Value;
                    }
                    else
                    {
                        param = function.Params[i];
                        expr = input;
                    }

                    object val;
                    try
                    {
                        val = rowInterp.Eval(expr, emptyEnv);
                    }
                    catch (OperationCanceledException) { throw; }
#pragma warning disable CA1031 // Unsupported row expression falls back to Z3.
                    catch (Exception)
#pragma warning restore CA1031
                    {
                        inputsValid = false;
                        break;
                    }

                    if (!NormalizeAndValidateDomainValue(ref val, param.Type, analysis, analysisCache, checkInterpCache))
                    {
                        inputsValid = false;
                        break;
                    }
                    callEnv[param.Name] = val;
                }

                if (!inputsValid || callEnv.Count != function.Params.Count)
                    continue;

                try
                {
                    Interpreter.RequireChecksPass(function, callEnv, fnInterp);
                }
                catch (OperationCanceledException) { throw; }
#pragma warning disable CA1031 // Failing or unevaluable precondition skips row.
                catch (Exception)
#pragma warning restore CA1031
                {
                    continue;
                }

                try
                {
                    fnInterp.Enter(function);
                    try
                    {
                        _ = fnInterp.EvalBlock(function.Body, callEnv);
                    }
                    finally
                    {
                        fnInterp.Leave();
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (LandingThrewException threw)
                {
                    if (!threw.InEnclosingBody)
                        continue;
                    for (var o = 0; o < owedLandings.Count; o++)
                    {
                        var owed = owedLandings[o];
                        if (owed.Type.Equals(threw.Type)
                            && (ReferenceEquals(owed.Node, threw.Site)
                                || (threw.Site is not null && owed.Node.Location == threw.Site.Location)))
                        {
                            return true;
                        }
                    }
                }
#pragma warning disable CA1031 // Any other runtime outcome falls back to Z3.
                catch (Exception)
#pragma warning restore CA1031
                {
                    // Fall through to next row or Z3.
                }
            }
        }

        return false;
    }

    private static bool NormalizeAndValidateDomainValue(
        ref object val,
        TypeRef typeRef,
        ModuleAnalysis analysis,
        Dictionary<string, ModuleAnalysis> analysisCache,
        Dictionary<string, Interpreter> checkInterpCache)
    {
        var bound = analysis.BindType(typeRef);
        if (bound is null) return false;

        if (bound.Identity is BoundTypeIdentity.BuiltIn bi)
        {
            switch (bi.Name)
            {
                case "Integer":
                    return val is BigInteger;
                case "Decimal":
                    if (val is decimal) return true;
                    if (val is Trulic.Runtime.Rational r)
                    {
                        try { val = r.ToDecimalExact(); return true; }
#pragma warning disable CA1031 // Non-exact decimal skips row.
                        catch (Exception) { return false; }
#pragma warning restore CA1031
                    }
                    if (val is BigInteger b)
                    {
                        try { val = (decimal)b; return true; }
#pragma warning disable CA1031 // Overflow skips row.
                        catch (Exception) { return false; }
#pragma warning restore CA1031
                    }
                    return false;
                case "Rational":
                    if (val is Trulic.Runtime.Rational) return true;
                    if (val is BigInteger biVal) { val = new Trulic.Runtime.Rational(biVal); return true; }
                    if (val is decimal decVal) { val = Trulic.Runtime.Rational.FromDecimal(decVal); return true; }
                    return false;
                case "Boolean":
                    return val is bool;
                case "String":
                    return val is string;
                default:
                    return false;
            }
        }

        if (bound.Identity is BoundTypeIdentity.Declared)
        {
            var found = analysis.DeclarationOf(bound);
            if (found is null) return false;
            var declMod = found.Module;
            if (!analysisCache.TryGetValue(declMod.Name, out var declAnalysis))
                analysisCache[declMod.Name] = declAnalysis = ModuleAnalysis.Build(declMod, analysis.BuiltOver);

            switch (found.Declaration)
            {
                case TypeAliasDecl alias:
                    if (!NormalizeAndValidateDomainValue(ref val, alias.BaseType, declAnalysis, analysisCache, checkInterpCache))
                        return false;
                    if (alias.Checks.Count > 0)
                    {
                        var checkInterp = GetDomainCheckInterpreter(declAnalysis, checkInterpCache);
                        if (!AllDomainChecksHold(alias.Checks, ValueEnv(val), checkInterp))
                            return false;
                    }
                    return true;
                case ShapeDecl shape:
                    return NormalizeAndValidateRecordValue(
                        ref val, shape.Fields, shape.Checks, declAnalysis, analysisCache, checkInterpCache);
                case EntityDecl entity:
                    return NormalizeAndValidateRecordValue(
                        ref val, entity.Fields, entity.Checks, declAnalysis, analysisCache, checkInterpCache);
                case EnumDecl:
                    return val is VariantValue;
                default:
                    return false;
            }
        }

        return false;
    }

    private static bool NormalizeAndValidateRecordValue(
        ref object val,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks,
        ModuleAnalysis declAnalysis,
        Dictionary<string, ModuleAnalysis> analysisCache,
        Dictionary<string, Interpreter> checkInterpCache)
    {
        if (val is not RecordValue rec) return false;
        var normalized = new Dictionary<string, object>(fields.Count, StringComparer.Ordinal);
        for (var i = 0; i < fields.Count; i++)
        {
            var field = fields[i];
            if (!rec.Fields.TryGetValue(field.Name, out var fval)) return false;
            if (!NormalizeAndValidateDomainValue(ref fval, field.Type, declAnalysis, analysisCache, checkInterpCache))
                return false;
            normalized[field.Name] = fval;
        }
        var updated = new RecordValue(rec.TypeName, normalized, rec.EqualityFields);
        if (checks.Count > 0)
        {
            var checkInterp = GetDomainCheckInterpreter(declAnalysis, checkInterpCache);
            if (!AllDomainChecksHold(checks, Interpreter.RecordEnv(updated), checkInterp))
                return false;
        }
        val = updated;
        return true;
    }

    private static Interpreter GetDomainCheckInterpreter(
        ModuleAnalysis declAnalysis, Dictionary<string, Interpreter> cache)
    {
        if (cache.TryGetValue(declAnalysis.Module.Name, out var existing))
            return existing;
        var dummyFn = new FunctionDecl(
            FunctionKind.Pure, "__domain_check", Array.Empty<ParamDecl>(),
            new TypeRef("Boolean", Array.Empty<TypeRef>(), declAnalysis.Module.Location),
            null, Array.Empty<string>(), Array.Empty<CheckClause>(), Array.Empty<VerifyBlock>(),
            null, null, Array.Empty<string>(), declAnalysis.Module.Location);
        var created = new Interpreter(dummyFn, declAnalysis.FunctionsByName, handlingForms: null, declAnalysis);
        cache[declAnalysis.Module.Name] = created;
        return created;
    }

    private static bool AllDomainChecksHold(
        IReadOnlyList<CheckClause> checks, Dictionary<string, object> env, Interpreter interp)
    {
        try
        {
            return interp.ChecksHold(checks, env);
        }
        catch (OperationCanceledException) { throw; }
#pragma warning disable CA1031 // Unevaluable check skips row.
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
    }
}
