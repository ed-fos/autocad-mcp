using System.Text.Json;

namespace Nodal.AcadMcp.Contracts;

/// <summary>
/// A tool argument that is missing or has the wrong JSON type. The add-in reports it as
/// <see cref="Code"/>, with <see cref="Detail"/> as the error's detail when there is a hint.
/// </summary>
public sealed class ToolArgumentException(string message, string? detail = null) : Exception(message)
{
    public const string Code = "bad_argument";

    public string? Detail { get; } = detail;
}

/// <summary>
/// Typed extraction of tool arguments from the request JSON.
///
/// This lives in Contracts, away from any AutoCAD dependency, so the rules can be unit-tested
/// without launching AutoCAD. The add-in's Args class is a thin wrapper over it.
///
/// The one rule that matters: absent and null both mean "not supplied", but a value that IS
/// supplied with the wrong JSON type is an error, for optional arguments as much as required
/// ones. Falling back to the default instead would silently run the tool with something the
/// caller did not ask for — e.g. a layer name sent as an object landing on the current layer.
///
/// One wrong type is read rather than refused: a STRING holding the JSON text of the value that
/// was asked for ("false" for a flag, "12.5" for a number, "[\"1A2\",\"1A3\"]" for a list). A
/// client that is given no typed schema for a tool sends every argument as text, so these arrive
/// from real sessions, and each has exactly one meaning. That is the opposite of a fallback: the
/// value the caller wrote is the value used. Text that does not parse as the expected type is
/// still an error. See <see cref="UnwrapJsonText"/> and <see cref="ToolSchema.Coerce"/> for the
/// same repair made once per call.
/// </summary>
public static class ToolArgs
{
    /// <summary>
    /// Parses a tool-call body. Empty means no arguments; anything else must be a JSON object.
    /// Returns null on success, or the error to send back.
    /// </summary>
    public static ToolError? TryParseBody(string body, out JsonElement args)
    {
        args = default;
        if (string.IsNullOrWhiteSpace(body))
        {
            using var empty = JsonDocument.Parse("{}");
            args = empty.RootElement.Clone();
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return new ToolError("bad_json",
                    $"Request body must be a JSON object of tool arguments; got {Describe(doc.RootElement)}.");

            args = doc.RootElement.Clone();
            return null;
        }
        catch (JsonException ex)
        {
            return new ToolError("bad_json", "Request body is not valid JSON.", ex.Message);
        }
    }

    // ------------------------------------------------------------------ scalars

    public static string Str(JsonElement e, string name) =>
        Prop(e, name) is { } v ? AsString(v, name) : throw Missing(name, "a string");

    public static string? StrOpt(JsonElement e, string name, string? fallback = null) =>
        Prop(e, name) is { } v ? AsString(v, name) : fallback;

    public static int Int(JsonElement e, string name) =>
        Prop(e, name) is { } v ? AsInt(v, name) : throw Missing(name, "an integer");

    public static int IntOpt(JsonElement e, string name, int fallback) =>
        Prop(e, name) is { } v ? AsInt(v, name) : fallback;

    public static double Dbl(JsonElement e, string name) =>
        Prop(e, name) is { } v ? AsDouble(v, name) : throw Missing(name, "a number");

    public static double DblOpt(JsonElement e, string name, double fallback) =>
        Prop(e, name) is { } v ? AsDouble(v, name) : fallback;

    public static bool BoolOpt(JsonElement e, string name, bool fallback) =>
        Prop(e, name) is { } v
            ? v.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String when TextAsBool(v.GetString()!) is { } flag => flag,
                _ => throw WrongType(name, "true or false", v),
            }
            : fallback;

    // ------------------------------------------------------------------ arrays

    public static string[] StrArray(JsonElement e, string name) =>
        Prop(e, name) is { } v ? AsStringArray(v, name) : throw Missing(name, "an array of strings");

    public static string[] StrArrayOpt(JsonElement e, string name) =>
        Prop(e, name) is { } v ? AsStringArray(v, name) : [];

    /// <summary>A point as [x, y] or [x, y, z]; returns its 2 or 3 numbers.</summary>
    public static double[] Coords(JsonElement e, string name) =>
        Prop(e, name) is { } v ? Coordinates(v, name) : throw Missing(name, "an array like [x, y] or [x, y, z]");

    /// <summary>
    /// A value that must be [x, y] or [x, y, z]. <paramref name="label"/> names it in errors,
    /// e.g. "points[3]", so tools reading a list of points get the offending index for free.
    /// </summary>
    public static double[] Coordinates(JsonElement value, string label)
    {
        value = Unwrapped(value, JsonValueKind.Array);
        if (value.ValueKind != JsonValueKind.Array)
            throw WrongType(label, "an array like [x, y] or [x, y, z]", value);

        var nums = Numbers(value, label);
        if (nums.Length is < 2 or > 3)
            throw new ToolArgumentException($"Argument '{label}' must have 2 or 3 numbers; got {nums.Length}.");

        return nums;
    }

    /// <summary>A value that must be an array of numbers, every item a number.</summary>
    public static double[] Numbers(JsonElement value, string label)
    {
        value = Unwrapped(value, JsonValueKind.Array);
        if (value.ValueKind != JsonValueKind.Array)
            throw WrongType(label, "an array of numbers", value);

        var nums = new double[value.GetArrayLength()];
        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            nums[i] = AsDouble(item, $"{label}[{i}]");
            i++;
        }

        return nums;
    }

    /// <summary>A value that must be an integer (an integral number such as 50.0 counts).</summary>
    public static int Integer(JsonElement value, string label) => AsInt(value, label);

    /// <summary>A value that must be an array of integers, every item an integer.</summary>
    public static int[] Integers(JsonElement value, string label)
    {
        value = Unwrapped(value, JsonValueKind.Array);
        if (value.ValueKind != JsonValueKind.Array)
            throw WrongType(label, "an array of integers", value);

        var ints = new int[value.GetArrayLength()];
        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            ints[i] = AsInt(item, $"{label}[{i}]");
            i++;
        }

        return ints;
    }

    // ------------------------------------------------------------------ internals

    private static JsonElement? Prop(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null
            ? v : null;

    private static string AsString(JsonElement v, string name) =>
        v.ValueKind == JsonValueKind.String ? v.GetString()! : throw WrongType(name, "a string", v);

    private static int AsInt(JsonElement v, string name)
    {
        if (v.ValueKind == JsonValueKind.String && TextAsNumber(v.GetString()!) is { } parsed)
        {
            if (parsed == Math.Floor(parsed) && parsed >= int.MinValue && parsed <= int.MaxValue) return (int)parsed;
            throw WrongType(name, "an integer", v);
        }

        if (v.ValueKind == JsonValueKind.Number)
        {
            if (v.TryGetInt32(out var i)) return i;

            // 50.0 is how several JSON writers (Python's json, JavaScript) emit an integral
            // count, so accept it; 2.5 is a genuine mistake and is not rounded.
            var d = v.GetDouble();
            if (d == Math.Floor(d) && d >= int.MinValue && d <= int.MaxValue) return (int)d;
        }

        throw WrongType(name, "an integer", v);
    }

    private static double AsDouble(JsonElement v, string name) => v.ValueKind switch
    {
        JsonValueKind.Number => v.GetDouble(),
        JsonValueKind.String when TextAsNumber(v.GetString()!) is { } parsed => parsed,
        _ => throw WrongType(name, "a number", v),
    };

    private static string[] AsStringArray(JsonElement v, string name)
    {
        v = Unwrapped(v, JsonValueKind.Array);
        if (v.ValueKind != JsonValueKind.Array)
            throw WrongType(name, "an array of strings", v);

        var items = new string[v.GetArrayLength()];
        var i = 0;
        foreach (var item in v.EnumerateArray())
        {
            items[i] = item.ValueKind == JsonValueKind.String
                ? item.GetString()!
                : throw WrongType($"{name}[{i}]", "a string", item);
            i++;
        }

        return items;
    }

    // ------------------------------------------------------------------ values sent as text

    /// <summary>"true" or "false", any case, as the flag it spells; null for anything else.</summary>
    public static bool? TextAsBool(string text) => text.Trim().ToLowerInvariant() switch
    {
        "true" => true,
        "false" => false,
        _ => null,
    };

    /// <summary>
    /// A finite number written the way JSON writes one ("12", "-0.5", "1e3"); null for anything
    /// else, so "1,5", "12 in" and an empty string stay errors.
    /// </summary>
    public static double? TextAsNumber(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0 || trimmed.Length > 64) return null;
        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            return doc.RootElement.ValueKind == JsonValueKind.Number
                && doc.RootElement.TryGetDouble(out var number) && double.IsFinite(number) ? number : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// The array or object a string spells, when it spells one of <paramref name="wanted"/> kind;
    /// otherwise the value unchanged, for the caller to accept or refuse as it always did.
    /// </summary>
    public static JsonElement Unwrapped(JsonElement value, JsonValueKind wanted)
    {
        if (value.ValueKind != JsonValueKind.String) return value;

        var text = value.GetString()!.Trim();
        var opens = wanted == JsonValueKind.Array ? '[' : '{';
        var closes = wanted == JsonValueKind.Array ? ']' : '}';
        if (text.Length < 2 || text[0] != opens || text[^1] != closes) return value;

        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.ValueKind == wanted ? doc.RootElement.Clone() : value;
        }
        catch (JsonException) { return value; }
    }

    /// <summary>
    /// Arguments whose text is the user's own words or code. A string in one of these is never
    /// reread as JSON, whatever it looks like: "[1]" is a perfectly good note or attribute value.
    /// </summary>
    private static readonly HashSet<string> FreeText = new(StringComparer.OrdinalIgnoreCase)
    {
        "text", "contents", "content", "string", "value", "code", "prelude", "expression", "command",
        "name", "newName", "description", "comments", "label", "title", "caption", "note", "notes",
        "prefix", "suffix", "prompt", "tag", "rise", "override", "pattern", "fileNamePattern",
    };

    /// <summary>
    /// For a tool that advertises no typed schema: each top-level argument sent as a string that
    /// spells a JSON array or object becomes that array or object. A client with no schema to go
    /// by sends "handles": "[\"1A2\",\"1A3\"]", and the tool then read a string where it
    /// expected a list. Free-text arguments are left alone, and so is any string that is not valid
    /// JSON. Numbers and flags are not touched here, because "101" is as likely a room number as a
    /// count; they are read by type, where the tool asks for them (<see cref="Int"/>,
    /// <see cref="Dbl"/>, <see cref="BoolOpt"/>).
    /// </summary>
    public static JsonElement UnwrapJsonText(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object) return args;

        Dictionary<string, JsonElement>? repaired = null;
        foreach (var member in args.EnumerateObject())
        {
            if (member.Value.ValueKind != JsonValueKind.String || FreeText.Contains(member.Name)) continue;

            var unwrapped = Unwrapped(member.Value, JsonValueKind.Array);
            if (unwrapped.ValueKind == JsonValueKind.String) unwrapped = Unwrapped(member.Value, JsonValueKind.Object);
            if (unwrapped.ValueKind != JsonValueKind.String) (repaired ??= [])[member.Name] = unwrapped;
        }
        if (repaired is null) return args;

        var rebuilt = new Dictionary<string, JsonElement>();
        foreach (var member in args.EnumerateObject())
            rebuilt[member.Name] = repaired.TryGetValue(member.Name, out var fixedValue) ? fixedValue : member.Value;
        return JsonSerializer.SerializeToElement(rebuilt);
    }

    private static ToolArgumentException Missing(string name, string expected) =>
        new($"Argument '{name}' is required and must be {expected}.");

    /// <summary>The error for a supplied value of the wrong type, for tools that read a JSON value themselves.</summary>
    public static ToolArgumentException WrongType(string name, string expected, JsonElement got) =>
        new($"Argument '{name}' must be {expected}; got {Describe(got)}.",
            LooksLikePowerShellString(got) ? PowerShellHint : null);

    private static string Describe(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Object => "an object",
        JsonValueKind.Array => "an array",
        JsonValueKind.String => "a string",
        JsonValueKind.Number => $"the number {v.GetRawText()}",
        JsonValueKind.True or JsonValueKind.False => $"the boolean {v.GetRawText()}",
        _ => v.ValueKind.ToString().ToLowerInvariant(),
    };

    private const string PowerShellHint =
        "This looks like a PowerShell string serialised together with its extended properties " +
        "(PSPath, PSDrive, ...), which is what ConvertTo-Json does to Get-Content output. Send the " +
        "plain string instead: [string]$text, or read the file with [IO.File]::ReadAllText(path). " +
        "Do not raise ConvertTo-Json's -Depth to work around it: at -Depth 6 that one string " +
        "already serialises to about 100 MB, and higher depths never finish.";

    /// <summary>
    /// Windows PowerShell's ConvertTo-Json emits a string that carries ETS note properties as
    /// {"value": "...", "PSPath": ..., "PSDrive": {...}, ...}. Recognising the shape costs
    /// nothing and saves the caller from guessing why a string argument "is not a string".
    /// </summary>
    private static bool LooksLikePowerShellString(JsonElement v) =>
        v.ValueKind == JsonValueKind.Object
        && v.TryGetProperty("value", out var inner) && inner.ValueKind == JsonValueKind.String
        && (v.TryGetProperty("PSPath", out _) || v.TryGetProperty("PSChildName", out _)
            || v.TryGetProperty("PSDrive", out _) || v.TryGetProperty("PSProvider", out _));
}
