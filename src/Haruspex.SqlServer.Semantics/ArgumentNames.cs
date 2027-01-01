namespace Haruspex.SqlServer.Semantics;

/// <summary>What the arguments of a procedure of the server's name, and what the call does to it (<see cref="SystemProcedureNames"/>).</summary>
internal enum ArgumentNames
{
    /// <summary>No object.</summary>
    None,

    /// <summary>The object that an extended property is of, by the kind and the name of each level.</summary>
    Property,

    /// <summary>An object, by the first argument.</summary>
    Names,

    /// <summary>A module, by the first argument, and by the second whether it is a trigger on the database or the server.</summary>
    NamesModule,

    /// <summary>An object or a type, by the first argument.</summary>
    NamesObjectOrType,

    /// <summary>A table or a view, by its name, its schema and its database, each an argument.</summary>
    Columns,

    /// <summary>What it renames or moves (<see cref="Syntax.Renaming"/>).</summary>
    Renames,

    /// <summary>A trigger that it changes, by the first argument, and by the last whether it is one on the database or the server.</summary>
    Trigger,

    /// <summary>A default or a rule, and the column or the type that has it from then on.</summary>
    Binds,

    /// <summary>A column or a type that no longer has one.</summary>
    Unbinds,

    /// <summary>An object that it changes, by the first argument.</summary>
    Changes,

    /// <summary>A type of <c>dbo</c>'s that it makes.</summary>
    MakesType,

    /// <summary>A type of <c>dbo</c>'s that it drops.</summary>
    DropsType,
}
