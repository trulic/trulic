using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Names every method, property and field the workflow reader declares. A
/// member enters the table by being written, not by being remembered.
/// </summary>
/// <remarks>
/// An earlier version named only the members that called one of a listed set
/// of matcher names. That list was itself an enumeration, so it omitted the
/// members nobody thought to list. <c>Lines</c> and <c>Entries</c> read nodes
/// through LINQ and called none of the listed names.
/// <para>
/// Deriving from a list is still enumerating. The default is inverted here.
/// Every declared member is in the table. A caller drops one only by
/// excusing it by name, and saying why.
/// </para>
/// <para>
/// This asks the reader about itself, so both sides of the comparison come
/// from one file. A key GitHub defines and the reader never mentions produces
/// no member, and so no missing row. That blind spot hid <c>container</c> and
/// step-level <c>env</c>. <c>KeysOnGatedJobs</c> in the test class is the
/// other side, and it takes its keys from the committed workflows.
/// </para>
/// <para>
/// The reader is parsed, not searched. A gate whose lesson is that text
/// matching loses to structure must not read its own source as text.
/// </para>
/// </remarks>
internal static class WorkflowReaderSurface
{
    /// <summary>Every method, property and field name the reader declares.</summary>
    public static IReadOnlyList<string> DeclaredMembers(string source) =>
        Members(source).Keys.OrderBy(name => name, StringComparer.Ordinal).ToList();

    /// <summary>
    /// The member's own text, with runs of whitespace collapsed. A doc comment
    /// is leading trivia, so rewording one does not change this.
    /// </summary>
    public static string? BodyOf(string source, string name) =>
        Members(source).TryGetValue(name, out var text) ? text : null;

    private static Dictionary<string, string> Members(string source)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        var members = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var member in root.DescendantNodes().OfType<MemberDeclarationSyntax>())
        {
            foreach (var name in NamesOf(member))
            {
                members[name] = Regex.Replace(member.ToString(), @"\s+", " ").Trim();
            }
        }

        return members;
    }

    /// <summary>
    /// A field declaration can name several variables, and each one is its own
    /// member. A type declaration names no member of the reader.
    /// </summary>
    private static IEnumerable<string> NamesOf(MemberDeclarationSyntax member) =>
        member switch
        {
            MethodDeclarationSyntax method => [method.Identifier.ValueText],
            PropertyDeclarationSyntax property => [property.Identifier.ValueText],
            FieldDeclarationSyntax field =>
                field.Declaration.Variables.Select(variable => variable.Identifier.ValueText),
            _ => [],
        };
}
