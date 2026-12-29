using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>What a <see cref="Redefinition"/> means for a reader, in words: the reason an object's definition is not trusted.</summary>
public static class Redefinitions
{
    /// <summary>Why the object's definition cannot be trusted, in a sentence.</summary>
    /// <param name="redefinition">The statement that changes the object after its definition.</param>
    public static string Why(Redefinition redefinition)
    {
        ArgumentNullException.ThrowIfNull(redefinition);
        if (redefinition.Respelling is { } respelling)
            return $"{redefinition.Name} isn't known: {respelling.Why}";
        if (redefinition.InAnotherCaseThan is { } earlier)
        {
            return $"{redefinition.Name} may be {earlier}, which the script defines before the {Statement(redefinition.Statement)} at {redefinition.At}, or a second object, "
                + "which it is where the database's collation counts case. Whether it does isn't known, so nor is which definition applies. Write the name in the same case each time.";
        }

        return redefinition.Statement == RedefiningStatement.UnreadScript
            ? $"{redefinition.Name} is named in a deployment script at {redefinition.At} that haruspex can't read, so what it does to it isn't known."
            : redefinition.Statement == RedefiningStatement.UnreadString
            ? $"{redefinition.Name} is named in a string at {redefinition.At} that can't be read, since nothing sets a SQLCMD variable in it, so what it does to it isn't known."
            : redefinition.Statement == RedefiningStatement.Transaction
            ? InTransaction(redefinition.Name.ToString(), redefinition.At)
            : redefinition.IsThroughVariable
            ? $"{redefinition.Name} may be changed by {Statement(redefinition.Statement)} at {redefinition.At}: a SQLCMD variable that nothing sets is part of one of the two names, so which definition applies isn't known."
            : $"{redefinition.Name} {(redefinition.IsOfAny ? "may be" : "is")} changed by {Statement(redefinition.Statement)} at {redefinition.At}, {(redefinition.IsOfAny ? NotLiteral : "")}{Consequence(redefinition.Timing)}";
    }

    /// <summary>What follows where the script may roll back the definition it makes.</summary>
    private static string InTransaction(string name, SourceLocation at) =>
        $"{name} is defined or dropped in a transaction that begins at {at}, and nothing shows that the script commits it, so which definition applies isn't known.";

    /// <summary>Why a statement may be about an object it doesn't name.</summary>
    private const string NotLiteral = "which takes a name that isn't written as a literal, ";

    /// <summary>What follows from when the change runs, which ends the sentence.</summary>
    private static string Consequence(RedefinitionTiming timing) => timing switch
    {
        RedefinitionTiming.AnotherScript => "and which definition applies depends on the order the scripts run.",
        RedefinitionTiming.SameScript => "in the script that defines it, and haruspex doesn't apply that change.",
        RedefinitionTiming.Deployment => "in a script every deployment runs, and haruspex doesn't apply that change.",
        RedefinitionTiming.AnyTime => "which may run at any time, so which definition applies isn't known.",
    };

    /// <summary>Why a name may mean another object than the one the model gives it, in a sentence.</summary>
    /// <param name="written">The name as written: without its schema, or with it.</param>
    /// <param name="change">The statement that may make or take away an object of the name.</param>
    public static string Why(string written, NameChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.Respelling is { } respelling)
            return $"{written} may mean another object: {respelling.Why}";
        if (change.Move == RedefiningStatement.Transaction)
            return InTransaction(written, change.At);
        if (change.IsNeeded)
            return $"{written} may mean another object: the {change.Statement} at {change.At} needs {change.Schema}.{change.Name}, which the project doesn't define.";
        var what = change.Name is null ? (change.Appears ? "an object of any name" : "any object") + (change.Schema is { } schema ? $" in {schema}" : "")
            : change is { Schema: null, IsOfAny: true } ? $"an object named {change.Name} in any schema"
            : change.Schema is null ? $"an object named {change.Name} in the executing user's default schema" : $"{change.Schema}.{change.Name}";
        return $"{written} may mean another object: the {change.Statement} at {change.At}{(change.IsOfAny ? $", {NotLiteral}" : " ")}may {(change.Appears ? "make" : "take away")} {what}, and {(change is { Move: not null, Timing: not RedefinitionTiming.AnyTime } ? "haruspex doesn't apply that change" : "it may run before or after this")}.";
    }

    /// <summary>The statement as T-SQL writes it, in capitals: <c>ALTER TABLE</c>, <c>DROP PROCEDURE</c>.</summary>
    public static string Statement(RedefiningStatement statement) => statement switch
    {
        RedefiningStatement.AlterTable => "ALTER TABLE",
        RedefiningStatement.DropTable => "DROP TABLE",
        RedefiningStatement.AlterProcedure => "ALTER PROCEDURE",
        RedefiningStatement.DropProcedure => "DROP PROCEDURE",
        RedefiningStatement.AlterFunction => "ALTER FUNCTION",
        RedefiningStatement.DropFunction => "DROP FUNCTION",
        RedefiningStatement.CreateView => "CREATE VIEW",
        RedefiningStatement.AlterView => "ALTER VIEW",
        RedefiningStatement.CreateOrAlterView => "CREATE OR ALTER VIEW",
        RedefiningStatement.DropView => "DROP VIEW",
        RedefiningStatement.CreateTable => "CREATE TABLE",
        RedefiningStatement.SelectInto => "SELECT … INTO",
        RedefiningStatement.CreateProcedure => "CREATE PROCEDURE",
        RedefiningStatement.CreateOrAlterProcedure => "CREATE OR ALTER PROCEDURE",
        RedefiningStatement.CreateFunction => "CREATE FUNCTION",
        RedefiningStatement.CreateOrAlterFunction => "CREATE OR ALTER FUNCTION",
        RedefiningStatement.UnreadScript => "a deployment script that can't be read",
        RedefiningStatement.UnreadString => "a string that can't be read",
        RedefiningStatement.DropSynonym => "DROP SYNONYM",
        RedefiningStatement.OtherSpelling => "a statement that may make it again by another spelling of its name",
        RedefiningStatement.Rename => "sp_rename",
        RedefiningStatement.Transfer => "ALTER SCHEMA … TRANSFER",
        RedefiningStatement.ChangeOwner => "sp_changeobjectowner",
        RedefiningStatement.Transaction => "BEGIN TRANSACTION",
    };
}
