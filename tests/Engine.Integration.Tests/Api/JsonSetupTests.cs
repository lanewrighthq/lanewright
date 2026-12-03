using System.Text.Json;
using Engine.Api.Http;
using Engine.Integration.Tests.Api.Infrastructure;
using Microsoft.AspNetCore.Http.Json;

namespace Engine.Integration.Tests.Api;

public class JsonSetupTests
{
    private sealed record Item(int Known);

    private sealed record Holder(JsonElement V);

    private sealed record Status(Kind Kind);

    private enum Kind
    {
        Active,
        Completed,
    }

    private static JsonSerializerOptions Options()
    {
        var options = new JsonOptions();
        JsonSetup.Configure(options);
        return options.SerializerOptions;
    }

    [Fact]
    public void Unknown_members_are_refused() =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Item>("""{"known":1,"instanceId":"x"}""", Options()));

    [Fact]
    public void Known_members_are_read_in_camel_case() =>
        Assert.Equal(new Item(7), JsonSerializer.Deserialize<Item>("""{"known":7}""", Options()));

    [Fact]
    public void Nesting_beyond_the_limit_is_refused()
    {
        // The core accepts 32 levels of variables; the body adds two (the request and its "variables" member).
        var options = Options();

        Assert.Equal(34, options.MaxDepth);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<JsonElement>(JsonSamples.Nested(35), options));
        Assert.Equal(JsonValueKind.Object, JsonSerializer.Deserialize<JsonElement>(JsonSamples.Nested(34), options).ValueKind);
    }

    [Fact]
    public void Duplicate_members_are_refused_also_inside_a_JsonElement()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Holder>("""{"v":{"a":1,"a":2}}""", Options()));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Item>("""{"known":1,"known":2}""", Options()));
    }

    [Fact]
    public void Enums_are_written_and_read_as_names()
    {
        var options = Options();

        Assert.Equal("""{"kind":"Completed"}""", JsonSerializer.Serialize(new Status(Kind.Completed), options));
        Assert.Equal(new Status(Kind.Active), JsonSerializer.Deserialize<Status>("""{"kind":"Active"}""", options));
    }
}
