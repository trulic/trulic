using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq.Expressions;
using Trulic.Compiler.Analysis;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>The operations of the time model, through the runtime helpers the emitted C# calls.</summary>
internal sealed partial class CoreInterpreter
{
    /// <summary>The member of a time value that <see cref="TemporalMembers"/> lists. A member that rejects gives a
    /// <see cref="Result{T, E}"/>, as a call of a rejecting function does, unless the call site cannot reject.</summary>
    private object? TemporalMemberValue(CoreIntrinsicCall call, CoreExpr receiver, ImmutableArray<CoreExpr> arguments, Frame frame)
    {
        var value = Eval(receiver, frame);
        var argument = arguments.Length == 1 ? ScalarValue(arguments[0], frame) : null;
        var result = (value, call.Name, argument) switch
        {
            (DateTimeOffset at, "in", Zone zone) => zone.Project(at),
            (DateTime local, "Date", null) => HostCalendar.DateOf?.Invoke(local),
            (DateTime local, "Time", null) => HostCalendar.TimeOf?.Invoke(local),
            (DateTime local, "StartOfDay", null) => local.Date,
            (DateTime local, "at", Zone zone) => Held(zone.At(local), static at => at),
            (DateTime local, "atEarlier", Zone zone) => zone.AtEarlier(local),
            (DateTime local, "atLater", Zone zone) => zone.AtLater(local),
            (DateTime local, "plus", CalendarDuration span) => Held(TrulicCalendar.Plus(local, span), static shifted => shifted),
            (DateTime local, "plusClamping", CalendarDuration span) => TrulicCalendar.Clamp(local, span),
            (DateTime local, "calendarDurationUntil", DateTime end) => TrulicCalendar.Between(local, end),
            _ when HostCalendar.StartOf(value) is { } day => DateMemberValue(day, call.Name, argument),
            _ when HostCalendar.ClockOf(value) is { } clock => call.Name switch
            {
                "Hour" => (long)clock.Hours,
                "Minute" => (long)clock.Minutes,
                "Second" => (long)clock.Seconds,
                _ => null,
            },
            _ => null,
        };
        return result ?? throw Refuse(call, $"the {call.Name} of {Kind(value)}");

        object Held<T, E>(Result<T, E> shifted, Func<T, object> read) =>
            call.Rejection is { Failure: CoreCheckFailure.None } ? read(shifted.Value)
                : shifted.IsOk ? Result.Ok<object?, object?>(read(shifted.Value)) : Result.Error<object?, object?>(shifted.Error);

        object? DateMemberValue(DateTime day, string name, object? against) => (name, against) switch
        {
            ("Year", null) => (long)day.Year,
            ("Month", null) => (long)day.Month,
            ("Day", null) => (long)day.Day,
            ("DayOfYear", null) => (long)day.DayOfYear,
            ("DayOfWeek", null) => TrulicCivil.DayOfWeekOf((int)day.DayOfWeek),
            ("StartOfMonth", null) => Date(day.AddDays(1 - day.Day)),
            ("EndOfMonth", null) => Date(day.AddDays(DateTime.DaysInMonth(day.Year, day.Month) - day.Day)),
            ("DaysInMonth", null) => (long)DateTime.DaysInMonth(day.Year, day.Month),
            ("plus", CalendarDuration span) => Held(TrulicCalendar.Plus(day, span), Date),
            ("plusClamping", CalendarDuration span) => Date(TrulicCalendar.Clamp(day, span)),
            ("daysUntil", _) when HostCalendar.StartOf(against) is { } end => (long)(end - day).Days,
            ("calendarDurationUntil", _) when HostCalendar.StartOf(against) is { } end => TrulicCalendar.Between(day, end),
            _ => null,
        };

        static object Date(DateTime day) => HostCalendar.DateOf!(day);
    }

    /// <summary><c>.add(Duration)</c> on a time value, which the host's own <c>Add</c> answers, or null.</summary>
    private static object? Shifted(object? value, object? by) => (value, by) switch
    {
        (DateTimeOffset at, TimeSpan window) => at.Add(window),
        (DateTime local, TimeSpan window) => local.Add(window),
        (TimeSpan length, TimeSpan window) => length.Add(window),
        (_, TimeSpan window) when HostCalendar.ClockOf(value) is not null => HostCalendar.AddToTime!(value!, window),
        _ => null,
    };

    /// <summary>The arithmetic <see cref="TemporalArithmetic"/> admits over two time values, or null.</summary>
    private static object? TemporalArithmeticValue(CoreBinaryOperator op, object? left, object? right) => (op, left, right) switch
    {
        (CoreBinaryOperator.Add, DateTimeOffset at, TimeSpan window) => at + window,
        (CoreBinaryOperator.Subtract, DateTimeOffset at, TimeSpan window) => at - window,
        (CoreBinaryOperator.Subtract, DateTimeOffset end, DateTimeOffset start) => end - start,
        (CoreBinaryOperator.Add, TimeSpan length, TimeSpan window) => length + window,
        (CoreBinaryOperator.Subtract, TimeSpan length, TimeSpan window) => length - window,
        (CoreBinaryOperator.Multiply, TimeSpan length, long times) => TimeSpan.FromTicks(checked(length.Ticks * times)),
        (CoreBinaryOperator.Multiply, long times, TimeSpan length) => TimeSpan.FromTicks(checked(length.Ticks * times)),
        _ => null,
    };

    private static bool IsTimeValue(object? value) =>
        value is DateTimeOffset or DateTime or TimeSpan || HostCalendar.IsCivil(value);

    private static readonly string[] TimeTypes =
        ["Instant", "LocalDateTime", "Date", "Time", "Duration", "CalendarDuration", "Zone", "DayOfWeek"];

    /// <summary>Whether <paramref name="value"/> is a value of the time type <paramref name="type"/>, or null when the
    /// name is of no such type.</summary>
    private static bool? IsTimeValueOf(string type, object? value) => type switch
    {
        "Instant" => value is DateTimeOffset,
        "LocalDateTime" => value is DateTime,
        "Date" => HostCalendar.StartOf(value) is not null,
        "Time" => HostCalendar.ClockOf(value) is not null,
        "Duration" => value is TimeSpan,
        "CalendarDuration" => value is CalendarDuration,
        "Zone" => value is Zone,
        "DayOfWeek" => value is Trulic.Runtime.DayOfWeek,
        _ => null,
    };

    // This assembly targets netstandard2.0, which has no DateOnly and no TimeOnly. A host without them refuses the value.
    private static class HostCalendar
    {
        private static readonly Type? DateType = typeof(DateTime).Assembly.GetType("System.DateOnly");
        private static readonly Type? TimeType = typeof(DateTime).Assembly.GetType("System.TimeOnly");
        private static readonly Func<object, DateTime>? StartOfDate = DateType is null || TimeType is null ? null
            : Of<Func<object, DateTime>>([typeof(object)], given => Expression.Call(Expression.Convert(given[0], DateType),
                DateType.GetMethod("ToDateTime", [TimeType])!, Expression.Default(TimeType)));
        private static readonly Func<object, TimeSpan>? SinceMidnight = TimeType is null ? null
            : Of<Func<object, TimeSpan>>([typeof(object)], given => Expression.Call(Expression.Convert(given[0], TimeType), "ToTimeSpan", null));

        internal static readonly Func<DateTime, object>? DateOf = FromDateTime(DateType);
        internal static readonly Func<DateTime, object>? TimeOf = FromDateTime(TimeType);
        internal static readonly Func<object, TimeSpan, object>? AddToTime = TimeType is null ? null
            : Of<Func<object, TimeSpan, object>>([typeof(object), typeof(TimeSpan)], given => Expression.Call(
                Expression.Convert(given[0], TimeType), TimeType.GetMethod("Add", [typeof(TimeSpan)])!, given[1]));
        private static readonly Func<string, object>? ReadDate = Parser(DateType);
        private static readonly Func<string, object>? ReadTime = Parser(TimeType);

        internal static bool IsCivil(object? value) =>
            value?.GetType() is { } type && (type == DateType || type == TimeType);

        /// <summary>The start of the day a <c>Date</c> names, or null for any other value.</summary>
        internal static DateTime? StartOf(object? value) => value is not null && value.GetType() == DateType ? StartOfDate?.Invoke(value) : null;

        /// <summary>How far a <c>Time</c> is past midnight, or null for any other value.</summary>
        internal static TimeSpan? ClockOf(object? value) => value is not null && value.GetType() == TimeType ? SinceMidnight?.Invoke(value) : null;

        internal static object? Parse(string type, string text) => (type == "Date" ? ReadDate : ReadTime)?.Invoke(text);

        private static Func<DateTime, object>? FromDateTime(Type? type) => type is null ? null
            : Of<Func<DateTime, object>>([typeof(DateTime)], given => Expression.Call(type.GetMethod("FromDateTime")!, given[0]));

        private static Func<string, object>? Parser(Type? type) =>
            type?.GetMethod("Parse", [typeof(string), typeof(IFormatProvider)]) is not { } parse ? null
                : Of<Func<string, object>>([typeof(string)], given => Expression.Call(parse, given[0],
                    Expression.Constant(CultureInfo.InvariantCulture, typeof(IFormatProvider))));

        private static TDelegate Of<TDelegate>(Type[] parameters, Func<ParameterExpression[], Expression> body) where TDelegate : Delegate
        {
            var given = Array.ConvertAll(parameters, Expression.Parameter);
            var result = typeof(TDelegate).GetMethod("Invoke")!.ReturnType;
            return Expression.Lambda<TDelegate>(Expression.Convert(body(given), result), given).Compile();
        }
    }
}
