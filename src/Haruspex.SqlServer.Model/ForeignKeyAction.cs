namespace Haruspex.SqlServer.Model;

/// <summary>What a foreign key does when a row it references is deleted or its key changed.</summary>
public enum ForeignKeyAction
{
    /// <summary>The change is refused (<c>NO ACTION</c>, or nothing written).</summary>
    None,

    /// <summary>The referencing rows are deleted or changed with it (<c>CASCADE</c>).</summary>
    Cascade,

    /// <summary>The referencing columns are set to NULL (<c>SET NULL</c>).</summary>
    SetNull,

    /// <summary>The referencing columns are set to their defaults (<c>SET DEFAULT</c>).</summary>
    SetDefault,
}
