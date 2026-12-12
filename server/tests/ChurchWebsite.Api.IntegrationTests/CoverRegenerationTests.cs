using System.Net;
using ChurchWebsite.Api.IntegrationTests.TestInfrastructure;
using FluentAssertions;
using Xunit;

namespace ChurchWebsite.Api.IntegrationTests;

/// <summary>
/// Single-episode and batch cover regeneration endpoints
/// (POST /api/podcast/episodes/{id}/regenerate-cover — AdminView row button —
/// and POST /api/admin/podcast/episodes/regenerate-covers — script-only batch).
/// Both are free operations with no external calls.
/// </summary>
public class CoverRegenerationTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private async Task<Guid> CreateEpisodeAsync(Action<EpisodeFormBuilder>? customize = null)
    {
        var builder = new EpisodeFormBuilder { SkipTranscription = true };
        customize?.Invoke(builder);
        var response = await SendFormAsync(HttpMethod.Post, "/api/podcast/episodes", builder.Build(), AdminToken);
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var json = await ReadJsonObjectAsync(response);
        return Guid.Parse(json["id"]!.GetValue<string>());
    }

    private static string FileNameFromUrl(string url) => Path.GetFileName(url);

    // ---- single episode ----

    [Fact]
    public async Task RegenerateCover_ForPlaceholderCover_RebuildsFileFromCurrentMetadata()
    {
        var id = await CreateEpisodeAsync(b => b.Title = "Original Title");
        var originalUrl = (await GetEpisodeDtoAsync(id))["coverImageUrl"]!.GetValue<string>();

        // Simulate the placeholder file being lost from disk.
        File.Delete(Path.Combine(Factory.ImagesPath, FileNameFromUrl(originalUrl)));

        var response = await PostJsonAsync($"/api/podcast/episodes/{id}/regenerate-cover", new { }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await ReadJsonObjectAsync(response);
        AssertEpisodeDtoContract(dto);
        var newUrl = dto["coverImageUrl"]!.GetValue<string>();
        newUrl.Should().Match("/uploads/images/sermon-placeholder-*" + id.ToString("N") + "_*.svg");

        File.Exists(Path.Combine(Factory.ImagesPath, FileNameFromUrl(newUrl))).Should().BeTrue();
        (await GetAsync(newUrl)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task RegenerateCover_ForCustomCoverWithFile_Returns400()
    {
        var id = await CreateEpisodeAsync(b => b.Cover = ("custom.png", "image/png", EpisodeFormBuilder.PngBytes));
        var customUrl = (await GetEpisodeDtoAsync(id))["coverImageUrl"]!.GetValue<string>();

        var response = await PostJsonAsync($"/api/podcast/episodes/{id}/regenerate-cover", new { }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var messages = await ReadErrorMessagesAsync(response);
        messages.Should().Contain(m => m.Contains("uploaded cover image", StringComparison.OrdinalIgnoreCase));

        // The custom cover is untouched.
        (await GetEpisodeDtoAsync(id))["coverImageUrl"]!.GetValue<string>().Should().Be(customUrl);
    }

    [Fact]
    public async Task RegenerateCover_ForCustomCoverWithLostFile_ReplacesWithPlaceholder()
    {
        var id = await CreateEpisodeAsync(b => b.Cover = ("custom.png", "image/png", EpisodeFormBuilder.PngBytes));
        var customUrl = (await GetEpisodeDtoAsync(id))["coverImageUrl"]!.GetValue<string>();
        File.Delete(Path.Combine(Factory.ImagesPath, FileNameFromUrl(customUrl)));

        var response = await PostJsonAsync($"/api/podcast/episodes/{id}/regenerate-cover", new { }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await ReadJsonObjectAsync(response);
        dto["coverImageUrl"]!.GetValue<string>().Should().StartWith("/uploads/images/sermon-placeholder-");
    }

    [Fact]
    public async Task RegenerateCover_UnknownEpisode_Returns404()
    {
        var response = await PostJsonAsync($"/api/podcast/episodes/{Guid.NewGuid()}/regenerate-cover", new { }, AdminToken);
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task RegenerateCover_WithoutToken_Returns401()
    {
        var id = await CreateEpisodeAsync();
        var response = await PostJsonAsync($"/api/podcast/episodes/{id}/regenerate-cover", new { });
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ---- batch (emergency, script-only) ----

    [Fact]
    public async Task BatchRegenerate_DefaultMode_RebuildsOnlyMissingFiles()
    {
        var healthy = await CreateEpisodeAsync(b => b.Title = "Healthy Placeholder");
        var lostPlaceholder = await CreateEpisodeAsync(b => b.Title = "Lost Placeholder");
        var lostCustom = await CreateEpisodeAsync(b =>
        {
            b.Title = "Lost Custom Cover";
            b.Cover = ("custom.png", "image/png", EpisodeFormBuilder.PngBytes);
        });

        var healthyUrl = (await GetEpisodeDtoAsync(healthy))["coverImageUrl"]!.GetValue<string>();
        File.Delete(Path.Combine(Factory.ImagesPath, FileNameFromUrl((await GetEpisodeDtoAsync(lostPlaceholder))["coverImageUrl"]!.GetValue<string>())));
        File.Delete(Path.Combine(Factory.ImagesPath, FileNameFromUrl((await GetEpisodeDtoAsync(lostCustom))["coverImageUrl"]!.GetValue<string>())));

        var response = await PostJsonAsync("/api/admin/podcast/episodes/regenerate-covers", new { force = false }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await ReadJsonObjectAsync(response);
        json["totalEpisodes"]!.GetValue<int>().Should().Be(3);
        json["regenerated"]!.GetValue<int>().Should().Be(1);
        json["replacedMissingCustomCovers"]!.GetValue<int>().Should().Be(1);
        json["skipped"]!.GetValue<int>().Should().Be(1);
        json["failed"]!.GetValue<int>().Should().Be(0);
        json["errors"]!.AsArray().Should().BeEmpty();

        // The healthy cover keeps its exact path; the others now resolve on disk.
        (await GetEpisodeDtoAsync(healthy))["coverImageUrl"]!.GetValue<string>().Should().Be(healthyUrl);
        foreach (var id in new[] { lostPlaceholder, lostCustom })
        {
            var url = (await GetEpisodeDtoAsync(id))["coverImageUrl"]!.GetValue<string>();
            url.Should().StartWith("/uploads/images/sermon-placeholder-");
            File.Exists(Path.Combine(Factory.ImagesPath, FileNameFromUrl(url))).Should().BeTrue();
        }
    }

    [Fact]
    public async Task BatchRegenerate_ForceMode_RebuildsEveryPlaceholderButNeverCustomCovers()
    {
        var placeholder = await CreateEpisodeAsync(b => b.Title = "Placeholder Episode");
        var custom = await CreateEpisodeAsync(b =>
        {
            b.Title = "Custom Episode";
            b.Cover = ("custom.png", "image/png", EpisodeFormBuilder.PngBytes);
        });
        var originalPlaceholderUrl = (await GetEpisodeDtoAsync(placeholder))["coverImageUrl"]!.GetValue<string>();
        var originalCustomUrl = (await GetEpisodeDtoAsync(custom))["coverImageUrl"]!.GetValue<string>();

        var response = await PostJsonAsync("/api/admin/podcast/episodes/regenerate-covers", new { force = true }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await ReadJsonObjectAsync(response);
        json["totalEpisodes"]!.GetValue<int>().Should().Be(2);
        json["regenerated"]!.GetValue<int>().Should().Be(1);
        json["skipped"]!.GetValue<int>().Should().Be(1);

        (await GetEpisodeDtoAsync(placeholder))["coverImageUrl"]!.GetValue<string>()
            .Should().NotBe(originalPlaceholderUrl, "force rebuilds placeholders even when the file exists");
        (await GetEpisodeDtoAsync(custom))["coverImageUrl"]!.GetValue<string>()
            .Should().Be(originalCustomUrl, "custom covers with an existing file are never touched");
    }

    [Fact]
    public async Task BatchRegenerate_WithoutToken_Returns401()
    {
        var response = await PostJsonAsync("/api/admin/podcast/episodes/regenerate-covers", new { force = false });
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
