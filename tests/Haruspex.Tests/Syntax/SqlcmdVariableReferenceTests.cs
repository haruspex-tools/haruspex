using Haruspex.SqlServer.Syntax;

namespace Haruspex.Tests.Syntax;

/// <summary>What a variable that only a deployment sets is read as.</summary>
public sealed class SqlcmdVariableReferenceTests
{
    [Theory]
    [InlineData("DatabaseName", true)]
    [InlineData("databaseName", true)]
    [InlineData("DatabaseNames", false)]
    [InlineData("Ledger", false)]
    public void Only_the_variable_for_the_databases_own_name_is_told_from_the_others(string variable, bool isOwn)
    {
        var read = SqlcmdVariableReference.UnsetFor(variable);

        Assert.Equal(isOwn, SqlcmdVariableReference.IsDatabaseName(read));
        Assert.Equal(isOwn, SqlcmdVariableReference.IsDatabaseName($"$({variable})"));

        // Whoever asks whether a name isn't known finds either.
        Assert.Contains(SqlcmdVariableReference.Unset, read, StringComparison.Ordinal);
        Assert.Equal($"SELECT * FROM [{read}].dbo.hive", LiteralDynamicSql.InBrackets($"SELECT * FROM {read}.dbo.hive"));
    }

    [Theory]
    [InlineData("$(DatabaseName)_log")]
    [InlineData("apiary")]
    public void A_name_that_only_holds_it_is_not_the_databases(string name) => Assert.False(SqlcmdVariableReference.IsDatabaseName(name));
}
