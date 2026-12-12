using ChurchWebsite.Core.Interfaces;

namespace ChurchWebsite.Api.IntegrationTests.TestInfrastructure;

/// <summary>
/// In-memory stand-in for <see cref="ITranscriptionService"/>. Replaces the
/// AssemblyAI implementation in every integration test so that no external
/// transcription or LLM call (and therefore no cost) is ever made.
/// Behavior is configurable per test; call records are kept for assertions.
/// </summary>
public class FakeTranscriptionService : ITranscriptionService
{
    private readonly object _lock = new();

    public const string DefaultTranscriptId = "fake-transcript-id-0001";
    public const string DefaultTranscriptText =
        "Beloved brethren, let us turn our hearts to the word of God. " +
        "The shepherd knoweth his sheep and calleth them each by name.";
    public const string DefaultSummary =
        "A reverent meditation on the Good Shepherd, drawing comfort from John 10.";

    /// <summary>Absolute paths passed to <see cref="SubmitAsync"/>.</summary>
    public List<string> SubmitCalls { get; } = [];

    /// <summary>Transcript ids passed to <see cref="GetResultAsync"/>.</summary>
    public List<string> GetResultCalls { get; } = [];

    /// <summary>Prompt texts passed to <see cref="SummarizeAsync"/>.</summary>
    public List<string> SummarizeCalls { get; } = [];

    /// <summary>Overrides the default submit behavior (return a transcript id).</summary>
    public Func<string, Task<string>>? SubmitBehavior { get; set; }

    /// <summary>Overrides the default poll behavior (return a completed transcript).</summary>
    public Func<string, Task<TranscriptionResult>>? GetResultBehavior { get; set; }

    /// <summary>Overrides the default summarize behavior (return a summary string).</summary>
    public Func<string, Task<string>>? SummarizeBehavior { get; set; }

    public Task<string> SubmitAsync(string audioFilePath, CancellationToken ct = default)
    {
        lock (_lock) { SubmitCalls.Add(audioFilePath); }
        return SubmitBehavior is not null
            ? SubmitBehavior(audioFilePath)
            : Task.FromResult(DefaultTranscriptId);
    }

    public Task<TranscriptionResult> GetResultAsync(string transcriptId, CancellationToken ct = default)
    {
        lock (_lock) { GetResultCalls.Add(transcriptId); }
        return GetResultBehavior is not null
            ? GetResultBehavior(transcriptId)
            : Task.FromResult(new TranscriptionResult("completed", DefaultTranscriptText, null));
    }

    public Task<string> SummarizeAsync(string transcriptText, CancellationToken ct = default)
    {
        lock (_lock) { SummarizeCalls.Add(transcriptText); }
        return SummarizeBehavior is not null
            ? SummarizeBehavior(transcriptText)
            : Task.FromResult(DefaultSummary);
    }

    /// <summary>Clears call records and any per-test behavior overrides.</summary>
    public void Reset()
    {
        lock (_lock)
        {
            SubmitCalls.Clear();
            GetResultCalls.Clear();
            SummarizeCalls.Clear();
        }
        SubmitBehavior = null;
        GetResultBehavior = null;
        SummarizeBehavior = null;
    }
}
