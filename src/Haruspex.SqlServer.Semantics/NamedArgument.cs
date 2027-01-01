namespace Haruspex.SqlServer.Semantics;

/// <summary>What the arguments of one of the server's own functions name (<see cref="NamingFunctions.ArgumentOf"/>).</summary>
internal enum NamedArgument
{
    /// <summary>An object, by the first.</summary>
    Object,

    /// <summary>A type, by the first.</summary>
    Type,

    /// <summary>An assembly, by the first.</summary>
    Assembly,

    /// <summary>A cursor, by the second, and where it is known by the first.</summary>
    Cursor,

    /// <summary>Something of the class that the second gives, by the first.</summary>
    Securable,

    /// <summary>What an extended property is of, by the kind and the name of each level from the second on.</summary>
    Property,

    /// <summary>SQL, which the first holds and the function describes without running it.</summary>
    Text,
}
