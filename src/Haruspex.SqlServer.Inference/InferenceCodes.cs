using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The codes of what inference reports (HAR2xxx), each explained on its page in <c>docs/diagnostics</c>: an unknown in the
/// output, a note with one code for each of its reasons but those only a declaration resolves (<see cref="Of"/>), and what
/// inference could not check, a warning. The notes first given to the reasons only a declaration resolves (2002, 2016 to
/// 2020) are retired: the config layer reports those unknowns, each once, with what to declare.
/// </summary>
public static class InferenceCodes
{
    /// <summary>A write to a table the project doesn't define, so its triggers, which could return results, can't be seen.</summary>
    public static DiagnosticCode UndefinedWriteTarget { get; } = new(2101, DiagnosticSeverity.Warning, "A write to an object the project doesn't define");

    /// <summary>
    /// A JSON path that never finds a value in JSON whose shape is known, since the shape can never have what it asks for: a key
    /// a closed object doesn't have, a key of a string or an array, an index past a fixed array's end.
    /// </summary>
    public static DiagnosticCode PathFindsNothing { get; } = new(2102, DiagnosticSeverity.Warning, "A JSON path that never finds a value");

    /// <summary>
    /// The callers are declared to hold <c>UNMASK</c>, but a module runs as another user (<c>EXECUTE AS</c>), whose permissions decide
    /// what it reads, so masked columns are still read as masked.
    /// </summary>
    public static DiagnosticCode UnmaskNotApplied { get; } = new(2103, DiagnosticSeverity.Warning, "The callers' UNMASK isn't applied");

    /// <summary>
    /// A column <c>EXEC … WITH RESULT SETS</c> declares that doesn't hold every value of the callee's column it converts: a string
    /// cut short, by its length or by the bytes its characters may take, an <c>int</c> written <c>*</c>, a number failing the call, a
    /// type the callee's never converts to, or <c>NOT NULL</c> over a column that may be null. A lint: the declaration still
    /// types the call, since the server enforces it.
    /// </summary>
    public static DiagnosticCode NarrowerDeclaredColumn { get; } = new(2104, DiagnosticSeverity.Warning, "A declared result column narrower than the callee's");

    /// <summary>
    /// <c>EXEC … WITH RESULT SETS</c> that the callee's result sets never match: another number of sets, or a set of another
    /// number of columns. Every call fails, so no path continues past it.
    /// </summary>
    public static DiagnosticCode DeclaredSetsNeverMatch { get; } = new(2105, DiagnosticSeverity.Warning, "Declared result sets the callee never returns");

    /// <summary>
    /// A result column without a name, as the mssql driver sees it: typed in its place, but the driver hands every one over under
    /// the key <c>""</c>, and several as an array, or as nothing haruspex can type when the first may be NULL (decision 0159). An
    /// alias names it. Titled for the driver, apart from <see cref="UnnamedColumn"/>, the unknown where a name is needed.
    /// </summary>
    public static DiagnosticCode UnnamedColumns { get; } = new(2106, DiagnosticSeverity.Warning, "A result column the mssql driver keys by an empty name");

    /// <summary>
    /// A procedure's parameter declared to hold JSON of a schema that allows a value a read certain to run fails on: a key it leaves
    /// optional that a strict read requires, a kind a strict read fails on, or a value a column can't convert. The message quotes the
    /// value, which the schema as written allows. The declaration still types the parameter.
    /// </summary>
    public static DiagnosticCode DeclaredJsonRefused { get; } = new(2107, DiagnosticSeverity.Warning, "A declared JSON parameter the procedure refuses");

    /// <summary>
    /// A procedure's parameter declared to hold JSON of a schema that allows a number a <c>WITH</c> column certain to run can't hold:
    /// a digit past a decimal's or money's scale, or a number a <c>real</c> can't hold. The call goes on with another number. The
    /// message quotes the value, which the schema as written allows, and what the read makes of it. The declaration still types the
    /// parameter.
    /// </summary>
    public static DiagnosticCode DeclaredJsonChanged { get; } = new(2108, DiagnosticSeverity.Warning, "A declared JSON parameter the procedure changes");

    /// <summary>
    /// A view, function, procedure, trigger, table, type or sequence of the project that SQL Server surely refuses to create, with the error it gives and
    /// what creates it instead (<see cref="RefusedObjects"/>); or a query file it surely refuses to run (<see cref="RefusedFiles"/>). Reported whether or not anything reads it; what reads it is unknown.
    /// </summary>
    public static DiagnosticCode RefusedObject { get; } = new(2109, DiagnosticSeverity.Warning, "An object or query file SQL Server refuses");

    /// <summary>
    /// A column SQL Server can't find that no unknown reports: in WHERE, ORDER BY, an UPDATE, a variable never read, and the rest
    /// (<see cref="NotFoundColumns"/>), or a second one in an expression whose first is an unknown. No claim rests on it, so it is no
    /// unknown; but the server refuses the module at CREATE, or the statement when it runs, and the message says which.
    /// </summary>
    public static DiagnosticCode ColumnNotFound { get; } = new(2110, DiagnosticSeverity.Warning, "A column SQL Server can't find that no unknown reports");

    /// <summary>
    /// <c>FOR JSON … WITHOUT_ARRAY_WRAPPER</c> over a query that may return more than one row (<see cref="SeveralObjects"/>): claimed as one
    /// object, where two rows are text that isn't JSON.
    /// </summary>
    public static DiagnosticCode SeveralObjects { get; } = new(2111, DiagnosticSeverity.Warning, "JSON without its array wrapper that may be several objects");

    /// <summary>
    /// A result that looks its row up by a key, and may still return it twice, since the server may read it by a scan (<see cref="RepeatedRows"/>), so that
    /// it is claimed as any number of rows. A note, since nothing in the SQL is wrong.
    /// </summary>
    public static DiagnosticCode RepeatedRow { get; } = new(2112, DiagnosticSeverity.Note, "A result whose row a scan may return twice");

    /// <summary>
    /// A statement that fails whenever it runs, in a module the server creates (<see cref="FailingStatements"/>), such as a temporary table made with a column twice. A path that meets it returns
    /// nothing, so a procedure whose every path does lists no result set, and the message says why.
    /// </summary>
    public static DiagnosticCode FailingStatement { get; } = new(2113, DiagnosticSeverity.Warning, "A statement that fails whenever it runs");

    /// <summary>An unknown for <see cref="IrUnknownReason.UnsupportedStatement"/>.</summary>
    public static DiagnosticCode UnsupportedStatement { get; } = Unknown(2001, "A statement that isn't modelled yet");

    /// <summary>An unknown for <see cref="IrUnknownReason.Redefined"/>.</summary>
    public static DiagnosticCode Redefined { get; } = Unknown(2003, "An object defined again, or changed by another statement");

    /// <summary>An unknown for <see cref="IrUnknownReason.UnsupportedQuery"/>.</summary>
    public static DiagnosticCode UnsupportedQuery { get; } = Unknown(2004, "A query form that isn't modelled yet");

    /// <summary>An unknown for <see cref="IrUnknownReason.UnsupportedExpression"/>.</summary>
    public static DiagnosticCode UnsupportedExpression { get; } = Unknown(2005, "An expression that isn't modelled yet");

    /// <summary>An unknown for <see cref="IrUnknownReason.UnsupportedSource"/>.</summary>
    public static DiagnosticCode UnsupportedSource { get; } = Unknown(2006, "A table source that isn't modelled yet");

    /// <summary>An unknown for <see cref="IrUnknownReason.UnsupportedSqlType"/>.</summary>
    public static DiagnosticCode UnsupportedSqlType { get; } = Unknown(2007, "A SQL type that isn't modelled yet");

    /// <summary>An unknown for <see cref="IrUnknownReason.UnresolvedTable"/>.</summary>
    public static DiagnosticCode UnresolvedTable { get; } = Unknown(2008, "A table the project doesn't define");

    /// <summary>An unknown for <see cref="IrUnknownReason.UnresolvedColumn"/>.</summary>
    public static DiagnosticCode UnresolvedColumn { get; } = Unknown(2009, "A column that can't be found or is ambiguous");

    /// <summary>An unknown for <see cref="IrUnknownReason.UnnamedColumn"/>.</summary>
    public static DiagnosticCode UnnamedColumn { get; } = Unknown(2010, "A result column without a name");

    /// <summary>An unknown for <see cref="IrUnknownReason.DuplicateColumn"/>.</summary>
    public static DiagnosticCode DuplicateColumn { get; } = Unknown(2011, "Two result columns with the same key");

    /// <summary>An unknown for <see cref="IrUnknownReason.UnresolvedRecursion"/>.</summary>
    public static DiagnosticCode UnresolvedRecursion { get; } = Unknown(2012, "Recursion that reached no fixed point");

    /// <summary>An unknown for <see cref="IrUnknownReason.JsonShapeUnknown"/>.</summary>
    public static DiagnosticCode JsonShapeUnknown { get; } = Unknown(2013, "JSON whose shape isn't visible");

    /// <summary>An unknown for <see cref="IrUnknownReason.CallerTempTable"/>.</summary>
    public static DiagnosticCode CallerTempTable { get; } = Unknown(2014, "A temporary table the caller may create");

    /// <summary>An unknown for <see cref="IrUnknownReason.VaryingResults"/>.</summary>
    public static DiagnosticCode VaryingResults { get; } = Unknown(2015, "Result sets that depend on the path taken");

    /// <summary>An unknown for <see cref="IrUnknownReason.TriggerResults"/>.</summary>
    public static DiagnosticCode TriggerResults { get; } = Unknown(2021, "A trigger that may return result sets");

    /// <summary>An unknown for <see cref="IrUnknownReason.HiddenColumn"/>.</summary>
    public static DiagnosticCode HiddenColumn { get; } = Unknown(2022, "A result set with a hidden column");

    /// <summary>An unknown for <see cref="IrUnknownReason.SqlcmdVariable"/>.</summary>
    public static DiagnosticCode SqlcmdVariable { get; } = Unknown(2023, "A SQLCMD variable a deployment replaces");

    /// <summary>Retired: an unknown for <see cref="IrUnknownReason.ExternalCode"/> is reported as HAR4204 or HAR4205.</summary>
    public static DiagnosticCode ExternalCode { get; } = Retire(2002, "Results from code outside the project");

    /// <summary>Retired: an unknown for <see cref="IrUnknownReason.DynamicSql"/> is reported as HAR4204 or HAR4205.</summary>
    public static DiagnosticCode DynamicSql { get; } = Retire(2016, "Dynamic SQL");

    /// <summary>Retired: an unknown for <see cref="IrUnknownReason.ProcedureVariable"/> is reported as HAR4204 or HAR4205.</summary>
    public static DiagnosticCode ProcedureVariable { get; } = Retire(2017, "A procedure chosen when the call runs");

    /// <summary>Retired: an unknown for <see cref="IrUnknownReason.SystemProcedure"/> is reported as HAR4204 or HAR4205.</summary>
    public static DiagnosticCode SystemProcedure { get; } = Retire(2018, "A system procedure");

    /// <summary>Retired: an unknown for <see cref="IrUnknownReason.MissingProcedure"/> is reported as HAR4204 or HAR4205.</summary>
    public static DiagnosticCode MissingProcedure { get; } = Retire(2019, "A procedure that isn't in the project");

    /// <summary>Retired: an unknown for <see cref="IrUnknownReason.AmbiguousProcedure"/> is reported as HAR4204 or HAR4205.</summary>
    public static DiagnosticCode AmbiguousProcedure { get; } = Retire(2020, "A procedure name more than one schema has");

    /// <summary>A query file's parameter whose type its uses don't decide, which a declaration in the file decides instead.</summary>
    public static DiagnosticCode UndecidedParameter { get; } = Unknown(2024, "A query file's parameter its uses don't decide");

    /// <summary>
    /// JSON built as text, <c>'[' + string_agg(…) + ']'</c> and its kin, found by its construction wherever it is written
    /// (<see cref="JsonTextNotes"/>): the place, and the constructor that builds the same JSON, escaped by the engine and typed
    /// exactly. An inventory for modernisation, not an unknown: such text is typed where the server guarantees its shape.
    /// </summary>
    public static DiagnosticCode JsonBuiltAsText { get; } = new(2025, DiagnosticSeverity.Note, "JSON built as text");

    /// <summary>
    /// A result set a procedure or query file returns as <c>FOR XML</c> (<see cref="XmlResultNotes"/>): text the application must parse
    /// itself, which <c>FOR JSON</c> would build as JSON that haruspex types. A note beside the result's unknown.
    /// </summary>
    public static DiagnosticCode ForXmlResult { get; } = new(2026, DiagnosticSeverity.Note, "A result set returned as FOR XML");

    /// <summary>
    /// An unknown for <see cref="IrUnknownReason.Refused"/>: SQL the server refuses, or may, where something reads it. An object
    /// it surely refuses to create has the warning <see cref="RefusedObject"/> as well, read or not.
    /// </summary>
    public static DiagnosticCode Refused { get; } = Unknown(2027, "Refused by SQL Server, or may be");

    /// <summary>
    /// The code of the note an unknown with <paramref name="reason"/> is reported with; null for a reason only a declaration
    /// can resolve (code outside the project, an encrypted definition, dynamic SQL, a procedure chosen when it runs, a system procedure, one outside
    /// the project or one more than one schema has), whose unknowns the config layer reports instead, each once, with what to
    /// declare (HAR4204, HAR4205). A switch over every reason, so a reason added to the IR fails the build here until it is
    /// given a code or said to be one of those.
    /// </summary>
    public static DiagnosticCode? Of(IrUnknownReason reason) => reason switch
    {
        IrUnknownReason.UnsupportedStatement => UnsupportedStatement,
        IrUnknownReason.ExternalCode => null,
        IrUnknownReason.Redefined => Redefined,
        IrUnknownReason.UnsupportedQuery => UnsupportedQuery,
        IrUnknownReason.UnsupportedExpression => UnsupportedExpression,
        IrUnknownReason.UnsupportedSource => UnsupportedSource,
        IrUnknownReason.UnsupportedSqlType => UnsupportedSqlType,
        IrUnknownReason.UnresolvedTable => UnresolvedTable,
        IrUnknownReason.UnresolvedColumn => UnresolvedColumn,
        IrUnknownReason.UnnamedColumn => UnnamedColumn,
        IrUnknownReason.DuplicateColumn => DuplicateColumn,
        IrUnknownReason.UnresolvedRecursion => UnresolvedRecursion,
        IrUnknownReason.JsonShapeUnknown => JsonShapeUnknown,
        IrUnknownReason.CallerTempTable => CallerTempTable,
        IrUnknownReason.VaryingResults => VaryingResults,
        IrUnknownReason.DynamicSql => null,
        IrUnknownReason.ProcedureVariable => null,
        IrUnknownReason.SystemProcedure => null,
        IrUnknownReason.MissingProcedure => null,
        IrUnknownReason.AmbiguousProcedure => null,
        IrUnknownReason.TriggerResults => TriggerResults,
        IrUnknownReason.HiddenColumn => HiddenColumn,
        IrUnknownReason.EncryptedDefinition => null,
        IrUnknownReason.SqlcmdVariable => SqlcmdVariable,
        IrUnknownReason.UndecidedParameter => UndecidedParameter,
        IrUnknownReason.Refused => Refused,
    };

    private static DiagnosticCode Unknown(int number, string title) => new(number, DiagnosticSeverity.Note, title);

    private static DiagnosticCode Retire(int number, string title) => Unknown(number, title) with { Retired = true };
}
