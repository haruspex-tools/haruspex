namespace Haruspex.SqlServer.Graph;

/// <summary>Why the graph can't show all that an object does (<see cref="GraphDocument.GraphUnresolved.Reason"/>).</summary>
public static class UnresolvedReasons
{
    /// <summary>A name that nothing in the project has.</summary>
    public const string MissingObject = "missing-object";

    /// <summary>A name that nothing in the project has, though it may be of a kind that has no node: an external table or a constraint.</summary>
    public const string KindNotHeld = "kind-not-held";

    /// <summary>A name that a statement may give to another object, or that the collation may take for another's.</summary>
    public const string NameMayChange = "name-may-change";

    /// <summary>A permission on a whole schema, which holds whatever else is in it.</summary>
    public const string WholeSchema = "whole-schema";

    /// <summary>A name in a database that the project doesn't declare, which may be this one, where nothing has the name here.</summary>
    public const string MaybeThisDatabase = "maybe-this-database";

    /// <summary>A name in another database or on another server, whose triggers and views may come back here.</summary>
    public const string OtherDatabase = "other-database";

    /// <summary>A temporary table that the body doesn't surely make itself, so that it may be its caller's.</summary>
    public const string CallerTable = "caller-table";

    /// <summary>A temporary procedure, which the caller makes.</summary>
    public const string CallerProcedure = "caller-procedure";

    /// <summary>A cursor that the body doesn't surely declare itself, so that it may be its caller's.</summary>
    public const string CallerCursor = "caller-cursor";

    /// <summary>A temporal table whose history table the source doesn't name, so that the server names it.</summary>
    public const string HistoryNotNamed = "history-not-named";

    /// <summary>A statement whose event isn't known, so that it may fire any trigger on the database or the server.</summary>
    public const string DdlEvent = "ddl-event";

    /// <summary>A synonym for another synonym, which the server refuses to follow.</summary>
    public const string SynonymOfSynonym = "synonym-of-synonym";

    /// <summary>A module whose text the source doesn't hold, since it is encrypted.</summary>
    public const string Encrypted = "encrypted";

    /// <summary>A module whose code is in an assembly.</summary>
    public const string ClrBody = "clr-body";

    /// <summary>A module that the source lists without its text.</summary>
    public const string NoBody = "no-body";

    /// <summary>An object that another statement defines, changes or drops too, so that the definition that stands may not be the one that was read.</summary>
    public const string DefinedTwice = "defined-twice";

    /// <summary>A number of a numbered procedure other than the first, which isn't read.</summary>
    public const string ProcedureNumber = "procedure-number";

    /// <summary>A kind of statement or table source that no rule reads.</summary>
    public const string StatementNotHandled = "statement-not-handled";

    /// <summary>A name that no rule reads.</summary>
    public const string NameNotHandled = "name-not-handled";

    /// <summary>SQL that is run from a string.</summary>
    public const string DynamicSql = "dynamic-sql";

    /// <summary>A procedure whose name is in a variable.</summary>
    public const string ProcedureVariable = "procedure-variable";

    /// <summary>A procedure that may be the server's own, and act on what its arguments name.</summary>
    public const string SystemProcedure = "system-procedure";

    /// <summary>A function that takes an object's name or SQL as a string.</summary>
    public const string FunctionTakesName = "function-takes-name";

    /// <summary>A method or a property of a value, whose type may be a CLR one.</summary>
    public const string TypeMethod = "type-method";

    /// <summary>A call or a query that another database or server runs, whose code may name this database.</summary>
    public const string RunsElsewhere = "runs-elsewhere";

    /// <summary>Rows read from outside the database, by a source that runs nothing here.</summary>
    public const string ReadsElsewhere = "reads-elsewhere";

    /// <summary>A Service Broker statement, which may start a queue's procedure.</summary>
    public const string ServiceBroker = "service-broker";

    /// <summary>A change to a partition function or scheme, which changes each table on it.</summary>
    public const string PartitionFunction = "partition-function";
}
