namespace Haruspex.Ir;

/// <summary>How a procedure reads a key of a parameter's JSON as a scalar (<see cref="IrKeyRead"/>).</summary>
public enum IrKeyReadBy
{
    /// <summary>A column of <c>OPENJSON … WITH</c>, which converts the value's text to its type, and cuts a longer one without an error where the type is text.</summary>
    WithColumn,

    /// <summary><c>JSON_VALUE</c>, whose value is <c>nvarchar(4000)</c>: longer text isn't cut, but is NULL under a lax path.</summary>
    JsonValue,

    /// <summary>
    /// A read that keeps an object around the key whole, at any depth: <c>JSON_QUERY</c>, <c>OPENJSON</c> with no <c>WITH</c>, or a column
    /// <c>AS JSON</c>. The key's value is returned as it was sent, so it is converted to no type, loses nothing and fails on nothing.
    /// </summary>
    Object,
}
