namespace NewWords.Api.Helpers;

public static class DuplicateKeyDetector
{
    /// <summary>
    /// True when the exception, or one it wraps, reports a unique-index violation.
    /// </summary>
    public static bool IsDuplicateKey(Exception exception)
    {
        for (var current = exception; current != null; current = current.InnerException)
        {
            if (current.Message.Contains("duplicate", StringComparison.OrdinalIgnoreCase)
                || current.Message.Contains("unique", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
