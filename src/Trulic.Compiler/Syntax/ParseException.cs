namespace Trulic.Compiler.Syntax;

public class ParseException : Exception
{
    public int Line { get; }
    public int Column { get; }

    public ParseException(string message, int line = 0, int column = 0) : base(message)
    {
        Line = line;
        Column = column;
    }
}
