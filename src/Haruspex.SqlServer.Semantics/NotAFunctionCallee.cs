using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The call names an object that is no function, which SQL Server reads in place of a function of that name further along its
/// search: a table, or a synonym for one, is refused when the module is created (215), a procedure when the call runs (208)
/// (observed: A_call_in_from_without_a_schema_reads_whatever_object_takes_the_name).
/// </summary>
/// <param name="Named">The object the name means.</param>
/// <param name="Through">The synonym the name means, when <paramref name="Named"/> is what it stands for; null otherwise.</param>
public sealed record NotAFunctionCallee(SchemaObject Named, Synonym? Through) : Callee;
