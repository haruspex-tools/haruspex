using System.Globalization;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// Which statements of a script surely run, and which surely don't, where a transaction is open and the script raises no error: the two arms of
/// <c>IF @@ERROR = 0 COMMIT ELSE ROLLBACK</c>. That a script raises none is the README's assumption ("Every script deploys without an error").
/// </summary>
/// <remarks>
/// <para>
/// <b>What a condition may test.</b> <c>@@TRANCOUNT</c>, which is 1 or more while a transaction is open; <c>@@ERROR</c>, which is 0 after a statement that raised no
/// error; and <c>XACT_STATE()</c>, which is 1. One that tests anything else says nothing, whatever stands beside it.
/// </para>
/// <para>
/// <b>What raises no error and still changes them</b> (observed: <c>GuardedCommitObservationTests</c>). <c>RAISERROR … WITH SETERROR</c> sets <c>@@ERROR</c> at any
/// severity, in a procedure or a trigger too, so what rests on <c>@@ERROR</c> says so (<see cref="Place.RestsOnError"/>). An error that a <c>CATCH</c> keeps to itself may
/// leave the transaction one that can only be rolled back, so that <c>XACT_STATE()</c> is -1, until the batch ends.
/// </para>
/// <para>
/// <b>A <c>CATCH</c></b> doesn't run where it surely raises an error itself, since the script would then have raised one. One that may keep the error to itself may run.
/// </para>
/// </remarks>
internal sealed class TransactionGuards
{
    private static readonly Place Own = new(IsSure: true, IsSkipped: false, RestsOnError: false, EndsAll: false);

    private readonly Dictionary<TSqlStatement, Place> places = new(ReferenceEqualityComparer.Instance);

    /// <summary>Reads what stands around each statement of the batches.</summary>
    /// <param name="batches">Each batch's own statements.</param>
    public TransactionGuards(IEnumerable<IEnumerable<TSqlStatement>> batches)
    {
        foreach (var batch in batches)
        {
            // Whether something in the batch may have kept an error to itself.
            var mayHaveKept = false;
            foreach (var statement in batch)
            {
                Read(statement, Own, ref mayHaveKept);
            }
        }
    }

    /// <summary>What is known of a statement: nothing of one in a module's body.</summary>
    /// <param name="statement">The statement, at any depth.</param>
    public Place Of(TSqlStatement statement) => places.GetValueOrDefault(statement);

    /// <summary>Whether a statement surely raises an error where it runs.</summary>
    /// <param name="statement">The statement, with what it holds.</param>
    public static bool Raises(TSqlStatement statement) => statement switch
    {
        ThrowStatement => true,
        RaiseErrorStatement raise => Severity(raise) > 10,
        BeginEndBlockStatement block => Raise(block.StatementList),
        IfStatement { ElseStatement: { } other } either => Raises(either.ThenStatement) && Raises(other),
        _ => false,
    };

    /// <summary>Whether a <c>RAISERROR</c> is only a message: of a severity written as 10 or less, which leaves <c>@@ERROR</c> at 0.</summary>
    /// <param name="raise">The statement.</param>
    public static bool IsMessage(RaiseErrorStatement raise) => Severity(raise) is >= 0 and <= 10 && !SetsError(raise);

    /// <summary>Whether a statement is a <c>RAISERROR … WITH SETERROR</c>, which sets <c>@@ERROR</c> and may raise no error.</summary>
    /// <param name="statement">The statement.</param>
    public static bool SetsError(TSqlStatement statement) => statement is RaiseErrorStatement raise && (raise.RaiseErrorOptions & RaiseErrorOptions.SetError) != 0;

    private static int? Severity(RaiseErrorStatement raise) => Number(raise.SecondParameter);

    /// <summary>Whether a list of statements surely raises an error, with nothing before it that may leave the list.</summary>
    private static bool Raise(StatementList? list)
    {
        foreach (var statement in list?.Statements ?? [])
        {
            if (Raises(statement))
                return true;
            var exits = new Exits();
            statement.Accept(exits);
            if (exits.Found)
                return false;
        }

        return false;
    }

    private void Read(TSqlStatement statement, Place place, ref bool mayHaveKept)
    {
        places[statement] = place;
        switch (statement)
        {
            case BeginEndBlockStatement block:
                foreach (var inner in block.StatementList.Statements)
                    Read(inner, place, ref mayHaveKept);
                break;
            case IfStatement either:
                var known = Test(either.Predicate, mayHaveKept);
                Read(either.ThenStatement, Under(place, known, true), ref mayHaveKept);
                if (either.ElseStatement is { } other)
                    Read(other, Under(place, known, false), ref mayHaveKept);
                break;
            case WhileStatement loop:
                // Each pass commits one level, until none is open.
                var ends = Test(loop.Predicate, mayHaveKept) is { Value: true, RestsOnError: false } && place.IsSure && IsOnlyCommit(loop.Statement);
                Read(loop.Statement, ends ? place with { EndsAll = true } : Unknown(place), ref mayHaveKept);
                break;
            case TryCatchStatement tried:
                var isRaised = Raise(tried.CatchStatements);
                foreach (var inner in tried.TryStatements.Statements)
                    Read(inner, isRaised ? place : Unknown(place), ref mayHaveKept);
                foreach (var inner in tried.CatchStatements?.Statements ?? [])
                    Read(inner, isRaised ? place with { IsSure = false, IsSkipped = true } : Unknown(place), ref mayHaveKept);
                mayHaveKept |= !isRaised;
                break;
            default:
                // A procedure or a string may keep an error to itself too.
                mayHaveKept |= ModuleTransactions.RunsProjectCode(statement);
                break;
        }
    }

    private static Place Unknown(Place place) => place with { IsSure = false };

    private static Place Under(Place place, Known? known, bool arm) => known is not { } test
        ? Unknown(place)
        : test.Value == arm
        ? place with { RestsOnError = place.RestsOnError || test.RestsOnError }
        : new Place(IsSure: false, IsSkipped: true, RestsOnError: !place.IsSkipped && (place.RestsOnError || test.RestsOnError), EndsAll: false);

    private static bool IsOnlyCommit(TSqlStatement body) => body switch
    {
        CommitTransactionStatement => true,
        BeginEndBlockStatement { StatementList.Statements: var inner } => inner.OfType<CommitTransactionStatement>().Any() && inner.All(s => s is CommitTransactionStatement or PrintStatement),
        _ => false,
    };

    /// <summary>What a condition is where a transaction is open and no error was raised; null where that doesn't say.</summary>
    private static Known? Test(BooleanExpression condition, bool mayHaveKept) => condition switch
    {
        BooleanParenthesisExpression inner => Test(inner.Expression, mayHaveKept),
        BooleanNotExpression not => Test(not.Expression, mayHaveKept) is { } known ? known with { Value = !known.Value } : null,
        BooleanBinaryExpression both => Test(both.FirstExpression, mayHaveKept) is { } first && Test(both.SecondExpression, mayHaveKept) is { } second
            ? new Known(both.BinaryExpressionType == BooleanBinaryExpressionType.And ? first.Value && second.Value : first.Value || second.Value, first.RestsOnError || second.RestsOnError)
            : null,
        BooleanComparisonExpression { FirstExpression: var left, SecondExpression: var right, ComparisonType: var how } =>
            Number(right) is { } number ? Compare(left, how, number, mayHaveKept)
            : Number(left) is { } first && Turned(how) is { } turned ? Compare(right, turned, first, mayHaveKept)
            : null,
        _ => null,
    };

    private static Known? Compare(ScalarExpression tested, BooleanComparisonType how, int number, bool mayHaveKept)
    {
        switch (tested)
        {
            // Every value from 1 up must give the same answer, and one past the number is as good as the rest.
            case GlobalVariableExpression { Name: var name } when Is(name, "@@TRANCOUNT"):
                var first = Holds(1, how, number);
                return first is { } answer && Enumerable.Range(1, Math.Clamp(number, 1, 32) + 1).All(n => Holds(n, how, number) == answer) && number <= 32 ? new Known(answer, false) : null;
            case GlobalVariableExpression { Name: var name } when Is(name, "@@ERROR"):
                return Holds(0, how, number) is { } none ? new Known(none, true) : null;
            case FunctionCall { FunctionName.Value: var function, CallTarget: null, Parameters.Count: 0 } when Is(function, "XACT_STATE"):
                var open = Holds(1, how, number);
                return open is { } state && (!mayHaveKept || Holds(-1, how, number) == state) ? new Known(state, false) : null;
            default:
                return null;
        }
    }

    private static bool Is(string written, string name) => written.Equals(name, StringComparison.OrdinalIgnoreCase);

    private static bool? Holds(int value, BooleanComparisonType how, int number) => how switch
    {
        BooleanComparisonType.Equals => value == number,
        BooleanComparisonType.NotEqualToBrackets or BooleanComparisonType.NotEqualToExclamation => value != number,
        BooleanComparisonType.GreaterThan => value > number,
        BooleanComparisonType.GreaterThanOrEqualTo => value >= number,
        BooleanComparisonType.LessThan => value < number,
        BooleanComparisonType.LessThanOrEqualTo => value <= number,
        _ => null,
    };

    /// <summary>The comparison with its two sides exchanged.</summary>
    private static BooleanComparisonType? Turned(BooleanComparisonType how) => how switch
    {
        BooleanComparisonType.Equals or BooleanComparisonType.NotEqualToBrackets or BooleanComparisonType.NotEqualToExclamation => how,
        BooleanComparisonType.GreaterThan => BooleanComparisonType.LessThan,
        BooleanComparisonType.GreaterThanOrEqualTo => BooleanComparisonType.LessThanOrEqualTo,
        BooleanComparisonType.LessThan => BooleanComparisonType.GreaterThan,
        BooleanComparisonType.LessThanOrEqualTo => BooleanComparisonType.GreaterThanOrEqualTo,
        _ => null,
    };

    private static int? Number(ScalarExpression? expression) => expression switch
    {
        IntegerLiteral literal when int.TryParse(literal.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value) => value,
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Negative, Expression: var inner } => -Number(inner),
        ParenthesisExpression { Expression: var inner } => Number(inner),
        _ => null,
    };

    /// <summary>What is known of a statement, where a transaction is open and the script raises no error.</summary>
    /// <param name="IsSure">Whether it runs.</param>
    /// <param name="IsSkipped">Whether it doesn't.</param>
    /// <param name="RestsOnError">Whether either is known from <c>@@ERROR</c>, which <c>RAISERROR … WITH SETERROR</c> sets without an error.</param>
    /// <param name="EndsAll">Whether it is the <c>COMMIT</c> of a loop that runs until no transaction is open.</param>
    internal readonly record struct Place(bool IsSure, bool IsSkipped, bool RestsOnError, bool EndsAll);

    private readonly record struct Known(bool Value, bool RestsOnError);

    /// <summary>Whether a statement holds one that leaves its batch or its block.</summary>
    private sealed class Exits : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(ReturnStatement node) => Found = true;

        public override void Visit(GoToStatement node) => Found = true;

        public override void Visit(BreakStatement node) => Found = true;

        public override void Visit(ContinueStatement node) => Found = true;
    }
}
