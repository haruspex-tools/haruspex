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

    // Each is read alone, so that what stands beside a variable is never taken for a part of its name.
    [Theory]
    [InlineData("$(Region)", "$(region)", true)]
    [InlineData("$(EnvironmentName)", "$(environmentName)", true)]
    [InlineData("$(Region)", "$(Regions)", false)]
    [InlineData("$(Region)s", "$(Regions)", false)]
    [InlineData("$(Region)_old", "$(Region_old)", false)]
    [InlineData("$(EnvironmentName)", "$(EnvironmentNames)", false)]
    [InlineData("$(far-away)", "$(far_away)", false)]
    public void Each_variable_has_a_name_of_its_own_whatever_its_case(string one, string other, bool isSame) =>
        Assert.Equal(isSame, string.Equals(Read(one), Read(other), StringComparison.OrdinalIgnoreCase));

    [Theory]
    [InlineData("Region")]
    [InlineData("A")]
    [InlineData("DatabaseName")]
    public void A_name_is_written_with_its_variables_again(string variable)
    {
        var read = SqlcmdVariableReference.UnsetFor(variable);
        var reference = $"$({variable.ToUpperInvariant()})";

        Assert.True(SqlcmdVariableReference.IsUnset(read));
        Assert.False(SqlcmdVariableReference.IsUnset(read + "_log"));
        Assert.Equal($"old_{reference}_{reference}log", SqlcmdVariableReference.AsReference($"old_{read}_{read}log"));
    }

    [Theory]
    [InlineData("EnvironmentName")]
    [InlineData("far-away")]
    public void A_variable_whose_name_is_not_shown_is_one_reference_too(string variable)
    {
        var read = SqlcmdVariableReference.UnsetFor(variable);

        Assert.True(SqlcmdVariableReference.IsUnset(read));
        Assert.True(SqlcmdVariableReference.IsIn(SqlcmdVariableReference.AsReference(read)));
        Assert.True(read.Length <= 30);
    }

    [Theory]
    [InlineData("apiary")]
    [InlineData("haruspex_unset_")]
    [InlineData("haruspex_unset_9_short")]
    public void Any_other_name_stays_as_it_is(string name)
    {
        Assert.False(SqlcmdVariableReference.IsUnset(name));
        Assert.Equal(name, SqlcmdVariableReference.AsReference(name));
    }

    [Theory]
    [InlineData("$(DatabaseName)_log")]
    [InlineData("apiary")]
    public void A_name_that_only_holds_it_is_not_the_databases(string name) => Assert.False(SqlcmdVariableReference.IsDatabaseName(name));

    private static string Read(string name)
    {
        var start = name.IndexOf("$(", StringComparison.Ordinal);
        var end = name.IndexOf(')', start);
        return name[..start] + SqlcmdVariableReference.UnsetFor(name[(start + 2)..end]) + name[(end + 1)..];
    }
}
