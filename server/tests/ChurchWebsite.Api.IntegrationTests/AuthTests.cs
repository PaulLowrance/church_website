using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using ChurchWebsite.Api.IntegrationTests.TestInfrastructure;
using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace ChurchWebsite.Api.IntegrationTests;

/// <summary>
/// Auth contract tests. The UI (LoginView, auth store, Axios interceptors) depends on:
/// POST /api/auth/login returning { token, username, role }, 401 on bad credentials
/// (the interceptor logs out on ANY 401), and change-password returning
/// { errors } on validation failure.
/// </summary>
public class AuthTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    [Fact]
    public async Task Login_WithSeededAdminCredentials_ReturnsTokenUsernameAndRole()
    {
        var response = await Client.PostAsJsonAsync("/api/auth/login", new
        {
            username = TestDb.AdminUsername,
            password = TestDb.AdminPassword,
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await ReadJsonObjectAsync(response);
        json["token"]!.GetValue<string>().Should().NotBeNullOrWhiteSpace();
        json["username"]!.GetValue<string>().Should().Be("admin");
        json["role"]!.GetValue<string>().Should().Be("Admin");
    }

    [Fact]
    public async Task Login_WithWrongPassword_Returns401()
    {
        var response = await Client.PostAsJsonAsync("/api/auth/login", new
        {
            username = TestDb.AdminUsername,
            password = "wrong-password",
        });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Login_WithUnknownUsername_Returns401()
    {
        var response = await Client.PostAsJsonAsync("/api/auth/login", new
        {
            username = "nobody",
            password = "doesntmatter",
        });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Login_TokenGrantsAccessToAdminEndpoints()
    {
        var response = await GetAsync("/api/admin/dashboard", AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await ReadJsonObjectAsync(response);
        json["message"]!.GetValue<string>().Should().Be("Welcome to the admin dashboard!");
    }

    [Fact]
    public async Task AdminEndpoint_WithoutToken_Returns401()
    {
        var response = await GetAsync("/api/admin/dashboard");

        // 401 (not 403) matters: the Axios interceptor treats 401 as "session expired".
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AdminEndpoint_WithTokenSignedByWrongKey_Returns401()
    {
        var forgedToken = CreateTokenSignedWithKey("SomeOtherSigningKeyThatIsLongEnough123!");

        var response = await GetAsync("/api/admin/dashboard", forgedToken);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AdminEndpoint_WithExpiredToken_Returns401()
    {
        var expiredToken = CreateTokenSignedWithKey(
            ChurchWebsiteApiFactory.TestJwtKey,
            notBefore: DateTime.UtcNow.AddHours(-2),
            expires: DateTime.UtcNow.AddHours(-1));

        var response = await GetAsync("/api/admin/dashboard", expiredToken);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ChangePassword_WithoutToken_Returns401()
    {
        var response = await PostJsonAsync("/api/auth/change-password", new
        {
            currentPassword = TestDb.AdminPassword,
            newPassword = "brandnewpass1",
            confirmNewPassword = "brandnewpass1",
        });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ChangePassword_WithWrongCurrentPassword_Returns400WithErrors()
    {
        var response = await PostJsonAsync("/api/auth/change-password", new
        {
            currentPassword = "not-the-real-password",
            newPassword = "brandnewpass1",
            confirmNewPassword = "brandnewpass1",
        }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var messages = await ReadErrorMessagesAsync(response);
        messages.Should().Contain(m => m.Contains("Current password is incorrect", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ChangePassword_WithTooShortNewPassword_Returns400()
    {
        var response = await PostJsonAsync("/api/auth/change-password", new
        {
            currentPassword = TestDb.AdminPassword,
            newPassword = "short",
            confirmNewPassword = "short",
        }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var messages = await ReadErrorMessagesAsync(response);
        messages.Should().Contain(m => m.Contains("at least 8 characters", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ChangePassword_WithMismatchedConfirmation_Returns400()
    {
        var response = await PostJsonAsync("/api/auth/change-password", new
        {
            currentPassword = TestDb.AdminPassword,
            newPassword = "brandnewpass1",
            confirmNewPassword = "brandnewpass2",
        }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var messages = await ReadErrorMessagesAsync(response);
        messages.Should().Contain(m => m.Contains("do not match", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ChangePassword_SameAsCurrent_Returns400()
    {
        var response = await PostJsonAsync("/api/auth/change-password", new
        {
            currentPassword = TestDb.AdminPassword,
            newPassword = TestDb.AdminPassword,
            confirmNewPassword = TestDb.AdminPassword,
        }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var messages = await ReadErrorMessagesAsync(response);
        messages.Should().Contain(m => m.Contains("different from the current", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ChangePassword_Valid_ChangesPasswordAndReturnsMessage()
    {
        var response = await PostJsonAsync("/api/auth/change-password", new
        {
            currentPassword = TestDb.AdminPassword,
            newPassword = "brandnewpass1",
            confirmNewPassword = "brandnewpass1",
        }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await ReadJsonObjectAsync(response);
        json["message"]!.GetValue<string>().Should().Be("Password changed successfully.");

        // The new password works, the old one no longer does.
        (await Client.PostAsJsonAsync("/api/auth/login", new { username = "admin", password = "brandnewpass1" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await Client.PostAsJsonAsync("/api/auth/login", new { username = "admin", password = TestDb.AdminPassword }))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private static string CreateTokenSignedWithKey(
        string key,
        DateTime? notBefore = null,
        DateTime? expires = null)
    {
        var handler = new JwtSecurityTokenHandler();
        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([new Claim("name", "admin"), new Claim(ClaimTypes.Role, "Admin")]),
            Issuer = "ChurchWebsite",
            Audience = "ChurchWebsiteUsers",
            NotBefore = notBefore ?? DateTime.UtcNow.AddMinutes(-1),
            Expires = expires ?? DateTime.UtcNow.AddHours(1),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)),
                SecurityAlgorithms.HmacSha256Signature),
        };
        return handler.WriteToken(handler.CreateToken(descriptor));
    }
}
