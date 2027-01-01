using System.Collections;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;

namespace Haruspex.Tests.Model;

/// <summary>A model with one thing said of it, such as its collation or its descriptions, keeps everything else that was read.</summary>
public class DatabaseModelCopyTests
{
    [Fact]
    public void A_copy_has_all_that_its_model_has()
    {
        using var dir = new TempDirectory();
        dir.File("a.sql", """
            CREATE SCHEMA apiary;
            GO
            CREATE TABLE apiary.hive (id int NOT NULL);
            GO
            CREATE SEQUENCE apiary.tag AS int;
            GO
            CREATE XML SCHEMA COLLECTION apiary.notes AS N'<xsd:schema xmlns:xsd="http://www.w3.org/2001/XMLSchema"/>';
            GO
            CREATE ASSEMBLY bees FROM 0x4D;
            GO
            CREATE TRIGGER watch ON DATABASE FOR CREATE_TABLE AS RETURN;
            GO
            CREATE RULE apiary.positive AS @v > 0;
            GO
            EXEC sp_rename 'apiary.old', 'new';
            GO
            ALTER TABLE apiary.hive ADD CONSTRAINT uq UNIQUE (id);
            GO
            CREATE TRIGGER [$(Where)].counted ON [$(Where)].hive AFTER INSERT AS RETURN;
            GO
            EXEC sp_addextendedproperty N'MS_Description', N'A hive.', N'SCHEMA', N'apiary', N'TABLE', N'hive';
            """);
        var model = SqlScriptFolder.Read(dir.Path, collation: "Latin1_General_100_CS_AS", statements: true).Model;
        Assert.NotEmpty(model.NamesMade);
        Assert.NotNull(model.Kept);

        var copies = new Dictionary<string, DatabaseModel>(StringComparer.Ordinal)
        {
            [nameof(DatabaseModel.Descriptions)] = DescriptionFinder.Find(model, DescriptionFinder.DefaultNames).Model,
            [nameof(DatabaseModel.CatalogCollation)] = model.WithDeclaredCatalogCollation(CatalogCollations.DatabaseDefault),
            [nameof(DatabaseModel.CompatibilityLevel)] = model.WithDeclaredLevel(160),
        };

        foreach (var (given, copy) in copies)
        {
            Assert.NotSame(model, copy);

            // What a model is given, and each list that it was made with. The rest is worked out from those.
            var held = typeof(DatabaseModel).GetProperties().Where(p => p.SetMethod is not null || p.PropertyType.IsAssignableTo(typeof(IEnumerable)));
            foreach (var property in held.Where(p => p.Name != given && p.Name != nameof(DatabaseModel.LevelIsDeclared)))
                Assert.True(Same(property.GetValue(model), property.GetValue(copy)), $"The copy with its own {given} lacks {property.Name}.");
        }

        static bool Same(object? one, object? other) =>
            one is IEnumerable a and not string && other is IEnumerable b ? a.Cast<object?>().SequenceEqual(b.Cast<object?>()) : Equals(one, other);
    }
}
