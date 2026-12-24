using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Aetheric.Provisioning.Persistence;
using AethericForge.Runtime.Institutions.Campus.Participation;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AethericAdmin.Web.Workflow;

public static class Endpoints
{
    public static readonly JsonSerializerOptions Format = new()
    {
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    public static void AddWorkflowBearer(this IServiceCollection services, IConfiguration config)
    {
        services.AddAuthentication().AddJwtBearer("CouncilBearer", options =>
        {
            var authority = config["Keycloak:Authority"] ?? "";
            options.Authority = authority.Contains("/realms/", StringComparison.Ordinal)
                ? authority : $"{authority}/realms/{config["Keycloak:Realm"]}";
            options.Audience = "campus-governance";
            options.TokenValidationParameters.ClockSkew = TimeSpan.Zero;
            options.MapInboundClaims = false;
            options.TokenValidationParameters.ValidTypes = ["JWT", "at+jwt"];
        });
    }

    public static void MapWorkflow(this WebApplication app)
    {
        app.MapMethods("/governance", ["GET","POST"], Handle)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.SkipStatusCodePagesAttribute())
            .RequireAuthorization();
        app.MapMethods("/api/governance", ["GET","POST"], Handle)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.SkipStatusCodePagesAttribute())
            .RequireAuthorization(policy => policy.AddAuthenticationSchemes("CouncilBearer").RequireAuthenticatedUser());
    }

    static async Task<IResult> Handle(HttpContext http, IConfiguration config, IAntiforgery csrf)
    {
        http.Response.Headers.CacheControl = "no-store";
        var ct = http.RequestAborted;
        var api = http.Request.Path.StartsWithSegments("/api");
        var post = HttpMethods.IsPost(http.Request.Method);
        var options = config.GetSection("Workflow");
        if (options["Journal"] is not { Length: > 0 } journal ||
            options["Directory"] is not { Length: > 0 } directory)
            return Results.Problem("Campus workflow storage is not configured.", statusCode: 503);
        Guid.TryParse(options["Council"], out var responsible);
        try
        {
            Command? command = null;
            if (post && api)
                command = await http.Request.ReadFromJsonAsync<Command>(cancellationToken: ct);
            else if (post)
            {
                if (!await csrf.IsRequestValidAsync(http)) return Results.BadRequest();
                var f = await http.Request.ReadFormAsync(ct);
                Guid.TryParse(f["Principal"], out var principal);
                command = new(long.Parse(f["Version"].ToString()), f["Action"].ToString(),
                    Guid.Parse(f["Id"].ToString()), principal, f["Title"].ToString(),
                    f["Context"].ToString(), f["Decision"].ToString(), f["Consequences"].ToString(),
                    f["Reason"].ToString());
            }
            if (post && (command == null || string.IsNullOrWhiteSpace(command.Action))) return Results.BadRequest();

            var files = new FileStorage(directory);
            var path = files.PathFor("institutional-workflow-v1", ".json");
            await using var guard = await FileStorage.LockAsync(path + ".lock", ct);
            var register = ParticipationRegister.Replay((await Journal.ReadAsync(journal, ct)).Entries);
            var subjects = http.User.Claims.Where(c => c.Type is "sub" or ClaimTypes.NameIdentifier).ToArray();
            if (subjects.Length != 1) return Results.StatusCode(403);
            var principalRecord = register.Resolve(new(subjects[0].Issuer, subjects[0].Value));
            if (principalRecord == null) return Results.StatusCode(403);
            var actor = new Actor(principalRecord.Id, http.User.FindAll("campus_permission").Select(c => c.Value).ToArray(),
                register, options["Governance"] ?? "governance", options["Federation"] ?? "external-relations");
            var state = File.Exists(path)
                ? JsonSerializer.Deserialize<Workflow>(await File.ReadAllBytesAsync(path, ct), Format)
                    ?? throw new InvalidDataException()
                : new Workflow();
            if (command != null)
            {
                state.Execute(actor, responsible, command, DateTimeOffset.UtcNow);
                await FileStorage.WriteAsync(path, JsonSerializer.SerializeToUtf8Bytes(state, Format), ct);
                if (!api) return Results.Redirect("/governance");
            }
            var view = state.View(actor, responsible);
            if (api) return Results.Json(view, Format);
            return new RazorComponentResult<Desk>(new { Model = view, Token = csrf.GetAndStoreTokens(http).RequestToken });
        }
        catch (UnauthorizedAccessException) { return Results.StatusCode(403); }
        catch (InvalidOperationException) { return Results.Conflict("Check membership, ballot and version. Refresh before retrying."); }
        catch (Exception e) when (e is ArgumentException or FormatException or OverflowException or JsonException)
        { return Results.BadRequest("Check the supplied fields and version."); }
    }
}
