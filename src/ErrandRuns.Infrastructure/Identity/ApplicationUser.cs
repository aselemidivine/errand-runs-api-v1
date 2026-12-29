using Microsoft.AspNetCore.Identity;

namespace ErrandRuns.Infrastructure.Identity;

/// <summary>
/// The single login account for both customers and runners.
/// A role determines which API operations the account can perform.
/// </summary>
public sealed class ApplicationUser : IdentityUser<Guid>
{
    public ApplicationUser(string displayName, string email, string? phoneNumber = null, DateTimeOffset? joinedAt = null)
    {
        Id = Guid.NewGuid();
        DisplayName = displayName.Trim();
        UserName = email.Trim();
        Email = email.Trim();
        PhoneNumber = string.IsNullOrWhiteSpace(phoneNumber) ? null : phoneNumber.Trim();
        JoinedAt = joinedAt ?? DateTimeOffset.UtcNow;
    }

    // EF Core needs a parameterless constructor when materialising an account.
    private ApplicationUser() { DisplayName = string.Empty; }

    public string DisplayName { get; private set; }
    public DateTimeOffset? JoinedAt { get; private set; }
    public bool JoinedAtIsEstimated { get; private set; }
    public string? Bio { get; private set; }
    public byte[]? ProfilePictureData { get; private set; }
    public string? ProfilePictureContentType { get; private set; }
    public DateTimeOffset? ProfilePictureUpdatedAt { get; private set; }
    public bool SmsTwoFactorEnabled { get; private set; }
    public bool IsDisabled { get; private set; }
    public DateTimeOffset? LastDisabledAt { get; private set; }
    public DateTimeOffset? PasswordChangedAt { get; private set; }
    public void SetDisabled(bool disabled, DateTimeOffset now)
    {
        IsDisabled = disabled;
        if (disabled) LastDisabledAt = now;
    }
    public void SetSmsTwoFactor(bool enabled)=>SmsTwoFactorEnabled=enabled;
    public void RecordPasswordChanged(DateTimeOffset now)=>PasswordChangedAt=now;

    public void UpdateProfile(string displayName, string? phoneNumber, string? bio)
    {
        DisplayName = displayName.Trim();
        PhoneNumber = string.IsNullOrWhiteSpace(phoneNumber) ? null : phoneNumber.Trim();
        Bio = string.IsNullOrWhiteSpace(bio) ? null : bio.Trim();
    }

    public void SetProfilePicture(byte[] data, string contentType, DateTimeOffset now)
    {
        if (data.Length is < 8 or > 5 * 1024 * 1024)
            throw new ArgumentException("Profile picture must be between 8 bytes and 5 MB.");
        if (contentType is not ("image/jpeg" or "image/png" or "image/webp"))
            throw new ArgumentException("Profile picture must be JPEG, PNG, or WebP.");
        ProfilePictureData = data;
        ProfilePictureContentType = contentType;
        ProfilePictureUpdatedAt = now;
    }

    public void RemoveProfilePicture()
    {
        ProfilePictureData = null;
        ProfilePictureContentType = null;
        ProfilePictureUpdatedAt = null;
    }
}
