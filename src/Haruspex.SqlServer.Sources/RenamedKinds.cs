namespace Haruspex.SqlServer.Sources;

/// <summary>What an <c>sp_rename</c> may rename, by its <c>@objtype</c> (<see cref="Renaming"/>).</summary>
[Flags]
internal enum RenamedKinds
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>What <c>sys.objects</c> lists: a table, a module, a constraint and the rest.</summary>
    Object = 1,

    /// <summary>An alias, CLR or table type.</summary>
    Type = 2,

    /// <summary>A column of a table or a view.</summary>
    Column = 4,

    /// <summary>An index, or the constraint or the statistics of its name.</summary>
    Index = 8,

    /// <summary>Whatever the name finds.</summary>
    Any = Object | Type | Column | Index,
}
