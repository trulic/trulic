using Trulic.Compiler.Analysis;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.Lowering;

/// <summary>Which types a boundary parser reads: a declaration with its own generated parser, or a
/// scalar the runtime parse support reads.</summary>
internal static class ParserSurface
{
    internal static BoundTypeDeclaration? ParserDeclarationOf(BoundType? type, ModuleAnalysis analysis)
    {
        var declaration = type is null ? null : analysis.DeclarationOf(type);
        return declaration?.Kind is TypeDeclarationKind.Alias or TypeDeclarationKind.Shape or TypeDeclarationKind.Entity
            or TypeDeclarationKind.Union or TypeDeclarationKind.Error or TypeDeclarationKind.Enum
            ? declaration
            : null;
    }

    internal static bool HasScalarParser(string trulicType) => TryScalarSupport(trulicType, out _, out _);

    internal static bool TryScalarSupport(string trulicType, out string tryMethod, out string csType)
    {
        (tryMethod, csType) = trulicType switch
        {
            "Integer" => ("TryLong", "long"),
            "Decimal" => ("TryDecimal", "decimal"),
            "Rational" => ("TryRational", EmittedTypeNames.Rational),
            "String" => ("TryString", "string"),
            "Boolean" => ("TryBool", "bool"),
            "Uuid" => ("TryGuid", EmittedFrameworkTypeNames.Guid),
            "Instant" => ("TryDateTimeOffset", EmittedFrameworkTypeNames.DateTimeOffset),
            "LocalDateTime" => ("TryDateTime", EmittedFrameworkTypeNames.DateTime),
            "Date" => ("TryDateOnly", EmittedFrameworkTypeNames.DateOnly),
            "Time" => ("TryTimeOnly", EmittedFrameworkTypeNames.TimeOnly),
            "Duration" => ("TryDuration", EmittedFrameworkTypeNames.TimeSpan),
            "Bytes" => ("TryBytes", EmittedTypeNames.TrulicBytes),
            _ => ("", ""),
        };
        return tryMethod.Length > 0;
    }
}
