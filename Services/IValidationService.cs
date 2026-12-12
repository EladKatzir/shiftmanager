namespace ShiftManager.Services;

/// <summary>
/// Outcome of a validation that can end for a reason other than the input itself.
/// </summary>
public enum ValidationVerdict
{
    // Invalid is declared first so it is the zero value: default(ValidationVerdict), an uninitialised field or a loose
    // mock without a ValidateEmail setup means "refused", never "accepted" (C30 review M1). Do not reorder.

    /// <summary>The input was checked and refused.</summary>
    Invalid,

    /// <summary>The input matched.</summary>
    Valid,

    /// <summary>
    /// The check could not finish (the regex match timed out, twice). The input was NOT judged: callers must still
    /// refuse it, but must not tell the user that the input is malformed.
    /// </summary>
    TimedOut
}

/// <summary>
/// Service for validating user input with proper regex patterns and security checks.
/// </summary>
public interface IValidationService
{
    /// <summary>
    /// Validates an email address using a proper regex pattern.
    /// </summary>
    /// <param name="email">The email address to validate</param>
    /// <returns>True if valid, false otherwise</returns>
    bool IsValidEmail(string? email);

    /// <summary>
    /// Validates an email address like <see cref="IsValidEmail"/>, but tells a refused address
    /// (<see cref="ValidationVerdict.Invalid"/>) apart from a check that could not finish
    /// (<see cref="ValidationVerdict.TimedOut"/>). Only <see cref="ValidationVerdict.Valid"/> means "accepted".
    /// </summary>
    /// <param name="email">The email address to validate</param>
    ValidationVerdict ValidateEmail(string? email);

    /// <summary>
    /// Runs every validator pattern once so the first request does not pay their first-use cost.
    /// Called once at startup; never throws for a pattern failure (it is logged).
    /// </summary>
    void WarmUp();

    /// <summary>
    /// Validates a phone number (supports international formats).
    /// </summary>
    /// <param name="phone">The phone number to validate</param>
    /// <returns>True if valid, false otherwise</returns>
    bool IsValidPhone(string? phone);

    /// <summary>
    /// Validates that a string contains only safe characters (alphanumeric + common punctuation).
    /// Prevents injection attacks and malformed data.
    /// </summary>
    /// <param name="input">The string to validate</param>
    /// <returns>True if safe, false otherwise</returns>
    bool IsSafeString(string? input);

    /// <summary>
    /// Normalizes input text for safe comparison and search.
    /// Applies Unicode NFC normalization to handle Hebrew niqqud consistently.
    /// </summary>
    /// <param name="input">The string to normalize</param>
    /// <returns>NFC-normalized, trimmed string</returns>
    string NormalizeForSearch(string? input);

    /// <summary>
    /// Validates a URL format.
    /// </summary>
    /// <param name="url">The URL to validate</param>
    /// <returns>True if valid, false otherwise</returns>
    bool IsValidUrl(string? url);
}
