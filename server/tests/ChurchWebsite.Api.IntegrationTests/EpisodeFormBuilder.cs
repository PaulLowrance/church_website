using System.Net.Http.Headers;
using ChurchWebsite.Api.IntegrationTests.TestInfrastructure;

namespace ChurchWebsite.Api.IntegrationTests;

/// <summary>
/// Builds multipart forms that mirror EXACTLY what the Vue UI sends
/// (PodcastCreateView / PodcastEditView / ImageUploadHelper field names).
/// </summary>
public class EpisodeFormBuilder
{
    public string Title { get; set; } = "Test Sermon";
    public string? SpeakerTitle { get; set; } = "Elder";
    public string SpeakerName { get; set; } = "John Miller";
    public string? Description { get; set; }
    public string? Scripture { get; set; }
    public string? SeriesName { get; set; }
    public DateTime PublishedAt { get; set; } = new(2026, 11, 1, 14, 0, 0, DateTimeKind.Utc);
    public string? Tags { get; set; }
    /// <summary>Only sent when set — the UI create form never sends it (no checkbox yet); tests set it explicitly.</summary>
    public bool? SkipTranscription { get; set; }
    /// <summary>Null omits the audio part entirely.</summary>
    public (string FileName, string ContentType, byte[] Bytes)? Audio { get; set; } =
        ("test-sermon.mp3", "audio/mpeg", TestDb.FakeMp3Bytes("test-sermon.mp3"));
    public (string FileName, string ContentType, byte[] Bytes)? Cover { get; set; }
    /// <summary>Set for update forms (PodcastEditView appends the id field).</summary>
    public Guid? Id { get; set; }

    public static byte[] PngBytes => Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    public MultipartFormDataContent Build()
    {
        var form = new MultipartFormDataContent();
        if (Id is { } id)
        {
            form.Add(new StringContent(id.ToString()), "id");
        }
        form.Add(new StringContent(Title), "title");
        if (!string.IsNullOrWhiteSpace(SpeakerTitle))
        {
            form.Add(new StringContent(SpeakerTitle), "speakerTitle");
        }
        form.Add(new StringContent(SpeakerName), "speakerName");
        if (!string.IsNullOrWhiteSpace(Description))
        {
            form.Add(new StringContent(Description), "description");
        }
        if (!string.IsNullOrWhiteSpace(Scripture))
        {
            form.Add(new StringContent(Scripture), "scripture");
        }
        if (!string.IsNullOrWhiteSpace(SeriesName))
        {
            form.Add(new StringContent(SeriesName), "seriesName");
        }
        form.Add(new StringContent(PublishedAt.ToString("o")), "publishedAt");
        if (!string.IsNullOrWhiteSpace(Tags))
        {
            form.Add(new StringContent(Tags), "tags");
        }
        if (SkipTranscription is { } skip)
        {
            form.Add(new StringContent(skip ? "true" : "false"), "skipTranscription");
        }
        if (Cover is { } cover)
        {
            form.Add(FilePart(cover.FileName, cover.ContentType, cover.Bytes), "coverImageFile", cover.FileName);
        }
        if (Audio is { } audio)
        {
            form.Add(FilePart(audio.FileName, audio.ContentType, audio.Bytes), "audioFile", audio.FileName);
        }
        return form;
    }

    private static StreamContent FilePart(string fileName, string contentType, byte[] bytes)
    {
        var content = new StreamContent(new MemoryStream(bytes));
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return content;
    }
}
