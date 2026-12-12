using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nodal.AcadMcp.Contracts;

/// <summary>The bounded JSON-schema subset used by the new typed workflows.</summary>
public static class ToolSchema
{
    public static JsonElement Object(string[] required, params (string Name, object Schema)[] properties) =>
        JsonSerializer.SerializeToElement(new
        {
            type = "object",
            required,
            additionalProperties = false,
            properties = properties.ToDictionary(p => p.Name, p => p.Schema)
        });
    /// <summary>
    /// A string. With no description the member is left out, never written as "description": null:
    /// a client that checks the schema (Claude Code is one) rejects a description that is not a
    /// string and drops the whole tool, which once hid 22 tools from the model.
    /// </summary>
    public static object Text(string? description = null)
    {
        var schema = new { type = "string", minLength = 1, maxLength = 2048 };
        return description is null ? schema : Describe(schema, description);
    }
    public static object Number(double minimum = -1e12, double maximum = 1e12) => new { type = "number", minimum, maximum };
    public static object Flag() => new { type = "boolean" };
    public static object Choice(params string[] values) => new Dictionary<string, object> { ["type"] = "string", ["enum"] = values };
    public static object Array(object items, int min = 1, int max = 5000) => new { type = "array", items, minItems = min, maxItems = max };
    public static object Point(int dimensions = 3) => Array(Number(), dimensions, dimensions);
    public static object Integer(int minimum, int maximum) => new { type = "integer", minimum, maximum };
    /// <summary>Any JSON value; the tool checks the type itself (e.g. a scale given as "1:48" or 0.0208).</summary>
    public static object Any() => new { };
    /// <summary>A free-form object whose members the tool checks itself (e.g. a name → value map).</summary>
    public static object Map() => new { type = "object" };

    /// <summary>Adds a description to any schema built here, for the property list a client shows the model.</summary>
    public static object Describe(object schema, string description)
    {
        var node = JsonSerializer.SerializeToNode(schema)!.AsObject();
        node["description"] = description;
        return node;
    }

    /// <summary>
    /// The schema with every null member removed, at any depth. Null says nothing in JSON Schema,
    /// so this loses nothing, and it is what the MCP server sends to the client: an add-in built
    /// before <see cref="Text"/> stopped writing a null description is then advertised correctly
    /// without being redeployed.
    /// </summary>
    public static JsonElement WithoutNulls(JsonElement schema)
    {
        var node = JsonNode.Parse(schema.GetRawText());
        Strip(node);
        return JsonSerializer.SerializeToElement(node);

        static void Strip(JsonNode? node)
        {
            if (node is JsonObject obj)
            {
                foreach (var key in obj.Where(member => member.Value is null).Select(member => member.Key).ToList())
                    obj.Remove(key);
                foreach (var member in obj) Strip(member.Value);
            }
            else if (node is JsonArray array)
            {
                foreach (var item in array) Strip(item);
            }
        }
    }

    /// <summary>
    /// The value with every string that spells the type its schema asks for turned into that
    /// type: "false" where a boolean belongs, "12.5" where a number does, "[\"1A2\"]" where an
    /// array does. Some clients send a typed argument as text; each of these has one meaning, so
    /// reading it is not guessing. A string where the schema asks for a string, or for nothing in
    /// particular, is never touched, and text that does not spell the type is left for
    /// <see cref="Validate"/> to refuse.
    /// </summary>
    public static JsonElement Coerce(JsonElement value, JsonElement schema)
    {
        var node = JsonNode.Parse(value.GetRawText());
        var changed = false;
        var result = Coerce(node, schema, ref changed);
        return changed ? JsonSerializer.SerializeToElement(result) : value;
    }

    private static JsonNode? Coerce(JsonNode? node, JsonElement schema, ref bool changed)
    {
        if (node is null || schema.ValueKind != JsonValueKind.Object) return node;
        var type = schema.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;

        if (node is JsonValue scalar && scalar.TryGetValue<string>(out var text))
        {
            JsonNode? reread = type switch
            {
                "boolean" => ToolArgs.TextAsBool(text) is { } flag ? JsonValue.Create(flag) : null,
                "number" => ToolArgs.TextAsNumber(text) is { } number ? JsonValue.Create(number) : null,
                "integer" => ToolArgs.TextAsNumber(text) is { } whole && whole == Math.Floor(whole)
                    && Math.Abs(whole) <= long.MaxValue ? JsonValue.Create((long)whole) : null,
                "array" => Reparse(text, JsonValueKind.Array),
                "object" => Reparse(text, JsonValueKind.Object),
                _ => null,
            };
            if (reread is null) return node;
            changed = true;
            node = reread;
        }

        if (type == "object" && node is JsonObject obj
            && schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in obj.Select(member => member.Key).ToList())
            {
                if (!properties.TryGetProperty(name, out var child)) continue;
                var before = obj[name];
                var after = Coerce(before, child, ref changed);
                if (!ReferenceEquals(before, after)) obj[name] = after;
            }
        }
        else if (type == "array" && node is JsonArray array && schema.TryGetProperty("items", out var items))
        {
            for (var i = 0; i < array.Count; i++)
            {
                var before = array[i];
                var after = Coerce(before, items, ref changed);
                if (!ReferenceEquals(before, after)) array[i] = after;
            }
        }
        return node;

        static JsonNode? Reparse(string text, JsonValueKind wanted)
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(text));
            var unwrapped = ToolArgs.Unwrapped(doc.RootElement, wanted);
            return unwrapped.ValueKind == wanted ? JsonNode.Parse(unwrapped.GetRawText()) : null;
        }
    }

    public static string? Validate(JsonElement value, JsonElement schema, string path = "arguments")
    {
        var type = schema.TryGetProperty("type", out var t) ? t.GetString() : null;
        bool valid = type switch
        {
            "object" => value.ValueKind == JsonValueKind.Object,
            "array" => value.ValueKind == JsonValueKind.Array,
            "string" => value.ValueKind == JsonValueKind.String,
            "number" => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var n) && double.IsFinite(n),
            "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
            "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            _ => true
        };
        if (!valid) return $"{path} must be {type}.";
        if (schema.TryGetProperty("enum", out var choices) && !choices.EnumerateArray().Any(c =>
            c.ValueKind == JsonValueKind.String && value.ValueKind == JsonValueKind.String
                ? c.GetString() == value.GetString() : c.GetRawText() == value.GetRawText()))
            return $"{path} must be one of {choices.GetRawText()}.";
        if (type == "object")
        {
            if (schema.TryGetProperty("required", out var required))
                foreach (var key in required.EnumerateArray())
                    if (!value.TryGetProperty(key.GetString()!, out _)) return $"{path}.{key.GetString()} is required.";
            schema.TryGetProperty("properties", out var properties);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var prop in value.EnumerateObject())
            {
                if (!seen.Add(prop.Name)) return $"{path}.{prop.Name} is duplicated.";
                if (properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(prop.Name, out var child))
                { var error = Validate(prop.Value, child, path + "." + prop.Name); if (error is not null) return error; }
                else if (schema.TryGetProperty("additionalProperties", out var extra) && extra.ValueKind == JsonValueKind.False)
                    return $"{path}.{prop.Name} is not supported.";
            }
        }
        if (type == "array")
        {
            var length = value.GetArrayLength();
            if (schema.TryGetProperty("minItems", out var min) && length < min.GetInt32() ||
                schema.TryGetProperty("maxItems", out var max) && length > max.GetInt32()) return $"{path} has an invalid number of items.";
            if (schema.TryGetProperty("items", out var child))
            { int i = 0; foreach (var item in value.EnumerateArray()) { var error = Validate(item, child, $"{path}[{i++}]"); if (error is not null) return error; } }
        }
        if (type == "string")
        {
            var text = value.GetString()!;
            if (string.IsNullOrWhiteSpace(text)) return $"{path} must not be blank.";
            if (text.Any(char.IsControl)) return $"{path} must not contain control characters.";
            if (schema.TryGetProperty("minLength", out var min) && text.Length < min.GetInt32() ||
                schema.TryGetProperty("maxLength", out var max) && text.Length > max.GetInt32()) return $"{path} has an invalid length.";
        }
        if (type is "number" or "integer")
        {
            var n = value.GetDouble();
            if (schema.TryGetProperty("minimum", out var min) && n < min.GetDouble() ||
                schema.TryGetProperty("maximum", out var max) && n > max.GetDouble()) return $"{path} is outside its allowed range.";
        }
        return null;
    }
}
