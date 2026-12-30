namespace Haruspex.SqlServer.Semantics;

/// <summary>Why what something reaches isn't known.</summary>
public enum UnfollowedReason
{
    /// <summary>A kind of statement or table source that the closed list doesn't have (<see cref="StatementAccess"/>).</summary>
    StatementNotHandled,

    /// <summary>A name that no rule reads.</summary>
    NameNotHandled,

    /// <summary>SQL run from a string.</summary>
    DynamicSql,

    /// <summary>A procedure named by a variable.</summary>
    ProcedureVariable,

    /// <summary>A procedure whose name begins <c>sp_</c> or <c>xp_</c>, which may be the server's own, and act on what its arguments name.</summary>
    SystemProcedure,

    /// <summary>A number of a numbered procedure other than the first, whose body the model doesn't hold.</summary>
    ProcedureNumber,

    /// <summary>A function that takes an object's name or SQL as a string, or one not known to take neither.</summary>
    FunctionTakesName,

    /// <summary>A method or a property of a value whose type may be a CLR one, so an assembly's code.</summary>
    TypeMethod,

    /// <summary>A call or a query that another database or server runs, whose code may name this database.</summary>
    RunsElsewhere,

    /// <summary>Rows read from outside the database, by a source that runs nothing here.</summary>
    ReadsElsewhere,

    /// <summary>A Service Broker statement, which may start a queue's procedure.</summary>
    ServiceBroker,

    /// <summary>A change to a partition function or scheme, which changes each table on it (observed: a <c>SPLIT RANGE</c> repartitions the tables).</summary>
    PartitionFunction,
}
