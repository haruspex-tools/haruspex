using Haruspex.SqlServer.Model;

namespace Haruspex.Tests.Model;

/// <summary>
/// Two names compare as the collation compares them, or are unsure where its rules aren't modelled; each rule observed in the
/// differential tests' <c>NameComparisonObservationTests.cs</c>.
/// </summary>
public class NameComparisonTests
{
    [Theory]
    [InlineData("Latin1_General_100_CI_AS", "Code", "code", NameMatch.Same)]
    [InlineData("SQL_Latin1_General_CP1_CI_AS", "ORDERS", "orders", NameMatch.Same)]
    [InlineData("Latin1_General_100_CI_AS", "code", "cod", NameMatch.Different)]
    [InlineData("Latin1_General_100_CS_AS", "Code", "code", NameMatch.Different)]
    [InlineData("Latin1_General_100_CS_AS", "code", "code", NameMatch.Same)]
    [InlineData("Latin1_General_100_BIN2", "Code", "code", NameMatch.Different)]
    [InlineData("Latin1_General_100_BIN", "code", "code", NameMatch.Same)]
    [InlineData("Japanese_XJIS_140_CI_AS", "ID", "id", NameMatch.Same)]
    public void Ascii_names_compare_by_case_exactly_as_the_collation_says(string collation, string a, string b, NameMatch match) =>
        Assert.Equal(match, NameComparison.For(collation).Compare(a, b));

    [Theory]
    [InlineData("Latin1_General_100_CI_AS")]
    [InlineData("Latin1_General_100_CS_AS")]
    [InlineData("Latin1_General_100_BIN2")]
    [InlineData("Turkish_100_CI_AS")]
    [InlineData(null)]
    public void Trailing_spaces_count_for_nothing_under_every_collation(string? collation)
    {
        var names = NameComparison.For(collation);

        Assert.Equal(NameMatch.Same, names.Compare("x ", "x"));
        Assert.Equal(NameMatch.Same, names.Compare("x", "x   "));
        Assert.NotEqual(NameMatch.Same, names.Compare(" x", "x"));
        Assert.NotEqual(NameMatch.Same, names.Compare("x\t", "x"));
    }

    [Theory]
    [InlineData("Turkish_100_CI_AS", "ID", "id")]
    [InlineData("Czech_100_CI_AS", "cH", "ch")]
    [InlineData("Finnish_Swedish_100_CI_AS", "v", "w")]
    [InlineData("Hungarian_100_CS_AS", "ccs", "cscs")]
    [InlineData("Hungarian_100_CI_AS", "ddzs", "dzsdzs")]
    [InlineData("Hungarian_100_CI_AS", "SZS", "sszs")]
    [InlineData("SQL_Hungarian_CP1250_CS_AS", "ccs", "cscs")]
    [InlineData("Welsh_100_CS_AS", "FF", "ff")]
    [InlineData("Frisian_100_CI_AI", "ij", "Yj")]
    [InlineData("Maori_100_CI_AS", "a-b", "ab")]
    [InlineData("Mohawk_100_CI_AS", "a:b", "ab")]
    [InlineData("Welsh_100_CS_AS", "fan", "gan")]
    [InlineData("Danish_Norwegian_CI_AS", "Køb", "Kåb")]
    public void Under_a_collation_that_compares_ascii_by_more_than_case_a_spelling_it_may_take_for_another_is_unsure(string collation, string a, string b)
    {
        var names = NameComparison.For(collation);

        Assert.False(names.SettlesAsciiNames);
        Assert.Equal(NameMatch.Unsure, names.Compare(a, b));
        Assert.Equal(NameMatch.Same, names.Compare(a, a + " "));
    }

    [Theory]
    [InlineData("Turkish_100_CI_AS", "a", "b")]
    [InlineData("Danish_Norwegian_CI_AS", "item", "order")]
    [InlineData("Finnish_Swedish_100_CI_AS", "wave", "ward")]
    [InlineData("Hungarian_100_CI_AS", "cash", "cast")]
    [InlineData("Danish_Norwegian_CI_AS", "Køb", "order")]
    [InlineData("Danish_Norwegian_CI_AS", "vest", "west")]
    [InlineData("Maori_100_CI_AS", "a:b", "ab")]
    public void Under_a_collation_that_compares_ascii_by_more_than_case_other_names_are_different(string collation, string a, string b)
    {
        // Observed: No_collation_takes_two_ascii_names_for_one_that_NameComparison_tells_apart.
        Assert.Equal(NameMatch.Different, NameComparison.For(collation).Compare(a, b));
        Assert.Equal(NameMatch.Different, NameComparison.Of(collation, null).Compare(a, b));
    }

    [Theory]
    [InlineData("Latin1_General_100_CI_AS", "straße", "strasse", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_CI_AS", "æ", "ae", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_CI_AS", "résumé", "resume", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_CS_AS", "Größe", "id", NameMatch.Different)]
    [InlineData("Latin1_General_100_CI_AS", "Größe", "groesse", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_CS_AS", "a\u00ADb", "ab", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_CI_AS", "a\u200Bb", "ab", NameMatch.Different)]
    [InlineData("Latin1_General_100_CI_AS", "naïve", "naïve", NameMatch.Same)]
    [InlineData("Latin1_General_100_CI_AS", "ﬃx", "FFIX", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_CI_AS", "нет", "id", NameMatch.Different)]
    [InlineData(null, "нет", "id", NameMatch.Different)]
    [InlineData("Latin1_General_100_CI_AS", "сafe", "cafe", NameMatch.Different)]
    [InlineData("Latin1_General_100_CI_AS", "нет", "НЕТ", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_CI_AS", "ёлка", "елка", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_CI_AS", "нетx", "нет", NameMatch.Different)]
    [InlineData("Latin1_General_100_CI_AS", "нет", "", NameMatch.Different)]
    [InlineData("Latin1_General_CI_AS", "Ѐx", "x", NameMatch.Unsure)]
    [InlineData("Tamazight_100_CI_AI", "k°", "k", NameMatch.Unsure)]
    [InlineData(null, "k°", "k", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_CI_AS", "idー", "idd", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_CI_AS", "ａー", "aa", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_CI_AI", "éー", "ee", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_CI_AS", "aーー", "aaa", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_CI_AI", "a々ー", "aaa", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_CI_AS", "кー", "кk", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_CI_AS", "кー", "кー", NameMatch.Same)]
    [InlineData("Latin1_General_CI_AS", "a\uD83D\uDE00b", "ab", NameMatch.Unsure)]
    public void A_name_with_a_character_outside_ascii_is_unsure_only_where_it_could_match(string? collation, string a, string b, NameMatch match)
    {
        var names = NameComparison.For(collation);

        Assert.Equal(match, names.Compare(a, b));
        Assert.Equal(match, names.Compare(b, a));
    }

    [Theory]
    [InlineData("Latin1_General_100_CI_AI", "a", "á", NameMatch.Same)]
    [InlineData("Latin1_General_100_CI_AI", "résumé", "RESUME", NameMatch.Same)]
    [InlineData("Latin1_General_100_CI_AI", "á", "b", NameMatch.Different)]
    [InlineData("Latin1_General_100_CI_AI", "café", "cafes", NameMatch.Different)]
    [InlineData("Latin1_General_CI_AI", "é", "e", NameMatch.Same)]
    [InlineData("SQL_Latin1_General_CP1_CI_AI", "é", "E", NameMatch.Same)]
    [InlineData("Japanese_XJIS_140_CI_AI", "é", "e", NameMatch.Same)]
    [InlineData("Latin1_General_100_CS_AI", "á", "a", NameMatch.Same)]
    [InlineData("Latin1_General_100_CS_AI", "á", "A", NameMatch.Different)]
    [InlineData("Latin1_General_100_CI_AI_SC_UTF8", "á", "a", NameMatch.Same)]
    [InlineData("Latin1_General_100_CI_AI_SC", "á", "a", NameMatch.Same)]
    [InlineData("Latin1_General_100_CI_AI_KS_WS", "á", "A", NameMatch.Same)]
    [InlineData("Greek_100_CI_AI", "άλφα", "αλφα", NameMatch.Same)]
    [InlineData("Modern_Spanish_100_CI_AI", "á", "a", NameMatch.Same)]
    // A letter the designator keeps apart from its base, under every collation of it or under some: not folded, so unsure.
    [InlineData("Icelandic_100_CI_AI", "á", "a", NameMatch.Unsure)]
    [InlineData("Modern_Spanish_100_CI_AI", "ñ", "n", NameMatch.Unsure)]
    [InlineData("Hungarian_Technical_100_CS_AI", "À", "A", NameMatch.Unsure)]
    [InlineData("Hungarian_Technical_100_CI_AI", "À", "a", NameMatch.Unsure)]
    [InlineData("German_PhoneBook_100_CI_AI", "ä", "a", NameMatch.Unsure)]
    // A letter one version folds and another doesn't: й from version 140, \u0218 (S with a comma below) from version 100.
    [InlineData("Latin1_General_100_CI_AI", "й", "и", NameMatch.Unsure)]
    [InlineData("Japanese_XJIS_140_CI_AI", "й", "и", NameMatch.Same)]
    [InlineData("Latin1_General_CI_AI", "\u0218", "S", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_CI_AI", "\u0218", "S", NameMatch.Same)]
    // A folded capital is its base's capital: case still counts where the collation counts it.
    [InlineData("Latin1_General_100_CS_AI", "Á", "a", NameMatch.Different)]
    // The model folds nothing under a collation that heeds accents, though the server takes a few letters with a mark for their
    // base there (\u04DA is \u04D8 under Latin1_General_CI_AS and SQL_Latin1_General_CP1_CI_AS).
    [InlineData("Latin1_General_100_CI_AS", "á", "a", NameMatch.Unsure)]
    [InlineData("Greek_100_CI_AS", "άλφα", "αλφα", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_BIN2", "á", "a", NameMatch.Unsure)]
    [InlineData("Latin1_General_CI_AS", "\u04DA", "\u04D8", NameMatch.Unsure)]
    // A combining sequence is settled only against itself, whatever the collation: whether it is its letter depends on the
    // collation and its version (a + U+0301 is á under _CI_AS, not under _BIN2; S + U+0326 is \u0218 under version 100, not 80).
    [InlineData("Latin1_General_100_CI_AI", "a\u0301", "á", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_CI_AI", "a\u0301", "a", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_BIN2", "a\u0301", "á", NameMatch.Unsure)]
    [InlineData("Latin1_General_CI_AI", "S\u0326", "\u0218", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_CI_AI", "S\u0326", "\u0218", NameMatch.Unsure)]
    // A collation or version haruspex doesn't know, and a designator that compares ASCII names by more than case, fold nothing.
    [InlineData("Klingon_100_CI_AI", "á", "a", NameMatch.Unsure)]
    [InlineData("Latin1_General_200_CI_AI", "á", "a", NameMatch.Unsure)]
    [InlineData("Czech_100_CI_AI", "á", "a", NameMatch.Unsure)]
    [InlineData(null, "á", "a", NameMatch.Unsure)]
    public void Under_a_collation_that_ignores_accents_a_letter_is_its_base_where_every_such_collation_of_its_designator_folds_it(string? collation, string a, string b, NameMatch match)
    {
        // Observed: The_letters_each_collation_that_ignores_accents_takes_for_their_base_are_the_table_s,
        // A_letter_the_accent_table_folds_is_its_base_beside_other_characters_too and the binding rows of NameComparisonObservationTests.Accents.cs.
        var names = NameComparison.For(collation);

        Assert.Equal(match, names.Compare(a, b));
        Assert.Equal(match, names.Compare(b, a));
    }

    [Fact]
    public void Where_the_collation_is_not_known_a_name_in_another_case_is_unsure()
    {
        // Decision 0220's assumption: the rules outside the collations that compare ASCII names by more than case.
        foreach (var names in (NameComparison[])[NameComparison.For(null), NameComparison.Server])
        {
            Assert.False(names.SettlesAsciiNames);
            Assert.Equal(NameMatch.Unsure, names.Compare("Code", "code"));
            Assert.Equal(NameMatch.Same, names.Compare("code", "code "));
            Assert.Equal(NameMatch.Different, names.Compare("code", "id"));
        }
    }

    [Theory]
    // The catalog's collation decides, whatever the database's own.
    [InlineData("Latin1_General_100_CS_AS", "DATABASE_DEFAULT", "Code", "code", NameMatch.Different)]
    [InlineData("Latin1_General_100_CS_AS", "SQL_Latin1_General_CP1_CI_AS", "Code", "code", NameMatch.Same)]
    [InlineData("Latin1_General_100_CS_AS", "Latin1_General_100_CI_AS_KS_WS_SC", "Code", "code", NameMatch.Same)]
    [InlineData("Latin1_General_100_CI_AI", "DATABASE_DEFAULT", "café", "cafe", NameMatch.Same)]
    [InlineData("Latin1_General_100_CI_AI", "SQL_Latin1_General_CP1_CI_AS", "café", "cafe", NameMatch.Unsure)]
    // Where nothing says, only what both say is settled.
    [InlineData("Latin1_General_100_CS_AS", null, "Code", "code", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_BIN2", null, "Code", "code", NameMatch.Unsure)]
    [InlineData("Latin1_General_100_CS_AS", null, "code", "code ", NameMatch.Same)]
    [InlineData("Latin1_General_100_CS_AS", null, "code", "id", NameMatch.Different)]
    [InlineData("Latin1_General_100_CI_AS", null, "Code", "code", NameMatch.Same)]
    [InlineData("Latin1_General_100_CI_AI", null, "Code", "code", NameMatch.Same)]
    [InlineData("Latin1_General_100_CI_AI", null, "café", "cafe", NameMatch.Unsure)]
    [InlineData("Turkish_100_CI_AS", null, "ID", "id", NameMatch.Unsure)]
    [InlineData(null, null, "Code", "code", NameMatch.Unsure)]
    [InlineData(null, "SQL_Latin1_General_CP1_CI_AS", "Code", "code", NameMatch.Same)]
    public void A_database_s_names_compare_by_its_catalog_s_collation_or_by_what_each_it_may_be_says(string? collation, string? catalog, string a, string b, NameMatch match)
    {
        var names = NameComparison.Of(collation, catalog);

        Assert.Equal(match, names.Compare(a, b));
        Assert.Equal(match, names.Compare(b, a));
        Assert.Equal(match == NameMatch.Same, names.Is(a, b));
        Assert.Equal(match != NameMatch.Different, names.May(a, b));
    }

    [Theory]
    [InlineData("Latin1_General_100_CS_AS", true)]
    [InlineData("Latin1_General_100_BIN2", true)]
    [InlineData("Turkish_100_CS_AS", false)]
    public void Two_names_that_differ_only_in_case_are_all_alike_unsettled_by_the_catalog_where_both_collations_go_by_case_alone(string collation, bool alike)
    {
        Assert.Equal(alike, NameComparison.Of(collation, null).DiffersOnlyInCase("Code", "code"));
        Assert.False(NameComparison.Of(collation, null).DiffersOnlyInCase("code", "code"));
        Assert.False(NameComparison.Of(collation, "DATABASE_DEFAULT").DiffersOnlyInCase("Code", "code"));
    }

    [Fact]
    public void A_collation_haruspex_does_not_know_settles_nothing_but_the_same_spelling()
    {
        var names = NameComparison.For("Klingon_100_CI_AS");

        Assert.Equal(NameMatch.Unsure, names.Compare("code", "id"));
        Assert.Equal(NameMatch.Same, names.Compare("code", "code"));
    }

    [Fact]
    public void Folding_ignores_case_and_trailing_spaces_and_keeps_the_laws()
    {
        Assert.True(NameComparison.Folds("Code ", "code"));
        Assert.False(NameComparison.Folds(" code", "code"));
        Assert.Equal(NameComparison.Folded.GetHashCode("Code  "), NameComparison.Folded.GetHashCode("CODE"));
        string[] sample = ["a", "A", "a ", "b", " a"];
        foreach (var x in sample)
        {
            foreach (var y in sample)
            {
                Assert.Equal(NameComparison.Folded.Equals(x, y), NameComparison.Folded.Equals(y, x));
                if (NameComparison.Folded.Equals(x, y))
                    Assert.Equal(NameComparison.Folded.GetHashCode(x), NameComparison.Folded.GetHashCode(y));
            }
        }
    }
}
