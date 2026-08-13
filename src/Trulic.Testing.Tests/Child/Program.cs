using System;
using System.Globalization;

// A child that floods both of its pipes. It writes standard ERROR first, and
// past any platform's pipe buffer (64 KiB on Linux, 4 KiB on Windows), so a
// parent that drains the two streams one after the other stops for good: the
// child blocks writing its error stream, so it never writes its output stream
// and never exits, so the parent's standard-output read never reaches end of
// file. Both counts are byte counts, and both characters are ASCII.
var errorBytes = int.Parse(args[0], CultureInfo.InvariantCulture);
var outputBytes = int.Parse(args[1], CultureInfo.InvariantCulture);

Console.Error.Write(new string('E', errorBytes));
Console.Out.Write(new string('O', outputBytes));
