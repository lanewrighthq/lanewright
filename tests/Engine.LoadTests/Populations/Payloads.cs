using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Engine.LoadTests.Processes;
using Engine.LoadTests.Profiles;

namespace Engine.LoadTests.Populations;

/// <summary>The variables an instance starts with.</summary>
internal static class Payloads
{
    // One block of the hash chain; the payload is the chain cut to length.
    private const int BlockBytes = 32;

    // Base64 turns 3 bytes into 4 characters.
    private const int BytesPerFourCharacters = 3;
    private const int CharactersPerThreeBytes = 4;

    /// <summary>
    /// The owner, the group, the route and its timer delay, and the payload; an instance that waits at <c>approve</c> also gets
    /// <c>skipReview</c>, which the mix never sends.
    /// </summary>
    public static JsonObject Variables(InstancePlan plan, LoadProfile profile)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(profile);

        var variables = new JsonObject
        {
            [LoadProcesses.Variables.Owner] = plan.Owner.UserId,
            [LoadProcesses.Variables.Group] = plan.Group,
            [LoadProcesses.Variables.Route] = plan.Route,
            [LoadProcesses.Variables.TimerDelay] = profile.TimerDelay,
            [LoadProcesses.Variables.Payload] = Text(plan.Index, plan.Large ? profile.LargePayloadBytes : profile.PayloadBytes),
        };
        if (plan.AtApprove)
        {
            variables[LoadProcesses.Variables.SkipReview] = true;
        }

        // CONTRACT 9: variables are parsed, not built from .NET values.
        return JsonNode.Parse(variables.ToJsonString())!.AsObject();
    }

    /// <summary>
    /// Text that does not compress and depends only on the seed (J1): a chain of SHA-256 hashes, as URL-safe base64, which needs no
    /// escaping in JSON. A payload of one repeated character would be stored in a tenth of its size and never reach TOAST.
    /// </summary>
    internal static string Text(long seed, int length)
    {
        var needed = (int)Math.Ceiling((double)length * BytesPerFourCharacters / CharactersPerThreeBytes);
        var chain = new byte[(needed + BlockBytes - 1) / BlockBytes * BlockBytes];
        var block = SHA256.HashData(BitConverter.GetBytes(seed));
        for (var offset = 0; offset < chain.Length; offset += BlockBytes)
        {
            block.CopyTo(chain, offset);
            block = SHA256.HashData(block);
        }

        return Base64Url.EncodeToString(chain)[..length];
    }
}
