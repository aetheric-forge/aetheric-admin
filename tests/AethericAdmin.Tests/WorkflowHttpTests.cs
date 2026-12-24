using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using AethericAdmin.Web.Workflow;
using AethericForge.Runtime.Institutions.Campus.Participation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

public sealed class WorkflowHttpTests
{
    [Fact]
    public async Task DashboardRequiresCsrfAndRechecksAuthorityOnPost()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var path = Path.Combine(directory.FullName, "participation.json");
            builder.Configuration["Workflow:Directory"] = directory.FullName;
            builder.Configuration["Workflow:Journal"] = path;
            var id = Guid.NewGuid();
            using var key = RSA.Create(2048);
            const string issuer = "https://issuer.example/realms/test";
            var sponsor = Guid.NewGuid();
            var agent = Guid.NewGuid();
            Change[] changes = [new RegisterPrincipal(id,PrincipalKind.Human),
                new BindIdentity(id,new("issuer","subject")),
                new Admit(sponsor,id,"external-relations","Sponsor","",null,null),
                new RegisterPrincipal(agent,PrincipalKind.Agentic),
                new Admit(Guid.NewGuid(),agent,"external-relations","Agent","",sponsor,null),
                new BindIdentity(agent,new(issuer,"synced")),
                new Admit(Guid.NewGuid(),id,"governance","Test","",null,null)];
            await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(new Journal(1,
                changes.Select(c => new Entry("fixture",DateTimeOffset.UtcNow,c)).ToArray()),Journal.Format));
            builder.Services.AddRazorComponents();
            builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
            builder.Configuration["Keycloak:Authority"] = issuer;
            builder.Services.AddAuthentication("fixture").AddCookie("fixture");
            builder.Services.AddWorkflowBearer(builder.Configuration);
            builder.Services.Configure<JwtBearerOptions>("CouncilBearer", options =>
                options.Configuration = new OpenIdConnectConfiguration {
                    Issuer = issuer, SigningKeys = { new RsaSecurityKey(key.ExportParameters(false)) } });
            builder.Services.AddAuthorization();
            await using var app = builder.Build();
            var canCreate = true;
            app.Use(async (ctx, next) =>
            {
                var identity = new ClaimsIdentity("fixture");
                identity.AddClaim(new("sub","subject",ClaimValueTypes.String,"issuer"));
                var roles = new List<string> { "campus:governance:council:read" };
                if (canCreate) roles.Add("campus:governance:council:create");
                identity.AddClaim(new("realm_access", JsonSerializer.Serialize(new { roles }), "JSON", "issuer"));
                ctx.User = new(identity);
                await next();
            });
            app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
            app.MapGet("/not-found", () => "Browser error page");
            app.UseAuthorization();
            app.UseAntiforgery();
            app.MapWorkflow();
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            void Sign(string audience, string subject, bool legacy = false)
            {
                var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
                {
                    Issuer = issuer, Audience = audience, Expires = DateTime.UtcNow.AddMinutes(2),
                    Claims = new Dictionary<string,object> { ["sub"] = subject,
                        ["campus_permission"] = new[] { "campus:federation:interaction:read" },
                        ["realm_access"] = new Dictionary<string, object> { ["roles"] = legacy ? Array.Empty<string>() :
                            new[] { "campus:federation:interaction:read" } } },
                    SigningCredentials = new(new RsaSecurityKey(key),SecurityAlgorithms.RsaSha256)
                });
                client.DefaultRequestHeaders.Authorization = new("Bearer", token);
            }
            const string endpoint = "/api/governance";
            using var challenge = await client.GetAsync(endpoint);
            Assert.Equal(HttpStatusCode.Unauthorized, challenge.StatusCode);
            Assert.Equal("Bearer", Assert.Single(challenge.Headers.WwwAuthenticate).Scheme);
            Assert.Empty(await challenge.Content.ReadAsStringAsync());
            Sign("campus-mcp","synced");
            Assert.Equal(HttpStatusCode.Unauthorized,(await client.GetAsync(endpoint)).StatusCode);
            Sign("campus-governance","unknown");
            Assert.Equal(HttpStatusCode.Forbidden,(await client.GetAsync(endpoint)).StatusCode);
            Sign("campus-governance","synced", legacy: true);
            Assert.Equal(HttpStatusCode.Forbidden,(await client.GetAsync(endpoint)).StatusCode);
            Sign("campus-governance","synced");
            Assert.Equal(HttpStatusCode.OK,(await client.GetAsync(endpoint)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden,(await client.PostAsJsonAsync(endpoint,new Command(0,"propose"))).StatusCode);
            client.DefaultRequestHeaders.Authorization = null;
            var html = await client.GetStringAsync("/governance");
            Assert.Contains("Confirm create", html);
            var token = Regex.Match(html, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
            var form = new Dictionary<string,string> { ["Action"]="create", ["Version"]="0",
                ["Id"]=Guid.Empty.ToString(), ["Title"]="Council <Pilot>", ["Context"]="Description", ["Decision"]="Mandate" };
            Task<HttpResponseMessage> Post() => client.PostAsync("/governance",new FormUrlEncodedContent(form));
            Assert.Equal(HttpStatusCode.BadRequest,(await Post()).StatusCode);
            form["__RequestVerificationToken"] = token;
            canCreate = false;
            Assert.Equal(HttpStatusCode.Forbidden,(await Post()).StatusCode);
            Assert.DoesNotContain("Confirm create",await client.GetStringAsync("/governance"));
            canCreate = true;
            Assert.Contains("Council &lt;Pilot&gt;",await (await Post()).Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.Conflict,(await Post()).StatusCode);
        }
        finally { directory.Delete(true); }
    }
}
