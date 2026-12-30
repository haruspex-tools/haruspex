namespace Haruspex.SqlServer.Semantics;

/// <summary>What a table's or function's name a statement writes means here (<see cref="WrittenObject"/>).</summary>
public enum WrittenObjectKind
{
    /// <summary>A local temporary table, there only once something creates it.</summary>
    Temporary,

    /// <summary>An object of another database or a linked server, which the project doesn't show.</summary>
    Elsewhere,

    /// <summary>A name that is, or may be, of an object of the server's own (<see cref="Model.ServerNames"/>), whatever the project has of it.</summary>
    Servers,

    /// <summary>A name the project has no object of, or no function of where a function is called.</summary>
    Missing,

    /// <summary>An object of the project: <see cref="WrittenObject.Found"/>.</summary>
    Found,

    /// <summary>
    /// A built-in rowset function, as SQL writes it (<c>STRING_SPLIT</c>, <c>GENERATE_SERIES</c>, the <c>REGEXP_</c> tables, or
    /// <c>OPENJSON</c> without <c>WITH</c>), which a compatibility level that lacks it takes for an object it can't find.
    /// </summary>
    BuiltIn,
}
