using Haruspex.Collections;

namespace Haruspex.Ir;

/// <param name="Name">The parameter's name as declared, including any sigil such as <c>@</c>.</param>
/// <param name="Type">
/// The declared type, with its facts: what the parameter keeps of a value a caller sends, and so the rule a client checks a
/// value against before sending it (a longer string is cut short, a decimal of more places rounded).
/// </param>
/// <param name="HasDefault">Whether the caller may omit it.</param>
/// <param name="Passing">How it is passed: input, with what a NULL argument does; <c>OUTPUT</c>; or table-valued.</param>
public sealed record IrParameter(string Name, IrType Type, bool HasDefault, IrPassing Passing)
{
    /// <summary>
    /// How it is passed (<see cref="IrPassing"/>): input, with what a NULL argument does; <c>OUTPUT</c>; or table-valued, with the
    /// key of its type. One value, so an <c>OUTPUT</c> or table-valued parameter can't hold a NULL argument the body was never
    /// tested for, and a table-valued one can't be <c>OUTPUT</c>.
    /// </summary>
    public IrPassing Passing
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = Passing ?? throw new ArgumentNullException(nameof(Passing));

    // IsOutput, TableType and Null are read from Passing, as the four below them are from Null, never stored, and can't be set: they
    // stay for the code that only reads a parameter. Code that builds or writes a parameter uses Passing.

    /// <summary>Whether it is an <c>OUTPUT</c> parameter (<see cref="IrPassedOut"/>).</summary>
    public bool IsOutput => Passing is IrPassedOut;

    /// <summary>
    /// For a table-valued parameter (0.26), the key of its type's definition in <see cref="IrDocument.TableTypes"/>
    /// (<see cref="IrPassedTable.TableType"/>); null for every other parameter.
    /// </summary>
    public string? TableType => Passing is IrPassedTable table ? table.TableType : null;

    /// <summary>
    /// For a parameter of <c>xml</c> typed by a schema collection whose definition the document holds (0.48), the key of that
    /// definition in <see cref="IrDocument.XmlSchemaCollections"/>; null for every other parameter, and for one whose collection's
    /// schemas the source doesn't give.
    /// </summary>
    public string? XmlSchemaCollection { get; init; }

    /// <summary>
    /// For a parameter of a CLR user-defined type whose definition the document holds (0.48), the key of that definition in
    /// <see cref="IrDocument.ClrTypes"/>; null for every other parameter.
    /// </summary>
    public string? ClrType { get; init; }

    /// <summary>
    /// The database's description of the parameter (0.33), from an extended property the config file names; null when it has none. Documentation, not a claim, so
    /// <see cref="IrComparison"/> reports no change in it. Why: docs/decisions/0128-a-column-s-description-reaches-the-fields-that-are-that-column.md.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>
    /// For a parameter declared to hold JSON of a schema (0.37, <see cref="IrDeclarations.Parameters"/>), what a non-null value of it
    /// parses to, as declared: the JSON a caller is to send, which <see cref="Type"/>, the text it is sent as, still bounds. Null
    /// for every other parameter. Why: docs/decisions/0143-a-parameter-s-json-may-be-declared.md.
    /// </summary>
    public IrType? Content { get; init; }

    /// <summary>
    /// For a parameter no declaration covers, whose every use the body makes is a read of it as JSON the inference follows (0.49),
    /// what a non-null value of it parses to, as those reads take it: a value is refused only where a read certain to run fails on
    /// it, or no read keeps it. Proven from the body, not declared, so never beside <see cref="Content"/>, and listed in no
    /// declaration or override. Null for every other parameter. Why:
    /// docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md.
    /// </summary>
    public IrType? InferredContent { get; init; }

    /// <summary>
    /// For a parameter the body reads as JSON but whose JSON isn't inferred (0.49), the first use that stops it; null for every other
    /// parameter, so never beside <see cref="Content"/> or <see cref="InferredContent"/>.
    /// </summary>
    public IrContentNotInferred? ContentNotInferred { get; init; }

    /// <summary>
    /// What a non-null value of the parameter parses to, declared (<see cref="Content"/>) or inferred (<see cref="InferredContent"/>):
    /// the JSON a caller sends, which every reader of the types a parameter reaches walks; null when it has neither.
    /// </summary>
    public IrType? JsonContent => Content ?? InferredContent;

    /// <summary>
    /// Whether the parameter is of SQL Server's <c>json</c> type: JSON text whose content its type doesn't give, as inference types one
    /// (a <c>vector(n)</c>'s type gives its array), or a scalar the document says is <c>json</c>. The type rewrites a number written
    /// with an exponent, which the emitters check or say
    /// (docs/decisions/0195-a-json-parameter-s-numbers-are-checked-as-the-json-type-keeps-them.md). Derived, not written.
    /// </summary>
    public bool IsJsonType =>
        Type is IrJsonText { Content: null } || (Type is IrScalar { Sql: { } sql } && string.Equals(sql, "json", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// What a NULL argument does (0.43): an input parameter's (<see cref="IrPassedIn.Null"/>), and untested for an <c>OUTPUT</c> or
    /// table-valued one, which holds none.
    /// </summary>
    public IrNullArgument Null => Passing is IrPassedIn input ? input.Null : Untested;

    // The four below are read from Null, never stored, and can't be set: they stay for the code that only reads a parameter (the
    // comparison, the fit, the Zod emitter, explain and the tests), which would otherwise each switch over the cases to ask one
    // question.

    /// <summary>For a refused parameter, each statement that ends a path the NULL takes (<see cref="IrNullRefused.By"/>); empty for every other.</summary>
    public EquatableArray<IrRefusal> RefusedBy => Null is IrNullRefused refused ? refused.By : [];

    /// <summary>For an accepted parameter, why (<see cref="IrNullAccepted.Because"/>); empty for every other.</summary>
    public EquatableArray<IrNullReason> AcceptedBecause => Null is IrNullAccepted accepted ? accepted.Because : [];

    /// <summary>
    /// Whether a NULL argument fails every call (<see cref="IrNullRefused"/>), so a caller may not send one. False claims nothing: a
    /// caller may send NULL.
    /// </summary>
    public bool RefusesNull => Null is IrNullRefused;

    /// <summary>
    /// Whether a refused parameter's declared default is a NULL it refuses (<see cref="IrNullRefused.DefaultRefused"/>). False for
    /// every other parameter, so false says nothing of what the default is: the fact is written only where it decides a claim.
    /// </summary>
    public bool DefaultRefused => Null is IrNullRefused { DefaultRefused: true };

    /// <summary>Whether a caller may leave it out: it has a default, and that default is not a NULL the procedure refuses.</summary>
    public bool MayBeLeftOut => HasDefault && !DefaultRefused;

    /// <summary>The NULL argument of every parameter that holds none.</summary>
    private static readonly IrNullUntested Untested = new();
}
