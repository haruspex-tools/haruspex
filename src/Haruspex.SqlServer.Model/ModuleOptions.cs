namespace Haruspex.SqlServer.Model;

/// <summary>What a view or an inline function was created <c>WITH</c>, for whether SQL Server surely creates it.</summary>
/// <param name="IsSchemaBound">Whether it is <c>WITH SCHEMABINDING</c>, which refuses names without a schema, <c>*</c> and what isn't bound itself.</param>
/// <param name="HasOthers">Whether it has any other option, such as <c>ENCRYPTION</c>. A view's <c>WITH CHECK OPTION</c> isn't counted, since no view is refused for it.</param>
public readonly record struct ModuleOptions(bool IsSchemaBound, bool HasOthers);
