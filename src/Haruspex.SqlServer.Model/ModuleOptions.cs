namespace Haruspex.SqlServer.Model;

/// <summary>What a view or an inline function was created <c>WITH</c>, for whether SQL Server surely creates it.</summary>
/// <param name="IsSchemaBound">Whether it is <c>WITH SCHEMABINDING</c>, which refuses names without a schema, <c>*</c> and what isn't bound itself.</param>
/// <param name="HasOthers">Whether it has any other option, such as <c>ENCRYPTION</c>, or a view's <c>WITH CHECK OPTION</c>.</param>
public readonly record struct ModuleOptions(bool IsSchemaBound, bool HasOthers);
