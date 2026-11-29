namespace Haruspex.Config;

/// <summary>A schema of an OpenAPI document that can't be rewritten exactly, saying why: its type is unknown.</summary>
public sealed class UntranslatableSchemaException : Exception
{
    /// <summary>Not rewritten, for no reason given.</summary>
    public UntranslatableSchemaException()
    {
    }

    /// <summary>Not rewritten, saying why.</summary>
    public UntranslatableSchemaException(string message)
        : base(message)
    {
    }

    /// <summary>Not rewritten, saying why, because of another failure.</summary>
    public UntranslatableSchemaException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
