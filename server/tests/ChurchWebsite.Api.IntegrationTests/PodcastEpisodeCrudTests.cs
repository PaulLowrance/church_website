using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ChurchWebsite.Api.IntegrationTests.TestInfrastructure;
using FluentAssertions;
using Xunit;

namespace ChurchWebsite.Api.IntegrationTests;

/// <summary>
/// Episode create/read/update/delete contract as consumed by PodcastCreateView,
/// PodcastEditView, PodcastAdminView, PodcastListView and SermonDetailView.
/// All transcription is faked — no AssemblyAI calls are made (the poller is
/// disabled in this fixture, so statuses only change through endpoints).
/// </summary>
public class PodcastEpisodeCrudTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private async Task<(Guid Id, string Title)> CreateEpisodeAsync(Action<EpisodeFormBuilder>? customize = null)
    {
        var builder = new EpisodeFormBuilder { SkipTranscription = true };
        customize?.Invoke(builder);

        var response = await SendFormAsync(HttpMethod.Post, "/api/podcast/episodes", builder.Build(), AdminToken);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, $"create returned: {body}");

        var json = await ReadJsonObjectAsync(response);
        return (Guid.Parse(json["id"]!.GetValue<string>()), json["title"]!.GetValue<string>());
    }

    // ---- create ----

    [Fact]
    public async Task CreateEpisode_SkipTranscription_Returns202AndFullDtoContract()
    {
        var publishedAt = new DateTime(2026, 11, 1, 14, 0, 0, DateTimeKind.Utc);
        var audioBytes = TestDb.FakeMp3Bytes("test-sermon.mp3");

        var (id, title) = await CreateEpisodeAsync(b =>
        {
            b.Title = "The Shepherd's Voice";
            b.SpeakerTitle = "Elder";
            b.SpeakerName = "John Miller";
            b.Description = "A sermon on John 10.";
            b.Scripture = "John 10:1-18";
            b.SeriesName = "Gospel of John";
            b.PublishedAt = publishedAt;
            b.Tags = "Faith, faith, shepherd ,Gospel";
            b.Audio = ("test-sermon.mp3", "audio/mpeg", audioBytes);
        });

        title.Should().Be("The Shepherd's Voice");

        var dto = await GetEpisodeDtoAsync(id);
        AssertEpisodeDtoContract(dto);

        dto["id"]!.GetValue<string>().Should().Be(id.ToString());
        dto["title"]!.GetValue<string>().Should().Be("The Shepherd's Voice");
        dto["speakerTitle"]!.GetValue<string>().Should().Be("Elder");
        dto["speakerName"]!.GetValue<string>().Should().Be("John Miller");
        // SpeakerFormatter.FullFormal — the exact string every sermon card renders.
        dto["speakerDisplay"]!.GetValue<string>().Should().Be("Elder. John Miller");
        dto["description"]!.GetValue<string>().Should().Be("A sermon on John 10.");
        dto["scripture"]!.GetValue<string>().Should().Be("John 10:1-18");
        dto["seriesName"]!.GetValue<string>().Should().Be("Gospel of John");
        dto["audioUrl"]!.GetValue<string>().Should().StartWith("/uploads/audio/test-sermon_").And.EndWith(".mp3");
        dto["audioFileName"]!.GetValue<string>().Should().Be("test-sermon.mp3");
        dto["audioFileSize"]!.GetValue<long>().Should().Be(audioBytes.Length);
        dto["audioContentType"]!.GetValue<string>().Should().Be("audio/mpeg");
        DateTime.Parse(dto["publishedAt"]!.GetValue<string>()).ToUniversalTime().Should().Be(publishedAt);
        dto["transcriptStatus"]!.GetValue<string>().Should().Be("none");
        dto["transcriptUrl"].Should().BeNull();
        dto["summaryStatus"]!.GetValue<string>().Should().Be("none");
        // Tags: lowercased, trimmed, de-duplicated — SermonDetailView renders them as Topics.
        dto["tags"]!.AsArray().Select(t => t!.GetValue<string>())
            .Should().BeEquivalentTo(["faith", "shepherd", "gospel"]);

        // The uploaded audio must actually be served back (AudioPlayer src).
        var audio = await GetAsync(dto["audioUrl"]!.GetValue<string>());
        audio.StatusCode.Should().Be(HttpStatusCode.OK);
        (await audio.Content.ReadAsByteArrayAsync()).Should().BeEquivalentTo(audioBytes);

        // The fake was never called — skipTranscription means no submission at all.
        FakeTranscription.SubmitCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateEpisode_WithoutCover_GeneratesPlaceholderSvgThatIsServed()
    {
        var (id, _) = await CreateEpisodeAsync(b => b.Title = "Placeholder Cover Sermon");

        var dto = await GetEpisodeDtoAsync(id);
        var coverUrl = dto["coverImageUrl"]!.GetValue<string>();
        coverUrl.Should().Match("/uploads/images/sermon-placeholder-*" + id.ToString("N") + "_*.svg");

        var fileOnDisk = Directory.GetFiles(Factory.ImagesPath, $"sermon-placeholder-{id:N}_*.svg");
        fileOnDisk.Should().HaveCount(1);

        var served = await GetAsync(coverUrl);
        served.StatusCode.Should().Be(HttpStatusCode.OK);
        served.Content.Headers.ContentType!.MediaType.Should().Be("image/svg+xml");
        (await served.Content.ReadAsStringAsync()).Should().Contain("<svg");
    }

    [Fact]
    public async Task CreateEpisode_WithCustomCover_UsesUploadedCoverInsteadOfPlaceholder()
    {
        var (id, _) = await CreateEpisodeAsync(b =>
        {
            b.Cover = ("custom-cover.png", "image/png", EpisodeFormBuilder.PngBytes);
        });

        var dto = await GetEpisodeDtoAsync(id);
        var coverUrl = dto["coverImageUrl"]!.GetValue<string>();
        coverUrl.Should().StartWith("/uploads/images/custom-cover_").And.EndWith(".png");

        var served = await GetAsync(coverUrl);
        served.StatusCode.Should().Be(HttpStatusCode.OK);
        (await served.Content.ReadAsByteArrayAsync()).Should().BeEquivalentTo(EpisodeFormBuilder.PngBytes);

        Directory.GetFiles(Factory.ImagesPath, "sermon-placeholder-*").Should().BeEmpty();
    }

    [Fact]
    public async Task CreateEpisode_WithoutSkipTranscription_QueuesPendingSubmitWithoutCallingService()
    {
        var (id, _) = await CreateEpisodeAsync(b => b.SkipTranscription = null);

        var dto = await GetEpisodeDtoAsync(id);
        // The background poller (disabled in this fixture) would pick this up;
        // the endpoint itself must only mark intent.
        dto["transcriptStatus"]!.GetValue<string>().Should().Be("pending_submit");
        FakeTranscription.SubmitCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateEpisode_WithoutToken_Returns401()
    {
        var response = await SendFormAsync(HttpMethod.Post, "/api/podcast/episodes", new EpisodeFormBuilder().Build());
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task CreateEpisode_MissingTitle_Returns400()
    {
        var response = await SendFormAsync(
            HttpMethod.Post, "/api/podcast/episodes",
            new EpisodeFormBuilder { Title = "  " }.Build(), AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var messages = await ReadErrorMessagesAsync(response);
        messages.Should().Contain(m => m.Contains("Title is required", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CreateEpisode_MissingSpeakerName_Returns400()
    {
        var response = await SendFormAsync(
            HttpMethod.Post, "/api/podcast/episodes",
            new EpisodeFormBuilder { SpeakerName = "" }.Build(), AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var messages = await ReadErrorMessagesAsync(response);
        messages.Should().Contain(m => m.Contains("Speaker name is required", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CreateEpisode_MissingAudioFile_Returns400()
    {
        var response = await SendFormAsync(
            HttpMethod.Post, "/api/podcast/episodes",
            new EpisodeFormBuilder { Audio = null }.Build(), AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task CreateEpisode_RejectsDisallowedAudioExtension()
    {
        var response = await SendFormAsync(
            HttpMethod.Post, "/api/podcast/episodes",
            new EpisodeFormBuilder { Audio = ("sermon.exe", "audio/mpeg", [1, 2, 3]) }.Build(), AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var messages = await ReadErrorMessagesAsync(response);
        messages.Should().Contain(m => m.Contains("Invalid audio file extension", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CreateEpisode_RejectsDisallowedAudioContentType()
    {
        var response = await SendFormAsync(
            HttpMethod.Post, "/api/podcast/episodes",
            new EpisodeFormBuilder { Audio = ("sermon.mp3", "application/octet-stream", [1, 2, 3]) }.Build(), AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var messages = await ReadErrorMessagesAsync(response);
        messages.Should().Contain(m => m.Contains("content type", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(".mp3", "audio/mpeg")]
    [InlineData(".wav", "audio/wav")]
    [InlineData(".m4a", "audio/mp4")]
    [InlineData(".ogg", "audio/ogg")]
    public async Task CreateEpisode_AcceptsEveryAudioTypeTheFormAllows(string fileName, string contentType)
    {
        var (id, _) = await CreateEpisodeAsync(b => b.Audio = (fileName, contentType, TestDb.FakeMp3Bytes(fileName)));

        var dto = await GetEpisodeDtoAsync(id);
        dto["audioContentType"]!.GetValue<string>().Should().Be(contentType);
    }

    // ---- read ----

    [Fact]
    public async Task GetEpisode_UnknownId_Returns404()
    {
        var response = await GetAsync($"/api/podcast/episodes/{Guid.NewGuid()}");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetEpisode_InvalidGuidId_Returns400()
    {
        var response = await GetAsync("/api/podcast/episodes/not-a-guid");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GetEpisode_ScheduledInFuture_Returns404ForAnonymous()
    {
        await TestDb.SeedEpisodeAsync(Factory, ConnectionString, new TestDb.EpisodeSeed
        {
            Title = "Future Conference",
            PublishedAt = DateTime.UtcNow.AddDays(30),
            AudioFileName = "future-sermon.mp3",
        });
        var future = await RawSql.QueryFirstAsync<Guid>(ConnectionString,
            "SELECT id FROM podcast_episodes WHERE title = 'Future Conference'");

        (await GetAsync($"/api/podcast/episodes/{future}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetEpisodes_Anonymous_ExcludesFutureAndOrdersByPublishedAtDesc()
    {
        var newest = Guid.NewGuid();
        var middle = Guid.NewGuid();
        var oldest = Guid.NewGuid();
        await TestDb.SeedEpisodeAsync(Factory, ConnectionString, new TestDb.EpisodeSeed
        {
            Id = oldest, Title = "Oldest", PublishedAt = new DateTime(2024, 7, 7, 12, 0, 0, DateTimeKind.Utc), AudioFileName = "oldest.mp3",
        });
        await TestDb.SeedEpisodeAsync(Factory, ConnectionString, new TestDb.EpisodeSeed
        {
            Id = newest, Title = "Newest", PublishedAt = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc), AudioFileName = "newest.mp3",
        });
        await TestDb.SeedEpisodeAsync(Factory, ConnectionString, new TestDb.EpisodeSeed
        {
            Id = middle, Title = "Middle", PublishedAt = new DateTime(2026, 10, 4, 12, 0, 0, DateTimeKind.Utc), AudioFileName = "middle.mp3",
        });
        await TestDb.SeedEpisodeAsync(Factory, ConnectionString, new TestDb.EpisodeSeed
        {
            Title = "Future", PublishedAt = DateTime.UtcNow.AddDays(30), AudioFileName = "future.mp3",
        });

        var response = await GetAsync("/api/podcast/episodes");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var episodes = await ReadJsonArrayAsync(response);
        // HomeView's hero takes episodes[0] — order is a UI-visible contract.
        episodes.Select(e => e!["title"]!.GetValue<string>())
            .Should().ContainInOrder("Newest", "Middle", "Oldest");
        episodes.Count.Should().Be(3);
        AssertEpisodeDtoContract(episodes[0]);
    }

    [Fact]
    public async Task AdminListEpisodes_IncludesFutureEpisodes_AndRequiresAdmin()
    {
        await TestDb.SeedEpisodeAsync(Factory, ConnectionString, new TestDb.EpisodeSeed
        {
            Title = "Future Conference", PublishedAt = DateTime.UtcNow.AddDays(30), AudioFileName = "future.mp3",
        });

        (await GetAsync("/api/admin/podcast/episodes")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var response = await GetAsync("/api/admin/podcast/episodes", AdminToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var episodes = await ReadJsonArrayAsync(response);
        episodes.Should().ContainSingle(e => e!["title"]!.GetValue<string>() == "Future Conference");
        AssertEpisodeDtoContract(episodes[0]);
    }

    // ---- update ----

    [Fact]
    public async Task UpdateEpisode_MetadataOnly_Returns202WithUpdatedDto()
    {
        var (id, _) = await CreateEpisodeAsync(b =>
        {
            b.Title = "Original Title";
            b.SeriesName = "Original Series";
            b.Tags = "alpha";
        });
        var originalDto = await GetEpisodeDtoAsync(id);
        var originalCover = originalDto["coverImageUrl"]!.GetValue<string>();

        var form = new EpisodeFormBuilder
        {
            Id = id,
            Title = "Corrected Title",
            SpeakerTitle = "Pastor",
            SpeakerName = "James Parker",
            Description = "Updated description.",
            Scripture = "Psalm 23",
            SeriesName = "Psalms Series",
            PublishedAt = new DateTime(2026, 9, 6, 14, 0, 0, DateTimeKind.Utc),
            Tags = "psalm,comfort",
            Audio = null, // PodcastEditView only appends audioFile when replacing
        };

        var response = await SendFormAsync(HttpMethod.Put, $"/api/podcast/episodes/{id}", form.Build(), AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var dto = await ReadJsonObjectAsync(response);
        AssertEpisodeDtoContract(dto);
        dto["title"]!.GetValue<string>().Should().Be("Corrected Title");
        dto["speakerDisplay"]!.GetValue<string>().Should().Be("Pastor. James Parker");
        dto["description"]!.GetValue<string>().Should().Be("Updated description.");
        dto["scripture"]!.GetValue<string>().Should().Be("Psalm 23");
        dto["seriesName"]!.GetValue<string>().Should().Be("Psalms Series");
        dto["tags"]!.AsArray().Select(t => t!.GetValue<string>()).Should().BeEquivalentTo(["psalm", "comfort"]);

        // Placeholder covers are rebuilt from current metadata on every update.
        var newCover = dto["coverImageUrl"]!.GetValue<string>();
        newCover.Should().NotBe(originalCover);
        Directory.GetFiles(Factory.ImagesPath, "sermon-placeholder-*").Should().HaveCount(1, "the stale placeholder file is deleted");
    }

    [Fact]
    public async Task UpdateEpisode_KeepsCustomCoverWhenOnlyMetadataChanges()
    {
        var (id, _) = await CreateEpisodeAsync(b => b.Cover = ("custom.png", "image/png", EpisodeFormBuilder.PngBytes));
        var customCover = (await GetEpisodeDtoAsync(id))["coverImageUrl"]!.GetValue<string>();

        var form = new EpisodeFormBuilder { Id = id, Title = "Renamed Sermon", Audio = null };
        var response = await SendFormAsync(HttpMethod.Put, $"/api/podcast/episodes/{id}", form.Build(), AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var dto = await ReadJsonObjectAsync(response);
        dto["coverImageUrl"]!.GetValue<string>().Should().Be(customCover, "an uploaded cover is never replaced by a placeholder");
    }

    [Fact]
    public async Task UpdateEpisode_ReplacingAudio_ResetsTranscriptStateAndDeletesOldFiles()
    {
        var (id, _) = await CreateEpisodeAsync();
        var oldAudioFile = new DirectoryInfo(Factory.AudioPath).GetFiles("test-sermon_*").Single();

        // Arrange a completed transcript as if the pipeline had run.
        var transcriptPath = await TestDb.WriteTranscriptFileAsync(Factory, "old-transcript.txt", "Old transcript text.");
        await RawSql.ExecuteAsync(ConnectionString,
            """
            UPDATE podcast_episodes
            SET transcript_status = 'completed', transcript_file_path = @transcriptPath,
                assemblyai_transcript_id = 'some-id', description = 'Old summary.', summary_status = 'completed'
            WHERE id = @id
            """, new { transcriptPath, id });

        var newAudio = TestDb.FakeMp3Bytes("replacement.mp3");
        var form = new EpisodeFormBuilder
        {
            Id = id,
            Title = "Test Sermon",
            Audio = ("replacement.mp3", "audio/mpeg", newAudio),
        };

        var response = await SendFormAsync(HttpMethod.Put, $"/api/podcast/episodes/{id}", form.Build(), AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var dto = await ReadJsonObjectAsync(response);
        dto["transcriptStatus"]!.GetValue<string>().Should().Be("pending_submit");
        dto["transcriptUrl"].Should().BeNull();
        dto["summaryStatus"]!.GetValue<string>().Should().Be("none");
        dto["audioUrl"]!.GetValue<string>().Should().StartWith("/uploads/audio/replacement_");

        File.Exists(oldAudioFile.FullName).Should().BeFalse("the replaced audio file is deleted");
        File.Exists(transcriptPath).Should().BeFalse("the stale transcript file is deleted");
    }

    [Fact]
    public async Task UpdateEpisode_UnknownId_Returns404()
    {
        var form = new EpisodeFormBuilder { Id = Guid.NewGuid(), Audio = null };
        var response = await SendFormAsync(HttpMethod.Put, $"/api/podcast/episodes/{form.Id}", form.Build(), AdminToken);
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task UpdateEpisode_WithoutToken_Returns401()
    {
        var (id, _) = await CreateEpisodeAsync();
        var form = new EpisodeFormBuilder { Id = id, Audio = null };
        var response = await SendFormAsync(HttpMethod.Put, $"/api/podcast/episodes/{id}", form.Build());
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task UpdateEpisode_MissingTitle_Returns400()
    {
        var (id, _) = await CreateEpisodeAsync();
        var form = new EpisodeFormBuilder { Id = id, Title = "", Audio = null };
        var response = await SendFormAsync(HttpMethod.Put, $"/api/podcast/episodes/{id}", form.Build(), AdminToken);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // ---- delete ----

    [Fact]
    public async Task DeleteEpisode_RemovesRowAndAllFiles()
    {
        var (id, _) = await CreateEpisodeAsync();
        var dto = await GetEpisodeDtoAsync(id);
        var audioFile = Path.Combine(Factory.AudioPath, Path.GetFileName(dto["audioUrl"]!.GetValue<string>()));
        var coverFile = Path.Combine(Factory.ImagesPath, Path.GetFileName(dto["coverImageUrl"]!.GetValue<string>()));
        File.Exists(audioFile).Should().BeTrue();
        File.Exists(coverFile).Should().BeTrue();

        var response = await DeleteAsync($"/api/podcast/episodes/{id}", AdminToken);
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await GetAsync($"/api/podcast/episodes/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        File.Exists(audioFile).Should().BeFalse();
        File.Exists(coverFile).Should().BeFalse();
    }

    [Fact]
    public async Task DeleteEpisode_UnknownId_Returns404()
    {
        var response = await DeleteAsync($"/api/podcast/episodes/{Guid.NewGuid()}", AdminToken);
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DeleteEpisode_WithoutToken_Returns401()
    {
        var (id, _) = await CreateEpisodeAsync();
        var response = await DeleteAsync($"/api/podcast/episodes/{id}");
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
