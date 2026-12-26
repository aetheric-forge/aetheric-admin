using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using AethericAdmin.Web.Grants;
using AethericForge.Runtime.Institutions.Campus.Participation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using WorldForge.GrantManagement;
using WorldForge.Web.Persistence;
using Xunit;

public sealed class GrantDeskTests
{
    [Theory]
    [InlineData("/other/forge-admins", false)]
    [InlineData("forge-admin", false)]
    [InlineData("/forge-admins", true)]
    public void OnlyRootGroupGetsSessionStamp(string group, bool allowed)
    {
        var properties = new AuthenticationProperties();
        GrantEndpoints.StampSession(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("groups", group), new Claim("roles", "forge-admins")], "oidc")), properties, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(allowed, properties.Items.Count == 1);
    }

    sealed class MongoFact : FactAttribute
    {
        public MongoFact()
        {
            if (Environment.GetEnvironmentVariable("ADMIN_GRANTS_TEST_MONGO") != "1")
                Skip = "Requires disposable MongoDB on loopback port 37029.";
        }
    }

    [MongoFact]
    public async Task AdminChecksGroupCsrfAndLiveTargetAndWritesForgeCompatibleAudit()
    {
        using var mongo = new MongoClient("mongodb://127.0.0.1:37029/?directConnection=true");
        var db = mongo.GetDatabase("grantdesk_" + Guid.NewGuid().ToString("N"));
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var journal = Path.Combine(dir.FullName, "journal.json");
            var principal = Guid.NewGuid();
            var target = Guid.NewGuid();
            var world = Guid.NewGuid().ToString("N");
            var id = Guid.NewGuid().ToString("N");
            await db.GetCollection<BsonDocument>("worlds").InsertOneAsync(new() { ["_id"] = world, ["Name"] = "Istren" });
            Change[] changes = [new RegisterPrincipal(principal, PrincipalKind.Human),
                new Admit(target, principal, "world-forge", "Reader One", "", null, null)];
            await File.WriteAllBytesAsync(journal, JsonSerializer.SerializeToUtf8Bytes(new Journal(1,
                changes.Select(c => new Entry("test", DateTimeOffset.UtcNow, c)).ToArray()), Journal.Format));
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddRazorComponents();
            builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
            builder.Services.AddAuthentication("Cookies").AddCookie("Cookies");
            builder.Services.AddAuthorization();
            builder.Services.AddSingleton(new GrantDesk(db, journal, TimeProvider.System));
            await using var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseAntiforgery();
            app.MapGrantDesk();
            app.MapGet("/fixture/{kind}", async (HttpContext http, string kind) =>
            {
                var user = new ClaimsPrincipal(new ClaimsIdentity([
                    new Claim("sub", "operator", ClaimValueTypes.String, "https://issuer"),
                    new Claim("groups", kind == "user" ? "/other/forge-admins" : "/forge-admins")
                ], "Cookies"));
                var props = new AuthenticationProperties();
                GrantEndpoints.StampSession(user, props, DateTime.UtcNow.AddMinutes(kind == "expired" ? -1 : 5));
                await http.SignInAsync("Cookies", user, props);
            });
            await app.StartAsync();
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
                { BaseAddress = new Uri(app.Urls.Single()) };
            const string route = GrantEndpoints.Route;
            await client.GetAsync("/fixture/user");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(route)).StatusCode);
            await client.GetAsync("/fixture/expired");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(route, null)).StatusCode);
            await client.GetAsync("/fixture/root");
            var html = await client.GetStringAsync(route);
            Assert.Contains("Reader One", html);
            Assert.Contains("Istren", html);
            var token = Regex.Match(html, """name="__RequestVerificationToken" value="([^"]+)" """).Groups[1].Value;
            var form = new Dictionary<string,string> { ["action"]="grant", ["participant"]=target.ToString("N"),
                ["scope"]=world, ["role"]="Reader", ["reason"]="Test approval", ["id"]=id, ["issuer"]="spoof" };
            async Task<HttpStatusCode> Post() => (await client.PostAsync(route, new FormUrlEncodedContent(form))).StatusCode;
            Assert.Equal(HttpStatusCode.BadRequest, await Post());
            form["__RequestVerificationToken"] = token;
            form["participant"] = principal.ToString("N");
            Assert.Equal(HttpStatusCode.Conflict, await Post());
            form["participant"] = target.ToString("N");
            form["role"] = "Creator";
            Assert.Equal(HttpStatusCode.BadRequest, await Post());
            form["role"] = "Reader";
            Assert.Equal(HttpStatusCode.Redirect, await Post());
            form["id"] = Guid.NewGuid().ToString("N");
            Assert.Equal(HttpStatusCode.Redirect, await Post());
            Assert.Equal(1, await db.GetCollection<BsonDocument>("worldGrants").CountDocumentsAsync(new BsonDocument()));
            form["id"] = id;
            var store = new WorldGrantStore(db, TimeProvider.System);
            Assert.True(await store.AllowsAsync(target, "Read", world, default));
            Assert.False(await store.AllowsAsync(target, "Read", null, default));
            File.Delete(journal);
            html = await client.GetStringAsync(route);
            Assert.Contains("operator", html);
            Assert.DoesNotContain("spoof", html);
            form["action"] = "revoke";
            await client.GetAsync("/fixture/user");
            Assert.Equal(HttpStatusCode.Forbidden, await Post());
            await client.GetAsync("/fixture/root");
            Assert.Equal(HttpStatusCode.Redirect, await Post());
            Assert.False(await store.AllowsAsync(target, "Read", world, default));
            Assert.Contains("Revoked", await client.GetStringAsync(route));
        }
        finally { await mongo.DropDatabaseAsync(db.DatabaseNamespace.DatabaseName); dir.Delete(true); }
    }
}
