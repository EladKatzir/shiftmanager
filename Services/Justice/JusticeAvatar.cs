namespace ShiftManager.Services;

/// <summary>
/// The avatar thumbnail URL of a person row. Cross-company avatars must use the USER's own company id, never the caller's
/// tenant (project rule), so the company id is a required argument. One shared implementation for the old and the new
/// Justice code.
/// </summary>
internal static class JusticeAvatar
{
    /// <summary>"/avatars/{companyId}/{userId}_thumb.jpg", or null when the user has no avatar file.</summary>
    internal static string? ThumbUrl(string? avatarFileName, int userCompanyId, int userId)
        => string.IsNullOrWhiteSpace(avatarFileName) ? null : $"/avatars/{userCompanyId}/{userId}_thumb.jpg";
}
