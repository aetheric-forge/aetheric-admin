using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using AethericAdmin.Web.Workflow;
using AethericForge.Runtime.Institutions.Campus.Participation;
using Grpc.Core;
using Grpc.Net.Client;
using Institutional.Transport.V1;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Xunit;

public class WorkflowRpcTests
{
    [Fact]
    public async Task ScopedCallsRecheckAuthorityAndPersistAttributedChanges()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, l => l.Protocols = HttpProtocols.Http2));
            const string issuer = "https://issuer.example/realms/test";
            var principal = Guid.NewGuid();
            var participant = Guid.NewGuid();
            var outsider = Guid.NewGuid();
            var journal = Path.Combine(directory.FullName, "journal");
            Change[] entries = [new RegisterPrincipal(principal, PrincipalKind.Human),
                new BindIdentity(principal, new(issuer, "bound")),
                new Admit(participant, principal, "governance", "Fixture", "", null, null),
                new Admit(Guid.NewGuid(), principal, "external-relations", "Fixture", "", null, null),
                new RegisterPrincipal(outsider, PrincipalKind.Human),
                new BindIdentity(outsider, new(issuer, "outsider"))];
            await File.WriteAllBytesAsync(journal, JsonSerializer.SerializeToUtf8Bytes(new Journal(1,
                entries.Select(e => new Entry("fixture", DateTimeOffset.UtcNow, e)).ToArray()), Journal.Format));
            builder.Configuration["Workflow:Journal"] = journal;
            builder.Configuration["Workflow:Directory"] = directory.FullName;
            builder.Configuration["Keycloak:Authority"] = issuer;
            using var key = RSA.Create(2048);
            builder.Services.AddWorkflowBearer(builder.Configuration);
            builder.Services.AddRazorComponents();
            builder.Services.AddAuthorization();
            builder.Services.Configure<JwtBearerOptions>("CouncilBearer", o => o.Configuration =
                new OpenIdConnectConfiguration { Issuer = issuer, SigningKeys = { new RsaSecurityKey(key.ExportParameters(false)) } });
            await using var app = builder.Build();
            app.MapWorkflow();
            await app.StartAsync();
            using var channel = GrpcChannel.ForAddress(app.Urls.Single());
            var client = new InstitutionalWorkflow.InstitutionalWorkflowClient(channel);
            Metadata Sign(string sub, params string[] roles)
            {
                var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
                {
                    Issuer = issuer, Audience = "campus-governance", Expires = DateTime.UtcNow.AddMinutes(2),
                    Claims = new Dictionary<string, object> { ["sub"] = sub, ["azp"] = "fixture",
                        ["realm_access"] = new Dictionary<string, object> { ["roles"] = roles } },
                    SigningCredentials = new(new RsaSecurityKey(key), SecurityAlgorithms.RsaSha256)
                });
                return new Metadata { { "authorization", "Bearer " + token } };
            }
            const string read = "campus:governance:council:read";
            var grants = Sign("bound", read, "campus:governance:council:create", "campus:federation:interaction:read");
            var request = new Request { Institution = "governance", Correlation = Guid.NewGuid().ToString() };
            static async Task Reject(StatusCode code, AsyncUnaryCall<Reply> call) =>
                Assert.Equal(code, (await Assert.ThrowsAsync<RpcException>(() => call.ResponseAsync)).StatusCode);
            await Reject(StatusCode.Unauthenticated, client.DiscoverAsync(request));
            await Reject(StatusCode.PermissionDenied, client.DiscoverAsync(request, Sign("outsider", read)));
            await Reject(StatusCode.PermissionDenied, client.DiscoverAsync(request, Sign("bound", "forge-admin")));
            var discovery = await client.DiscoverAsync(request, grants);
            Assert.Equal(request.Correlation, discovery.Correlation);
            Assert.Contains("governance.create", discovery.ResultJson);
            Assert.DoesNotContain("federation.", discovery.ResultJson);
            request.Capability = "governance.create";
            request.CommandJson = JsonSerializer.Serialize(new Command(0, "create", Title: "Sandbox",
                Context: "Isolated", Decision: "Test"));
            await Reject(StatusCode.PermissionDenied, client.ExecuteAsync(request, Sign("bound", read)));
            request.Institution = "external-relations";
            await Reject(StatusCode.PermissionDenied, client.ExecuteAsync(request, grants));
            request.Institution = "governance";
            var forged = request.Clone();
            forged.CommandJson = """{"Version":0,"Action":"create","Delegation":"forged"}""";
            await Reject(StatusCode.InvalidArgument, client.ExecuteAsync(forged, grants));
            var result = await client.ExecuteAsync(request, grants);
            Assert.Equal(request.Correlation, result.Correlation);
            await Reject(StatusCode.FailedPrecondition, client.ExecuteAsync(request, grants));
            request.CommandJson = "";
            request.Capability = "governance.councils";
            Assert.Contains("Sandbox", (await client.QueryAsync(request, grants)).ResultJson);
            request.Institution = "external-relations";
            await Reject(StatusCode.PermissionDenied, client.QueryAsync(request, grants));
            request.Capability = "federation.participation";
            Assert.Contains(principal.ToString(), (await client.QueryAsync(request, grants)).ResultJson);
            var state = JsonSerializer.Deserialize<Workflow>(await File.ReadAllBytesAsync(
                directory.GetFiles("*.json").Single().FullName), Endpoints.Format)!;
            var change = Assert.Single(state.History);
            Assert.Equal(principal, change.By);
            Assert.Equal(new Provenance(issuer, "bound", "fixture", participant, "governance",
                "governance.create", Guid.Parse(request.Correlation), null, null), change.Origin);
        }
        finally { directory.Delete(true); }
    }
}
