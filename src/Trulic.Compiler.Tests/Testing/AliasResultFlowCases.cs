using System.Linq;
using Trulic.Compiler.Ast;
using System.Collections.Generic;

namespace Trulic.Compiler.Tests.Testing;

public static class AliasResultFlowCases
{
    public static IReadOnlyList<string> Routes { get; } =
        ["leaf", "block", "if", "match", "table", "some", "list", "repeat", "add-receiver", "add-item", "add-fixed", "map", "map-direct", "nested-map",
            "fixed-add-map", "filter", "reverse", "mapped-add"];

    // Block values have no source spelling at a row equality; exercise that binder route through its AST seam.
    public static ModuleDecl ApplyRoute(ModuleDecl module, string route) => route != "block" ? module : module with
    {
        Declarations = module.Declarations.Select(declaration => declaration is FunctionDecl fn ? fn with
        {
            VerifyBlocks = fn.VerifyBlocks.Select(block => block with { Assertions = block.Assertions.Select(Wrap).ToList() }).ToList(),
            ForallBlocks = fn.ForallBlocks.Select(block => block with { Assertions = block.Assertions.Select(Wrap).ToList() }).ToList(),
        } : declaration).ToList(),
    };

    private static VerifyAssertion Wrap(VerifyAssertion row) => row.Expected.EqualityValue is { } value
        ? row with { Expected = row.Expected with { EqualityValue = new Block([], value, value.Location) } } : row;

    public static (string Type, string Expected, string Literal) Wrap(
        string route, string inner, string other, string valid, string flag, string literal, bool reverseBranches = false)
    {
        var x = reverseBranches ? valid : other;
        var y = reverseBranches ? other : valid;
        var branch = $"if ({flag}) {{ {x} }} else {{ {y} }}";
        return route switch
        {
            "leaf" or "block" => (inner, other, literal),
            "if" => (inner, branch, literal),
            "match" => (inner, $"match Pick.A {{ A => {x}, B => {valid}, C => {y} }}", literal),
            "table" => (inner, $"table() {{ () => {other} }}", literal),
            "some" => ($"Option<{inner}>", $"Some({branch})", $"Some({literal})"),
            "list" => ($"List<{inner}>", $"[{branch}]", $"[{literal}]"),
            "repeat" => ($"List<{inner}>", $"List.Repeat({branch}, 1)", $"[{literal}]"),
            "add-receiver" => ($"List<{inner}>", $"(if ({flag}) {{ [{x}] }} else {{ [{y}] }}).add({valid})", $"[{literal}, {literal}]"),
            "add-item" => ($"List<{inner}>", $"(if ({flag}) {{ [Base()] }} else {{ [{valid}] }}).add({branch})", $"[{literal}, {literal}]"),
            "add-fixed" => ($"List<{inner}>", $"[{other}].add({other})", $"[{literal}, {literal}]"),
            "map" => ($"List<{inner}>", $"[1].map(i => {branch})", $"[{literal}]"),
            "map-direct" => ($"List<{inner}>", $"[1].map(i => {other})", $"[{literal}]"),
            "nested-map" => ($"List<List<{inner}>>", $"[[1]].map(xs => xs.map(i => {branch}))", $"[[{literal}]]"),
            "fixed-add-map" => ($"List<List<{inner}>>", $"[[Base()]].add([1].map(i => {branch}))", $"[[{literal}], [{literal}]]"),
            "filter" => ($"List<{inner}>", $"[1].map(i => {branch}).filter(xs => true)", $"[{literal}]"),
            "reverse" => ($"List<{inner}>", $"[1].map(i => {branch}).Reverse", $"[{literal}]"),
            "mapped-add" => ($"List<{inner}>", $"[1].map(i => {branch}).add({valid})", $"[{literal}, {literal}]"),
            _ => throw new System.ArgumentOutOfRangeException(nameof(route)),
        };
    }
}
