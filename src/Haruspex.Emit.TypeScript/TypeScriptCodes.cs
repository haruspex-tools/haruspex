using Haruspex.Diagnostics;

namespace Haruspex.Emit.TypeScript;

/// <summary>
/// The codes of what the TypeScript schema emitters refuse (HAR50xx; the JSON Schema emitter has HAR51xx and the mssql emitter HAR52xx),
/// each explained on its page in <c>docs/diagnostics</c>: a document it can't write as TypeScript, refused before anything is
/// built.
/// </summary>
public static class TypeScriptCodes
{
    /// <summary>What <see cref="KeyUnusable"/> and <see cref="ColumnUnusable"/> ask of a type's key, which a run with a baseline rewords where only the baseline has the key.</summary>
    public const string NameOtherwise = "name it otherwise in the SQL.";

    /// <summary>A name in the IR that isn't a TypeScript identifier, or is a reserved word.</summary>
    public static DiagnosticCode BadName { get; } = new(5001, DiagnosticSeverity.Error, "An IR name isn't a TypeScript identifier");

    /// <summary>An imported name that isn't a TypeScript identifier, or is a reserved word.</summary>
    public static DiagnosticCode BadImportName { get; } = new(5002, DiagnosticSeverity.Error, "An imported name isn't a TypeScript identifier");

    /// <summary>One name imported from two modules, which one module can't bind twice.</summary>
    public static DiagnosticCode ImportedTwice { get; } = new(5003, DiagnosticSeverity.Error, "A name is imported from two modules");

    /// <summary>An imported name that the module also declares or uses.</summary>
    public static DiagnosticCode ImportClashes { get; } = new(5004, DiagnosticSeverity.Error, "An imported name the module also declares");

    /// <summary>A named type that one result reads as rows and another as JSON, whose scalars arrive differently in each.</summary>
    public static DiagnosticCode TwoEncodings { get; } = new(5005, DiagnosticSeverity.Error, "A type read both as rows and as JSON");

    /// <summary>A procedure whose parameters' schema would take a name the module already declares.</summary>
    public static DiagnosticCode ParametersNameTaken { get; } = new(5006, DiagnosticSeverity.Error, "A procedure's parameters' name is taken");

    /// <summary>A result set named with a key a TypeScript object can't hold (<see cref="TypeScriptNames.IsUnusableKey"/>).</summary>
    public static DiagnosticCode SetNameUnusable { get; } = new(5007, DiagnosticSeverity.Error, "A result set's name can't be a key");

    /// <summary>
    /// A field, a parameter or a table type's column whose key a TypeScript object can't hold, and which a schema never checks
    /// (<see cref="TypeScriptNames.IsUnusableKey"/>).
    /// </summary>
    public static DiagnosticCode KeyUnusable { get; } = new(5008, DiagnosticSeverity.Error, "A key a schema can't check");

    /// <summary>
    /// A column of rows named as a member every object inherits (<see cref="TypeScriptNames.IsInheritedMember"/>), which the
    /// mssql driver hands over as an array rather than the column's value.
    /// </summary>
    public static DiagnosticCode ColumnUnusable { get; } = new(5009, DiagnosticSeverity.Error, "A column the driver can't hand over");

    /// <summary>
    /// A parameter that may be left out, named as a member every object inherits (<see cref="TypeScriptNames.IsInheritedMember"/>), so
    /// that its absent key reads that member and a call that leaves it out is refused.
    /// </summary>
    public static DiagnosticCode LeftOutKeyInherited { get; } = new(5010, DiagnosticSeverity.Error, "A parameter that can't be left out");

    /// <summary>
    /// A key of JSON that may be absent, named as a member every object inherits (<see cref="TypeScriptNames.IsInheritedMember"/>), so that a
    /// value without it is checked as if it held that member, and refused.
    /// </summary>
    public static DiagnosticCode AbsentKeyInherited { get; } = new(5011, DiagnosticSeverity.Error, "A key that can't be absent");
}
