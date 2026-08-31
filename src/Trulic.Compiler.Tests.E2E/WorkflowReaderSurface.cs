using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Names every method, property and field a reader declares, and which types in
/// this project are readers. A member enters the table by being written, not by
/// being remembered; a reader enters the set the same way.
/// </summary>
/// <remarks>
/// Selecting members by a list of matcher names would be an enumeration. Such
/// a list omits whatever nobody thought to put in it. Every declared member is in
/// the table instead. A caller drops one only by excusing it by name.
/// <para>
/// <b>The same argument applies one level up, and this type used not to make
/// it.</b> Two callers handed it two paths, so the population of READERS was a
/// pair somebody wrote down, and a third reader was outside every gate here in
/// silence — the defect this type exists to prevent, wearing the type's own
/// clothes. <see cref="Readers"/> derives the set instead, from the shape a
/// reader has rather than from its name or its file.
/// </para>
/// <para>
/// This asks the reader about itself, so both sides of the comparison come
/// from one file. A key GitHub defines and the reader never mentions produces
/// no member, and so no missing row. <c>KeysOnGatedJobs</c> in the test class
/// is the other side, and it takes its keys from the committed workflows.
/// </para>
/// <para>
/// The reader is parsed, not searched. A gate whose lesson is that text
/// matching loses to structure must not read its own source as text.
/// </para>
/// <para>
/// <b>What it still cannot do, unchanged by the widening.</b> It cannot make a
/// row correct. It bounds which members must be answered for; whether the tests
/// a row names actually exercise the member it names is not something anything
/// here re-takes, and
/// <c>WorkflowCrashDumpTests.EveryPinnedRowNamesTestsThatExist</c> checks only
/// that those tests exist.
/// </para>
/// </remarks>
internal static class WorkflowReaderSurface
{
    /// <summary>
    /// Every type in this project that carries a disposition table, which is
    /// what makes a type a reader rather than a helper.
    /// </summary>
    /// <remarks>
    /// <b>The shape, not the name and not the file.</b> A disposition table is
    /// a keyed collection whose value type declares a CATEGORY — a bool or an
    /// enum — beside a <c>string Reason</c>. Those are separate members in
    /// every such table this project has, deliberately, because carrying the
    /// category inside the sentence would let a rewording reclassify the entry;
    /// that separation is what makes the shape recognisable from outside.
    /// <para>
    /// A type matching it decides something and says why, which is the kind of
    /// type whose members need answering for. A helper that computes without
    /// judging — a YAML accessor, an IL probe — declares no such table and is
    /// not in the set.
    /// </para>
    /// <para>
    /// The population is the assembly, so a reader written tomorrow is in the
    /// set tomorrow, and it cannot be kept out by living in an unexpected file
    /// or wearing an unexpected name.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<Type> Readers() =>
        typeof(WorkflowReaderSurface).Assembly.GetTypes()
            .Where(CarriesADispositionTable)
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ToList();

    private static bool CarriesADispositionTable(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.NonPublic
                | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Select(field => field.FieldType)
            .Where(fieldType => fieldType.IsGenericType
                && typeof(IEnumerable).IsAssignableFrom(fieldType)
                && fieldType.GetGenericArguments().Length == 2)
            .Select(fieldType => fieldType.GetGenericArguments()[1])
            .Any(IsADisposition);

    private static bool IsADisposition(Type value)
    {
        var properties = value.GetProperties(BindingFlags.Public | BindingFlags.Instance);

        return properties.Any(property =>
                property.PropertyType == typeof(string)
                && string.Equals(property.Name, "Reason", StringComparison.Ordinal))
            && properties.Any(property =>
                property.PropertyType == typeof(bool) || property.PropertyType.IsEnum);
    }

    /// <summary>
    /// The file that declares a type, found by asking the sources rather than
    /// by assuming the file is named after it.
    /// </summary>
    /// <remarks>
    /// A convention — <c>Name + ".cs"</c> — would be a second hand-written
    /// side: right today for every reader, and silently finding nothing the day
    /// a reader moved into a file beside another one. The population of files
    /// is the project's compiled set, shared with
    /// <see cref="EnumAxisSurface.ProjectFiles"/>, and a type declared in none
    /// of them or in two of them throws rather than picking one.
    /// </remarks>
    public static string SourceOf(Type type)
    {
        var matches = EnumAxisSurface.ProjectFiles()
            .Where(path => Declares(path, type.Name))
            .ToList();

        return matches.Count == 1
            ? matches[0]
            : throw new InvalidOperationException(
                $"{matches.Count} compiled file(s) of this project declare a type named "
                + $"'{type.Name}'. The reader surface reads exactly one.");
    }

    private static bool Declares(string path, string name) =>
        CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetRoot()
            .DescendantNodes().OfType<BaseTypeDeclarationSyntax>()
            .Any(declaration => string.Equals(
                declaration.Identifier.ValueText, name, StringComparison.Ordinal));

    /// <summary>Every member name the given reader declares.</summary>
    public static IReadOnlyList<string> DeclaredMembers(Type reader) =>
        DeclaredMembers(File.ReadAllText(SourceOf(reader)));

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
    /// member. A record's positional parameters are members too. Each is named
    /// by its record, so two records can carry the same field name.
    /// </summary>
    private static IEnumerable<string> NamesOf(MemberDeclarationSyntax member) =>
        member switch
        {
            MethodDeclarationSyntax method => [method.Identifier.ValueText],
            PropertyDeclarationSyntax property => [property.Identifier.ValueText],
            FieldDeclarationSyntax field =>
                field.Declaration.Variables.Select(variable => variable.Identifier.ValueText),
            RecordDeclarationSyntax record => record.ParameterList is null
                ? []
                : record.ParameterList.Parameters.Select(parameter =>
                    record.Identifier.ValueText + "." + parameter.Identifier.ValueText),
            _ => [],
        };
}
