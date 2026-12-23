using System.Collections;
using System.Globalization;

namespace Tapestry.Engine.Rules;

/// <summary>
/// Reads the loosely typed values YAML hands to a check or effect.
/// Scalars arrive as strings, maps as dictionaries keyed by object, lists as lists of object.
/// </summary>
public static class RuleArgs
{
    public static string? Str(object? argument)
    {
        return argument switch
        {
            null => null,
            string s => s,
            IDictionary => null,
            IEnumerable => null,
            _ => Convert.ToString(argument, CultureInfo.InvariantCulture),
        };
    }

    public static int? Int(object? argument)
    {
        switch (argument)
        {
            case int i:
                return i;
            case long l:
                return (int)l;
            case double d:
                return (int)d;
            case string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                return parsed;
            default:
                return null;
        }
    }

    public static IReadOnlyDictionary<string, object?>? Map(object? argument)
    {
        if (argument is not IDictionary dictionary)
        {
            return null;
        }

        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in dictionary)
        {
            var key = Convert.ToString(entry.Key, CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(key))
            {
                map[key] = entry.Value;
            }
        }
        return map;
    }

    /// <summary>One string, or a list of them. Anything else is empty.</summary>
    public static IReadOnlyList<string> Strings(object? argument)
    {
        if (argument is string single)
        {
            return [single];
        }
        if (argument is IDictionary || argument is not IEnumerable sequence)
        {
            var scalar = Str(argument);
            return scalar == null ? [] : [scalar];
        }

        var list = new List<string>();
        foreach (var item in sequence)
        {
            var text = Str(item);
            if (text != null)
            {
                list.Add(text);
            }
        }
        return list;
    }

    /// <summary>A map whose values are all whole numbers, such as track to level.</summary>
    public static IReadOnlyDictionary<string, int>? IntMap(object? argument)
    {
        var map = Map(argument);
        if (map == null)
        {
            return null;
        }

        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (key, value) in map)
        {
            var number = Int(value);
            if (number == null)
            {
                return null;
            }
            result[key] = number.Value;
        }
        return result;
    }
}
