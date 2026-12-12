using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ChurchWebsite.Api.IntegrationTests.TestInfrastructure;
using ChurchWebsite.Core.Interfaces;
using FluentAssertions;
using Xunit;

namespace ChurchWebsite.Api.IntegrationTests;

/// <summary>
/// On-demand transcription/summary retry endpoints (the "Transcribe",
/// "Retry Transcription", "Retry Summary" and "Regenerate Summary" buttons in
/// PodcastAdminView / PodcastEditView). Exercised entirely against
/// <see cref="FakeTranscriptionService"/> — no AssemblyAI calls, no cost.
/// </summary>
public class TranscriptionActionTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private class TranscriptRow
    {
        public string? TranscriptId { get; set; }
        public string? TranscriptError { get; set; }
    }

    private async Task<Guid> SeedAsync(TestDb.EpisodeSeed seed)
    {
        await TestDb.SeedEpisodeAsync(Factory, ConnectionString, seed);
        return seed.Id;
    }

    // ---- retry-transcription ----

    [Fact]
    public async Task RetryTranscription_FromNone_QueuesPendingSubmit()
    {
        var id = await SeedAsync(new TestDb.EpisodeSeed { Title = "Never Transcribed", TranscriptStatus = "none" });

        var response = await PostJsonAsync($"/api/podcast/episodes/{id}/retry-transcription", new { }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var dto = await ReadJsonObjectAsync(response);
        AssertEpisodeDtoContract(dto);
        dto["transcriptStatus"]!.GetValue<string>().Should().Be("pending_submit");
        dto["transcriptError"].Should().BeNull();
        FakeTranscription.SubmitCalls.Should().BeEmpty("submission happens in the background poller, not the endpoint");
    }

    [Fact]
    public async Task RetryTranscription_FromError_ClearsErrorAndQueues()
    {
        var id = await SeedAsync(new TestDb.EpisodeSeed
        {
            Title = "Failed Sermon",
            TranscriptStatus = "error",
            TranscriptError = "AssemblyAI exploded",
            AssemblyAiTranscriptId = "stale-id",
        });

        var response = await PostJsonAsync($"/api/podcast/episodes/{id}/retry-transcription", new { }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var dto = await ReadJsonObjectAsync(response);
        dto["transcriptStatus"]!.GetValue<string>().Should().Be("pending_submit");

        var row = await RawSql.QueryFirstAsync<TranscriptRow>(ConnectionString,
            "SELECT assemblyai_transcript_id AS TranscriptId, transcript_error AS TranscriptError FROM podcast_episodes WHERE id = @id", new { id });
        row.TranscriptId.Should().BeNull();
        row.TranscriptError.Should().BeNull();
    }

    [Theory]
    [InlineData("pending_submit")]
    [InlineData("queued")]
    [InlineData("processing")]
    [InlineData("completed")]
    public async Task RetryTranscription_FromNonRetryableStatus_Returns400(string status)
    {
        var id = await SeedAsync(new TestDb.EpisodeSeed
        {
            Title = $"Status {status}",
            TranscriptStatus = status,
            AssemblyAiTranscriptId = status == "pending_submit" ? null : "some-id",
        });

        var response = await PostJsonAsync($"/api/podcast/episodes/{id}/retry-transcription", new { }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var messages = await ReadErrorMessagesAsync(response);
        messages.Should().Contain(m => m.Contains("failed or has not been run", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task RetryTranscription_UnknownEpisode_Returns404()
    {
        var response = await PostJsonAsync($"/api/podcast/episodes/{Guid.NewGuid()}/retry-transcription", new { }, AdminToken);
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task RetryTranscription_WithoutToken_Returns401()
    {
        var id = await SeedAsync(new TestDb.EpisodeSeed());
        var response = await PostJsonAsync($"/api/podcast/episodes/{id}/retry-transcription", new { });
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ---- retry-summary ----

    [Fact]
    public async Task RetrySummary_WithCompletedTranscript_GeneratesDescriptionFromFakeLlm()
    {
        var transcriptPath = await TestDb.WriteTranscriptFileAsync(Factory, "sermon-transcript.txt", "The full transcript text of the sermon.");
        var id = await SeedAsync(new TestDb.EpisodeSeed
        {
            Title = "Summarizable Sermon",
            SpeakerTitle = "Elder",
            SpeakerName = "John Miller",
            Description = null,
            TranscriptStatus = "completed",
            TranscriptFilePath = transcriptPath,
            AssemblyAiTranscriptId = "done-id",
        });

        var response = await PostJsonAsync($"/api/podcast/episodes/{id}/retry-summary", new { }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await ReadJsonObjectAsync(response);
        AssertEpisodeDtoContract(dto);
        dto["description"]!.GetValue<string>().Should().Be(FakeTranscriptionService.DefaultSummary);
        dto["summaryStatus"]!.GetValue<string>().Should().Be("completed");
        dto["summaryError"].Should().BeNull();

        // The prompt passed to the LLM includes the transcript (and a speaker hint).
        FakeTranscription.SummarizeCalls.Should().ContainSingle();
        FakeTranscription.SummarizeCalls[0].Should().Contain("The full transcript text of the sermon.");
        FakeTranscription.SummarizeCalls[0].Should().Contain("John Miller");
    }

    [Fact]
    public async Task RetrySummary_OverwritesExistingDescription()
    {
        var transcriptPath = await TestDb.WriteTranscriptFileAsync(Factory, "t.txt", "Transcript body.");
        var id = await SeedAsync(new TestDb.EpisodeSeed
        {
            Description = "A hand-written description.",
            TranscriptStatus = "completed",
            TranscriptFilePath = transcriptPath,
        });

        var response = await PostJsonAsync($"/api/podcast/episodes/{id}/retry-summary", new { }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await ReadJsonObjectAsync(response);
        dto["description"]!.GetValue<string>().Should().Be(FakeTranscriptionService.DefaultSummary,
            "the admin explicitly asked to regenerate — the old description is replaced");
    }

    [Fact]
    public async Task RetrySummary_WithoutCompletedTranscript_Returns400()
    {
        var id = await SeedAsync(new TestDb.EpisodeSeed { TranscriptStatus = "none" });

        var response = await PostJsonAsync($"/api/podcast/episodes/{id}/retry-summary", new { }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var messages = await ReadErrorMessagesAsync(response);
        messages.Should().Contain(m => m.Contains("completed transcript is required", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task RetrySummary_WhenTranscriptFileIsMissing_Returns400()
    {
        var id = await SeedAsync(new TestDb.EpisodeSeed
        {
            TranscriptStatus = "completed",
            TranscriptFilePath = Path.Combine(Factory.TranscriptsPath, "not-on-disk.txt"),
        });

        var response = await PostJsonAsync($"/api/podcast/episodes/{id}/retry-summary", new { }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var messages = await ReadErrorMessagesAsync(response);
        messages.Should().Contain(m => m.Contains("missing or empty", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task RetrySummary_WhenLlmThrows_Returns400AndPersistsErrorState()
    {
        var transcriptPath = await TestDb.WriteTranscriptFileAsync(Factory, "t2.txt", "Transcript body.");
        var id = await SeedAsync(new TestDb.EpisodeSeed
        {
            TranscriptStatus = "completed",
            TranscriptFilePath = transcriptPath,
        });
        FakeTranscription.SummarizeBehavior = _ => throw new InvalidOperationException("LLM gateway unreachable");

        var response = await PostJsonAsync($"/api/podcast/episodes/{id}/retry-summary", new { }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var messages = await ReadErrorMessagesAsync(response);
        messages.Should().Contain(m => m.Contains("LLM gateway unreachable"));

        // PodcastAdminView renders the error chip + tooltip from the persisted state.
        var dto = await GetEpisodeDtoAsync(id);
        dto["summaryStatus"]!.GetValue<string>().Should().Be("error");
        dto["summaryError"]!.GetValue<string>().Should().Contain("LLM gateway unreachable");
        dto["transcriptStatus"]!.GetValue<string>().Should().Be("completed", "a failed summary never flips transcript status");
    }

    [Fact]
    public async Task RetrySummary_WhenLlmReturnsEmpty_Returns400AndPersistsErrorState()
    {
        var transcriptPath = await TestDb.WriteTranscriptFileAsync(Factory, "t3.txt", "Transcript body.");
        var id = await SeedAsync(new TestDb.EpisodeSeed
        {
            TranscriptStatus = "completed",
            TranscriptFilePath = transcriptPath,
        });
        FakeTranscription.SummarizeBehavior = _ => Task.FromResult("   ");

        var response = await PostJsonAsync($"/api/podcast/episodes/{id}/retry-summary", new { }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var dto = await GetEpisodeDtoAsync(id);
        dto["summaryStatus"]!.GetValue<string>().Should().Be("error");
        dto["summaryError"]!.GetValue<string>().Should().Contain("empty summary");
    }

    [Fact]
    public async Task RetrySummary_UnknownEpisode_Returns404()
    {
        var response = await PostJsonAsync($"/api/podcast/episodes/{Guid.NewGuid()}/retry-summary", new { }, AdminToken);
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task RetrySummary_WithoutToken_Returns401()
    {
        var id = await SeedAsync(new TestDb.EpisodeSeed());
        var response = await PostJsonAsync($"/api/podcast/episodes/{id}/retry-summary", new { });
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
