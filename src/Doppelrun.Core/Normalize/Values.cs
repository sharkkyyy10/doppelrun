using System.Globalization;
using Doppelrun.Contracts;

namespace Doppelrun.Core.Normalize;

/// <summary>Formats provider values as typed invariant strings, and compares them.</summary>
public static class Values
{
    /// <summary>Formats <paramref name="value"/> as a <see cref="TypedValue"/> named <paramref name="name"/>.</summary>
    public static TypedValue Typed(string name, object? value)
    {
        if (value is null || value is DBNull)
        {
            return new TypedValue(name, null, null);
        }

        return new TypedValue(name, value.GetType().Name, Format(value));
    }

    /// <summary>Invariant text of a primitive value.</summary>
    public static string? Format(object? value) => value switch
    {
        null or DBNull => null,
        string s => s,
        bool b => b ? "true" : "false",
        decimal m => m.ToString(CultureInfo.InvariantCulture),
        double f => f.ToString("R", CultureInfo.InvariantCulture),
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        DateTime t => t.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset t => t.ToString("O", CultureInfo.InvariantCulture),
        DateOnly t => t.ToString("O", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("O", CultureInfo.InvariantCulture),
        TimeSpan t => t.ToString("c", CultureInfo.InvariantCulture),
        Guid g => g.ToString("D"),
        byte[] bytes => Convert.ToBase64String(bytes),
        Enum e => Convert.ToInt64(e, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    /// <summary>
    /// True when two values are the same: equal text, or equal as decimals (so <c>20</c> equals <c>20.00</c>).
    /// </summary>
    public static bool Same(string? a, string? b)
    {
        if (string.Equals(a, b, StringComparison.Ordinal))
        {
            return true;
        }

        if (a is null || b is null)
        {
            return false;
        }

        return decimal.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
            && decimal.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
            && x == y;
    }
}
