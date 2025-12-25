// Global aliases for Trulic primitives to C# types
// This allows the generator to emit "TrulicInteger" and have it resolve to "long"
// which makes changing the backend (e.g. to NodaTime) easier by just changing these aliases.
// Backend is configurable via <TrulicDateBackend> (System vs NodaTime)
//
// NOTE: These global usings must be kept in sync with TypeAliasDefinitions.GetTypeAliasUsings()
// in Trulic.Compiler, which generates the equivalent regular using statements for source generation.

// Core primitives (System Backend - Default)
global using TrulicInteger = System.Int64;
global using TrulicDecimal = System.Decimal;
global using TrulicByte = System.Byte;
global using TrulicBoolean = System.Boolean;
global using TrulicString = System.String;

// Date/Time types (System Backend - Default)
global using TrulicDate = System.DateOnly;
global using TrulicTime = System.TimeOnly;
global using TrulicDateTime = System.DateTimeOffset;
global using TrulicZonedDate = System.DateTimeOffset; // For System backend; use NodaTime.ZonedDateTime for NodaTime backend
global using TrulicDuration = System.TimeSpan;

// Identity types
global using TrulicUuid = System.Guid;
global using TrulicSeed = Trulic.Runtime.TrulicSeed;

// Physical unit types (backed by UnitsNet when available)
global using TrulicWeight = Trulic.Runtime.TrulicWeight;
global using TrulicLength = Trulic.Runtime.TrulicLength;
global using TrulicVolume = Trulic.Runtime.TrulicVolume;
