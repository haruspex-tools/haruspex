using System.Globalization;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What SQL Server refuses a module for because of an argument of a rowset function in <c>FROM</c>: a type the function doesn't take, <c>GENERATE_SERIES</c>'s arguments of two types, its step
/// of 0, and <c>STRING_SPLIT</c>'s ordinal flag (observed: <c>RefusedRowsetObservationTests</c>; docs/decisions/0234).
/// </summary>
/// <remarks>
/// The server goes through the arguments in order and names the first it refuses, so nothing is said past one whose type isn't known. A <c>NULL</c> without a type is taken in every place.
/// </remarks>
/// <param name="model">The project, whose level and functions count.</param>
internal sealed class RowsetRefusals(DatabaseModel model)
{
    private static readonly BuiltInType[] Strings = [BuiltInType.Char, BuiltInType.VarChar, BuiltInType.NChar, BuiltInType.NVarChar];

    private static readonly BuiltInType[] Numbers = [BuiltInType.TinyInt, BuiltInType.SmallInt, BuiltInType.Int, BuiltInType.BigInt, BuiltInType.Decimal, BuiltInType.Numeric];

    private readonly bool observed = ModuleRefusal.ObservedAt(model.CompatibilityLevel);

    /// <summary>A call this reads.</summary>
    /// <param name="function">The function.</param>
    /// <param name="name">Its name as it is written.</param>
    /// <param name="arguments">Its arguments, in order.</param>
    /// <param name="scope">What they are read in.</param>
    /// <param name="at">The call.</param>
    public sealed class Call(BuiltInFunction function, string name, IReadOnlyList<ScalarExpression> arguments, QueryScope scope, TableReference at)
    {
        /// <summary>The function.</summary>
        public BuiltInFunction Function => function;

        /// <summary>Its name as it is written.</summary>
        public string Name => name;

        /// <summary>Its arguments, in order.</summary>
        public IReadOnlyList<ScalarExpression> Arguments => arguments;

        /// <summary>What they are read in.</summary>
        public QueryScope Scope => scope;

        /// <summary>The call.</summary>
        public TableReference At => at;
    }

    /// <summary>
    /// The call a source is, where the level has the function and it has a number of arguments the function takes; null otherwise. A level that lacks the function takes the name for one that
    /// isn't there, and looks at no argument. Where the project defines a function of that name nothing is said.
    /// </summary>
    /// <param name="relation">A source.</param>
    public Call? Of(RelationSymbol? relation)
    {
        var call = relation switch
        {
            SplitCall { Syntax: { Parameters.Count: 2 or 3 } split } symbol => new Call(RowsetFunctions.StringSplit, split.Name.Value, [.. split.Parameters], symbol.Arguments, split),
            SeriesCall { Syntax: { Parameters.Count: 2 or 3 } series } symbol => new Call(RowsetFunctions.GenerateSeries, series.Name.Value, [.. series.Parameters], symbol.Arguments, series),
            RegexpTableCall { Syntax: { Parameters.Count: 2 or 3 } regexp } symbol => new Call(symbol.Function, regexp.Name.Value, [.. regexp.Parameters], symbol.Arguments, regexp),
            OpenJsonCall { Syntax: { Variable: { } document } json } symbol => new Call(RowsetFunctions.OpenJson, "OPENJSON", json.RowPattern is { } path ? [document, path] : [document], symbol.Arguments, json),
            _ => null,
        };
        return observed && call is not null && model.CompatibilityLevel >= RowsetFunctions.LevelOf(call.Function)
            && !model.Functions.Any(o => model.Names.Compare(o.Name.Name, call.Name) != NameMatch.Different)
                ? call : null;
    }

    /// <summary>
    /// The call a source is where it isn't read (<see cref="Of"/>) and the server may refuse it: of a number of arguments the function doesn't take, in a project with a function of its name, or
    /// where no level is declared. Null for any other source, and below the level that has the function, where its name is one that isn't there.
    /// </summary>
    /// <param name="relation">A source.</param>
    public TableReference? Unread(RelationSymbol? relation)
    {
        (BuiltInFunction Function, TableReference At)? call = relation switch
        {
            SplitCall split => (RowsetFunctions.StringSplit, split.Syntax),
            SeriesCall series => (RowsetFunctions.GenerateSeries, series.Syntax),
            RegexpTableCall regexp => (regexp.Function, regexp.Syntax),
            OpenJsonCall json => (RowsetFunctions.OpenJson, json.Syntax),
            _ => null,
        };
        return call is var (function, at) && Of(relation) is null && !(model.CompatibilityLevel < RowsetFunctions.LevelOf(function)) ? at : null;
    }

    /// <summary>Adds to <paramref name="found"/> what the server surely refuses <paramref name="call"/> for, after what its arguments hold.</summary>
    /// <param name="call">The call.</param>
    /// <param name="scope">Where its arguments stand.</param>
    /// <param name="found">What is found so far.</param>
    public static void Check(Call call, CreateScope scope, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(found);
        var refused = call.Function == RowsetFunctions.StringSplit ? Split(call, scope)
            : call.Function == RowsetFunctions.GenerateSeries ? Series(call, scope)
            : call.Function == RowsetFunctions.OpenJson ? Each(call, scope, Json)
            : Each(call, scope, Regexp);
        if (refused is not var (what, error, remedy))
            return;
        var last = call.Arguments[^1];
        if (ReferenceEquals(refused, Refused.Unsaid))
        {
            found.Add(PlacedRefusal.MayBe(call.At, last.StartOffset + last.FragmentLength + 1));
            return;
        }

        found.Add(new PlacedRefusal(
            call.At, last.StartOffset + last.FragmentLength + 1, new ModuleRefusal($"{call.Name}({string.Join(", ", call.Arguments.Select(FragmentText.OneLine))}) {what}, which SQL Server refuses (error {error})", remedy)));
    }

    // ---- types -------------------------------------------------------------------------------------------------------------

    /// <summary>The first argument <paramref name="refusal"/> has an error for, or <see cref="Refused.Unsaid"/> where one before it has no known type; null where there is none.</summary>
    private static Refused? Each(Call call, CreateScope scope, Func<int, ScalarType, (string Error, string Remedy)?> refusal)
    {
        for (var i = 0; i < call.Arguments.Count; i++)
        {
            if (scope.TypeOf(call.Arguments[i]) is not { } given)
                return Refused.Unsaid;
            if (given.Type is { } type && refusal(i, type) is var (error, remedy))
                return Given(given, i, error, remedy);
        }

        return null;
    }

    private static Refused Given(OperandType given, int argument, string error, string remedy) =>
        new(string.Create(CultureInfo.InvariantCulture, $"is given {given.Text} as argument {argument + 1}"), error, remedy);

    private static (string Error, string Remedy)? Json(int argument, ScalarType given)
    {
        const string Remedy = "convert it to `nvarchar(max)`";
        return given.Type.IsAnyOf(BuiltInType.Xml, BuiltInType.SqlVariant) || (argument == 1 && given.Type == BuiltInType.Json) ? ("257", Remedy)
            : given.Type.IsAnyOf(BuiltInType.Image, BuiltInType.Timestamp) ? ("206", Remedy)
            : null;
    }

    private static (string Error, string Remedy)? Regexp(int argument, ScalarType given) =>
        !given.Type.IsAnyOf(Strings) ? ("8116", "convert it to a string")
        : argument > 0 && given.IsMax ? ("8116", "convert it to a string of a length, not `max`")
        : argument == 2 && given.Type.IsAnyOf(BuiltInType.NChar, BuiltInType.NVarChar) ? ("8116", "give the flags as `varchar`, such as `'i'` without an `N`")
        : null;

    // ---- STRING_SPLIT ------------------------------------------------------------------------------------------------------

    /// <summary>The two strings, then the flag: an <c>int</c> or a <c>bit</c> before it is a constant, and a constant before it is 0 or 1.</summary>
    private static Refused? Split(Call call, CreateScope scope)
    {
        const string Remedy = "write `1` for the column `ordinal`, or `0`";
        if (Each(call, scope, (i, type) => type.Type.IsAnyOf(i < 2 ? Strings : [BuiltInType.Int, BuiltInType.Bit]) ? null : ("8116", i < 2 ? "convert it to a string" : Remedy)) is { } typed)
            return typed;
        if (call.Arguments is not [_, _, var flag] || Bare(flag) is NullLiteral)
            return null;
        if (Constant(flag, scope) is { Value: var value })
            return value is null or 0 or 1 ? null : new Refused("has an ordinal flag that is neither 0 nor 1", "4199", Remedy);
        return IsNoConstant(flag) ? new Refused("has an ordinal flag that isn't a constant", "8748", Remedy) : Refused.Unsaid;
    }

    // ---- GENERATE_SERIES ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// Numbers of one type, one after another, and then a step that isn't 0, which the server looks at only where all three are constants and the first isn't a <c>NULL</c> without a type. Two
    /// <c>decimal</c>s are one type whatever their digits, unless no <c>decimal</c> holds both, past which nothing is said, nor past a <c>decimal</c> beside a <c>numeric</c>.
    /// </summary>
    private static Refused? Series(Call call, CreateScope scope)
    {
        (int Argument, OperandType Type)? before = null;
        var (whole, fraction) = (0, 0);
        for (var i = 0; i < call.Arguments.Count; i++)
        {
            if (scope.TypeOf(call.Arguments[i]) is not { } given)
                return Refused.Unsaid;
            if (given.Type is not { Type: var type })
                continue;
            if (!type.IsAnyOf(Numbers))
                return Given(given, i, "8116", "convert it to a whole number or a `decimal`");
            if (before is var (first, other) && other.Type is { Type: var held })
            {
                if (held != type && IsDecimal(held) && IsDecimal(type))
                    return Refused.Unsaid;
                if (held != type)
                    return new Refused(string.Create(CultureInfo.InvariantCulture, $"is given {other.Text} as argument {first + 1} and {given.Text} as argument {i + 1}"), "5373", "convert its arguments to one type");
            }

            before = (i, given);
            if (IsDecimal(type))
                (whole, fraction) = (Math.Max(whole, given.Type.Precision - given.Type.Scale), Math.Max(fraction, given.Type.Scale));
            if (whole + fraction > 38)
                return Refused.Unsaid;
        }

        if (call.Arguments is not [var start, var stop, var step] || start is NullLiteral || Bare(step) is NullLiteral || call.Arguments.Any(IsNoConstant) || Constant(step, scope) is { Value: null or not 0 })
            return null;
        return Constant(start, scope) is not null && (stop is NullLiteral || Constant(stop, scope) is not null) && Constant(step, scope) is not null
            ? new Refused("has a step of 0", "4199", "give it a step above or below 0")
            : Refused.Unsaid;

        static bool IsDecimal(BuiltInType type) => type.IsAnyOf(BuiltInType.Decimal, BuiltInType.Numeric);
    }

    // ---- constants ---------------------------------------------------------------------------------------------------------

    /// <summary>The whole number an argument surely is to the server, a <c>NULL</c> with a type included; null for any other expression.</summary>
    private static WorkedConstant? Constant(ScalarExpression argument, CreateScope scope) =>
        SortConstant.Of(argument) is { Kind: SortConstant.Kinds.Constant, Position: { } value } ? new WorkedConstant(BuiltInType.Int, value) : WorkedConstant.Of(argument, scope.TypeOf);

    /// <summary>Whether an argument surely isn't a constant to the server. One that neither this nor <see cref="Constant"/> tells of may be either.</summary>
    private static bool IsNoConstant(ScalarExpression argument) => Bare(argument) is var bare && (bare is ColumnReferenceExpression or VariableReference || ComputedExpression.Surely(bare));

    private static ScalarExpression Bare(ScalarExpression expression) => expression is ParenthesisExpression { Collation: null, Expression: var inner } ? Bare(inner) : expression;

    private sealed record Refused(string What, string Error, string Remedy)
    {
        /// <summary>What the server may refuse, which haruspex doesn't work out.</summary>
        public static Refused Unsaid { get; } = new("", "", "");
    }
}
