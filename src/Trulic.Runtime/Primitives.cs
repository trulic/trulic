// Global aliases for Trulic primitives to C# types
// This allows the generator to emit "TrulicInteger" and have it resolve to "long"
// which makes changing the backend (e.g. to NodaTime) easier by just changing these aliases.

global using TrulicInteger = System.Int64;
global using TrulicDecimal = System.Decimal;
global using TrulicByte = System.Byte;
global using TrulicBoolean = System.Boolean;
global using TrulicString = System.String;
global using TrulicDate = System.DateOnly;
global using TrulicTime = System.TimeOnly;
global using TrulicDateTime = System.DateTimeOffset;
global using TrulicDuration = System.TimeSpan;
global using TrulicUuid = System.Guid;
