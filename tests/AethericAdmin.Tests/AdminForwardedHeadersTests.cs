using System.Net;
using AethericAdmin.Web.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AethericAdmin.Tests;

public sealed class AdminForwardedHeadersTests
{
    [Theory]
    [InlineData("127.0.0.1", "https", "https", "203.0.113.10")]
    [InlineData("::1", "https", "https", "203.0.113.10")]
    [InlineData("192.0.2.42", "https", "http", "192.0.2.42")]
    [InlineData("127.0.0.1", "http", "http", "203.0.113.10")]
    public async Task Forwarded_scheme_and_client_address_are_only_accepted_from_loopback(
        string peer, string forwardedScheme, string expectedScheme, string expectedClient)
    {
        using var services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var app = new ApplicationBuilder(services);
        app.UseAdminForwardedHeaders();
        app.Run(context =>
        {
            Assert.Equal(expectedScheme, context.Request.Scheme);
            Assert.Equal(IPAddress.Parse(expectedClient), context.Connection.RemoteIpAddress);
            return Task.CompletedTask;
        });

        var request = new DefaultHttpContext { RequestServices = services };
        request.Connection.RemoteIpAddress = IPAddress.Parse(peer);
        request.Request.Scheme = "http";
        request.Request.Host = new HostString("admin.example.org");
        request.Request.Headers["X-Forwarded-Proto"] = forwardedScheme;
        request.Request.Headers["X-Forwarded-For"] = "203.0.113.10";

        await app.Build()(request);
    }
}
