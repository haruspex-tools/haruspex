namespace Haruspex.Ir;

/// <summary>What one read of a key of a parameter's JSON does with one value (<see cref="IrSqlTypes.Reading"/>).</summary>
internal enum IrReadOutcome
{
    /// <summary>Nothing observed says.</summary>
    CantSay,

    /// <summary>It gives the value back as sent.</summary>
    Keeps,

    /// <summary>It gives another value without an error: text cut short, a fraction rounded.</summary>
    Changes,

    /// <summary>It gives another value or fails, by the type of the parameter: a number too long for the text it is read as is cut from <c>nvarchar(max)</c>, and is <c>*</c> or an error from <c>json</c>.</summary>
    Loses,

    /// <summary>It gives a value for text that isn't written as one of its type: 0 for <c>""</c> as an <c>int</c>.</summary>
    MakesUp,

    /// <summary>It fails, or gives NULL where the session's options say so.</summary>
    Fails,
}
