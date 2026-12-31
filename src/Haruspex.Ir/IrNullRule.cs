namespace Haruspex.Ir;

/// <summary>A reason a value can be null. Its name in the IR's JSON is in <see cref="IrWireNames"/>.</summary>
/// <remarks>
/// Each names the reason, never the SQL that causes it, so that a front end for any dialect can give it: the construct is
/// where the reason's <see cref="IrNullReason.At"/> points. The examples below are SQL Server's, which the SQL Server front
/// end gives each reason for; its README lists them all (<c>docs/decisions/0025-null-reasons-in-neutral-terms.md</c>).
/// </remarks>
public enum IrNullRule
{
    /// <summary>The column it reads is declared nullable (or not declared <c>NOT NULL</c>).</summary>
    NullableColumn,

    /// <summary>
    /// It comes from the optional side of an outer join, which has no row when nothing matches: a left join's right side, or
    /// either side of a full join (0.13).
    /// </summary>
    UnmatchedRow,

    /// <summary>
    /// It comes from the right side of an outer lateral join (SQL Server's <c>OUTER APPLY</c>), whose query returns no row for
    /// some row of the left. A lateral query that always returns a row (an aggregate without <c>GROUP BY</c>, a query without
    /// <c>FROM</c>, a <c>VALUES</c> list) never gives it. Apart from <see cref="UnmatchedRow"/> because what removes it differs:
    /// a query that always returns a row, rather than a condition that the row matched.
    /// </summary>
    UnmatchedLateralRow,

    /// <summary>It is a subquery, which is null when it returns no rows.</summary>
    EmptySubquery,

    /// <summary>It is a nested object that is left out when every one of its fields is null.</summary>
    AllFieldsNull,

    /// <summary>
    /// It is an aggregate over rows that may be none, and null over none: <c>MIN</c>, <c>MAX</c>, <c>json_arrayagg</c> or
    /// <c>json_objectagg</c> without GROUP BY, or a PIVOT's column where its group has no matching row.
    /// </summary>
    EmptyAggregate,

    /// <summary>It is a scalar function's result, typed from the declared return type only, so it may be NULL.</summary>
    FunctionResult,

    /// <summary>It is a function's parameter, which a caller may pass as NULL.</summary>
    Parameter,

    /// <summary>
    /// It is a call of a function declared <c>WITH RETURNS NULL ON NULL INPUT</c> with an argument that may be null: such
    /// a call is NULL without running the body.
    /// </summary>
    NullInput,

    /// <summary>It is a query result, which returns nothing when no rows match.</summary>
    NoRows,

    /// <summary>
    /// It is a result whose statement may not run (it is in a branch, or after a <c>RETURN</c> that may be taken), so the
    /// result set may be missing altogether rather than empty. Only a result after which every result may be missing too
    /// has it, so the result sets a client receives are always the first ones listed.
    /// </summary>
    NotRun,

    /// <summary>It is a procedure's variable, which holds null until a value that is never null is assigned on every path.</summary>
    Variable,

    /// <summary>
    /// It is a <c>COUNT</c>, an <c>int</c>, which over more than 2,147,483,647 rows overflows: an error by default, but NULL
    /// when the caller's session has <c>ANSI_WARNINGS</c> and <c>ARITHABORT</c> off, which a procedure cannot prevent.
    /// <c>COUNT_BIG</c> does not.
    /// </summary>
    CountOverflow,

    /// <summary>
    /// It is arithmetic, a <c>SUM</c>, <c>AVG</c> or <c>PRODUCT</c>, a numeric function (<c>ROUND</c>, <c>ABS</c>, <c>POWER</c>, …) or a
    /// conversion that can overflow its type or divide by zero: an error by default, but NULL when the caller's session has
    /// <c>ANSI_WARNINGS</c> and <c>ARITHABORT</c> off, which a procedure cannot prevent.
    /// <c>COALESCE</c> or <c>ISNULL</c> with a value never null removes it.
    /// </summary>
    ArithmeticOverflow,

    /// <summary>
    /// It is a decimal value that may be rounded to fewer places than it has (0.18): a conversion to a type of fewer places,
    /// an assignment that converts so, values brought to a common type of fewer places, arithmetic whose result keeps fewer
    /// places than its operands need, an average, a product. In SQL Server that rounds silently by default, but with
    /// <c>NUMERIC_ROUNDABORT</c> on it is an error, NULL when the caller's session also has <c>ANSI_WARNINGS</c> and
    /// <c>ARITHABORT</c> off, and NULL under <c>TRY_CAST</c> and <c>TRY_CONVERT</c> whatever those are: a session a procedure
    /// cannot prevent.
    /// </summary>
    PrecisionLoss,

    /// <summary>It is <c>TRY_CAST</c>, <c>TRY_CONVERT</c> or <c>TRY_PARSE</c> of a value that may not convert, which gives NULL instead of an error.</summary>
    FailedConversion,

    /// <summary>
    /// It is a grouped column or expression, and the query adds subtotal rows, which total over it and hold NULL in it (super-aggregate rows:
    /// <c>ROLLUP</c>, <c>CUBE</c>, <c>GROUPING SETS</c>), unless a test shows that the row doesn't.
    /// </summary>
    SubtotalRow,

    /// <summary>
    /// It is a column a statement that takes several actions reports, which has no value for some of them: in SQL Server's
    /// <c>MERGE</c> ... <c>OUTPUT</c>, a <c>deleted</c> column for the rows it inserts, an <c>inserted</c> column for the rows it
    /// deletes, and a column of its source for the rows it changes because they are not matched by the source.
    /// </summary>
    MissingForAction,

    /// <summary>
    /// It is a column of a row a statement proposed, which other code runs in place of storing (SQL Server's <c>INSTEAD OF</c>
    /// trigger), so what the table requires of a stored row, a value included, was never checked of it.
    /// </summary>
    ProposedRow,

    /// <summary>It is a choice with no branch for when no condition holds (a <c>CASE</c> without <c>ELSE</c>), so NULL then.</summary>
    NoBranchMatched,

    /// <summary>
    /// A result of a <c>CASE</c>, <c>IIF</c> or <c>CHOOSE</c> it may give is the <c>NULL</c> literal, or it is (or reads) the
    /// <c>NULL</c> literal itself, as a bare <c>NULL</c> select item (an <c>int</c>) or <c>CAST(NULL AS date)</c> (0.14).
    /// </summary>
    NullLiteral,

    /// <summary>
    /// It is given an argument outside the range it reads, an index, a code, a position, a count or a length, for which it
    /// gives NULL rather than an error: a <c>CHOOSE</c> whose index may be below 1 or above its count of values, or (from 0.21)
    /// a string function such as <c>CHAR</c> of a code past 255, <c>ASCII</c> of an empty string, or <c>STUFF</c> at a start
    /// past its string's end. A name or an id is such an argument too (worded so since 5 Dec 2026, the format unchanged): a lookup
    /// gives NULL for one that resolves to nothing, or to something the caller isn't allowed to see, which the project can't
    /// rule out for an object it defines (<c>DB_NAME(id)</c>, <c>IDENT_CURRENT</c>, <c>OBJECT_ID</c> and the other catalogue
    /// functions). Why: docs/decisions/0174-a-catalogue-lookup-is-nullable-whatever-the-project-defines.md.
    /// </summary>
    OutOfRange,

    /// <summary>
    /// It is a <c>COALESCE</c> one of whose arguments, a subquery or a call, is tested and then read again: the second read may
    /// be NULL (another statement changed the rows between them, or the call gives another value). Or it is an inline function's
    /// parameter that the function tests, given such an argument, which is read for each place the parameter is. Or
    /// it is read by the key of a row an existence guard found, which nothing holds until the read. Before 0.12 the argument's
    /// own reasons were given instead. No seed reaches it; it is observed.
    /// </summary>
    ReadTwice,

    /// <summary>It is made NULL when it equals a given value (<c>NULLIF</c>, NULL when its two arguments compare equal).</summary>
    NullWhenEqual,

    /// <summary>
    /// It is read from JSON at a path, and the JSON holds <c>null</c> there or, read leniently, nothing or the wrong kind of
    /// value. In SQL Server: a column <c>OPENJSON</c> reads (0.13), or a <c>JSON_VALUE</c> (0.14), NULL where the JSON holds
    /// <c>null</c>, under a <c>strict</c> path too, and, under a lax path, where nothing is there, or an <c>AS JSON</c> column
    /// finds a scalar, or a scalar column or <c>JSON_VALUE</c> an object or array (or, for <c>JSON_VALUE</c>, a string longer
    /// than 4,000 characters). (A number too large for the column is NULL as well under the caller's <c>ANSI_WARNINGS</c> and
    /// <c>ARITHABORT</c> off.) And a <c>JSON_CONTAINS</c> whose path finds nothing, a <c>strict</c> one too.
    /// </summary>
    JsonNullOrAbsent,

    /// <summary>
    /// It is a window function over a frame that may hold no row (0.14): an aggregate, <c>FIRST_VALUE</c> or
    /// <c>LAST_VALUE</c> whose <c>ROWS</c> frame may leave out the current row (<c>ROWS BETWEEN 2 PRECEDING AND 1 PRECEDING</c>
    /// has nothing before the first row) is NULL there, over a column never null too. The default frame, and any frame that
    /// holds the current row, is never empty.
    /// </summary>
    EmptyFrame,

    /// <summary>
    /// It is <c>LAG</c> or <c>LEAD</c> without a default (0.14), NULL where the row it reads is past the partition's edge.
    /// </summary>
    WindowEdge,

    /// <summary>
    /// It is a math function that may be given a value outside its domain (0.15): <c>SQRT</c> of a negative, <c>LOG</c> or
    /// <c>LOG10</c> of 0 or less or to a base of 0 or 1, <c>POWER</c> of a negative to a fractional power. That is an invalid
    /// floating point operation: an error by default, but NULL when the caller's session has <c>ANSI_WARNINGS</c> and
    /// <c>ARITHABORT</c> off, which a procedure cannot prevent, as for <see cref="ArithmeticOverflow"/>.
    /// </summary>
    DomainError,

    /// <summary>
    /// It is a sample statistic, <c>STDEV</c> or <c>VAR</c> (0.15), which is NULL over fewer than two values that are not NULL:
    /// a group or a window's frame of one row, with <c>GROUP BY</c> too. The population forms, <c>STDEVP</c> and <c>VARP</c>,
    /// are 0 over one value.
    /// </summary>
    TooFewValues,

    /// <summary>Its type is unknown, so nothing is proved about it.</summary>
    Unknown,

    /// <summary>
    /// Its declaration says it may be null, or absent: in results declared for a procedure whose results cannot be inferred (in the
    /// config file, or in the SQL by <c>haruspex.results</c>), where <see cref="IrNullReason.At"/> is the procedure declared; or (0.28) in the JSON a column is declared to
    /// hold, where it is the column, <c>schema.table.column</c>.
    /// </summary>
    Declared,

    /// <summary>
    /// Of a result in a document combining two databases (0.24): only one of them returns it, so against the other it is missing.
    /// </summary>
    NotInBoth,

    /// <summary>
    /// It is read from XML by <c>.value()</c> (0.34) or as an <c>OPENXML</c> column, which is NULL where its path finds no node,
    /// or the XML is NULL. Why: docs/decisions/0133-an-xml-value-is-a-kind-of-its-own-a-branded-string.md and
    /// docs/decisions/0137-xml-s-nodes-query-for-xml-and-openxml-are-typed-as-the-server-gives-them.md.
    /// </summary>
    XmlValue,

    /// <summary>
    /// It reads the state of the session, the call or the server, which may hold no value (0.38; the server since 5 Dec 2026, the
    /// format unchanged): in SQL Server, <c>SCOPE_IDENTITY()</c> and <c>@@IDENTITY</c> before an insert gives an identity, and after
    /// one into a table without one; the error functions (<c>ERROR_MESSAGE()</c> and the rest) outside a <c>CATCH</c>;
    /// <c>@@SERVERNAME</c> on a server with no local name; <c>COLUMNS_UPDATED()</c> outside a DML trigger and <c>EVENTDATA()</c>
    /// outside a DDL trigger, a procedure a trigger runs included. Where it is read never removes it: a value that is NULL in some
    /// state is nullable in every one. <see cref="IrNullReason.Detail"/> says which state. Why:
    /// docs/decisions/0146-a-session-value-is-nullable-unless-it-is-never-null-in-any-state.md.
    /// </summary>
    SessionState,

    /// <summary>
    /// It is computed by a call the server may run again after a filter has tested it (0.39): in SQL Server, a CLR scalar
    /// function's, or a T-SQL scalar function's that reaches one, which the server copies into the filter and the select list and
    /// runs for each when the method is marked deterministic, whether it is or not; or any call not known to give one value each
    /// time, such as <c>NEWID()</c>, in a <c>VALUES</c> list of several rows or a <c>UNION ALL</c> that reads no table, whose values
    /// the server computes where they are read. So a filter, a <c>CASE</c> branch or
    /// <c>COALESCE</c> that tested the column proves nothing of what is read; rows stored first keep what they hold.
    /// <see cref="IrNullReason.Detail"/> names the call. Why: docs/decisions/0150-a-value-the-server-may-compute-again-is-proved-by-no-filter.md.
    /// </summary>
    ComputedAgain,

    /// <summary>
    /// It is a parameter whose body tests it for NULL, but a NULL argument may still not fail the call (0.43): a path the NULL
    /// takes reaches a return or the end with no error, or first meets a statement that may change something outside the
    /// procedure, an assignment to the parameter, or a construct the walk doesn't follow. Where <see cref="IrNullReason.At"/> points
    /// is that statement, and <see cref="IrNullReason.Detail"/> says which. Only on an <see cref="IrParameter"/>. Why:
    /// docs/decisions/0158-a-parameter-a-guard-refuses-null-is-required.md.
    /// </summary>
    NullAccepted,

    /// <summary>
    /// It is encrypted, decrypted or signed with a key that may not be usable (in 0.49), and gives NULL then rather than
    /// an error: in SQL Server, a symmetric key not open in the session (<c>ENCRYPTBYKEY</c>, <c>DECRYPTBYKEY</c>), or a key,
    /// passphrase, password or authenticator that doesn't fit the bytes it is given (bytes that are another key's ciphertext or no
    /// ciphertext at all, a wrong passphrase, a protected private key's missing password, or a certificate's wrong one). Where it is
    /// read never removes it: an <c>OPEN SYMMETRIC KEY</c> before the call doesn't make the bytes the key's.
    /// <see cref="IrNullReason.Detail"/> says which states. Why: docs/decisions/0193-a-key-a-call-may-not-be-able-to-use-is-a-null-reason-of-its-own.md.
    /// </summary>
    KeyUnusable,
}
