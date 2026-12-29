namespace ReceiptSplit.Extraction;

internal static class ExceptionReasons
{
    /// <summary>
    /// The message for the log. When connecting takes too long, HttpClient only says that the operation was canceled
    /// and leaves why to the inner exception.
    /// </summary>
    public static string Reason(this Exception exception) =>
        exception is OperationCanceledException { InnerException: TimeoutException timeout }
            ? $"{exception.Message} {timeout.Message}"
            : exception.Message;
}
