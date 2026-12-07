using Doppelrun.Contracts;
using Doppelrun.Core.Normalize;

namespace Doppelrun.Core.Tests;

public sealed class SqlNormalizerTests
{
    [Theory]
    [InlineData(
        "SELECT \"p\".\"Id\", \"p\".\"Name\"\n      FROM \"Products\" AS \"p\"\n      WHERE \"p\".\"Id\" = @__id_0\n      LIMIT 1",
        "SELECT \"p\".\"Id\", \"p\".\"Name\" FROM \"Products\" AS \"p\" WHERE \"p\".\"Id\" = ? LIMIT 1")]
    [InlineData(
        "insert into [Orders] ([Total],[CustomerId]) values (@p0,@p1)",
        "INSERT INTO \"Orders\" (\"Total\", \"CustomerId\") VALUES (?, ?)")]
    [InlineData(
        "select count(*) from orders where id = $1 -- trailing comment",
        "SELECT COUNT(*) FROM orders WHERE id = ?")]
    [InlineData(
        "UPDATE `Products` /* hot path */ SET `Stock` = `Stock` - :qty WHERE `Id` = ?",
        "UPDATE \"Products\" SET \"Stock\" = \"Stock\" - ? WHERE \"Id\" = ?")]
    [InlineData(
        "SELECT 'it''s; fine' FROM t",
        "SELECT 'it''s; fine' FROM t")]
    public void Normalisation_goldens(string sql, string expected)
    {
        Assert.Equal(expected, SqlNormalizer.Normalize(sql));
    }

    [Fact]
    public void Batches_split_at_top_level_semicolons_only()
    {
        var statements = SqlNormalizer.Parse("INSERT INTO a (x) VALUES ('a;b'); UPDATE b SET y = 1; SELECT changes();");
        Assert.Equal(["INSERT", "UPDATE", "SELECT"], statements.Select(s => s.Verb));
        Assert.Equal(["a", "b", null], statements.Select(s => s.Table));
    }

    [Fact]
    public void Placeholder_styles_normalise_to_the_same_text()
    {
        var forms = new[] { "WHERE id = @p0", "WHERE id = :p0", "WHERE id = $1", "WHERE id = ?" }
            .Select(w => SqlNormalizer.Normalize("SELECT * FROM t " + w)).Distinct().ToList();
        Assert.Single(forms);
    }

    [Fact]
    public void Ef_core_sqlite_insert_becomes_an_intent_with_per_column_values()
    {
        const string sql = "INSERT INTO \"Orders\" (\"CreatedAt\", \"ProductId\", \"Quantity\", \"Total\")\nVALUES (@p0, @p1, @p2, @p3)\nRETURNING \"Id\";";
        var intents = SqlNormalizer.Intents(sql,
        [
            new TypedValue("@p0", "DateTime", "2026-01-01T00:00:00.0000000Z"),
            new TypedValue("@p1", "Int32", "3"),
            new TypedValue("@p2", "Int32", "2"),
            new TypedValue("@p3", "Decimal", "19.99"),
        ]);
        var intent = Assert.Single(intents);
        Assert.Equal("INSERT", intent.Verb);
        Assert.Equal("Orders", intent.Target);
        Assert.Equal("INSERT INTO \"Orders\" (\"CreatedAt\", \"ProductId\", \"Quantity\", \"Total\") VALUES (?, ?, ?, ?) RETURNING \"Id\"", intent.Normalized);
        Assert.Equal(new TypedValue("Total", "Decimal", "19.99"), intent.Values.Single(v => v.Field() == "Total"));
    }

    [Fact]
    public void Update_with_expression_is_rendered_with_values_and_where_fields()
    {
        var intents = SqlNormalizer.Intents(
            "UPDATE \"Products\" SET \"Stock\" = \"Stock\" - @qty WHERE \"Id\" = @id",
            [new TypedValue("@qty", "Int32", "2"), new TypedValue("@id", "Int32", "7")]);
        var intent = Assert.Single(intents);
        Assert.Equal("Products", intent.Target);
        Assert.Equal(new TypedValue("Stock", "expr", "\"Stock\" - 2"), intent.Values[0]);
        Assert.Equal(new TypedValue("where:Id", "Int32", "7"), intent.Values[1]);
    }

    [Fact]
    public void Positional_parameters_map_by_order()
    {
        var intent = Assert.Single(SqlNormalizer.Intents("DELETE FROM t WHERE a = ? AND b = ?",
            [new TypedValue("?", "Int64", "1"), new TypedValue("?", "String", "x")]));
        Assert.Equal(["where:a=1", "where:b=x"], intent.Values.Select(v => $"{v.Name}={v.Value}"));
    }

    [Fact]
    public void Reads_produce_no_intents()
    {
        Assert.Empty(SqlNormalizer.Intents("SELECT * FROM t WHERE id = @p", [new TypedValue("@p", "Int32", "1")]));
    }

    [Fact]
    public void Multi_row_insert_suffixes_columns_by_row()
    {
        var intent = Assert.Single(SqlNormalizer.Intents("INSERT INTO t (a) VALUES (1), (2)", []));
        Assert.Equal(["a=1", "a[1]=2"], intent.Values.Select(v => $"{v.Name}={v.Value}"));
    }
}

internal static class TypedValueExtensions
{
    public static string Field(this TypedValue v) => v.Name;
}
