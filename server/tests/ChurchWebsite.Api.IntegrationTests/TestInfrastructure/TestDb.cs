using System.Text;
using Dapper;
using Npgsql;

namespace ChurchWebsite.Api.IntegrationTests.TestInfrastructure;

/// <summary>
/// Direct database seeding/resetting for integration tests. Talks to the same
/// Testcontainers PostgreSQL the API uses, so tests can arrange states that
/// would otherwise require the (deliberately disabled) transcription pipeline.
/// </summary>
public static class TestDb
{
    public const string AdminUsername = "admin";
    public const string AdminPassword = "testing123";

    /// <summary>Wipes all rows and re-seeds the superadmin + home page (mirrors DbInitializer).</summary>
    public static async Task ResetAsync(string connectionString)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();

        await conn.ExecuteAsync("""
            DELETE FROM episode_tags;
            DELETE FROM podcast_episodes;
            DELETE FROM pages;
            DELETE FROM users;
            """);

        await conn.ExecuteAsync(
            "INSERT INTO users (id, username, password_hash, role, created_at) VALUES (@id, @username, @hash, 'Admin', @now)",
            new
            {
                id = Guid.NewGuid(),
                username = AdminUsername,
                hash = BCrypt.Net.BCrypt.HashPassword(AdminPassword),
                now = DateTime.UtcNow,
            });

        await conn.ExecuteAsync(
            """
            INSERT INTO pages (id, slug, title, body, content_type, is_published, show_in_nav, nav_title, updated_at)
            VALUES (@id, 'home', 'Welcome to Our Church',
                    '<h1>Welcome</h1><p>This is the home page for our church website.</p>',
                    'wysiwyg', TRUE, TRUE, 'Welcome', @now)
            """,
            new { id = Guid.NewGuid(), now = DateTime.UtcNow });
    }

    public record PageSeed
    {
        public Guid Id { get; init; } = Guid.NewGuid();
        public string Slug { get; init; } = "seeded-page";
        public string Title { get; init; } = "Seeded Page";
        public string Body { get; init; } = "<p>Seeded body.</p>";
        public string ContentType { get; init; } = "wysiwyg";
        public bool IsPublished { get; init; } = true;
        public bool ShowInNav { get; init; } = true;
        public string? NavTitle { get; init; }
        public DateTime UpdatedAt { get; init; } = DateTime.UtcNow;
    }

    public static async Task SeedPageAsync(string connectionString, PageSeed page)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.ExecuteAsync(
            """
            INSERT INTO pages (id, slug, title, body, content_type, is_published, show_in_nav, nav_title, updated_at)
            VALUES (@Id, @Slug, @Title, @Body, @ContentType, @IsPublished, @ShowInNav, @NavTitle, @UpdatedAt)
            """,
            new
            {
                page.Id,
                page.Slug,
                page.Title,
                page.Body,
                page.ContentType,
                page.IsPublished,
                page.ShowInNav,
                NavTitle = string.IsNullOrWhiteSpace(page.NavTitle) ? page.Title : page.NavTitle,
                page.UpdatedAt,
            });
    }

    public record EpisodeSeed
    {
        public Guid Id { get; init; } = Guid.NewGuid();
        public string Title { get; init; } = "Seeded Sermon";
        public string? SpeakerTitle { get; init; }
        public string SpeakerName { get; init; } = "Seeded Speaker";
        public string? Description { get; init; }
        public string? Scripture { get; init; }
        public string? SeriesName { get; init; }
        public DateTime PublishedAt { get; init; } = new(2026, 1, 4, 15, 0, 0, DateTimeKind.Utc);
        public string AudioFileName { get; init; } = "seeded-sermon.mp3";
        public string AudioContentType { get; init; } = "audio/mpeg";
        public string? CoverImagePath { get; init; }
        public string TranscriptStatus { get; init; } = "none";
        public string? TranscriptFilePath { get; init; }
        public string? AssemblyAiTranscriptId { get; init; }
        public string? TranscriptError { get; init; }
        public string SummaryStatus { get; init; } = "none";
        public string? SummaryError { get; init; }
        public IReadOnlyList<string> Tags { get; init; } = [];
        /// <summary>When true (default) a small audio file is created on disk so static serving works.</summary>
        public bool CreateAudioFile { get; init; } = true;
    }

    /// <summary>Inserts an episode (plus tags and on-disk audio file) directly into the test database.</summary>
    public static async Task SeedEpisodeAsync(ChurchWebsiteApiFactory factory, string connectionString, EpisodeSeed episode)
    {
        var audioFilePath = Path.Combine(factory.AudioPath, episode.AudioFileName);
        long audioFileSize = 0;
        if (episode.CreateAudioFile)
        {
            var bytes = FakeMp3Bytes(episode.AudioFileName);
            await File.WriteAllBytesAsync(audioFilePath, bytes);
            audioFileSize = bytes.Length;
        }

        await using var conn = new NpgsqlConnection(connectionString);
        var now = DateTime.UtcNow;
        await conn.ExecuteAsync(
            """
            INSERT INTO podcast_episodes (
                id, title, speaker_title, speaker_name, description, scripture, series_name,
                audio_file_path, audio_file_name, audio_file_size, audio_content_type,
                published_at, created_at, updated_at,
                transcript_status, transcript_file_path, assemblyai_transcript_id, transcript_error,
                summary_status, summary_error, cover_image_path)
            VALUES (
                @Id, @Title, @SpeakerTitle, @SpeakerName, @Description, @Scripture, @SeriesName,
                @AudioFilePath, @AudioFileName, @AudioFileSize, @AudioContentType,
                @PublishedAt, @CreatedAt, @UpdatedAt,
                @TranscriptStatus, @TranscriptFilePath, @AssemblyAiTranscriptId, @TranscriptError,
                @SummaryStatus, @SummaryError, @CoverImagePath)
            """,
            new
            {
                episode.Id,
                episode.Title,
                episode.SpeakerTitle,
                episode.SpeakerName,
                episode.Description,
                episode.Scripture,
                episode.SeriesName,
                AudioFilePath = audioFilePath,
                episode.AudioFileName,
                AudioFileSize = audioFileSize,
                episode.AudioContentType,
                episode.PublishedAt,
                CreatedAt = now,
                UpdatedAt = now,
                episode.TranscriptStatus,
                episode.TranscriptFilePath,
                episode.AssemblyAiTranscriptId,
                episode.TranscriptError,
                episode.SummaryStatus,
                episode.SummaryError,
                episode.CoverImagePath,
            });

        foreach (var tag in episode.Tags)
        {
            await conn.ExecuteAsync(
                "INSERT INTO episode_tags (episode_id, tag) VALUES (@episodeId, @tag)",
                new { episodeId = episode.Id, tag });
        }
    }

    /// <summary>Writes a transcript text file into the factory's transcript storage and returns its absolute path.</summary>
    public static async Task<string> WriteTranscriptFileAsync(ChurchWebsiteApiFactory factory, string fileName, string text)
    {
        var path = Path.Combine(factory.TranscriptsPath, fileName);
        await File.WriteAllTextAsync(path, text, Encoding.UTF8);
        return path;
    }

    /// <summary>Small deterministic byte payload that passes the audio validator (name/type/size checks).</summary>
    public static byte[] FakeMp3Bytes(string fileName) =>
        Encoding.ASCII.GetBytes($"ID3FAKEMP3DATA::{fileName}::{new string('x', 64)}");
}
