using System.Security.Claims;
using System.Text;
using iD_Develops.Data;
using iD_Develops.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace iD_Develops.Services;

public enum LevelTestResultAccessState { Allowed, Unavailable, SignIn, ConfirmEmail, WrongAccount, Claim, AccountsUnavailable }

public sealed class LevelTestResultAccessService(ApplicationDbContext db, IDataProtectionProvider protection, ISiteAccessPolicy siteAccess)
{
    private const string Purpose = "LevelTestPublicResult:v1";
    public bool AccountsEnabled => siteAccess.PublicAccountsEnabled;

    public static string CreateToken(IDataProtectionProvider protection, Guid recordId, string email)
        => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(protection.CreateProtector(Purpose)
            .Protect($"{recordId:N}|{email.Trim().ToLowerInvariant()}")));

    public string? Recipient(Guid recordId, string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        try
        {
            var payload = protection.CreateProtector(Purpose).Unprotect(Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(token)));
            var parts = payload.Split('|', 2, StringSplitOptions.TrimEntries);
            return parts.Length == 2 && Guid.TryParseExact(parts[0], "N", out var id) && id == recordId && !string.IsNullOrWhiteSpace(parts[1])
                ? parts[1] : null;
        }
        catch { return null; }
    }

    public async Task<LevelTestResultAccessState> ResolveAsync(Record record, ClaimsPrincipal principal, string? token, CancellationToken ct = default)
    {
        if (record.IsDeleted || record.ExamStatus != ExamStatus.Completed) return LevelTestResultAccessState.Unavailable;
        if (record.LevelTestResultAccess == LevelTestResultAccess.EmailLink)
            return Recipient(record.Id, token) != null ? LevelTestResultAccessState.Allowed : LevelTestResultAccessState.Unavailable;
        if (record.LevelTestResultAccess != LevelTestResultAccess.VerifiedAccount) return LevelTestResultAccessState.Unavailable;
        if (!AccountsEnabled) return LevelTestResultAccessState.AccountsUnavailable;
        if (principal.Identity?.IsAuthenticated != true) return LevelTestResultAccessState.SignIn;
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(user => user.Id == userId, ct);
        if (user == null) return LevelTestResultAccessState.SignIn;
        if (!user.EmailConfirmed) return LevelTestResultAccessState.ConfirmEmail;
        if (!string.IsNullOrEmpty(record.UserId))
            return record.UserId == user.Id ? LevelTestResultAccessState.Allowed : LevelTestResultAccessState.WrongAccount;
        var recipient = Recipient(record.Id, token);
        return recipient != null && string.Equals(user.Email?.Trim(), recipient, StringComparison.OrdinalIgnoreCase)
            ? LevelTestResultAccessState.Claim : LevelTestResultAccessState.WrongAccount;
    }

    public async Task<bool> ClaimAsync(Record record, ClaimsPrincipal principal, string? token, CancellationToken ct = default)
    {
        if (record.LevelTestResultAccess != LevelTestResultAccess.VerifiedAccount) return false;
        var access = await ResolveAsync(record, principal, token, ct);
        if (access == LevelTestResultAccessState.Allowed) return true;
        if (access != LevelTestResultAccessState.Claim) return false;
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier)!;
        // Competing claimants cannot replace an owner. Repeated claims by that owner are safe.
        var changed = await db.Records.Where(item => item.Id == record.Id && !item.IsDeleted && item.UserId == null &&
                item.ExamStatus == ExamStatus.Completed && item.LevelTestResultAccess == LevelTestResultAccess.VerifiedAccount)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.UserId, userId), ct);
        return changed == 1 || await db.Records.AsNoTracking().AnyAsync(item => item.Id == record.Id && !item.IsDeleted && item.UserId == userId, ct);
    }
}
