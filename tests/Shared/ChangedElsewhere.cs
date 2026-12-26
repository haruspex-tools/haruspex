namespace Haruspex.TestSupport;

/// <summary>
/// What another database's project does to its table <c>books.entry</c> after creating it, with what a read of the table from this database
/// then returns: the unit tests ask haruspex, and the differential tests ask the server too.
/// </summary>
/// <param name="Change">The other project's later script.</param>
/// <param name="Row">A row the table then takes.</param>
/// <param name="Returned">What <c>SELECT entry_id</c> gives, NULL where the first definition has <c>int NOT NULL</c>.</param>
/// <param name="Named">The statement the reason names; null where the claim stays.</param>
public sealed record ChangedElsewhere(string Change, string Row, string Returned, string? Named)
{
    /// <summary>The other project's tables and a synonym of one, each in a script of its own.</summary>
    public static readonly IReadOnlyList<string> Tables =
    [
        "CREATE TABLE books.entry (entry_id int NOT NULL, memo varchar(20) NULL);",
        "CREATE TABLE books.page (entry_id varchar(9) NULL, memo varchar(20) NULL);",
        "CREATE SYNONYM books.line FOR books.entry;",
    ];

    /// <summary>Each change, by what it does.</summary>
    public static readonly IReadOnlyDictionary<string, ChangedElsewhere> All = new Dictionary<string, ChangedElsewhere>(StringComparer.Ordinal)
    {
        ["gives its name to another table"] = new(
            "EXEC sp_rename 'books.entry', 'entry_old'; EXEC sp_rename 'books.page', 'entry';", "INSERT books.entry VALUES (NULL, 'x');", "entry_id: NULL", "sp_rename"),
        ["gives its column's name to another"] = new(
            "EXEC sp_rename 'books.entry.entry_id', 'old_id', 'COLUMN'; EXEC sp_rename 'books.entry.memo', 'entry_id', 'COLUMN';", "INSERT books.entry VALUES (1, NULL);", "entry_id: NULL", "sp_rename"),
        ["alters the column"] = new("ALTER TABLE books.entry ALTER COLUMN entry_id bigint NULL;", "INSERT books.entry VALUES (NULL, 'x');", "entry_id: NULL", "ALTER TABLE"),

        // What only tightens a table takes nothing away.
        ["adds a check"] = new("ALTER TABLE books.entry ADD CONSTRAINT ck CHECK (entry_id > 0);", "INSERT books.entry VALUES (1, 'x');", "entry_id: 1", null),
        ["adds a default"] = new("ALTER TABLE books.entry ADD CONSTRAINT df DEFAULT 1 FOR entry_id;", "INSERT books.entry VALUES (1, 'x');", "entry_id: 1", null),
        ["adds a foreign key"] = new("ALTER TABLE books.entry ADD CONSTRAINT pk PRIMARY KEY (entry_id); ALTER TABLE books.entry ADD CONSTRAINT fk FOREIGN KEY (entry_id) REFERENCES books.entry (entry_id);", "INSERT books.entry VALUES (1, 'x');", "entry_id: 1", null),
        ["turns a check off and on"] = new("ALTER TABLE books.entry ADD CONSTRAINT ck CHECK (entry_id > 0); ALTER TABLE books.entry NOCHECK CONSTRAINT ck; ALTER TABLE books.entry CHECK CONSTRAINT ck;", "INSERT books.entry VALUES (1, 'x');", "entry_id: 1", null),
        ["turns its triggers off and on"] = new("ALTER TABLE books.entry DISABLE TRIGGER ALL; ALTER TABLE books.entry ENABLE TRIGGER ALL;", "INSERT books.entry VALUES (1, 'x');", "entry_id: 1", null),
        ["adds a key"] = new("ALTER TABLE books.entry ADD CONSTRAINT pk PRIMARY KEY (entry_id);", "INSERT books.entry VALUES (1, 'x');", "entry_id: 1", null),
    };
}
