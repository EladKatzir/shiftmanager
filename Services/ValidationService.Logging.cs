using Microsoft.Extensions.Logging;

namespace ShiftManager.Services;

// Source-generated LoggerMessage delegates for ValidationService (C30).
// EventId range 19300-19399 reserved for ValidationService. Allocations:
//   19300: a regex match timed out (Warning)
//   19301: startup warm-up finished (Information)
//   19302: one validator failed to warm (Warning)
// None of these may carry the validated input: it can be an e-mail address or other personal data.
public partial class ValidationService
{
    [LoggerMessage(EventId = 19300, Level = LogLevel.Warning,
        Message = "Input validator {Validator}: regex match timed out after {ElapsedMs} ms (timeout {TimeoutMs} ms), attempt {Attempt} of {MaxAttempts}")]
    private static partial void LogMatchTimedOut(ILogger logger, string validator, long elapsedMs, long timeoutMs, int attempt, int maxAttempts);

    [LoggerMessage(EventId = 19301, Level = LogLevel.Information,
        Message = "Input validators warmed: {Warmed} of {Total} in {ElapsedMs} ms")]
    private static partial void LogWarmUpCompleted(ILogger logger, int warmed, int total, long elapsedMs);

    [LoggerMessage(EventId = 19302, Level = LogLevel.Warning,
        Message = "Input validator {Validator} could not be warmed up")]
    private static partial void LogWarmUpFailed(ILogger logger, System.Exception ex, string validator);
}
