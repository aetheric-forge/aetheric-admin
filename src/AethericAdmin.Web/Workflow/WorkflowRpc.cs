using System.Text.Json;
using Institutional.Transport.V1;
using Grpc.Core;

namespace AethericAdmin.Web.Workflow;

public sealed class WorkflowRpc(IConfiguration config) : InstitutionalWorkflow.InstitutionalWorkflowBase
{
    static readonly JsonSerializerOptions CommandFormat = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    public override Task<Reply> Discover(Request request, ServerCallContext context) =>
        Run(request, context, (service, _) => service.Discover());

    public override Task<Reply> Query(Request request, ServerCallContext context) =>
        Run(request, context, (service, _) => service.Query(request.Capability));

    public override Task<Reply> Execute(Request request, ServerCallContext context) =>
        Run(request, context, (service, correlation) =>
        {
            var user = context.GetHttpContext().User;
            var sub = user.FindFirst("sub") ?? throw new UnauthorizedAccessException();
            var command = JsonSerializer.Deserialize<Command>(request.CommandJson, CommandFormat)
                ?? throw new ArgumentException();
            return service.Execute(request.Capability, command, sub.Issuer, sub.Value,
                user.FindFirst("azp")?.Value, correlation);
        }, true);

    async Task<Reply> Run(Request request, ServerCallContext context,
        Func<InstitutionalCapabilities, Guid, object> invoke, bool write = false)
    {
        try
        {
            if (!Guid.TryParseExact(request.Correlation, "D", out var correlation) || correlation == Guid.Empty)
                throw new ArgumentException();
            return await Endpoints.WithWorkflow(context.GetHttpContext(), config, (state, actor, council) =>
            {
                var result = invoke(new(state, actor, council, request.Institution), correlation);
                return new Reply { Correlation = request.Correlation, ResultJson = JsonSerializer.Serialize(result, Endpoints.Format) };
            }, write);
        }
        catch (UnauthorizedAccessException) { throw new RpcException(new(StatusCode.PermissionDenied, "Denied")); }
        catch (InvalidOperationException) { throw new RpcException(new(StatusCode.FailedPrecondition, "Refresh workflow")); }
        catch (Endpoints.StorageUnavailable) { throw new RpcException(new(StatusCode.Unavailable, "Unavailable")); }
        catch (Exception e) when (e is ArgumentException or JsonException or FormatException or OverflowException)
        { throw new RpcException(new(StatusCode.InvalidArgument, "Invalid input")); }
    }
}
