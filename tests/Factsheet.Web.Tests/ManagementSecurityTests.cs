using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Factsheet.Web.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Factsheet.Web.Tests;

public sealed class ManagementSecurityTests
{
    [Fact]
    [Trait("Category", "Integration")]
    public async Task Management_cookie_only_opens_granted_company_routes()
    {
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var salt = RandomNumberGenerator.GetBytes(16);
        var digest = Rfc2898DeriveBytes.Pbkdf2(password, salt, 600_000, HashAlgorithmName.SHA256, 32);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ManagementAuth:AllowInsecureLoopback"] = "true",
            ["ManagementAuth:Origin"] = "",
            ["ManagementAuth:Accounts:0:UserName"] = "test-editor",
            ["ManagementAuth:Accounts:0:PasswordHash"] = $"v1:{Convert.ToBase64String(salt)}:{Convert.ToBase64String(digest)}",
            ["ManagementAuth:Accounts:0:IsAdmin"] = "false",
            ["ManagementAuth:Accounts:0:CompanyCodes:0"] = "company-a"
        });
        builder.AddManagementSecurity();

        await using var app = builder.Build();
        app.UseManagementSecurity();
        app.MapManagementSessions();
        app.MapGet("/api/designs/{companyCode}", () => Results.Ok());
        app.MapPut("/api/designs/{companyCode}", () => Results.NoContent());
        app.MapGet("/preview/{companyCode}/style.css", () => Results.Ok());
        app.MapDelete("/api/companies/{companyCode}", () => Results.NoContent()).WithMetadata(ManagementAccess.AdminOnly);
        app.MapGet("/embed/{companyCode}/{language}", () => Results.Ok());
        await app.StartAsync();

        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { BaseAddress = new Uri(app.Urls.Single()) };
        using var privateBeforeLogin = await client.GetAsync("/api/designs/company-a");
        using var previewBeforeLogin = await client.GetAsync("/preview/company-a/style.css");
        using var publicBeforeLogin = await client.GetAsync("/embed/company-b/en");
        Assert.Equal(HttpStatusCode.Unauthorized, privateBeforeLogin.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, previewBeforeLogin.StatusCode);
        Assert.Equal(HttpStatusCode.OK, publicBeforeLogin.StatusCode);

        using var login = await client.PostAsJsonAsync("/api/auth/login", new { userName = "test-editor", password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie = Assert.Single(login.Headers.GetValues("Set-Cookie"));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);

        using var ownDesign = await client.GetAsync("/api/designs/company-a");
        using var otherDesign = await client.GetAsync("/api/designs/company-b");
        using var ownPreview = await client.GetAsync("/preview/COMPANY-A/style.css");
        using var otherPreview = await client.GetAsync("/preview/COMPANY-B/style.css");
        using var ownDelete = await client.DeleteAsync("/api/companies/company-a");
        Assert.Equal(HttpStatusCode.OK, ownDesign.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherDesign.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ownPreview.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherPreview.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, ownDelete.StatusCode);

        using var crossOrigin = new HttpRequestMessage(HttpMethod.Put, "/api/designs/company-a");
        crossOrigin.Headers.Add("Origin", "https://other.example");
        using var rejected = await client.SendAsync(crossOrigin);
        Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);

        using var logout = await client.PostAsync("/api/auth/logout", null);
        using var privateAfterLogout = await client.GetAsync("/api/designs/company-a");
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, privateAfterLogout.StatusCode);
    }
}
