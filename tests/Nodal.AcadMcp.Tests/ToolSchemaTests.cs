using System.Text.Json;
using Nodal.AcadMcp.Contracts;
using Xunit;

namespace Nodal.AcadMcp.Tests;

/// <summary>
/// A tool's schema is what the client validates before the model ever sees the tool. A member a
/// client rejects does not fail the call: it removes the tool from the list without a word, so
/// these tests check the bytes that go out rather than the behaviour of a call.
/// </summary>
public class ToolSchemaTests
{
    private static JsonElement Json(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    private static bool HasNull(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => true,
        JsonValueKind.Object => value.EnumerateObject().Any(member => HasNull(member.Value)),
        JsonValueKind.Array => value.EnumerateArray().Any(HasNull),
        _ => false,
    };

    [Fact]
    public void A_string_without_a_description_has_no_description_member()
    {
        var schema = JsonSerializer.SerializeToElement(ToolSchema.Text());

        Assert.False(schema.TryGetProperty("description", out _));
        Assert.Equal("string", schema.GetProperty("type").GetString());
        Assert.Equal(1, schema.GetProperty("minLength").GetInt32());
        Assert.Equal(2048, schema.GetProperty("maxLength").GetInt32());
    }

    [Fact]
    public void A_string_with_a_description_carries_it()
    {
        var schema = JsonSerializer.SerializeToElement(ToolSchema.Text("Layer name."));

        Assert.Equal("Layer name.", schema.GetProperty("description").GetString());
        Assert.Equal("string", schema.GetProperty("type").GetString());
    }

    [Fact]
    public void No_builder_writes_a_null_anywhere_in_a_schema()
    {
        // One of everything the tools build schemas from, nested the way the tools nest them.
        var schema = ToolSchema.Object(["expectedDocument"],
            ("expectedDocument", ToolSchema.Text()),
            ("layer", ToolSchema.Text("Layer name.")),
            ("size", ToolSchema.Number(0)),
            ("count", ToolSchema.Integer(1, 10)),
            ("erase", ToolSchema.Flag()),
            ("mode", ToolSchema.Choice("a", "b")),
            ("handles", ToolSchema.Array(ToolSchema.Text(), 1, 100)),
            ("loops", ToolSchema.Array(ToolSchema.Array(ToolSchema.Point(), 3, 256), 0, 64)),
            ("at", ToolSchema.Point()),
            ("scale", ToolSchema.Any()),
            ("custom", ToolSchema.Map()),
            ("note", ToolSchema.Describe(ToolSchema.Any(), "String or number.")));

        Assert.False(HasNull(schema), schema.GetRawText());
    }

    [Fact]
    public void Stripping_nulls_removes_them_at_every_depth_and_keeps_the_rest()
    {
        // What an add-in built before the fix advertised for a tool with one bare string.
        var advertised = Json("""
            {
              "type": "object",
              "required": ["handle"],
              "additionalProperties": false,
              "properties": {
                "handle": { "type": "string", "minLength": 1, "maxLength": 2048, "description": null },
                "names": { "type": "array", "items": { "type": "string", "description": null }, "minItems": 1 },
                "layer": { "type": "string", "description": "Layer name." }
              }
            }
            """);

        var clean = ToolSchema.WithoutNulls(advertised);

        Assert.False(HasNull(clean), clean.GetRawText());
        var properties = clean.GetProperty("properties");
        Assert.Equal(2048, properties.GetProperty("handle").GetProperty("maxLength").GetInt32());
        Assert.Equal("string", properties.GetProperty("names").GetProperty("items").GetProperty("type").GetString());
        Assert.Equal("Layer name.", properties.GetProperty("layer").GetProperty("description").GetString());
        Assert.False(clean.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal("handle", clean.GetProperty("required")[0].GetString());
    }

    [Fact]
    public void Stripping_nulls_leaves_a_clean_schema_as_it_was()
    {
        var schema = ToolSchema.Object(["name"], ("name", ToolSchema.Text()), ("at", ToolSchema.Point()));

        Assert.Equal(schema.GetRawText(), ToolSchema.WithoutNulls(schema).GetRawText());
    }

    [Fact]
    public void A_schema_with_its_nulls_stripped_validates_the_same_calls()
    {
        var advertised = Json("""
            {
              "type": "object", "required": ["handle"], "additionalProperties": false,
              "properties": { "handle": { "type": "string", "minLength": 1, "maxLength": 2048, "description": null } }
            }
            """);
        var clean = ToolSchema.WithoutNulls(advertised);

        Assert.Null(ToolSchema.Validate(Json("""{"handle":"1A2"}"""), clean));
        Assert.NotNull(ToolSchema.Validate(Json("""{"handle":5}"""), clean));
        Assert.NotNull(ToolSchema.Validate(Json("""{}"""), clean));
    }

    // ------------------------------------------------------------------ typed arguments sent as text

    private static readonly JsonElement Typed = ToolSchema.Object(["handles"],
        ("handles", ToolSchema.Array(ToolSchema.Text(), 1, 100)),
        ("at", ToolSchema.Point()),
        ("size", ToolSchema.Number(0)),
        ("count", ToolSchema.Integer(1, 10)),
        ("erase", ToolSchema.Flag()),
        ("layer", ToolSchema.Text()),
        ("scale", ToolSchema.Any()),
        ("custom", ToolSchema.Map()));

    [Fact]
    public void Coercion_rereads_each_string_that_spells_the_type_the_schema_asks_for()
    {
        var sent = Json("""
            {
              "handles": "[\"1A2\",\"1A3\"]",
              "at": ["1", "2.5", 0],
              "size": "12.5",
              "count": "3",
              "erase": "false",
              "custom": "{\"a\":\"b\"}"
            }
            """);
        Assert.NotNull(ToolSchema.Validate(sent, Typed));

        var coerced = ToolSchema.Coerce(sent, Typed);

        Assert.Null(ToolSchema.Validate(coerced, Typed));
        Assert.Equal("1A3", coerced.GetProperty("handles")[1].GetString());
        Assert.Equal(2.5, coerced.GetProperty("at")[1].GetDouble());
        Assert.Equal(12.5, coerced.GetProperty("size").GetDouble());
        Assert.Equal(3, coerced.GetProperty("count").GetInt32());
        Assert.Equal(JsonValueKind.False, coerced.GetProperty("erase").ValueKind);
        Assert.Equal("b", coerced.GetProperty("custom").GetProperty("a").GetString());
    }

    [Fact]
    public void Coercion_leaves_strings_alone_where_a_string_or_anything_is_allowed()
    {
        // A layer named 101, a scale given as "1:48" or as "0.02": all are the caller's text.
        var sent = Json("""{"handles":["1A2"],"layer":"101","scale":"0.02"}""");

        var coerced = ToolSchema.Coerce(sent, Typed);

        Assert.Equal(sent.GetRawText(), coerced.GetRawText());
        Assert.Equal(JsonValueKind.String, coerced.GetProperty("layer").ValueKind);
        Assert.Equal(JsonValueKind.String, coerced.GetProperty("scale").ValueKind);
    }

    [Theory]
    [InlineData("""{"handles":["1A2"],"size":"12 in"}""", "arguments.size must be number.")]
    [InlineData("""{"handles":["1A2"],"count":"2.5"}""", "arguments.count must be integer.")]
    [InlineData("""{"handles":["1A2"],"erase":"no"}""", "arguments.erase must be boolean.")]
    [InlineData("""{"handles":"1A2,1A3"}""", "arguments.handles must be array.")]
    public void Coercion_leaves_text_that_does_not_spell_the_type_to_be_refused(string json, string error)
    {
        var sent = Json(json);

        var coerced = ToolSchema.Coerce(sent, Typed);

        Assert.Equal(sent.GetRawText(), coerced.GetRawText());
        Assert.Equal(error, ToolSchema.Validate(coerced, Typed));
    }

    [Fact]
    public void Coercion_returns_correct_arguments_untouched()
    {
        var sent = Json("""{"handles":["1A2"],"at":[1,2,3],"size":2,"erase":true,"custom":{"a":"b"}}""");

        Assert.Equal(sent.GetRawText(), ToolSchema.Coerce(sent, Typed).GetRawText());
    }
}
