using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

public record Login(string? Username, string? Password);

public static class Auth
{
    private const string Cookies = CookieAuthenticationDefaults.AuthenticationScheme;

    public static void AddMiniHypervisorAuth(this IServiceCollection services, IUserStore users)
    {
        services.AddAuthentication(Cookies).AddCookie(options =>
        {
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = false;
            // An API should answer with a status code, not redirect to a login page.
            options.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
            options.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
            // A removed or changed account loses its session at once.
            options.Events.OnValidatePrincipal = context =>
            {
                var user = users.Find(context.Principal?.Identity?.Name ?? "");
                if (user is null || !context.Principal!.IsInRole(user.Role)) context.RejectPrincipal();
                return Task.CompletedTask;
            };
        });
        services.AddAuthorizationBuilder().AddPolicy("manage", p => p.RequireRole("admin", "user"));
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
        });
    }

    private static ClaimsPrincipal Principal(string name, string role, string kind) =>
        new(new ClaimsIdentity([new(ClaimTypes.Name, name), new(ClaimTypes.Role, role)], kind));

    // True if another website's page is trying to open our live connection.
    private static bool ForeignSocket(HttpContext context)
    {
        var origin = context.Request.Headers.Origin.ToString();
        return context.Request.Path.StartsWithSegments("/hubs") && origin.Length > 0 &&
            (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Authority != context.Request.Host.Value);
    }

    public static void UseMiniHypervisorAuth(
        this WebApplication app, bool demo, string apiKey, bool publicView)
    {
        var expected = Encoding.UTF8.GetBytes(apiKey);
        app.UseAuthentication();
        app.Use(async (context, next) =>
        {
            var given = Encoding.UTF8.GetBytes(context.Request.Headers["X-Api-Key"].ToString());
            if (demo)
                context.User = Principal("visitor", "admin", "Demo");
            else if (apiKey.Length > 0 && CryptographicOperations.FixedTimeEquals(given, expected))
                context.User = Principal("api-key", "admin", "ApiKey");
            else if (context.User.Identity?.IsAuthenticated == true || context.Request.Path == "/rest/login")
            {
                // Browsers send cookies automatically, so also check the request came from our page.
                var changes = !HttpMethods.IsGet(context.Request.Method) && context.Request.Path.StartsWithSegments("/rest");
                if ((changes && context.Request.Headers["X-Requested-With"] != "dashboard") || ForeignSocket(context))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
            }

            // Without signing in, people may watch the statistics but nothing else.
            var path = context.Request.Path;
            var watching = path.StartsWithSegments("/hubs") ||
                (HttpMethods.IsGet(context.Request.Method) && path.StartsWithSegments("/rest/machines"));
            if (publicView && watching && context.User.Identity?.IsAuthenticated != true)
            {
                if (ForeignSocket(context))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
                context.User = Principal("guest", "guest", "Public");
            }
            await next();
        });
        app.UseRateLimiter();
        app.UseAuthorization();
    }

    public static void MapMiniHypervisorAuth(this WebApplication app, IUserStore users)
    {
        app.MapPost("/rest/login", async (Login login, HttpContext context) =>
        {
            var user = users.Find(login.Username ?? "");
            if (!Passwords.Matches(user, login.Password ?? "")) return Results.Unauthorized();
            await context.SignInAsync(Cookies, Principal(user!.Name, user.Role, Cookies));
            return Results.Ok(new { user.Name, user.Role, user.Quota });
        }).RequireRateLimiting("login");

        app.MapPost("/rest/logout", async (HttpContext context) =>
        {
            await context.SignOutAsync(Cookies);
            return Results.NoContent();
        }).RequireAuthorization();

        app.MapGet("/rest/me", (ClaimsPrincipal principal) =>
        {
            var name = principal.Identity!.Name!;
            return Results.Ok(new
            {
                Name = name,
                Role = principal.FindFirstValue(ClaimTypes.Role),
                Quota = principal.IsLimited() ? users.Find(name)?.Quota : null,
            });
        })
            .RequireAuthorization();
    }
}
