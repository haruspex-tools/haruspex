using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>The kinds of thing a name may mean.</summary>
public enum MeaningKind
{
    /// <summary>One or more objects of the project (<see cref="NameMeaning.Objects"/>), an assembly or a DDL trigger.</summary>
    Defined,

    /// <summary>Nothing the project defines, though its kind is one the model holds.</summary>
    Missing,

    /// <summary>Nothing the project defines, and it may be of a kind the model doesn't hold, such as an external table; or, for a model read without its statements, a kind only they say (<see cref="KeptSource.Others"/>).</summary>
    KindNotHeld,

    /// <summary>Every object of a schema, those the project doesn't define included.</summary>
    WholeSchema,

    /// <summary>
    /// Something of another database or server. Where the project doesn't declare the database, it may be this one, so <see cref="NameMeaning.Objects"/> has what the
    /// name would mean here, and <see cref="NameMeaning.Wanted"/> its name where that is nothing.
    /// </summary>
    Elsewhere,

    /// <summary>A temporary table, by its last part.</summary>
    TemporaryTable,

    /// <summary>A temporary procedure.</summary>
    TemporaryProcedure,

    /// <summary>A cursor.</summary>
    Cursor,

    /// <summary>The system's own: a view of <c>sys</c>, a system procedure, a system function called with its schema.</summary>
    System,

    /// <summary>A DML trigger's <c>inserted</c> or <c>deleted</c>: rows of the table it is on.</summary>
    ChangedRows,
}
