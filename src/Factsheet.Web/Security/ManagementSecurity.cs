using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Factsheet.Web.Companies;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;

namespace Factsheet.Web.Security;

internal static class ManagementSecurity
{
    private const string LoginRatePolicy = "management-login";

    public static void AddManagementSecurity(this WebApplicationBuilder builder)
    {
        var options = builder.Configuration.GetSection(ManagementAuthOptions.SectionName).Get<ManagementAuthOptions>() ?? new();
        var allowLoopbackHttp = builder.Environment.IsDevelopment() && options.AllowInsecureLoopback;
        var canonicalOrigin = ParseOrigin(options.Origin);
        builder.Services.AddSingleton(new ManagementAccounts(options));
        builder.Services.AddSingleton(new ManagementTransport(allowLoopbackHttp, canonicalOrigin));
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddAuthentication(ManagementAccounts.Scheme).AddCookie(ManagementAccounts.Scheme, cookie =>
        {
            cookie.Cookie.Name = allowLoopbackHttp ? "factsheet-management-dev" : "__Host-factsheet-management";
            cookie.Cookie.HttpOnly = true;
            cookie.Cookie.Path = "/";
            cookie.Cookie.SameSite = SameSiteMode.Strict;
            cookie.Cookie.SecurePolicy = allowLoopbackHttp ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
            cookie.ExpireTimeSpan = TimeSpan.FromHours(8);
            cookie.SlidingExpiration = false;
        });
        builder.Services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.AddFixedWindowLimiter(LoginRatePolicy, window =>
            {
                window.PermitLimit = 30;
                window.Window = TimeSpan.FromMinutes(1);
                window.QueueLimit = 0;
                window.AutoReplenishment = true;
            });
        });
    }

    public static void UseManagementSecurity(this WebApplication app)
    {
        app.UseRouting();
        app.UseAuthentication();
        app.UseMiddleware<ManagementAccessMiddleware>();
        app.UseRateLimiter();
    }

    public static void MapManagementSessions(this WebApplication app)
    {
        var sessions = app.MapGroup("/api/auth");
        sessions.MapPost("/login", async (HttpContext context, ManagementAccounts accounts, CancellationToken cancellationToken) =>
        {
            if (!accounts.HasAccounts)
                return Results.Json(new { message = "No management accounts are configured on the server." }, statusCode: StatusCodes.Status503ServiceUnavailable);

            var limit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = 4096;
            if (!context.Request.HasJsonContentType())
                return Results.BadRequest(new { message = "Sign-in requires a JSON request." });

            LoginInput? input;
            try
            {
                input = await context.Request.ReadFromJsonAsync<LoginInput>(cancellationToken);
            }
            catch (System.Text.Json.JsonException)
            {
                return Results.BadRequest(new { message = "Sign-in requires a valid username and password." });
            }

            var account = accounts.Authenticate(input?.UserName, input?.Password);
            if (account is null)
                return Results.Json(new { message = "Invalid username or password." }, statusCode: StatusCodes.Status401Unauthorized);

            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, account.UserName)], ManagementAccounts.Scheme);
            await context.SignInAsync(ManagementAccounts.Scheme, new ClaimsPrincipal(identity));
            return Session(account);
        }).AllowAnonymous().RequireRateLimiting(LoginRatePolicy);

        sessions.MapGet("/session", (HttpContext context, ManagementAccounts accounts) =>
            Session(accounts.Find(context.User)!)).WithMetadata(ManagementAccess.SignedIn);

        sessions.MapPost("/logout", async (HttpContext context) =>
        {
            await context.SignOutAsync(ManagementAccounts.Scheme);
            return Results.NoContent();
        }).WithMetadata(ManagementAccess.SignedIn);
    }

    private static IResult Session(ManagementAccount account) => Results.Ok(new { account.UserName, account.IsAdmin });

    private static string? ParseOrigin(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.AbsolutePath != "/")
            throw new InvalidOperationException("ManagementAuth:Origin must be an exact HTTPS origin without a path.");

        return uri.GetLeftPart(UriPartial.Authority);
    }

    private sealed record LoginInput(string? UserName, string? Password);
}

internal sealed class ManagementAccess
{
    public static readonly ManagementAccess SignedIn = new();
    public static readonly ManagementAccess AdminOnly = new();
    public static readonly ManagementAccess Page = new();
    private ManagementAccess() { }
}

internal sealed record ManagementTransport(bool AllowLoopbackHttp, string? Origin)
{
    public bool AllowsRequest(HttpContext context)
    {
        if (Origin is not null)
        {
            return Uri.TryCreate($"https://{context.Request.Host}", UriKind.Absolute, out var forwardedOrigin) &&
                string.Equals(forwardedOrigin.GetLeftPart(UriPartial.Authority), Origin, StringComparison.OrdinalIgnoreCase);
        }
        if (context.Request.IsHttps) return true;
        if (!AllowLoopbackHttp || context.Connection.RemoteIpAddress is not { } address) return false;

        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var host = context.Request.Host.Host.Trim('[', ']');
        return IPAddress.IsLoopback(address) && (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            (IPAddress.TryParse(host, out var hostAddress) && IPAddress.IsLoopback(hostAddress)));
    }

    public bool IsSameOriginMutation(HttpRequest request)
    {
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method))
            return true;

        if (request.Headers.TryGetValue("Sec-Fetch-Site", out var site) && site != "same-origin")
            return false;

        if (!request.Headers.TryGetValue("Origin", out var supplied)) return true;
        var expected = Origin;
        if (expected is null && Uri.TryCreate($"{request.Scheme}://{request.Host}", UriKind.Absolute, out var requestOrigin))
            expected = requestOrigin.GetLeftPart(UriPartial.Authority);
        return supplied.Count == 1 && expected is not null && string.Equals(supplied[0], expected, StringComparison.OrdinalIgnoreCase);
    }
}

internal sealed class ManagementAccessMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, ManagementAccounts accounts, ManagementTransport transport)
    {
        var request = context.Request;
        var endpoint = context.GetEndpoint();
        var access = endpoint?.Metadata.GetMetadata<ManagementAccess>();
        var isPage = ReferenceEquals(access, ManagementAccess.Page);
        var isApi = request.Path.StartsWithSegments("/api");
        var isPreview = request.Path.StartsWithSegments("/preview");
        if (!isPage && !isApi && !isPreview)
        {
            await next(context);
            return;
        }

        context.Response.Headers.CacheControl = "no-store";
        if (isPage) context.Response.Headers["X-Frame-Options"] = "DENY";
        if (!transport.AllowsRequest(context) || !transport.IsSameOriginMutation(request))
        {
            await RejectAsync(context, StatusCodes.Status403Forbidden, "Management requests require a secure, same-origin connection.");
            return;
        }

        if (endpoint?.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is not null)
        {
            await next(context);
            return;
        }

        var account = accounts.Find(context.User);
        if (account is null)
        {
            if (isPage)
            {
                var returnUrl = $"{request.PathBase}{request.Path}{request.QueryString}";
                context.Response.Redirect(QueryHelpers.AddQueryString($"{request.PathBase}/login", "returnUrl", returnUrl));
                return;
            }

            await RejectAsync(context, StatusCodes.Status401Unauthorized, "Sign in to access the management workspace.");
            return;
        }

        if (request.RouteValues.TryGetValue("companyCode", out var routeCode))
        {
            if (!CompanyCode.TryNormalize(routeCode?.ToString(), out var companyCode))
            {
                await RejectAsync(context, StatusCodes.Status400BadRequest, "Invalid CompanyCode.");
                return;
            }

            if (!account.CanAccess(companyCode))
            {
                await RejectAsync(context, StatusCodes.Status403Forbidden, "You do not have access to this company workspace.");
                return;
            }
        }

        var isScoped = request.RouteValues.ContainsKey("companyCode");
        var restrictToAdmins = ReferenceEquals(access, ManagementAccess.AdminOnly) ||
            (!isPage && !isScoped && !ReferenceEquals(access, ManagementAccess.SignedIn));
        if (restrictToAdmins && !account.IsAdmin)
        {
            await RejectAsync(context, StatusCodes.Status403Forbidden, "This action requires a management administrator.");
            return;
        }

        await next(context);
    }

    private static Task RejectAsync(HttpContext context, int statusCode, string message)
    {
        context.Response.StatusCode = statusCode;
        return context.Response.WriteAsJsonAsync(new { message }, context.RequestAborted);
    }
}
