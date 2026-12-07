using System.Data;
using System.Globalization;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>The arguments of a procedure's call on a data set, seeded: NULL, edges and the keys the data sets use.</summary>
internal static class Arguments
{
    public static IReadOnlyList<Argument> For(GeneratedProcedure procedure, int seed)
    {
        var random = new Random(Generator.Mix(seed, procedure.Name.GetHashCodeStable()));
        return [.. procedure.Parameters.Select(p => Make(p, random))];
    }

    private static Argument Make(Parameter parameter, Random random)
    {
#pragma warning disable CA5394 // Seeded on purpose, so a batch can be made again from its seed; nothing here is a secret.
        var roll = random.Next(100);
#pragma warning restore CA5394
        if (roll < 20)
            return new Argument(parameter.Name, Null(parameter.Type), "NULL");

        T Pick<T>(IReadOnlyList<T> items) =>
#pragma warning disable CA5394 // As above.
            items[random.Next(items.Count)];
#pragma warning restore CA5394

        switch (parameter.Type)
        {
            case "int":
            {
                var v = Pick([0, 1, 2, -1, int.MaxValue, int.MinValue, 7]);
                return new(parameter.Name, new RunArgument(v, SqlDbType.Int), v.ToString(CultureInfo.InvariantCulture));
            }

            case "bigint":
            {
                var v = Pick([0L, 1L, long.MaxValue, long.MinValue, 42L]);
                return new(parameter.Name, new RunArgument(v, SqlDbType.BigInt), v.ToString(CultureInfo.InvariantCulture));
            }

            case "smallint":
            {
                var v = Pick<short>([0, 1, short.MaxValue, short.MinValue, -400, 8800]);
                return new(parameter.Name, new RunArgument(v, SqlDbType.SmallInt), v.ToString(CultureInfo.InvariantCulture));
            }

            case "nvarchar(40)":
            {
                var v = Pick(["", "north", "a", "A ", new string('x', 40), "\U0001D11E"]);
                return new(parameter.Name, new RunArgument(v, SqlDbType.NVarChar, 40), "N'" + v + "'");
            }

            case "varchar(12)":
            {
                var v = Pick(["", "north", "West", "east ", new string('y', 12)]);
                return new(parameter.Name, new RunArgument(v, SqlDbType.VarChar, 12), "'" + v + "'");
            }

            case "date":
            {
                var v = Pick([new DateTime(1, 1, 1), new DateTime(9999, 12, 31), new DateTime(2024, 2, 29)]);
                return new(parameter.Name, new RunArgument(v, SqlDbType.Date), "'" + v.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "'");
            }

            case "datetime2(3)":
            {
                var v = Pick([new DateTime(1, 1, 1), new DateTime(9999, 12, 31, 23, 59, 59, 999), new DateTime(2024, 6, 1, 12, 30, 0)]);
                return new(parameter.Name, new RunArgument(v, SqlDbType.DateTime2, Scale: 7),
                    "'" + v.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture) + "'");
            }

            case "decimal(9,4)":
            {
                var v = Pick([0m, 99999.9999m, -99999.9999m, 0.0001m, 1.5m]);
                return new(parameter.Name, new RunArgument(v, SqlDbType.Decimal, Precision: 9, Scale: 4), v.ToString(CultureInfo.InvariantCulture));
            }

            case "bit":
            {
                var v = Pick([true, false]);
                return new(parameter.Name, new RunArgument(v, SqlDbType.Bit), v ? "1" : "0");
            }

            case "uniqueidentifier":
            {
                var v = Pick([Guid.Empty, Guid.Parse("FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF", CultureInfo.InvariantCulture)]);
                return new(parameter.Name, new RunArgument(v, SqlDbType.UniqueIdentifier), "'" + v.ToString("D", CultureInfo.InvariantCulture).ToUpperInvariant() + "'");
            }

            case "float":
            {
                var v = Pick([0d, 1.5d, double.MaxValue, double.MinValue, -0d]);
                return new(parameter.Name, new RunArgument(v, SqlDbType.Float), v.ToString("R", CultureInfo.InvariantCulture) + (v.ToString("R", CultureInfo.InvariantCulture).Contains('E', StringComparison.Ordinal) ? "" : "e0"));
            }

            case "nvarchar(max)":
            {
                var v = Pick(["{}", "[]", "{\"a\":1,\"s\":\"x\"}", "[{\"a\":1},{\"a\":null}]", "{\"o\":{\"b\":true},\"arr\":[1,\"two\"]}"]);
                return new(parameter.Name, new RunArgument(v, SqlDbType.NVarChar, -1), "N'" + v + "'");
            }

            default:
                throw new InvalidOperationException($"No arguments for {parameter.Type}.");
        }
    }

    private static RunArgument Null(string type) => type switch
    {
        "int" => new(null, SqlDbType.Int),
        "bigint" => new(null, SqlDbType.BigInt),
        "smallint" => new(null, SqlDbType.SmallInt),
        "nvarchar(40)" => new(null, SqlDbType.NVarChar, 40),
        "varchar(12)" => new(null, SqlDbType.VarChar, 12),
        "date" => new(null, SqlDbType.Date),
        "datetime2(3)" => new(null, SqlDbType.DateTime2, Scale: 7),
        "decimal(9,4)" => new(null, SqlDbType.Decimal, Precision: 9, Scale: 4),
        "bit" => new(null, SqlDbType.Bit),
        "uniqueidentifier" => new(null, SqlDbType.UniqueIdentifier),
        "float" => new(null, SqlDbType.Float),
        "nvarchar(max)" => new(null, SqlDbType.NVarChar, -1),
        _ => throw new InvalidOperationException($"No arguments for {type}."),
    };

    /// <summary>A string's hash, the same in every process (string.GetHashCode is salted per process).</summary>
    private static int GetHashCodeStable(this string s)
    {
        var hash = 17;
        foreach (var c in s)
            hash = unchecked((hash * 31) + c);
        return hash;
    }
}
