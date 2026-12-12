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
}
