using ErrandRuns.Application;
using ErrandRuns.Domain.Runners;
using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Errands;
using ErrandRuns.Domain.Payments;
using ErrandRuns.Domain.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ErrandRuns.Infrastructure.Identity;

/// <summary>
/// Adapts ASP.NET Core Identity to the application's authentication contracts.
/// Password hashing and credential verification are deliberately delegated to
/// Identity; passwords are never stored or logged by application code.
/// </summary>
public sealed class IdentityAuthenticationService(
    UserManager<ApplicationUser> users,
    RoleManager<IdentityRole<Guid>> roles,
    ErrandRunsDbContext db,
    IPhoneOtpSender otpSender,
    IClock clock) : IAuthenticationService
{
    private static readonly TimeSpan OtpLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(60);
    public Task<AuthenticationResult> RegisterCustomer(RegisterAccount request, CancellationToken ct) =>
        Register(request, "Customer", createRunnerProfile: false, ct);

    public Task<AuthenticationResult> RegisterRunner(RegisterAccount request, CancellationToken ct) =>
        Register(request, "Runner", createRunnerProfile: true, ct);
    public Task<AuthenticationResult> RegisterVendor(RegisterAccount request, CancellationToken ct) =>
        Register(request, "Vendor", createRunnerProfile: false, ct);

    public async Task<AuthenticationResult> ValidateCredentials(Login request, CancellationToken ct)
    {
        var identifier = request.EmailOrPhone ?? request.Email;
        if (string.IsNullOrWhiteSpace(identifier) || string.IsNullOrWhiteSpace(request.Password))
            return AuthenticationResult.Failure("Email or phone and password are required.");

        identifier = identifier.Trim();
        var user = identifier.Contains('@')
            ? await users.FindByEmailAsync(identifier)
            : await users.Users.SingleOrDefaultAsync(value => value.PhoneNumber == identifier, ct);
        if (user is null || user.IsDisabled || !await users.CheckPasswordAsync(user, request.Password))
            return AuthenticationResult.Failure("Email or password is incorrect.");

        return AuthenticationResult.Success(await ToAccount(user, ct));
    }

    public async Task<AuthenticationResult> AuthenticateGoogle(
        VerifiedGoogleIdentity identity, string role, CancellationToken ct)
    {
        role = role?.Trim() ?? string.Empty;
        if (role is not ("Customer" or "Runner" or "Vendor"))
            return AuthenticationResult.Failure("Role must be Customer, Runner, or Vendor.");

        var login = new UserLoginInfo("Google", identity.Subject, "Google");
        var user = await users.FindByLoginAsync(login.LoginProvider, login.ProviderKey);
        if (user is not null)
        {
            if (user.IsDisabled) return AuthenticationResult.Failure("Account is disabled.");
            if (!await users.IsInRoleAsync(user, role))
                return AuthenticationResult.Failure("This Google account is registered with a different ErrandRuns role.");
            return AuthenticationResult.Success(await ToAccount(user, ct));
        }

        user = await users.FindByEmailAsync(identity.Email);
        if (user is not null)
        {
            if (user.IsDisabled) return AuthenticationResult.Failure("Account is disabled.");
            if (!await users.IsInRoleAsync(user, role))
                return AuthenticationResult.Failure("This email is registered with a different ErrandRuns role.");
            var linked = await users.AddLoginAsync(user, login);
            return linked.Succeeded
                ? AuthenticationResult.Success(await ToAccount(user, ct))
                : Failure(linked);
        }

        var roleResult = await EnsureRole(role);
        if (!roleResult.Succeeded) return Failure(roleResult);
        user = new ApplicationUser(identity.DisplayName, identity.Email, joinedAt: clock.UtcNow) { EmailConfirmed = true };
        var created = await users.CreateAsync(user);
        if (!created.Succeeded) return Failure(created);
        var roleAdded = await users.AddToRoleAsync(user, role);
        if (!roleAdded.Succeeded)
        {
            await users.DeleteAsync(user);
            return Failure(roleAdded);
        }
        var loginAdded = await users.AddLoginAsync(user, login);
        if (!loginAdded.Succeeded)
        {
            await users.DeleteAsync(user);
            return Failure(loginAdded);
        }
        if (role == "Runner")
        {
            db.Runners.Add(new RunnerProfile(user.Id));
            await db.SaveChangesAsync(ct);
        }
        return AuthenticationResult.Success(await ToAccount(user, ct)) with { AccountCreated = true };
    }

    public async Task<AuthenticationResult> ChangePassword(Guid userId, ChangePassword request, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null) return AuthenticationResult.Failure("Account was not found.");
        var result = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if(result.Succeeded){user.RecordPasswordChanged(clock.UtcNow);await users.UpdateAsync(user);}
        return result.Succeeded
            ? AuthenticationResult.Success(await ToAccount(user, ct))
            : Failure(result);
    }

    public async Task<AuthenticationResult> UpdateManagedAccount(ApplicationUser user, UpdateAccount? profile,
        bool? isDisabled, CancellationToken ct)
    {
        if (isDisabled is bool disabled && user.IsDisabled != disabled)
        {
            var now = clock.UtcNow;
            user.SetDisabled(disabled, now);
            if (disabled)
            {
                var sessions = await db.AccountSessions.Where(x => x.UserId == user.Id && x.RevokedAt == null).ToListAsync(ct);
                foreach (var session in sessions) session.Revoke(now);
                var challenges = await db.LoginChallenges.Where(x => x.UserId == user.Id && x.UsedAt == null).ToListAsync(ct);
                foreach (var challenge in challenges) challenge.Use(now);
            }
        }

        return profile is null ? await SaveAccount(user, ct) : await UpdateProfile(user, profile, null, ct);
    }

    public async Task DeleteAccount(Guid userId, DeleteAccountRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.CurrentPassword))
            throw new ArgumentException("Current password is required.");
        var user = await users.FindByIdAsync(userId.ToString())
            ?? throw new KeyNotFoundException("Account was not found.");
        if (!await users.CheckPasswordAsync(user, request.CurrentPassword))
            throw new UnauthorizedAccessException("Current password is incorrect.");
        await DeleteAccount(user, ct);
    }

    public async Task DeleteAccount(ApplicationUser user, CancellationToken ct)
    {
        var userId = user.Id;
        var protectedStatuses=new[]{ErrandStatus.PaymentConfirmed,ErrandStatus.SearchingForRunner,ErrandStatus.RunnerAssigned,ErrandStatus.RunnerAccepted,ErrandStatus.RunnerEnRoute,ErrandStatus.AtStop,ErrandStatus.TaskInProgress,ErrandStatus.Delivering,ErrandStatus.AwaitingConfirmation,ErrandStatus.Disputed};
        var hasOpenErrands = await db.Errands.AnyAsync(errand =>
            (errand.CustomerId == userId || errand.RunnerId == userId) && protectedStatuses.Contains(errand.Status), ct);
        if (hasOpenErrands)
            throw new DomainException("A paid or in-progress errand must be completed, cancelled, or resolved before deleting your account.");

        var hasOpenPayout = await db.RunnerPayouts.AnyAsync(payout =>
            payout.RunnerId == userId &&
            (payout.Status == RunnerPayoutStatus.Pending ||
             payout.Status == RunnerPayoutStatus.Submitted), ct);
        if (hasOpenPayout)
            throw new DomainException("Wait for your pending runner payout before deleting your account.");

        var ledger = await db.RunnerLedger.Where(entry => entry.RunnerId == userId)
            .Select(entry => new { entry.Type, entry.Amount, entry.Currency })
            .ToListAsync(ct);
        if (ledger.GroupBy(entry => entry.Currency).Any(group =>
                group.Sum(entry => entry.Type == RunnerLedgerEntryType.Payout
                    ? -entry.Amount : entry.Amount) > 0))
            throw new DomainException("Withdraw your available runner earnings before deleting your account.");

        var vendor = await db.Vendors.SingleOrDefaultAsync(value => value.OwnerId == userId, ct);
        if (vendor is not null && await db.VendorOrders.AnyAsync(order => order.VendorId == vendor.Id, ct))
            throw new DomainException("This vendor account has marketplace order history that must be retained for customer support and financial reconciliation. Contact ErrandRuns support to close the store and request account erasure.");
        if (await db.VendorOrders.AnyAsync(order => order.CustomerId == userId, ct))
            throw new DomainException("This account has marketplace order history that must be retained.");

        // Identity and cleanup share this DbContext. On SQL Server, commit the
        // cleanup and account removal together so a failed delete rolls back.
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        db.Notifications.RemoveRange(await db.Notifications
            .Where(value => value.RecipientId == userId).ToListAsync(ct));
        db.RunnerPayoutAccounts.RemoveRange(await db.RunnerPayoutAccounts
            .Where(value => value.RunnerId == userId).ToListAsync(ct));
        db.Reviews.RemoveRange(await db.Reviews
            .Where(value=>value.ReviewerId==userId||value.RevieweeId==userId).ToListAsync(ct));
        if (vendor is not null)
        {
            db.VendorPromotions.RemoveRange(await db.VendorPromotions
                .Where(value => value.VendorId == vendor.Id).ToListAsync(ct));
            db.VendorProducts.RemoveRange(await db.VendorProducts
                .Where(value => value.VendorId == vendor.Id).ToListAsync(ct));
            db.Vendors.Remove(vendor);
        }
        var result = await users.DeleteAsync(user);
        if (!result.Succeeded)
            throw new DomainException("The account could not be deleted. Please try again.");
        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    public async Task<AccountDetails?> GetAccount(Guid userId, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        return user is null ? null : await ToAccount(user, ct);
    }

    public Task<AuthenticationResult> UpdateAccount(
        Guid userId, UpdateAccount request, CancellationToken ct) =>
        UpdateAccountProfile(userId, request, null, ct);

    public async Task<AuthenticationResult> UpdateAccountProfile(
        Guid userId,
        UpdateAccount request,
        ProfilePictureUpload? profilePicture,
        CancellationToken ct)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null) return AuthenticationResult.Failure("Account was not found.");
        return await UpdateProfile(user, request, profilePicture, ct);
    }

    private async Task<AuthenticationResult> UpdateProfile(ApplicationUser user, UpdateAccount request,
        ProfilePictureUpload? profilePicture, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.DisplayName))
            return AuthenticationResult.Failure("Display name is required.");
        if (request.DisplayName.Trim().Length > 120)
            return AuthenticationResult.Failure("Display name cannot exceed 120 characters.");
        if (request.Bio?.Trim().Length > 300)
            return AuthenticationResult.Failure("Bio cannot exceed 300 characters.");

        var phone = NormalizePhone(request.PhoneNumber);
        if (phone is not null && await users.Users.AnyAsync(value => value.Id != user.Id && value.PhoneNumber == phone, ct))
            return AuthenticationResult.Failure("Phone number is already in use.");

        var phoneChanged = !string.Equals(user.PhoneNumber, phone, StringComparison.Ordinal);
        user.UpdateProfile(request.DisplayName, phone, request.Bio);
        if (phoneChanged) user.PhoneNumberConfirmed = false;
        if (profilePicture is not null)
            user.SetProfilePicture(profilePicture.Data, profilePicture.ContentType, clock.UtcNow);

        return await SaveAccount(user, ct);
    }

    private async Task<AuthenticationResult> SaveAccount(ApplicationUser user, CancellationToken ct)
    {
        var result = await users.UpdateAsync(user);
        return result.Succeeded
            ? AuthenticationResult.Success(await ToAccount(user, ct))
            : Failure(result);
    }

    public async Task<ProfilePictureContent?> GetProfilePicture(Guid userId, CancellationToken ct)
    {
        var value = await users.Users.AsNoTracking()
            .Where(user => user.Id == userId && user.ProfilePictureData != null)
            .Select(user => new
            {
                user.ProfilePictureData,
                user.ProfilePictureContentType,
                user.ProfilePictureUpdatedAt
            })
            .SingleOrDefaultAsync(ct);
        return value?.ProfilePictureData is null
            || value.ProfilePictureContentType is null
            || value.ProfilePictureUpdatedAt is null
                ? null
                : new ProfilePictureContent(
                    value.ProfilePictureData,
                    value.ProfilePictureContentType,
                    value.ProfilePictureUpdatedAt.Value);
    }

    public async Task<AuthenticationResult> RemoveProfilePicture(Guid userId, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null) return AuthenticationResult.Failure("Account was not found.");
        user.RemoveProfilePicture();
        var result = await users.UpdateAsync(user);
        return result.Succeeded
            ? AuthenticationResult.Success(await ToAccount(user, ct))
            : Failure(result);
    }

    public async Task<PasswordResetTicket?> CreatePasswordReset(ForgotPassword request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Email)) return null;
        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user?.Email is not { Length: > 0 } email) return null;
        return new PasswordResetTicket(await users.GeneratePasswordResetTokenAsync(user), email, user.DisplayName);
    }

    public async Task<AuthenticationResult> ResetPassword(ResetPassword request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Token) || string.IsNullOrWhiteSpace(request.NewPassword))
            return AuthenticationResult.Failure("Email, reset token, and new password are required.");
        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user is null) return AuthenticationResult.Failure("The password reset request is invalid.");
        var result = await users.ResetPasswordAsync(user, request.Token, request.NewPassword);
        return result.Succeeded
            ? AuthenticationResult.Success(await ToAccount(user, ct))
            : Failure(result);
    }

    public async Task<PhoneVerificationChallengeDetails> RequestPhoneVerification(
        Guid userId, bool includeDevelopmentCode, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(userId.ToString())
            ?? throw new KeyNotFoundException("Account was not found.");
        var phone = NormalizePhone(user.PhoneNumber)
            ?? throw new DomainException("Add a valid phone number before requesting verification.");
        if (user.PhoneNumberConfirmed)
            throw new DomainException("The phone number is already verified.");

        var now = clock.UtcNow;
        var challenge = await db.PhoneVerificationChallenges
            .Where(x => x.UserId == userId && x.ConsumedAt == null)
            .OrderByDescending(x => x.SentAt)
            .FirstOrDefaultAsync(ct);

        if (challenge is not null && !challenge.CanResend(now, ResendCooldown))
        {
            var seconds = Math.Max(1, (int)Math.Ceiling((challenge.SentAt + ResendCooldown - now).TotalSeconds));
            throw new DomainException($"Wait {seconds} seconds before requesting another code.");
        }

        var code = await users.GenerateChangePhoneNumberTokenAsync(user, phone);
        var expiresAt = now + OtpLifetime;
        if (challenge is null || !string.Equals(challenge.PhoneNumber, phone, StringComparison.Ordinal))
        {
            challenge = new PhoneVerificationChallenge(Guid.NewGuid(), userId, phone, now, expiresAt);
            db.PhoneVerificationChallenges.Add(challenge);
        }
        else
        {
            challenge.Resent(now, expiresAt);
        }

        await db.SaveChangesAsync(ct);
        try
        {
            await otpSender.Send(phone, code, ct);
        }
        catch
        {
            // Do not make the user wait through the resend cooldown when the
            // provider rejected or failed to deliver the request.
            challenge.DeliveryFailed(clock.UtcNow, ResendCooldown);
            await db.SaveChangesAsync(ct);
            throw;
        }

        return new PhoneVerificationChallengeDetails(challenge.Id, Mask(phone), expiresAt,
            (int)ResendCooldown.TotalSeconds, includeDevelopmentCode ? code : null);
    }

    public async Task<AuthenticationResult> VerifyPhoneNumber(
        Guid userId, VerifyPhoneNumber request, CancellationToken ct)
    {
        if (request.Code?.Length != 6 || request.Code.Any(character => !char.IsDigit(character)))
            return AuthenticationResult.Failure("Enter the six-digit verification code.");

        var challenge = await db.PhoneVerificationChallenges
            .SingleOrDefaultAsync(x => x.Id == request.ChallengeId && x.UserId == userId, ct);
        if (challenge is null || !challenge.IsUsable(clock.UtcNow))
            return AuthenticationResult.Failure("The verification code is expired or no longer valid.");

        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null) return AuthenticationResult.Failure("Account was not found.");

        var result = await users.ChangePhoneNumberAsync(user, challenge.PhoneNumber, request.Code);
        if (!result.Succeeded)
        {
            challenge.RecordFailure();
            await db.SaveChangesAsync(ct);
            return AuthenticationResult.Failure(
                challenge.FailedAttempts >= 5
                    ? "Too many incorrect attempts. Request a new code."
                    : "The verification code is incorrect.");
        }

        challenge.Consume(clock.UtcNow);
        await db.SaveChangesAsync(ct);
        return AuthenticationResult.Success(await ToAccount(user, ct));
    }

    private async Task<AuthenticationResult> Register(RegisterAccount request, string role, bool createRunnerProfile, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.DisplayName) || string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
            return AuthenticationResult.Failure("Display name, email, and password are required.");

        var roleResult = await EnsureRole(role);
        if (!roleResult.Succeeded) return Failure(roleResult);

        var phone = NormalizePhone(request.PhoneNumber);
        if (phone is not null && await users.Users.AnyAsync(value => value.PhoneNumber == phone, ct))
            return AuthenticationResult.Failure("Phone number is already in use.");

        var user = new ApplicationUser(request.DisplayName, request.Email, phone, clock.UtcNow);
        var createResult = await users.CreateAsync(user, request.Password);
        if (!createResult.Succeeded) return Failure(createResult);

        var addRoleResult = await users.AddToRoleAsync(user, role);
        if (!addRoleResult.Succeeded) return Failure(addRoleResult);

        // Runner workflows rely on a profile. New runners start as Applicants
        // and cannot be matched until the operational verification flow approves them.
        if (createRunnerProfile)
        {
            db.Runners.Add(new RunnerProfile(user.Id));
            await db.SaveChangesAsync(ct);
        }

        return AuthenticationResult.Success(await ToAccount(user, ct));
    }

    private async Task<IdentityResult> EnsureRole(string role)
    {
        if (await roles.RoleExistsAsync(role)) return IdentityResult.Success;
        return await roles.CreateAsync(new IdentityRole<Guid>(role));
    }

    private async Task<AccountDetails> ToAccount(ApplicationUser user, CancellationToken ct)
    {
        var rolesForUser = await users.GetRolesAsync(user);
        var role = rolesForUser.FirstOrDefault(value => value is "Customer" or "Runner" or "Vendor")
            ?? rolesForUser.FirstOrDefault()
            ?? throw new InvalidOperationException("Account has no role.");
        var runnerStatus = role == "Runner"
            ? await db.Runners.AsNoTracking().Where(r => r.UserId == user.Id).Select(r => (RunnerStatus?)r.Status).SingleOrDefaultAsync(ct)
            : null;
        var ratingQuery=db.Reviews.AsNoTracking().Where(x=>x.RevieweeId==user.Id);
        var reviewCount=await ratingQuery.CountAsync(ct);
        var rating=reviewCount==0?0m:Math.Round(await ratingQuery.AverageAsync(x=>(decimal)x.Rating,ct),2);
        return new AccountDetails(
            user.Id,
            user.DisplayName,
            user.Email ?? string.Empty,
            user.PhoneNumber,
            user.EmailConfirmed,
            user.PhoneNumberConfirmed,
            user.Bio,
            role,
            runnerStatus,
            user.ProfilePictureData is null
                ? null
                : $"/api/v1/users/{user.Id:D}/profile-picture",
            user.ProfilePictureUpdatedAt,
            rating,
            reviewCount,
            user.IsDisabled);
    }

    private static AuthenticationResult Failure(IdentityResult result) =>
        AuthenticationResult.Failure(result.Errors.Select(error => error.Description).ToArray());

    private static string? NormalizePhone(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var compact = new string(value.Where(character => char.IsDigit(character) || character == '+').ToArray());
        if (compact.StartsWith("0", StringComparison.Ordinal) && compact.Length == 11)
            compact = "+234" + compact[1..];
        else if (compact.StartsWith("234", StringComparison.Ordinal))
            compact = "+" + compact;
        if (!compact.StartsWith('+') || compact.Length is < 9 or > 16 || compact[1..].Any(character => !char.IsDigit(character)))
            throw new DomainException("Phone number must be a valid international number, for example +2348012345678.");
        return compact;
    }

    private static string Mask(string phone)
    {
        var visible = phone.Length >= 4 ? phone[^4..] : phone;
        return $"{phone[..Math.Min(4, phone.Length)]} ••• ••• {visible}";
    }
}
