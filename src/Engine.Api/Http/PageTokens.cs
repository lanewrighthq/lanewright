using System.Buffers.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Engine.Api.Http;

/// <summary>
/// The opaque token of a page: the key of the last item of the page before it, as base64url of its JSON. A token holds
/// no more than the query itself would take as a filter, and every query is limited to the caller's tenant, so a forged
/// token can only move within what the caller may read.
/// </summary>
internal static class PageTokens
{
    // A key that lacks a member, or has one this version does not know, is no token of ours. A struct is built by its
    // default constructor and then its members are set, so a missing member would stay zero: every member is required.
    private static readonly JsonSerializerOptions Options = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { RequireEveryMember } },
    };

    public static string Encode<TKey>(TKey key) => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(key, Options));

    /// <returns><c>false</c> if the text is not a token of this key type.</returns>
    public static bool TryDecode<TKey>(string token, out TKey key)
    {
        ArgumentNullException.ThrowIfNull(token);

        try
        {
            key = JsonSerializer.Deserialize<TKey>(Base64Url.DecodeFromChars(token), Options)
                ?? throw new JsonException("The token holds no key.");
            return true;
        }
        catch (Exception failure) when (failure is FormatException or JsonException)
        {
            // What the token said is the client's, so nothing of it is kept: the caller answers a fixed problem.
            key = default!;
            return false;
        }
    }

    private static void RequireEveryMember(JsonTypeInfo type)
    {
        foreach (var property in type.Properties)
        {
            property.IsRequired = true;
        }
    }
}
