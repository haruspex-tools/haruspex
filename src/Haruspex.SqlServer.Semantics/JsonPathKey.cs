namespace Haruspex.SqlServer.Semantics;

/// <summary>How a column's name fits the object <c>FOR JSON PATH</c> builds (<see cref="JsonPathKeys.Add"/>).</summary>
public enum JsonPathKey
{
    /// <summary>It has a key of its own.</summary>
    Fits,

    /// <summary>A part of it between dots is empty, as in <c>a..b</c>, which SQL Server refuses (13603).</summary>
    EmptyPart,

    /// <summary>Another column has its key, or a key it nests under, which SQL Server refuses (13601).</summary>
    Taken,
}
