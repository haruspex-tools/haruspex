namespace Haruspex.Ir;

/// <summary>
/// How a claim differs between two documents (<see cref="IrComparison"/>). Each kind is one way what a reader of the IR or
/// its generated code receives can change; <see cref="IrChange.Before"/> and <see cref="IrChange.After"/> say from what and
/// to what.
/// </summary>
public enum IrChangeKind
{
    /// <summary>An object that only the later document has.</summary>
    ObjectAdded,

    /// <summary>An object that only the earlier document has.</summary>
    ObjectRemoved,

    /// <summary>The name settled for generated code changed.</summary>
    ObjectRenamed,

    /// <summary>The kind of object changed.</summary>
    ObjectKindChanged,

    /// <summary>The text a query runs changed, which its generated function sends.</summary>
    TextChanged,

    /// <summary>Whether a call may end with a return code other than 0 changed, which changes what its function returns.</summary>
    ReturnsCodeChanged,

    /// <summary>A parameter only the later document has.</summary>
    ParameterAdded,

    /// <summary>A parameter only the earlier document has.</summary>
    ParameterRemoved,

    /// <summary>The parameters both have are in another order.</summary>
    ParametersReordered,

    /// <summary>Whether a caller may leave the parameter out changed.</summary>
    ParameterDefaultChanged,

    /// <summary>Whether the parameter is an output parameter changed.</summary>
    ParameterDirectionChanged,

    /// <summary>
    /// Whether the parameter refuses NULL changed (0.43, <c>refusesNull</c>): a NULL argument now fails every call, or no longer does.
    /// Why: docs/decisions/0158-a-parameter-a-guard-refuses-null-is-required.md.
    /// </summary>
    ParameterRefusesNullChanged,

    /// <summary>
    /// Whether a caller may leave out a parameter that keeps its default changed (0.45): its default is now a NULL it refuses, or no
    /// longer is. Why: docs/decisions/0161-a-parameter-whose-null-default-a-guard-refuses-is-required.md.
    /// </summary>
    ParameterLeftOutChanged,

    /// <summary>The result sets could be listed and now can't.</summary>
    ResultsBecameUnknown,

    /// <summary>The result sets couldn't be listed and now can.</summary>
    ResultsBecameKnown,

    /// <summary>A result set only the later document has.</summary>
    ResultAdded,

    /// <summary>A result set only the earlier document has.</summary>
    ResultRemoved,

    /// <summary>A result set's name changed, was given, or was taken away: the key its function returns it under.</summary>
    ResultRenamed,

    /// <summary>A result is delivered as rows where it was JSON, or the reverse.</summary>
    EncodingChanged,

    /// <summary>How many rows a result's query returns changed.</summary>
    CardinalityChanged,

    /// <summary>A result that always arrived with a value may now arrive with none (<c>mayBeAbsent</c>).</summary>
    BecameMayBeAbsent,

    /// <summary>A result that could arrive with no value now always arrives with one.</summary>
    BecameAlwaysPresent,

    /// <summary>
    /// A result set every call returned may now be missing, so that the sets after it arrive in its place (<c>mayBeMissing</c>).
    /// </summary>
    BecameMayBeMissing,

    /// <summary>A result set that could be missing is now returned by every call that returns the sets before it.</summary>
    BecameAlwaysReturned,

    /// <summary>A field only the later type has.</summary>
    FieldAdded,

    /// <summary>A field only the earlier type has.</summary>
    FieldRemoved,

    /// <summary>The fields both types have are in another order.</summary>
    FieldsReordered,

    /// <summary>
    /// A result column was given a name where it had none, or lost the one it had: the key a reader by name finds it under changed
    /// (<see cref="IrChange.Before"/> and <see cref="IrChange.After"/> are the names, null for none).
    /// Why: docs/decisions/0159-an-unnamed-column-is-typed-in-its-place.md.
    /// </summary>
    ColumnNamed,

    /// <summary>A value proved never null may now be null: a field, an array's items, a record's values, a tuple's element.</summary>
    BecameNullable,

    /// <summary>A value that could be null is now proved never null.</summary>
    BecameNonNull,

    /// <summary>Whether a key is always there or left out when null changed.</summary>
    PresenceChanged,

    /// <summary>The value is of another type: another kind of node, or another scalar kind or format.</summary>
    TypeChanged,

    /// <summary>A value whose type was known is now unknown.</summary>
    BecameUnknown,

    /// <summary>A value whose type was unknown is now known.</summary>
    BecameKnown,

    /// <summary>A named object type is reached under another name.</summary>
    TypeRenamed,

    /// <summary>
    /// The source's own type of a scalar changed, as written. A claim, not a note: the mssql emitter declares a query file's
    /// parameters to <c>sp_executesql</c> by it, and the Zod and JSON Schema emitters parse a date or time parameter's range and
    /// fraction from it (README.md, "The SQL type a scalar keeps").
    /// </summary>
    SqlTypeChanged,

    /// <summary>
    /// A type the IR names but doesn't hold the definition of, such as an <c>xml</c> schema collection or a CLR type, so it can't
    /// be shown the same in both documents, though named alike. Only <see cref="IrFit"/> finds it.
    /// </summary>
    TypeUnproven,

    /// <summary>
    /// A table type's definition changed under its name (0.26): a column, a key, a condition, how a column is filled or its
    /// collation, as the definitions the two documents carry say.
    /// </summary>
    TableTypeChanged,

    /// <summary>
    /// An <c>xml</c> schema collection's definition changed (0.48): its schema documents, as the definitions the two documents carry
    /// say.
    /// </summary>
    XmlSchemaCollectionChanged,

    /// <summary>
    /// A CLR type's definition changed (0.48): its name, its class, or an assembly its values come from, as the definitions the two
    /// documents carry say.
    /// </summary>
    ClrTypeChanged,

    /// <summary>A string's maximum or fixed length changed.</summary>
    LengthChanged,

    /// <summary>A string's minimum length changed.</summary>
    MinLengthChanged,

    /// <summary>A decimal's precision and scale changed.</summary>
    DigitsChanged,

    /// <summary>A number's lower bound changed.</summary>
    MinChanged,

    /// <summary>A number's upper bound changed.</summary>
    MaxChanged,

    /// <summary>A number became, or stopped being, a whole number (0.49).</summary>
    WholeChanged,

    /// <summary>A number's step changed, appeared or went (0.49).</summary>
    StepChanged,

    /// <summary>The fewest or most items an array has changed.</summary>
    ItemsBoundsChanged,

    /// <summary>A value set has values it didn't have.</summary>
    ValuesAdded,

    /// <summary>A value set lacks values it had.</summary>
    ValuesRemoved,

    /// <summary>A value not drawn from a set now is.</summary>
    ValueSetAdded,

    /// <summary>A value drawn from a set no longer is.</summary>
    ValueSetRemoved,

    /// <summary>How a value relates to its set's items changed, or the fold that gives a value's canonical form.</summary>
    ValueMatchChanged,

    /// <summary>The source's dialect changed.</summary>
    DialectChanged,

    /// <summary>The options the callers' sessions are declared to set changed.</summary>
    SessionChanged,

    /// <summary>
    /// A package the source read is now declared a build in the config file, or no longer is (0.31): its primary keys and unique
    /// constraints are claimed, or no longer, on the user's word.
    /// </summary>
    BuildsChanged,

    /// <summary>The compatibility level the database is declared to have in the config file changed, or is now or no longer declared (0.49).</summary>
    CompatibilityLevelChanged,

    /// <summary>What the config file has the tool assume of the database changed (0.49), so claims rest on something else.</summary>
    AssumptionsChanged,

    /// <summary>
    /// The database's collation changed, or became or is no longer known (0.49), where both documents have text a caller sends that is held in it
    /// (<see cref="IrDatabaseCollation"/>): other characters of it may be kept.
    /// </summary>
    CollationChanged,

    /// <summary>
    /// A folder is now read as part of the source, or no longer is (0.32): the database is made of other scripts. Compared only where
    /// either document's source was read from several folders.
    /// </summary>
    FoldersChanged,

    /// <summary>A fold a canonical value set names was added, removed or compares otherwise.</summary>
    FoldChanged,

    /// <summary>
    /// A column's declared JSON (0.28) was added, removed, or reads another schema: another file or pointer, or a file whose text
    /// changed, which may change what every value read from the column is claimed to hold.
    /// </summary>
    ColumnDeclarationChanged,

    /// <summary>
    /// An endpoint's declared response (0.36) was added, removed, or reads another schema: another file or pointer, or a file whose
    /// text changed, which may change what every reply read from the endpoint is claimed to hold.
    /// </summary>
    EndpointDeclarationChanged,

    /// <summary>
    /// A parameter's declared JSON (0.37) was added, removed, or reads another schema: another file or pointer, or a file whose text
    /// changed, which may change what the body's reads of the parameter are claimed to hold and what a caller may send.
    /// </summary>
    ParameterDeclarationChanged,

    /// <summary>
    /// The JSON a CLR function's value or column is declared to return (0.40) was added, removed, or reads another schema: another
    /// file or pointer, or a file whose text changed, which may change what a caller's reads of it are claimed to hold.
    /// </summary>
    FunctionDeclarationChanged,

    /// <summary>
    /// A parameter's JSON content that can't be shown either way to take what the application may send there (<see cref="IrFit"/>
    /// under <see cref="IrFitOptions.Content"/>): set aside, never refused. Never a change <see cref="IrComparison"/> reports.
    /// </summary>
    ContentUndecided,

    /// <summary>
    /// A key a caller may leave out of a parameter's JSON may now be required by a strict read that isn't certain to run, or no longer may
    /// (<see cref="IrField.MayBeRequired"/>). Reported only where it may be left out in both documents: one that became required, or stopped being, is a
    /// <see cref="PresenceChanged"/>.
    /// </summary>
    MayBeRequiredChanged,

    /// <summary>
    /// A strict read that isn't certain to run may now fail on a null item of an array in a parameter's JSON, or no longer may
    /// (<see cref="IrArray.ItemsMayBeNonNull"/>). Reported only where an item may be null in both documents.
    /// </summary>
    ItemsMayBeNonNullChanged,

    /// <summary>
    /// A key of a parameter's JSON is read another way (<see cref="IrField.Reads"/>): as another SQL type, by another function, or by a read
    /// that is certain to run in only one of the documents. Reported only where the key's type didn't change.
    /// </summary>
    ReadsChanged,
}
