using System.Security.Claims;
using System.Text.Json;
using AethericForge.Runtime.Institutions.Campus.Participation;
using Forge.Primitives.MongoDb;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.HttpResults;
using MongoDB.Driver;
using WorldForge.GrantManagement;
using WorldForge.Web.Domain;

namespace AethericAdmin.Web.Grants;

public static class GrantEndpoints
{
    public const string Route = "/grants/world-forge";
    private const string Stamp = "world-forge.root-expiry";

    public static void StampSession(ClaimsPrincipal? user, AuthenticationProperties properties, DateTime expires)
    {
        properties.Items.Remove(Stamp);
        if (user?.Identities.ToArray() is [{ IsAuthenticated: true } identity] &&
            identity.HasClaim("groups", "/forge-admins"))
            properties.Items[Stamp] = expires.ToUniversalTime().Ticks.ToString();
    }

    public static void AddGrantDesk(this IServiceCollection services, IConfiguration config)
    {
        services.AddKeyedSingleton<MongoOptions>("WorldForgeGrants", (_, _) =>
        {
            var path = config["WorldForgeGrants:ConnectionFile"];
            if (path == null || !Path.IsPathFullyQualified(path)) throw new InvalidDataException();
            var options = JsonSerializer.Deserialize<MongoOptions>(File.ReadAllBytes(path));
            if (options == null || string.IsNullOrWhiteSpace(options.Username) ||
                string.IsNullOrWhiteSpace(options.Password) || string.IsNullOrWhiteSpace(options.Host) ||
                string.IsNullOrWhiteSpace(options.DatabaseName)) throw new InvalidDataException();
            return options;
        });
        services.AddKeyedSingleton<IMongoClient>("WorldForgeGrants", (sp, _) =>
        {
            var options = sp.GetRequiredKeyedService<MongoOptions>("WorldForgeGrants");
            var settings = MongoClientSettings.FromConnectionString(options.ToConnectionString());
            settings.ServerSelectionTimeout = TimeSpan.FromSeconds(5);
            return new MongoClient(settings);
        });
        services.AddSingleton(sp =>
        {
            var client = sp.GetRequiredKeyedService<IMongoClient>("WorldForgeGrants");
            var options = sp.GetRequiredKeyedService<MongoOptions>("WorldForgeGrants");
            return new GrantDesk(client.GetDatabase(options.DatabaseName), config["Workflow:Journal"], TimeProvider.System);
        });
    }

    public static void MapGrantDesk(this WebApplication app) =>
        app.MapMethods(Route, ["GET", "POST"], Handle)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.SkipStatusCodePagesAttribute())
            .RequireAuthorization();

    private static async Task<IResult> Handle(HttpContext http, IAntiforgery csrf)
    {
        http.Response.Headers.CacheControl = "no-store";
        var auth = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        if (auth.Principal?.Identities.ToArray() is not [{ IsAuthenticated: true } identity] ||
            !identity.HasClaim("groups", "/forge-admins") ||
            identity.Claims.Where(c => c.Type is "sub" or ClaimTypes.NameIdentifier).ToArray() is not [var subject] ||
            string.IsNullOrWhiteSpace(subject.Value) || string.IsNullOrWhiteSpace(subject.Issuer))
            return Results.StatusCode(403);

        if (!long.TryParse(auth.Properties?.GetString(Stamp), out var expiry) || expiry <= DateTime.UtcNow.Ticks)
        {
            if (HttpMethods.IsGet(http.Request.Method))
                return Results.Challenge(new AuthenticationProperties { RedirectUri = Route }, ["OpenIdConnect"]);
            return Results.Problem("Administrator session expired. Reopen the grants page.", statusCode: 403);
        }

        var actor = new ExternalIdentity(subject.Issuer, subject.Value);
        var ct = http.RequestAborted;
        var post = HttpMethods.IsPost(http.Request.Method);
        if (post && (!http.Request.HasFormContentType || !await csrf.IsRequestValidAsync(http)))
            return Results.BadRequest("Refresh the page and try again.");
        try
        {
            var desk = http.RequestServices.GetRequiredService<GrantDesk>();
            if (!post)
                return new RazorComponentResult<GrantPage>(new
                {
                    Model = await desk.ReadAsync(ct),
                    Token = csrf.GetAndStoreTokens(http).RequestToken,
                    Notice = http.Request.Query["result"].ToString()
                });
            var form = await http.Request.ReadFormAsync(ct);
            string Field(string key) => form[key].Count == 1 ? form[key].ToString() : throw new ArgumentException();
            var id = Guid.ParseExact(Field("id"), "N");
            var reason = Field("reason");
            string result;
            if (Field("action") == "revoke")
                result = await desk.RevokeAsync(actor, id, reason, ct) ? "revoked" : "unchanged";
            else if (Field("action") == "grant")
            {
                var role = Field("role");
                if (!Enum.GetNames<WorldRole>().Contains(role)) throw new ArgumentException();
                result = await desk.GrantAsync(actor, id, Guid.ParseExact(Field("participant"), "N"),
                    Enum.Parse<WorldRole>(role), Field("scope"), reason, ct) ? "granted" : "unchanged";
            }
            else return Results.BadRequest();
            return Results.LocalRedirect(Route + "?result=" + result);
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        { return Results.BadRequest("Check the participant, role, scope and reason. Creator requires all worlds."); }
        catch (InvalidOperationException)
        { return Results.Conflict("The target or assignment changed. Refresh before retrying."); }
        catch (Exception e) when (e is MongoException or IOException or InvalidDataException or JsonException
            or TimeoutException or UnauthorizedAccessException)
        { return Results.Problem("World Forge grant storage or the participation journal is unavailable.", statusCode: 503); }
    }
}
