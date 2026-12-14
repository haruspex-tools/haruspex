using Haruspex.Ir;

namespace Haruspex.SqlServer.Inference;

/// <summary>A parameter as a caller sees it: its name, the shape of what may be sent, and whether it may be left out or comes back.</summary>
/// <param name="Name">Its name, with its <c>@</c>.</param>
/// <param name="Type">What a caller may send.</param>
/// <param name="HasDefault">Whether a caller may leave it out.</param>
/// <param name="IsOutput">Whether its value comes back.</param>
internal sealed record ParameterShape(string Name, Shape Type, bool HasDefault, bool IsOutput)
{
    /// <summary>For a table-valued parameter of a table type the model defines, the type's name and definition; null otherwise.</summary>
    public (string Key, IrTableType Definition)? TableType { get; init; }

    /// <summary>For a parameter of <c>xml(collection)</c> whose collection the IR can define, the collection's key; null otherwise.</summary>
    public string? XmlSchemaCollection { get; init; }

    /// <summary>For a parameter of a CLR type the IR can define, the type's key; null otherwise.</summary>
    public string? ClrType { get; init; }

    /// <summary>
    /// The definitions of the collection and CLR type the parameter or its table type's columns are declared with, where the IR can
    /// define them (0.48).
    /// </summary>
    public UserTypeDefinitions UserTypes { get; init; } = UserTypeDefinitions.None;

    /// <summary>
    /// For a parameter declared to hold JSON of a schema, what a non-null value of it parses to, which a caller is to send; null
    /// otherwise (docs/decisions/0143-a-parameter-s-json-may-be-declared.md).
    /// </summary>
    public Shape? Content { get; init; }

    /// <summary>
    /// For an undeclared parameter whose every use is a JSON read the inference follows, what a non-null value of it parses to, as
    /// those reads take it; null otherwise (docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md).
    /// </summary>
    public Shape? InferredContent { get; init; }

    /// <summary>For a parameter the body reads as JSON whose JSON isn't inferred, the first use that stops it; null otherwise.</summary>
    public IrContentNotInferred? ContentNotInferred { get; init; }

    /// <summary>
    /// For an input parameter of a procedure whose body was read, what a NULL argument does to the call
    /// (<see cref="Walker.NullArguments"/>); null otherwise, when nothing is known of it.
    /// </summary>
    public NullArgument? Null { get; init; }

    /// <summary>
    /// Whether its declared default is NULL (<see cref="Model.Parameter.DefaultIsNull"/>), so that a call that leaves it out
    /// sends NULL (observed:
    /// <c>A_parameter_left_out_or_sent_default_takes_its_default_and_only_a_null_one_meets_the_guard</c>); false when it has none,
    /// or another. Why: docs/decisions/0161-a-parameter-whose-null-default-a-guard-refuses-is-required.md.
    /// </summary>
    public bool DefaultIsNull { get; init; }
}
