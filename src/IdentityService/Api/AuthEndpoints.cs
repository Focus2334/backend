using System.Security.Claims;
using IdentityService.Infrastructure;
using IdentityService.Infrastructure.Models;
using IdentityService.Security;
using Microsoft.EntityFrameworkCore;

namespace IdentityService.Api;

/// <summary>
/// Регистрация, аутентификация и выпуск JWT (ТЗ, Сервис 1).
/// </summary>
public static class AuthEndpoints
{
    private const int MinPasswordLength = 8;
    private const int MaxPasswordLength = 128;

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth").WithTags("Auth");

        group.MapPost("/register", RegisterAsync).WithName("Register").RequireRateLimiting("auth");
        group.MapPost("/login", LoginAsync).WithName("Login").RequireRateLimiting("auth");
        group.MapGet("/me", Me).RequireAuthorization().WithName("Me");

        return app;
    }

    private static async Task<IResult> RegisterAsync(
        RegisterRequest request,
        IdentityDbContext db,
        JwtTokenService tokens,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var errors = Validate(request.Email, request.Password);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var email = NormalizeEmail(request.Email);

        if (await db.Users.AnyAsync(u => u.Email == email, ct))
        {
            return EmailConflict();
        }

        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = email,
            PasswordHash = PasswordHasher.Hash(request.Password),
            Role = "User",
            CreatedAt = DateTimeOffset.UtcNow
        };

        db.Users.Add(user);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Гонка двух одновременных регистраций: сработал уникальный IX_Users_Email.
            return EmailConflict();
        }

        var token = tokens.CreateToken(user);

        logger.LogInformation("User {UserId} registered", user.Id);

        return Results.Created("/api/auth/me", ToResponse(user, token));
    }

    private static async Task<IResult> LoginAsync(
        LoginRequest request,
        IdentityDbContext db,
        JwtTokenService tokens,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var email = NormalizeEmail(request.Email ?? string.Empty);

        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);

        if (user is null || !PasswordHasher.Verify(request.Password ?? string.Empty, user.PasswordHash))
        {
            // Не раскрываем, существует ли пользователь.
            return Results.Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Invalid credentials",
                detail: "Email or password is incorrect.");
        }

        var token = tokens.CreateToken(user);

        logger.LogInformation("User {UserId} authenticated", user.Id);

        return Results.Ok(ToResponse(user, token));
    }

    private static IResult Me(ClaimsPrincipal principal) =>
        Results.Ok(new
        {
            userId = principal.FindFirstValue("sub"),
            email = principal.FindFirstValue("email"),
            role = principal.FindFirstValue("role")
        });

    private static Dictionary<string, string[]> Validate(string? email, string? password)
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(email) ||
            !new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(email.Trim()) ||
            email.Trim().Length > 320)
        {
            errors["email"] = ["A valid email address is required (max 320 characters)."];
        }

        if (string.IsNullOrEmpty(password) ||
            password.Length < MinPasswordLength ||
            password.Length > MaxPasswordLength)
        {
            errors["password"] =
                [$"Password must be between {MinPasswordLength} and {MaxPasswordLength} characters."];
        }

        return errors;
    }

    private static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    private static IResult EmailConflict() =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Email already registered",
            detail: "A user with this email already exists.");

    private static AuthResponse ToResponse(User user, TokenResult token) =>
        new(token.AccessToken, "Bearer", token.ExpiresAt, user.Id, user.Email, user.Role);
}
