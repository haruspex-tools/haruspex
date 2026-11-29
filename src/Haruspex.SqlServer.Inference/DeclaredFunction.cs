using Haruspex.Collections;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// JSON a CLR function is declared to return, in the IR's terms: a scalar function's value, or a table function's column. The
/// function's .NET code is not in the project, so this is a claim about it, which every call takes as what the text holds, as a
/// declared column's JSON is taken. It says nothing of NULL. Inference takes it as given, as it takes the model; where it comes from
/// (the config file or the SQL, in Haruspex.Config) is not its concern
/// (docs/decisions/0151-json-a-clr-function-returns-may-be-declared.md).
/// </summary>
/// <param name="Function">The function.</param>
/// <param name="Column">The table function's column; null for a scalar function's value.</param>
/// <param name="Content">What a non-null value parses to.</param>
/// <param name="Types">The object types <paramref name="Content"/> refers to.</param>
/// <param name="Record">The declaration as the IR records it, which names what it declares as the claims do.</param>
public sealed record DeclaredFunction(ObjectName Function, string? Column, IrType Content, EquatableMap<string, IrObjectType> Types, IrFunctionDeclaration Record);
