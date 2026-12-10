using ChurchWebsite.Core.Interfaces;
using FastEndpoints;
using Microsoft.Extensions.Configuration;

namespace ChurchWebsite.Api.Endpoints.Podcast;

public class RegenerateCoverRequest
{
    public Guid Id { get; set; }
}

/// <summary>
/// Re-triggers cover generation for a single episode, rebuilding the
/// placeholder SVG from the episode's current metadata (title, speaker,
/// publish date). Useful after a title change or speaker-name correction
/// made outside the edit form, or when just this one cover file was lost.
/// Uploaded custom covers whose file exists are rejected (400) — replace
/// those via the edit form instead. A custom cover whose file is missing
/// is replaced with a generated placeholder.
/// </summary>
public class RegenerateCoverEndpoint(
    IPodcastEpisodeRepository repo,
    IFileStorageService fileStorage,
    ISermonPlaceholderImageGenerator placeholderGenerator,
    IConfiguration configuration,
    ILogger<RegenerateCoverEndpoint> logger) : Endpoint<RegenerateCoverRequest, PodcastEpisodeDto>
{
    public override void Configure()
    {
        Post("/api/podcast/episodes/{id}/regenerate-cover");
        Roles("Admin");
    }

    public override async Task HandleAsync(RegenerateCoverRequest req, CancellationToken ct)
    {
        var episode = await repo.GetByIdAsync(req.Id);
        if (episode is null)
        {
            await Send.NotFoundAsync(cancellation: ct);
            return;
        }

        var hasCustomCoverOnDisk = !string.IsNullOrWhiteSpace(episode.CoverImagePath)
            && !placeholderGenerator.IsPlaceholderImage(episode.CoverImagePath)
            && fileStorage.ImageFileExists(episode.CoverImagePath);

        if (hasCustomCoverOnDisk)
        {
            ThrowError("This sermon uses an uploaded cover image, which cannot be regenerated. Replace the cover from the edit screen instead.");
            return;
        }

        try
        {
            episode.CoverImagePath = await placeholderGenerator.GenerateAsync(episode, ct);
            await repo.UpdateCoverImagePathAsync(episode.Id, episode.CoverImagePath);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to regenerate cover image for episode {EpisodeId}.", episode.Id);
            ThrowError("Failed to regenerate the cover image. See the server log for details.");
            return;
        }

        logger.LogInformation("Regenerated placeholder cover for episode {EpisodeId} from current metadata.", episode.Id);

        var abbr = PodcastEpisodeMapper.LoadTitleAbbreviations(configuration);
        await Send.OkAsync(
            PodcastEpisodeMapper.ToDto(episode, fileStorage, abbr, configuration),
            cancellation: ct);
    }
}
