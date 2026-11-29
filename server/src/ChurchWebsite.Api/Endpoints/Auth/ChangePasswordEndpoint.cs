using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using ChurchWebsite.Core.Interfaces;
using FastEndpoints;

namespace ChurchWebsite.Api.Endpoints.Auth;

public class ChangePasswordRequest
{
    public string CurrentPassword { get; set; } = string.Empty;
    public string NewPassword { get; set; } = string.Empty;
    public string ConfirmNewPassword { get; set; } = string.Empty;
}

public class ChangePasswordResponse
{
    public string Message { get; set; } = string.Empty;
}

public class ChangePasswordEndpoint(IAuthService authService) : Endpoint<ChangePasswordRequest, ChangePasswordResponse>
{
    public const int MinimumPasswordLength = 8;

    public override void Configure()
    {
        Post("/api/auth/change-password");
        Roles("Admin");
    }

    public override async Task HandleAsync(ChangePasswordRequest req, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(req.CurrentPassword))
        {
            ThrowError("Current password is required", nameof(req.CurrentPassword));
            return;
        }

        if (string.IsNullOrEmpty(req.NewPassword) || req.NewPassword.Length < MinimumPasswordLength)
        {
            ThrowError($"New password must be at least {MinimumPasswordLength} characters", nameof(req.NewPassword));
            return;
        }

        if (req.NewPassword != req.ConfirmNewPassword)
        {
            ThrowError("New passwords do not match", nameof(req.ConfirmNewPassword));
            return;
        }

        if (req.NewPassword == req.CurrentPassword)
        {
            ThrowError("New password must be different from the current password", nameof(req.NewPassword));
            return;
        }

        // Username comes from the JWT, so users can only change their own password.
        // The "name" claim may or may not be mapped to ClaimTypes.Name by the JWT handler.
        var username = User.FindFirstValue(JwtRegisteredClaimNames.Name)
                       ?? User.FindFirstValue(ClaimTypes.Name);
        if (string.IsNullOrEmpty(username))
        {
            await Send.UnauthorizedAsync(ct);
            return;
        }

        var changed = await authService.ChangePasswordAsync(username, req.CurrentPassword, req.NewPassword);
        if (!changed)
        {
            ThrowError("Current password is incorrect", nameof(req.CurrentPassword));
            return;
        }

        await Send.OkAsync(new ChangePasswordResponse
        {
            Message = "Password changed successfully."
        }, cancellation: ct);
    }
}
