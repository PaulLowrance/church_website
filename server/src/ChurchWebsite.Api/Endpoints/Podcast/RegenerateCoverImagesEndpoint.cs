using ChurchWebsite.Core.Interfaces;
using FastEndpoints;

namespace ChurchWebsite.Api.Endpoints.Podcast;

public class RegenerateCoverImagesRequest
{
    /// <summary>
    /// When true, rebuild every generated placeholder cover even if its file
    /// still exists (e.g. after a design change to the generator). When false
    /// (default), only covers whose files are missing from storage are rebuilt.
    /// </summary>
    public bool Force { get; set; }
}

public class CoverRegenerationError
{
    public Guid EpisodeId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Error { get; set; } = string.Empty;
}

public class RegenerateCoverImagesResponse
{
    public int TotalEpisodes { get; set; }
    public int Regenerated { get; set; }
    public int ReplacedMissingCustomCovers { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public List<CoverRegenerationError> Errors { get; set; } = [];
}

/// <summary>
/// Batch re-trigger for sermon cover image generation. Recovers environments
/// where generated placeholder SVGs were lost from Storage:ImagesPath (the DB
/// still references them), and optionally rebuilds all placeholders so design
/// changes to <c>SermonPlaceholderImageGenerator</c> can be applied retroactively.
/// Custom uploaded covers are never touched while their file exists; a custom
/// cover whose file is lost is replaced with a generated placeholder (the
/// original cannot be recovered) and reported separately.
/// </summary>
public class RegenerateCoverImagesEndpoint(
    IPodcastEpisodeRepository repo,
    IFileStorageService fileStorage,
    ISermonPlaceholderImageGenerator placeholderGenerator,
    ILogger<RegenerateCoverImagesEndpoint> logger)
    : Endpoint<RegenerateCoverImagesRequest, RegenerateCoverImagesResponse>
{
    private const int MaxReportedErrors = 20;

    public override void Configure()
    {
        Post("/api/admin/podcast/episodes/regenerate-covers");
        Roles("Admin");
    }

    public override async Task HandleAsync(RegenerateCoverImagesRequest req, CancellationToken ct)
    {
        var episodes = (await repo.GetAllAsync()).ToList();
        var response = new RegenerateCoverImagesResponse { TotalEpisodes = episodes.Count };

        foreach (var episode in episodes)
        {
            ct.ThrowIfCancellationRequested();

            var hasCover = !string.IsNullOrWhiteSpace(episode.CoverImagePath);
            var isPlaceholder = placeholderGenerator.IsPlaceholderImage(episode.CoverImagePath);
            var fileExists = hasCover && fileStorage.ImageFileExists(episode.CoverImagePath!);

            var shouldRegenerate = !hasCover
                || (isPlaceholder && (!fileExists || req.Force))
                || (!isPlaceholder && !fileExists);

            if (!shouldRegenerate)
            {
                response.Skipped++;
                continue;
            }

            try
            {
                var wasCustomCover = hasCover && !isPlaceholder;
                var newPath = await placeholderGenerator.GenerateAsync(episode, ct);
                await repo.UpdateCoverImagePathAsync(episode.Id, newPath);

                if (wasCustomCover)
                {
                    response.ReplacedMissingCustomCovers++;
                    logger.LogWarning(
                        "Custom cover file for episode {EpisodeId} was missing from storage; replaced with a generated placeholder.",
                        episode.Id);
                }
                else
                {
                    response.Regenerated++;
                }
            }
            catch (Exception ex)
            {
                response.Failed++;
                if (response.Errors.Count < MaxReportedErrors)
                {
                    response.Errors.Add(new CoverRegenerationError
                    {
                        EpisodeId = episode.Id,
                        Title = episode.Title,
                        Error = ex.Message,
                    });
                }
                logger.LogError(ex, "Failed to regenerate cover image for episode {EpisodeId}.", episode.Id);
            }
        }

        logger.LogInformation(
            "Cover regeneration finished (force={Force}): total={Total} regenerated={Regenerated} replacedMissingCustom={Replaced} skipped={Skipped} failed={Failed}",
            req.Force, response.TotalEpisodes, response.Regenerated, response.ReplacedMissingCustomCovers, response.Skipped, response.Failed);

        await Send.OkAsync(response, cancellation: ct);
    }
}
