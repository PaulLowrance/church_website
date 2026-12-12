using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ChurchWebsite.Api.IntegrationTests.TestInfrastructure;
using ChurchWebsite.Core.Interfaces;
using FluentAssertions;
using Xunit;

namespace ChurchWebsite.Api.IntegrationTests;

/// <summary>
/// End-to-end transcription pipeline tests: the REAL
/// <c>TranscriptionProcessingService</c> background poller runs (poll interval 1s)
/// against <see cref="FakeTranscriptionService"/> — the same code path as
/// production with AssemblyAI, minus any external call or cost.
/// </summary>
public class TranscriptionPipelineTests(PipelineFixture fixture) : PipelineTestBase(fixture)
{
    private async Task<Guid> CreateEpisodeAsync(Action<EpisodeFormBuilder>? customize = null)
    {
        var builder = new EpisodeFormBuilder(); // no skipTranscription → pipeline kicks in
        customize?.Invoke(builder);
        var response = await SendFormAsync(HttpMethod.Post, "/api/podcast/episodes", builder.Build(), AdminToken);
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var json = await ReadJsonObjectAsync(response);
        return Guid.Parse(json["id"]!.GetValue<string>());
    }

    private async Task<JsonObject> WaitForEpisodeAsync(
        Guid id,
        Func<JsonObject, bool> done,
        int timeoutSeconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        JsonObject dto;
        while (true)
        {
            var response = await GetAsync($"/api/podcast/episodes/{id}");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            dto = await ReadJsonObjectAsync(response);
            if (done(dto))
            {
                return dto;
            }
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException(
                    $"Episode {id} never reached the expected state within {timeoutSeconds}s. Last DTO: {dto.ToJsonString()}");
            }
            await Task.Delay(250);
        }
    }

    [Fact]
    public async Task Pipeline_TranscribesThenSummarizesEmptyDescription()
    {
        var id = await CreateEpisodeAsync(b =>
        {
            b.Title = "Pipeline Sermon";
            b.SpeakerTitle = "Elder";
            b.SpeakerName = "John Miller";
            b.Description = null;
        });

        var dto = await WaitForEpisodeAsync(id, d =>
            d["transcriptStatus"]!.GetValue<string>() is "completed" or "error");

        dto["transcriptStatus"]!.GetValue<string>().Should().Be("completed");
        dto["transcriptError"].Should().BeNull();
        dto["summaryStatus"]!.GetValue<string>().Should().Be("completed");
        dto["description"]!.GetValue<string>().Should().Be(FakeTranscriptionService.DefaultSummary,
            "an empty description is filled in from the LLM summary");

        // The transcript file exists on disk and is served to the UI.
        var transcriptUrl = dto["transcriptUrl"]!.GetValue<string>();
        transcriptUrl.Should().StartWith("/uploads/transcripts/Pipeline_Sermon_").And.EndWith(".txt");
        var transcriptResponse = await GetAsync(transcriptUrl);
        transcriptResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        (await transcriptResponse.Content.ReadAsStringAsync())
            .Should().Be(FakeTranscriptionService.DefaultTranscriptText);

        // The fake received exactly one submission with the stored absolute audio path.
        FakeTranscription.SubmitCalls.Should().ContainSingle();
        File.Exists(FakeTranscription.SubmitCalls[0]).Should().BeTrue();
    }

    [Fact]
    public async Task Pipeline_KeepsHandWrittenDescription_AndSkipsSummarization()
    {
        var id = await CreateEpisodeAsync(b =>
        {
            b.Title = "Described Sermon";
            b.Description = "A hand-written description the pastor composed.";
        });

        var dto = await WaitForEpisodeAsync(id, d =>
            d["transcriptStatus"]!.GetValue<string>() is "completed" or "error");

        dto["transcriptStatus"]!.GetValue<string>().Should().Be("completed");
        dto["description"]!.GetValue<string>().Should().Be("A hand-written description the pastor composed.");
        dto["summaryStatus"]!.GetValue<string>().Should().Be("none");
        FakeTranscription.SummarizeCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Pipeline_TranscriptionFailure_SetsErrorStateWithoutTouchingSummary()
    {
        FakeTranscription.GetResultBehavior = _ =>
            Task.FromResult(new TranscriptionResult("error", null, "AssemblyAI could not decode the audio"));

        var id = await CreateEpisodeAsync(b => b.Title = "Failing Sermon");

        var dto = await WaitForEpisodeAsync(id, d =>
            d["transcriptStatus"]!.GetValue<string>() is "error" or "completed");

        dto["transcriptStatus"]!.GetValue<string>().Should().Be("error");
        dto["transcriptError"]!.GetValue<string>().Should().Be("AssemblyAI could not decode the audio");
        dto["transcriptUrl"].Should().BeNull();
        dto["summaryStatus"]!.GetValue<string>().Should().Be("none");
        // The admin UI shows "Retry Transcription" for this state.
    }

    [Fact]
    public async Task Pipeline_SubmissionFailure_SetsErrorStateWithSubmissionPrefix()
    {
        FakeTranscription.SubmitBehavior = _ => throw new InvalidOperationException("AssemblyAI:ApiKey is not configured.");

        var id = await CreateEpisodeAsync(b => b.Title = "Unsubmittable Sermon");

        var dto = await WaitForEpisodeAsync(id, d =>
            d["transcriptStatus"]!.GetValue<string>() is "error" or "completed");

        dto["transcriptStatus"]!.GetValue<string>().Should().Be("error");
        dto["transcriptError"]!.GetValue<string>().Should().StartWith("Initial submission failed:")
            .And.Contain("AssemblyAI:ApiKey is not configured.");
    }

    [Fact]
    public async Task Pipeline_CompletedButEmptyTranscriptText_SetsErrorState()
    {
        FakeTranscription.GetResultBehavior = _ =>
            Task.FromResult(new TranscriptionResult("completed", "   ", null));

        var id = await CreateEpisodeAsync(b => b.Title = "Empty Transcript Sermon");

        var dto = await WaitForEpisodeAsync(id, d =>
            d["transcriptStatus"]!.GetValue<string>() is "error" or "completed");

        dto["transcriptStatus"]!.GetValue<string>().Should().Be("error");
        dto["transcriptError"]!.GetValue<string>().Should().Contain("returned no transcript text");
    }

    [Fact]
    public async Task Pipeline_SummaryFailure_LeavesTranscriptCompleted()
    {
        FakeTranscription.SummarizeBehavior = _ => throw new InvalidOperationException("LLM gateway timeout");

        var id = await CreateEpisodeAsync(b =>
        {
            b.Title = "Summary Failure Sermon";
            b.Description = null;
        });

        var dto = await WaitForEpisodeAsync(id, d =>
            d["summaryStatus"]!.GetValue<string>() is "error" or "completed");

        // Independent status tracking: a failed summary must not flip the transcript back.
        dto["transcriptStatus"]!.GetValue<string>().Should().Be("completed");
        dto["summaryStatus"]!.GetValue<string>().Should().Be("error");
        dto["summaryError"]!.GetValue<string>().Should().Contain("LLM gateway timeout");
        dto["transcriptUrl"]!.GetValue<string>().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Pipeline_RetryTranscriptionAfterError_ReprocessesEpisode()
    {
        // First pass fails at polling...
        FakeTranscription.GetResultBehavior = _ =>
            Task.FromResult(new TranscriptionResult("error", null, "transient failure"));
        var id = await CreateEpisodeAsync(b => b.Title = "Retried Sermon");
        await WaitForEpisodeAsync(id, d => d["transcriptStatus"]!.GetValue<string>() == "error");

        // ...admin hits "Retry Transcription", and the fake now succeeds.
        FakeTranscription.GetResultBehavior = null;
        var retry = await PostJsonAsync($"/api/podcast/episodes/{id}/retry-transcription", new { }, AdminToken);
        retry.StatusCode.Should().Be(HttpStatusCode.Accepted);

        var dto = await WaitForEpisodeAsync(id, d =>
            d["transcriptStatus"]!.GetValue<string>() is "completed" or "error");
        dto["transcriptStatus"]!.GetValue<string>().Should().Be("completed");
        dto["description"]!.GetValue<string>().Should().Be(FakeTranscriptionService.DefaultSummary);
    }
}
