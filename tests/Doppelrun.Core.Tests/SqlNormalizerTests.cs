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
    public void Positional_parameters_inside_expressions_use_their_absolute_position()
    {
        var intent = Assert.Single(SqlNormalizer.Intents("UPDATE t SET a = ? WHERE id = COALESCE(?, 0)",
            [new TypedValue("?0", "Int32", "5"), new TypedValue("?1", "Int32", "42")]));
        Assert.Equal(["a=5", "where:id=COALESCE(42, 0)"], intent.Values.Select(v => $"{v.Name}={v.Value}"));
    }

    [Fact]
    public void Positional_parameters_in_unparsed_clauses_still_shift_later_values()
    {
        var intent = Assert.Single(SqlNormalizer.Intents("UPDATE t SET a = ? FROM (SELECT id FROM u WHERE k = ?) s WHERE t.id = ?",
            [new TypedValue("?0", "Int32", "10"), new TypedValue("?1", "Int32", "20"), new TypedValue("?2", "Int32", "30")]));
        Assert.Equal(["a=10", "where:t.id=30"], intent.Values.Select(v => $"{v.Name}={v.Value}"));
    }

    [Fact]
    public void Positional_parameters_continue_across_the_statements_of_a_batch()
    {
        var intents = SqlNormalizer.Intents("INSERT INTO a (x) VALUES (?); SELECT ?; INSERT INTO b (y) VALUES (?)",
            [new TypedValue("?0", "Int32", "10"), new TypedValue("?1", "Int32", "15"), new TypedValue("?2", "Int32", "20")]);
        Assert.Equal(["a x=10", "b y=20"], intents.Select(i => $"{i.Target} {i.Values[0].Name}={i.Values[0].Value}"));
    }

    [Fact]
    public void A_write_after_a_with_clause_is_a_write_intent()
    {
        var statement = Assert.Single(SqlNormalizer.Parse("WITH old AS (SELECT id FROM items WHERE age > ?) DELETE FROM items WHERE id = ?"));
        Assert.Equal("DELETE", statement.Verb);
        Assert.Equal("items", statement.Table);
        var intent = Assert.Single(SqlNormalizer.Intents("WITH old AS (SELECT id FROM items WHERE age > ?) DELETE FROM items WHERE id = ?",
            [new TypedValue("?0", "Int32", "30"), new TypedValue("?1", "Int32", "7")]));
        Assert.Equal("where:id=7", $"{intent.Values[0].Name}={intent.Values[0].Value}");
    }

    [Fact]
    public void Qualified_where_columns_keep_their_names_and_other_conditions_stay_distinct()
    {
        var intent = Assert.Single(SqlNormalizer.Intents("UPDATE items AS i SET name = @p0 WHERE i.tenant_id = @p1 AND i.id = @p2 AND i.age > 3 AND i.size < 9",
            [new TypedValue("@p0", "String", "x"), new TypedValue("@p1", "Int32", "1"), new TypedValue("@p2", "Int32", "2")]));
        Assert.Equal(["name", "where:i.tenant_id", "where:i.id", "where#2", "where#3"], intent.Values.Select(v => v.Name));
    }

    [Fact]
    public void Insert_without_a_column_list_names_values_by_position()
    {
        var intent = Assert.Single(SqlNormalizer.Intents("INSERT INTO log VALUES (@p0, @p1)",
            [new TypedValue("@p0", "String", "a"), new TypedValue("@p1", "Int32", "2")]));
        Assert.Equal(["#0=a", "#1=2"], intent.Values.Select(v => $"{v.Name}={v.Value}"));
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
