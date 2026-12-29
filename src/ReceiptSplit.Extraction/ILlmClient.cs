namespace ReceiptSplit.Extraction;

public sealed record LlmImage(byte[] Data, string MimeType);

/// <summary>One question to a model. The model itself is the client's, since each server has its own name for it.</summary>
public sealed record LlmRequest(
    string System,
    string User,
    LlmImage? Image,
    int MaxOutputTokens,
    double Temperature,
    bool Thinking);

public sealed record LlmCompletion(
    string Content,
    string? Model,
    string? FinishReason,
    int? PromptTokens,
    int? CompletionTokens,
    TimeSpan Elapsed);

/// <summary>
/// A model on one server. It knows nothing about receipts, so supporting another API takes only another client.
/// Public because the tests' fake client implements it.
/// </summary>
public interface ILlmClient
{
    /// <summary>What the logs call it.</summary>
    string Name { get; }

    string Model { get; }

    Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// The names the server offers that <see cref="Model"/> may be among: all of them, or those a search for it
    /// finds. Doesn't run a model.
    /// </summary>
    Task<IReadOnlyList<string>> FindModelsAsync(CancellationToken cancellationToken);
}
