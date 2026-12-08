using System.Text;
using Doppelrun.Contracts;

namespace Doppelrun.Core.Normalize;

/// <summary>Kind of a SQL token.</summary>
public enum SqlTokenKind
{
    /// <summary>A keyword or unquoted identifier.</summary>
    Word,

    /// <summary>An identifier in double quotes, brackets or backticks (stored without the quotes).</summary>
    QuotedIdentifier,

    /// <summary>A string literal, including its quotes.</summary>
    Literal,

    /// <summary>A numeric literal.</summary>
    Number,

    /// <summary>A parameter placeholder: <c>@name</c>, <c>:name</c>, <c>$1</c> or <c>?</c>.</summary>
    Parameter,

    /// <summary>Any other symbol.</summary>
    Punct,
}

/// <summary>A SQL token.</summary>
/// <param name="Kind">Token kind.</param>
/// <param name="Text">Token text (identifier without quotes; parameter with its prefix).</param>
public readonly record struct SqlToken(SqlTokenKind Kind, string Text)
{
    /// <summary>Index of the token within its statement (set when a command is split into statements).</summary>
    public int Position { get; init; }

    /// <summary>True for a word equal to <paramref name="keyword"/>, ignoring case.</summary>
    public bool Is(string keyword) => Kind == SqlTokenKind.Word && string.Equals(Text, keyword, StringComparison.OrdinalIgnoreCase);

    /// <summary>True for the punctuation <paramref name="symbol"/>.</summary>
    public bool IsPunct(string symbol) => Kind == SqlTokenKind.Punct && Text == symbol;
}

/// <summary>A column (or WHERE field) assigned an expression by a write statement.</summary>
/// <param name="Field">Column name, or <c>where:column</c>, or <c>where</c> for complex conditions.</param>
/// <param name="Expression">The expression tokens.</param>
public sealed record SqlAssignment(string Field, IReadOnlyList<SqlToken> Expression)
{
    /// <summary>Positional (<c>?</c>) placeholders that precede the expression in its whole statement.</summary>
    public int PositionalOffset { get; init; }
}

/// <summary>One parsed and normalised SQL statement.</summary>
public sealed class SqlStatement
{
    /// <summary>Normalised text: whitespace collapsed, keywords upper-cased, identifiers double-quoted, placeholders as <c>?</c>.</summary>
    public required string Text { get; init; }

    /// <summary>First keyword, upper-case (SELECT, INSERT, UPDATE, DELETE, MERGE, WITH, …).</summary>
    public required string Verb { get; init; }

    /// <summary>Target table (for writes) or first FROM table (for SELECT), without quotes; <c>null</c> when not found.</summary>
    public string? Table { get; init; }

    /// <summary>Parameter placeholders in order of first appearance.</summary>
    public required IReadOnlyList<string> Parameters { get; init; }

    /// <summary>Column assignments and WHERE fields, for writes.</summary>
    public required IReadOnlyList<SqlAssignment> Assignments { get; init; }

    /// <summary>True for INSERT, UPDATE, DELETE and MERGE.</summary>
    public bool IsWrite => SqlNormalizer.IsWriteVerb(Verb);

    /// <summary>Number of positional (<c>?</c>) placeholders in the statement.</summary>
    public int PositionalCount { get; init; }

    /// <summary>Positional placeholders before the main statement (inside a <c>WITH</c> clause).</summary>
    public int PositionalPrefix { get; init; }
}

/// <summary>Normalises SQL text for matching and turns write statements into intents.</summary>
public static class SqlNormalizer
{
    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "ALL", "ALTER", "AND", "AS", "ASC", "AVG", "BEGIN", "BETWEEN", "BY", "CASE", "CAST", "COALESCE", "COMMIT", "COUNT", "CREATE",
        "CROSS", "DEFAULT", "DELETE", "DELETED", "DESC", "DISTINCT", "DROP", "ELSE", "END", "ESCAPE", "EXISTS", "FALSE", "FETCH",
        "FIRST", "FOREIGN", "FROM", "FULL", "GROUP", "HAVING", "IN", "INDEX", "INNER", "INSERT", "INSERTED", "INTO", "IS", "JOIN",
        "KEY", "LEFT", "LIKE", "LIMIT", "MATCHED", "MAX", "MERGE", "MIN", "NEXT", "NOT", "NULL", "OFFSET", "ON", "ONLY", "OR",
        "ORDER", "OUTER", "OUTPUT", "PRAGMA", "PRIMARY", "REFERENCES", "RETURNING", "RIGHT", "ROLLBACK", "ROWS", "SELECT", "SET",
        "SUM", "TABLE", "THEN", "TOP", "TRANSACTION", "TRUE", "UNION", "UPDATE", "USING", "VALUES", "WHEN", "WHERE", "WITH",
    };

    private static readonly HashSet<string> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        "AVG", "CAST", "COALESCE", "COUNT", "MAX", "MIN", "SUM",
    };

    /// <summary>True for INSERT, UPDATE, DELETE and MERGE.</summary>
    public static bool IsWriteVerb(string verb) => verb is "INSERT" or "UPDATE" or "DELETE" or "MERGE";

    /// <summary>Splits SQL into tokens. Comments and whitespace are dropped.</summary>
    public static IReadOnlyList<SqlToken> Tokenize(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var tokens = new List<SqlToken>();
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '-' && At(sql, i + 1) == '-')
            {
                while (i < sql.Length && sql[i] != '\n')
                {
                    i++;
                }
            }
            else if (c == '/' && At(sql, i + 1) == '*')
            {
                var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? sql.Length : end + 2;
            }
            else if (c == '\'')
            {
                var start = i++;
                while (i < sql.Length)
                {
                    if (sql[i] == '\'' && At(sql, i + 1) == '\'')
                    {
                        i += 2;
                    }
                    else if (sql[i++] == '\'')
                    {
                        break;
                    }
                }

                tokens.Add(new SqlToken(SqlTokenKind.Literal, sql[start..i]));
            }
            else if (c is '"' or '[' or '`')
            {
                var close = c == '[' ? ']' : c;
                var sb = new StringBuilder();
                i++;
                while (i < sql.Length)
                {
                    if (sql[i] == close && At(sql, i + 1) == close)
                    {
                        sb.Append(close);
                        i += 2;
                    }
                    else if (sql[i] == close)
                    {
                        i++;
                        break;
                    }
                    else
                    {
                        sb.Append(sql[i++]);
                    }
                }

                tokens.Add(new SqlToken(SqlTokenKind.QuotedIdentifier, sb.ToString()));
            }
            else if ((c is '@' or ':' or '$') && (char.IsLetterOrDigit(At(sql, i + 1)) || At(sql, i + 1) == '_') && !(c == ':' && At(sql, i - 1) == ':'))
            {
                var start = i++;
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_'))
                {
                    i++;
                }

                tokens.Add(new SqlToken(SqlTokenKind.Parameter, sql[start..i]));
            }
            else if (c == '?')
            {
                tokens.Add(new SqlToken(SqlTokenKind.Parameter, "?"));
                i++;
            }
            else if (char.IsDigit(c) || (c == '.' && char.IsDigit(At(sql, i + 1))))
            {
                var start = i;
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] == '.'))
                {
                    i++;
                }

                tokens.Add(new SqlToken(SqlTokenKind.Number, sql[start..i]));
            }
            else if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] is '_' or '$'))
                {
                    i++;
                }

                tokens.Add(new SqlToken(SqlTokenKind.Word, sql[start..i]));
            }
            else
            {
                var two = i + 1 < sql.Length ? sql.Substring(i, 2) : string.Empty;
                if (two is "<=" or ">=" or "<>" or "!=" or "||" or "::")
                {
                    tokens.Add(new SqlToken(SqlTokenKind.Punct, two));
                    i += 2;
                }
                else
                {
                    tokens.Add(new SqlToken(SqlTokenKind.Punct, c.ToString()));
                    i++;
                }
            }
        }

        return tokens;
    }

    /// <summary>Normalised text of all statements in <paramref name="sql"/>, joined with <c>; </c>.</summary>
    public static string Normalize(string sql) => string.Join("; ", Parse(sql).Select(s => s.Text));

    /// <summary>Upper-case verb of the first statement, or an empty string.</summary>
    public static string Verb(string sql) => Parse(sql) is [var first, ..] ? first.Verb : string.Empty;

    /// <summary>Splits <paramref name="sql"/> at top-level semicolons and parses each statement.</summary>
    public static IReadOnlyList<SqlStatement> Parse(string sql)
    {
        var statements = new List<SqlStatement>();
        var current = new List<SqlToken>();
        var depth = 0;
        foreach (var t in Tokenize(sql))
        {
            if (t.IsPunct("("))
            {
                depth++;
            }
            else if (t.IsPunct(")"))
            {
                depth = Math.Max(0, depth - 1);
            }

            if (t.IsPunct(";") && depth == 0)
            {
                if (current.Count > 0)
                {
                    statements.Add(Analyze(current));
                }

                current = [];
            }
            else
            {
                current.Add(t with { Position = current.Count });
            }
        }

        if (current.Count > 0)
        {
            statements.Add(Analyze(current));
        }

        return statements;
    }

    /// <summary>
    /// Turns the write statements of a command into intents, with the values written per column
    /// (single-parameter expressions take the parameter's typed value; others are rendered with values substituted).
    /// </summary>
    public static IReadOnlyList<Intent> Intents(string sql, IReadOnlyList<TypedValue> parameters, int firstSequence = 0)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var intents = new List<Intent>();
        var offset = 0;
        foreach (var s in Parse(sql))
        {
            var first = offset;
            offset += s.PositionalCount;
            if (!s.IsWrite)
            {
                continue;
            }

            var values = s.Assignments.Select(a => Render(a, s, parameters, first)).ToList();
            intents.Add(new Intent
            {
                Kind = IntentKind.DbWrite,
                Verb = s.Verb,
                Target = s.Table ?? string.Empty,
                Normalized = s.Text,
                Values = values,
                Sequence = firstSequence + intents.Count,
            });
        }

        return intents;
    }

    /// <summary>Renders tokens as normalised text; parameters are printed by <paramref name="parameter"/>.</summary>
    public static string Render(IReadOnlyList<SqlToken> tokens, Func<SqlToken, int, string>? parameter = null)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var sb = new StringBuilder();
        var paramIndex = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            var text = t.Kind switch
            {
                SqlTokenKind.Word => Keywords.Contains(t.Text) ? t.Text.ToUpperInvariant() : t.Text,
                SqlTokenKind.QuotedIdentifier => "\"" + t.Text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"",
                SqlTokenKind.Parameter => parameter?.Invoke(t, paramIndex++) ?? "?",
                _ => t.Text,
            };
            if (i > 0 && NeedsSpace(tokens[i - 1], t))
            {
                sb.Append(' ');
            }

            sb.Append(text);
        }

        return sb.ToString();
    }

    private static bool NeedsSpace(SqlToken previous, SqlToken current)
    {
        if (current.IsPunct(",") || current.IsPunct(")") || current.IsPunct(".") || current.IsPunct("::"))
        {
            return false;
        }

        if (previous.IsPunct("(") || previous.IsPunct(".") || previous.IsPunct("::"))
        {
            return false;
        }

        // Function calls: no space between an unquoted function name and its opening parenthesis.
        return !(current.IsPunct("(") && previous.Kind == SqlTokenKind.Word
            && (!Keywords.Contains(previous.Text) || Functions.Contains(previous.Text)));
    }

    private static char At(string s, int i) => i >= 0 && i < s.Length ? s[i] : '\0';

    private static readonly string[] MainVerbs = ["SELECT", "INSERT", "UPDATE", "DELETE", "MERGE"];

    private static SqlStatement Analyze(List<SqlToken> all)
    {
        // A WITH clause only defines common table expressions: the statement's verb, table and values are those of
        // the first top-level SELECT/INSERT/UPDATE/DELETE/MERGE that follows it.
        var tokens = all;
        var prefix = 0;
        if (all.Count > 0 && all[0].Is("WITH"))
        {
            var depth = 0;
            for (var i = 1; i < all.Count; i++)
            {
                depth += all[i].IsPunct("(") ? 1 : all[i].IsPunct(")") ? -1 : 0;
                if (depth == 0 && MainVerbs.Any(all[i].Is))
                {
                    tokens = all.GetRange(i, all.Count - i);
                    prefix = all.Take(i).Count(t => t.Kind == SqlTokenKind.Parameter && t.Text == "?");
                    break;
                }
            }
        }

        var verb = tokens.FirstOrDefault(t => t.Kind == SqlTokenKind.Word).Text?.ToUpperInvariant() ?? string.Empty;
        var parameters = all.Where(t => t.Kind == SqlTokenKind.Parameter && t.Text != "?").Select(t => t.Text).Distinct(StringComparer.Ordinal).ToList();
        var positional = all.Count(t => t.Kind == SqlTokenKind.Parameter && t.Text == "?");
        for (var k = 0; k < positional; k++)
        {
            parameters.Add("?" + k.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        string? table = null;
        var assignments = new List<SqlAssignment>();
        switch (verb)
        {
            case "INSERT":
                table = IdentifierAfter(tokens, "INTO");
                InsertAssignments(tokens, assignments);
                break;
            case "UPDATE":
                table = IdentifierAt(tokens, 1);
                UpdateAssignments(tokens, assignments);
                WhereAssignments(tokens, assignments);
                break;
            case "DELETE":
                table = IdentifierAfter(tokens, "FROM") ?? IdentifierAt(tokens, 1);
                WhereAssignments(tokens, assignments);
                break;
            case "MERGE":
                table = IdentifierAfter(tokens, "INTO") ?? IdentifierAt(tokens, 1);
                break;
            case "SELECT":
                table = IdentifierAfter(tokens, "FROM");
                break;
            default:
                break;
        }

        assignments = WithPositionalOffsets(all, assignments);
        return new SqlStatement
        {
            Text = Render(all),
            Verb = verb,
            Table = table,
            Parameters = parameters,
            Assignments = assignments,
            PositionalCount = positional,
            PositionalPrefix = prefix,
        };
    }

    /// <summary>
    /// Records, for each assignment, how many positional placeholders precede its expression in the whole statement,
    /// including those in clauses that are not parsed (a WITH clause, FROM, USING, …).
    /// </summary>
    private static List<SqlAssignment> WithPositionalOffsets(List<SqlToken> all, List<SqlAssignment> assignments) =>
        assignments.Select(a => a.Expression.Count == 0
            ? a
            : a with { PositionalOffset = all.Take(a.Expression[0].Position).Count(t => t.Kind == SqlTokenKind.Parameter && t.Text == "?") })
        .ToList();

    private static string? IdentifierAfter(List<SqlToken> tokens, string keyword)
    {
        var depth = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            depth += tokens[i].IsPunct("(") ? 1 : tokens[i].IsPunct(")") ? -1 : 0;
            if (depth == 0 && tokens[i].Is(keyword))
            {
                return IdentifierAt(tokens, i + 1);
            }
        }

        return null;
    }

    private static string? IdentifierAt(List<SqlToken> tokens, int i)
    {
        if (i >= tokens.Count || !IsIdentifier(tokens[i]))
        {
            return null;
        }

        var name = new StringBuilder(tokens[i].Text);
        while (i + 2 < tokens.Count && tokens[i + 1].IsPunct(".") && IsIdentifier(tokens[i + 2]))
        {
            name.Append('.').Append(tokens[i + 2].Text);
            i += 2;
        }

        return name.ToString();
    }

    private static bool IsIdentifier(SqlToken t) =>
        t.Kind == SqlTokenKind.QuotedIdentifier || (t.Kind == SqlTokenKind.Word && !Keywords.Contains(t.Text));

    private static void InsertAssignments(List<SqlToken> tokens, List<SqlAssignment> into)
    {
        var open = tokens.FindIndex(t => t.IsPunct("("));
        var values = tokens.FindIndex(t => t.Is("VALUES"));
        if (values < 0)
        {
            return;
        }

        // Without a column list the values are named by position: #0, #1, …
        var columns = open >= 0 && open < values
            ? SplitTopLevel(Group(tokens, open)).Select(c => c.Count == 1 ? c[0].Text : Render(c)).ToList()
            : null;
        var row = 0;
        var i = values + 1;
        while (i < tokens.Count && tokens[i].IsPunct("("))
        {
            var group = Group(tokens, i);
            var exprs = SplitTopLevel(group);
            for (var k = 0; k < (columns is null ? exprs.Count : Math.Min(columns.Count, exprs.Count)); k++)
            {
                var column = columns is null ? "#" + k.ToString(System.Globalization.CultureInfo.InvariantCulture) : columns[k];
                var field = row == 0 ? column : $"{column}[{row}]";
                into.Add(new SqlAssignment(field, exprs[k]));
            }

            i += group.Count + 2;
            row++;
            if (i < tokens.Count && tokens[i].IsPunct(","))
            {
                i++;
            }
        }
    }

    private static void UpdateAssignments(List<SqlToken> tokens, List<SqlAssignment> into)
    {
        var set = tokens.FindIndex(t => t.Is("SET"));
        if (set < 0)
        {
            return;
        }

        var end = TopLevelIndex(tokens, set + 1, "WHERE", "RETURNING", "FROM", "OUTPUT");
        foreach (var part in SplitTopLevel(tokens.GetRange(set + 1, end - set - 1)))
        {
            var eq = part.FindIndex(t => t.IsPunct("="));
            if (eq > 0)
            {
                into.Add(new SqlAssignment(Render(part.GetRange(0, eq)).Trim('"'), part.GetRange(eq + 1, part.Count - eq - 1)));
            }
        }
    }

    private static void WhereAssignments(List<SqlToken> tokens, List<SqlAssignment> into)
    {
        var where = TopLevelIndex(tokens, 0, "WHERE");
        if (where >= tokens.Count)
        {
            return;
        }

        var end = TopLevelIndex(tokens, where + 1, "RETURNING", "OUTPUT");
        var condition = tokens.GetRange(where + 1, end - where - 1);
        var parts = new List<List<SqlToken>> { new() };
        var depth = 0;
        foreach (var t in condition)
        {
            depth += t.IsPunct("(") ? 1 : t.IsPunct(")") ? -1 : 0;
            if (depth == 0 && t.Is("AND"))
            {
                parts.Add([]);
            }
            else
            {
                parts[^1].Add(t);
            }
        }

        var index = 0;
        foreach (var part in parts.Where(p => p.Count > 0))
        {
            // column = expr, or qualified: alias.column = expr
            var name = new StringBuilder();
            var i = 0;
            while (i < part.Count && IsIdentifier(part[i]))
            {
                name.Append(name.Length > 0 ? "." : string.Empty).Append(part[i].Text);
                i++;
                if (i < part.Count && part[i].IsPunct("."))
                {
                    i++;
                }
                else
                {
                    break;
                }
            }

            if (name.Length > 0 && i < part.Count - 1 && part[i].IsPunct("="))
            {
                into.Add(new SqlAssignment("where:" + name, part.GetRange(i + 1, part.Count - i - 1)));
            }
            else
            {
                into.Add(new SqlAssignment("where#" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), part));
            }

            index++;
        }
    }

    private static int TopLevelIndex(List<SqlToken> tokens, int from, params string[] keywords)
    {
        var depth = 0;
        for (var i = from; i < tokens.Count; i++)
        {
            depth += tokens[i].IsPunct("(") ? 1 : tokens[i].IsPunct(")") ? -1 : 0;
            if (depth == 0 && keywords.Any(tokens[i].Is))
            {
                return i;
            }
        }

        return tokens.Count;
    }

    private static List<SqlToken> Group(List<SqlToken> tokens, int open)
    {
        var depth = 0;
        for (var i = open; i < tokens.Count; i++)
        {
            depth += tokens[i].IsPunct("(") ? 1 : tokens[i].IsPunct(")") ? -1 : 0;
            if (depth == 0)
            {
                return tokens.GetRange(open + 1, i - open - 1);
            }
        }

        return tokens.GetRange(open + 1, tokens.Count - open - 1);
    }

    private static List<List<SqlToken>> SplitTopLevel(List<SqlToken> tokens)
    {
        var parts = new List<List<SqlToken>> { new() };
        var depth = 0;
        foreach (var t in tokens)
        {
            depth += t.IsPunct("(") ? 1 : t.IsPunct(")") ? -1 : 0;
            if (depth == 0 && t.IsPunct(","))
            {
                parts.Add([]);
            }
            else
            {
                parts[^1].Add(t);
            }
        }

        return parts.Where(p => p.Count > 0).ToList();
    }

    private static TypedValue Render(SqlAssignment a, SqlStatement s, IReadOnlyList<TypedValue> parameters, int offset)
    {
        TypedValue? Lookup(SqlToken t, int index)
        {
            if (t.Text == "?")
            {
                var positional = s.Parameters.Count(p => p.StartsWith('?'));
                return index < parameters.Count && positional > 0 ? parameters[index] : null;
            }

            var bare = t.Text.TrimStart('@', ':', '$');
            return parameters.FirstOrDefault(p => string.Equals(p.Name.TrimStart('@', ':', '$'), bare, StringComparison.Ordinal));
        }

        if (a.Expression.Count == 1 && a.Expression[0].Kind == SqlTokenKind.Parameter)
        {
            var p = Lookup(a.Expression[0], offset + a.PositionalOffset);
            return new TypedValue(a.Field, p?.Type, p?.Value);
        }

        if (a.Expression.Count == 1 && a.Expression[0].Kind is SqlTokenKind.Number or SqlTokenKind.Literal)
        {
            return new TypedValue(a.Field, "literal", a.Expression[0].Text);
        }

        var start = offset + a.PositionalOffset;
        var positionalSeen = 0;
        var text = Render(a.Expression, (t, _) => Lookup(t, t.Text == "?" ? start + positionalSeen++ : 0) is { } p ? p.Value ?? "NULL" : "?");
        return new TypedValue(a.Field, "expr", text);
    }
}
