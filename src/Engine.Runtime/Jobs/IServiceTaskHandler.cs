using System.Text.Json.Nodes;

namespace Engine.Runtime.Jobs;

/// <summary>What a handler is told about the service task it does.</summary>
/// <param name="JobId">
/// The same for every attempt of the task: the key with which the handler makes its own effect happen once, since an
/// attempt may run again after a crash or a lost lease.
/// </param>
/// <param name="Variables">A copy of the instance's variables when the attempt began; changing it changes nothing.</param>
/// <param name="Attempt">1 for the first attempt.</param>
public sealed record ServiceTaskContext(
    string TenantId, Guid JobId, Guid InstanceId, string ElementId, string HandlerType, JsonObject Variables, int Attempt);

/// <summary>Does the work of the service tasks of one type (<c>ext:type</c>), outside any transaction.</summary>
/// <remarks>
/// An exception, a timeout or a result the instance cannot take is a failed attempt: the task is tried again later,
/// and after its last retry it becomes an incident.
/// <para>
/// The exception's type and message are stored as the failure: they become the message of the incident and of the history
/// event, are kept as long as the history is, and the API shows them to callers with the <c>engine-admin</c> role
/// (incidents) and <c>engine-admin</c> or <c>engine-service</c> (history). A handler therefore puts no secret and no
/// system detail the tenant should not see in an exception message.
/// </para>
/// </remarks>
public interface IServiceTaskHandler
{
    /// <returns>Variables to merge into the instance's (top-level members replace), or <c>null</c> for none.</returns>
    Task<JsonObject?> HandleAsync(ServiceTaskContext context, CancellationToken ct);
}
