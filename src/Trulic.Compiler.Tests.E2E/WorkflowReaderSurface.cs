using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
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
/// <b>The same argument applies one level up.</b> A population of READERS handed
/// over as file paths is a pair somebody wrote down, and a third reader is then
/// outside every gate here in silence — the defect this type exists to prevent,
/// wearing the type's own clothes. <see cref="Readers"/> derives the set from the
/// shape a reader has rather than from its name or its file.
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
    /// <b>The shape, not the name and not the file.</b> A disposition table hands
    /// back key/value PAIRS whose value carries a CATEGORY — a bool or an enum —
    /// beside a string carrying the reason. Those are separate members in every
    /// such table this project has, deliberately, because carrying the category
    /// inside the sentence would let a rewording reclassify the entry; that
    /// separation is what makes the shape recognisable from outside.
    /// <para>
    /// A type matching it decides something and says why, which is the kind of
    /// type whose members need answering for. A helper that computes without
    /// judging — a YAML accessor, an IL probe — declares no such table and is
    /// not in the set.
    /// </para>
    /// <para>
    /// <b>Every way of exposing a table is read, because storage is not the
    /// question.</b> Asking only for STATIC FIELDS whose type is spelled as a
    /// two-argument generic describes how a table is written down rather than
    /// what makes it one, and three shapes escape that: a computed table — an
    /// expression-bodied property, or a method building the dictionary per call —
    /// has no field, an instance-held table is not static, and a named subclass
    /// of <c>Dictionary&lt;string, Disposition&gt;</c> is not itself generic. So
    /// fields, properties and parameterless methods are asked, static and
    /// instance alike, and what they hand back is asked of its INTERFACES.
    /// </para>
    /// <para>
    /// <b>The sentence is found by its TYPE and its company, not by its
    /// name.</b> A reader whose record spelled it <c>Why</c> was invisible while
    /// the identical record spelling it <c>Reason</c> was a reader — membership
    /// turning on one identifier, which is a hand-written side wearing a
    /// structural test's clothes. What the shape needs is that the category and
    /// the sentence are SEPARATE members, so any string member beside a category
    /// satisfies it.
    /// </para>
    /// <para>
    /// The population is the assembly, so a reader written tomorrow is in the
    /// set tomorrow, and it cannot be kept out by living in an unexpected file,
    /// wearing an unexpected name, or calling its reason something else.
    /// </para>
    /// <para>
    /// <b>What it CAN be kept out by, stated rather than implied.</b> The
    /// pairing must be the framework's: a <c>KeyValuePair</c> the type hands
    /// back, however it is stored — a list of them counts. A collection of a
    /// record that carries its own key as one more property does not, because
    /// nothing outside that record says which property is the key, and the
    /// alternative is to admit every sequence of records: that was measured, and
    /// it takes in eleven more types here, among them a matrix's cells, a
    /// workflow's jobs and a harvest of prose claims. So a disposition table
    /// stored as a keyed LIST OF RECORDS is outside this derivation, and it is
    /// named here rather than left for a reader to find.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<Type> Readers() =>
        // Cached: several assertions ask for it, and an assembly's type list
        // cannot change inside one run.
        _readers ??= typeof(WorkflowReaderSurface).Assembly.GetTypes()
            .Where(CarriesADispositionTable)
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ToList();

    private static IReadOnlyList<Type>? _readers;

    /// <summary>Every type a member of this type hands back.</summary>
    /// <remarks>
    /// Static and instance alike, and a method taking arguments excluded: that
    /// is a lookup rather than a table, answering about one key, with no
    /// collection a caller can enumerate without first choosing what to ask.
    /// Whether a table is held on the type or on an instance of it says nothing
    /// about whether its entries are judgements.
    /// </remarks>
    private static IEnumerable<Type> ExposedTypes(Type type)
    {
        const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

        foreach (var field in type.GetFields(Declared)) yield return field.FieldType;

        foreach (var property in type.GetProperties(Declared)) yield return property.PropertyType;

        foreach (var method in type.GetMethods(Declared))
        {
            if (method.GetParameters().Length == 0) yield return method.ReturnType;
        }
    }

    /// <summary>
    /// The value types of every MAPPING a type hands back.
    /// </summary>
    /// <remarks>
    /// <b>Asked of the interfaces, not of the declared shape.</b> Matching
    /// <c>IsGenericType</c> with two arguments describes how a table happens to
    /// be spelled, so a named subclass of <c>Dictionary&lt;string, Disposition&gt;</c>
    /// — which is not itself generic — was not a table. Every mapping
    /// implements <c>IEnumerable&lt;KeyValuePair&lt;K, V&gt;&gt;</c>, whatever
    /// it is called and however it is built, so that is what is asked.
    /// <para>
    /// <b>Keyed is the distinction, and it is load-bearing.</b> A disposition
    /// table maps a key to what the reader DOES about that key. A sequence of
    /// records is a grid, a corpus or a fixture set — measured rather than
    /// assumed: dropping the mapping requirement admits eleven more types here,
    /// among them a matrix's cells, a workflow's jobs and a harvest of prose
    /// claims, none of which is a judgement about a key.
    /// </para>
    /// <para>
    /// A lookup — one key to several values — is not read as a mapping. Nothing
    /// in this project holds judgements that way, and the one lookup it does
    /// hold answers with types the framework declares.
    /// </para>
    /// </remarks>
    private static IEnumerable<Type> MappedValueTypes(Type exposed) =>
        exposed.GetInterfaces().Append(exposed)
            .Where(face => face.IsGenericType
                && face.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            .Select(face => face.GetGenericArguments()[0])
            .Where(element => element.IsGenericType
                && element.GetGenericTypeDefinition() == typeof(KeyValuePair<,>))
            .Select(element => element.GetGenericArguments()[1]);

    private static bool CarriesADispositionTable(Type type) =>
        !type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false)
        && ExposedTypes(type).SelectMany(MappedValueTypes).Any(IsADisposition);

    /// <summary>
    /// Whether a table's value type carries a category and a sentence as
    /// separate members.
    /// </summary>
    /// <remarks>
    /// <b>The vocabulary must be this author's.</b> A disposition is a
    /// vocabulary a reader defines to record its own judgements; a type from
    /// elsewhere carries whatever members its own author gave it, and the
    /// category-beside-a-sentence shape then says nothing about a judgement.
    /// Measured rather than assumed: without that bound, <c>System.Type</c>
    /// satisfies the shape — a string <c>Name</c> beside an enum
    /// <c>Attributes</c> — so every table keyed by a type became a disposition
    /// table.
    /// <para>
    /// <b>A tuple is this author's vocabulary, and the bound was excluding it
    /// for a reason aimed at something else.</b>
    /// <c>Dictionary&lt;string, (bool ReadByTheGate, string Reason)&gt;</c> maps
    /// keys to judgements in the most literal reading of that sentence, and a
    /// tuple holding a reason beside something else is house style here. It
    /// escaped twice over: <c>ValueTuple</c> is declared elsewhere, and its
    /// elements are FIELDS, so a reading of properties alone finds nothing on
    /// it. Neither rule was written for it. Both are answered rather than
    /// excepted — the members read are fields as well as properties, and a tuple
    /// counts as this author's because its element types are the ones this
    /// author wrote at the declaration. No table here pairs that spelling with a
    /// CATEGORY today, which is why <see cref="TupleDispositionFixture"/> is the
    /// case this rests on rather than a live one.
    /// </para>
    /// <para>
    /// What a tuple cannot carry across the seam is its element NAMES: they live
    /// at the declaration, not in the type. So a tuple disposition is recognised
    /// by its shape and not by what it calls its reason, which is the same bound
    /// <see cref="Readers"/> already states for a named record.
    /// </para>
    /// </remarks>
    private static bool IsADisposition(Type value)
    {
        if (!IsThisAuthors(value)) return false;

        var carried = value.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => property.PropertyType)
            .Concat(value.GetFields(BindingFlags.Public | BindingFlags.Instance)
                .Select(field => field.FieldType))
            .ToList();

        return carried.Any(type => type == typeof(string))
            && carried.Any(type => type == typeof(bool) || type.IsEnum);
    }

    /// <summary>
    /// Whether a value type's vocabulary is written in this assembly — declared
    /// here, or a tuple whose elements are.
    /// </summary>
    private static bool IsThisAuthors(Type value) =>
        value.Assembly == typeof(WorkflowReaderSurface).Assembly
        || (value.IsGenericType
            && value.FullName?.StartsWith("System.ValueTuple`", StringComparison.Ordinal) is true);

    /// <summary>
    /// The file that declares a type, found by asking the sources rather than
    /// by assuming the file is named after it.
    /// </summary>
    /// <remarks>
    /// A convention — <c>Name + ".cs"</c> — would be a second hand-written
    /// side: right today for every reader, and silently finding nothing the day
    /// a reader moved into a file beside another one. The population of files
    /// is the project's compiled set, <see cref="ProjectSources.Files"/>, and a
    /// type declared in none of them or in two of them throws rather than
    /// picking one.
    /// </remarks>
    public static string SourceOf(Type type)
    {
        var matches = ProjectSources.Files()
            .Where(path => Declares(path, type.Name))
            .ToList();

        return matches.Count == 1
            ? matches[0]
            : throw new InvalidOperationException(
                $"{matches.Count} compiled file(s) of this project declare a type named "
                + $"'{type.Name}'. The reader surface reads exactly one.");
    }

    /// <summary>
    /// Whether one compiled file declares a type of that name, read under the
    /// symbols the build used.
    /// </summary>
    /// <remarks>
    /// The options are <see cref="ProjectSources.ParseOptions"/> rather than the
    /// default: under no symbols a reader behind a preprocessor
    /// guard is one reflection finds and this does not, and the refusal below
    /// then reports a type declared in no file.
    /// </remarks>
    private static bool Declares(string path, string name) =>
        CSharpSyntaxTree.ParseText(File.ReadAllText(path), ProjectSources.ParseOptions())
            .GetRoot()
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
        var root = CSharpSyntaxTree.ParseText(source, ProjectSources.ParseOptions()).GetRoot();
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
