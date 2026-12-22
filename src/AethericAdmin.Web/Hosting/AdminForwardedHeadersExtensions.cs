using Microsoft.AspNetCore.HttpOverrides;

namespace AethericAdmin.Web.Hosting;

public static class AdminForwardedHeadersExtensions
{
    public static IApplicationBuilder UseAdminForwardedHeaders(this IApplicationBuilder app)
    {
        // Nginx terminates TLS and connects from loopback. Process its scheme before
        // HTTPS redirects and OIDC challenges; retain the default loopback proxy trust.
        return app.UseForwardedHeaders(new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
        });
    }
}
