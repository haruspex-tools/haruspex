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
        return redefinition.Statement == RedefiningStatement.UnreadScript
            ? $"{redefinition.Name} is named in a deployment script at {redefinition.At} that haruspex can't read, so what it does to it isn't known."
            : redefinition.Statement == RedefiningStatement.UnreadString
            ? $"{redefinition.Name} is named in a string at {redefinition.At} that can't be read, since nothing sets a SQLCMD variable in it, so what it does to it isn't known."
            : redefinition.IsThroughVariable
            ? $"{redefinition.Name} may be changed by {Statement(redefinition.Statement)} at {redefinition.At}: a SQLCMD variable that nothing sets is part of one of the two names, so which definition applies isn't known."
            : $"{redefinition.Name} is changed by {Statement(redefinition.Statement)} at {redefinition.At}, and which definition applies depends on the order the scripts run.";
    }

    /// <summary>Why a name may mean another object than the one the model gives it, in a sentence.</summary>
    /// <param name="written">The name as written: without its schema, or with it.</param>
    /// <param name="change">The statement that may make or take away an object of the name.</param>
    public static string Why(string written, NameChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.IsNeeded)
            return $"{written} may mean another object: the {change.Statement} at {change.At} needs {change.Schema}.{change.Name}, which the project doesn't define.";
        var what = change.Schema is null ? $"an object named {change.Name} in the executing user's default schema" : $"{change.Schema}.{change.Name}";
        return $"{written} may mean another object: the {change.Statement} at {change.At} may {(change.Appears ? "make" : "take away")} {what}, and it may run before or after this.";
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
    };
}
