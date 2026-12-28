namespace Haruspex.SqlServer.Model;

/// <summary>What a view or an inline function was created <c>WITH</c>, for whether SQL Server surely creates it.</summary>
/// <param name="IsSchemaBound">Whether it is <c>WITH SCHEMABINDING</c>, which refuses names without a schema, <c>*</c> and what isn't bound itself.</param>
/// <param name="HasOthers">Whether it has any other option, such as <c>ENCRYPTION</c>.</param>
/// <param name="IsChecked">Whether it is a view <c>WITH CHECK OPTION</c>. No view is refused for it, but one with a <c>TOP</c> in or under it can't be written through (4427).</param>
public readonly record struct ModuleOptions(bool IsSchemaBound, bool HasOthers, bool IsChecked = false);
