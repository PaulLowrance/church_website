using ChurchWebsite.Core.Interfaces;
using ChurchWebsite.Infrastructure.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace ChurchWebsite.Api.IntegrationTests.TestInfrastructure;

/// <summary>
/// Boots the real API (Program.cs, FastEndpoints, Dapper, DbInitializer) against a
/// Testcontainers PostgreSQL instance with:
/// <list type="bullet">
///   <item><description>AssemblyAI replaced by <see cref="FakeTranscriptionService"/> — no external calls, no cost;</description></item>
///   <item><description>AssemblyAI URLs pointed at a dead local port as defense-in-depth;</description></item>
///   <item><description>file storage redirected to a per-factory temp directory;</description></item>
///   <item><description>the background transcription poller removed (unless <c>runTranscriptionPoller</c>),</description></item>
/// </list>
/// so endpoint behavior is deterministic.
/// <para>
/// Configuration overrides are applied as <c>__</c>-delimited environment variables —
/// the same mechanism production deploys use — because Program.cs reads the connection
/// string, JWT key, and storage paths from <c>builder.Configuration</c> BEFORE
/// <c>Build()</c>, where <c>ConfigureAppConfiguration</c> callbacks have not run yet.
/// Env vars also load after user-secrets, guaranteeing a real local AssemblyAI key
/// can never leak into a test run.
/// </para>
/// </summary>
public class ChurchWebsiteApiFactory : WebApplicationFactory<Program>
{
    private readonly bool _runTranscriptionPoller;

    public const string TestJwtKey = "IntegrationTestSigningKey-PleaseDoNotUseInProd!";
    public const string TestChurchName = "Integration Test Church";
    public const string TestPodcastBaseUrl = "https://podcast.example.org";
    public const string TestPodcastTitle = "Integration Test Sermon Feed";
    public const string TestPodcastDescription = "Sermons from the integration test church";
    public const string TestPodcastAuthor = "Test Church Author";

    /// <summary>The controllable fake that replaces the AssemblyAI service.</summary>
    public FakeTranscriptionService Transcription { get; } = new();

    /// <summary>Root of the temp file-storage tree used by this factory instance.</summary>
    public string StorageRoot { get; }

    public string AudioPath => Path.Combine(StorageRoot, "audio");
    public string ImagesPath => Path.Combine(StorageRoot, "images");
    public string TranscriptsPath => Path.Combine(StorageRoot, "transcripts");

    /// <summary>The git-tracked default image assets copied into <see cref="ImagesPath"/>.</summary>
    public static readonly string[] DefaultImageAssets =
    [
        "bhpbc-header-footer.svg",
        "bhpbc-sermon-placeholder.svg",
    ];

    public ChurchWebsiteApiFactory(string connectionString, bool runTranscriptionPoller)
    {
        _runTranscriptionPoller = runTranscriptionPoller;

        StorageRoot = Path.Combine(Path.GetTempPath(), "churchwebsite-itests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(AudioPath);
        Directory.CreateDirectory(ImagesPath);
        Directory.CreateDirectory(TranscriptsPath);

        // Mirror production: the default cover/header assets live in the images storage dir.
        foreach (var asset in DefaultImageAssets)
        {
            var source = Path.Combine(RepoPaths.DefaultImagesDir, asset);
            if (File.Exists(source))
            {
                File.Copy(source, Path.Combine(ImagesPath, asset), overwrite: true);
            }
        }

        ApplyConfigurationEnvironment(connectionString);
    }

    private void ApplyConfigurationEnvironment(string connectionString)
    {
        Set("ASPNETCORE_ENVIRONMENT", "Development");

        // Program.cs reads "churchwebsite" (Aspire-injected name) first.
        Set("ConnectionStrings__churchwebsite", connectionString);
        Set("ConnectionStrings__DefaultConnection", connectionString);

        Set("Jwt__Key", TestJwtKey);
        Set("Jwt__Issuer", "ChurchWebsite");
        Set("Jwt__Audience", "ChurchWebsiteUsers");

        // Absolute temp paths — Program.cs keeps rooted paths as-is.
        Set("Storage__AudioPath", AudioPath);
        Set("Storage__PublicPath", "/uploads/audio");
        Set("Storage__ImagesPath", ImagesPath);
        Set("Storage__ImagesPublicPath", "/uploads/images");
        Set("Storage__TranscriptPath", TranscriptsPath);
        Set("Storage__TranscriptPublicPath", "/uploads/transcripts");
        Set("Storage__DefaultCoverImage", "bhpbc-sermon-placeholder.svg");

        // Hard guarantees that AssemblyAI is never contacted: a bogus key (env vars
        // override user-secrets/appsettings) plus dead URLs on the discard port.
        Set("AssemblyAI__ApiKey", "integration-test-not-a-real-key");
        Set("AssemblyAI__BaseUrl", "http://127.0.0.1:9");
        Set("AssemblyAI__LlmGatewayUrl", "http://127.0.0.1:9");
        Set("AssemblyAI__PollIntervalSeconds", "1");

        Set("Podcast__BaseUrl", TestPodcastBaseUrl);
        Set("Podcast__Title", TestPodcastTitle);
        Set("Podcast__Description", TestPodcastDescription);
        Set("Podcast__Author", TestPodcastAuthor);
        Set("Podcast__Category", "Religion & Spirituality");

        Set("Site__ChurchName", TestChurchName);

        static void Set(string name, string value) => Environment.SetEnvironmentVariable(name, value);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        builder.ConfigureTestServices(services =>
        {
            // Swap the AssemblyAI implementation for the in-memory fake.
            services.RemoveAll<ITranscriptionService>();
            services.AddSingleton<ITranscriptionService>(Transcription);

            if (!_runTranscriptionPoller)
            {
                // Endpoint tests need the background poller out of the way so
                // transcript statuses only change when a test says so.
                var pollerDescriptors = services
                    .Where(d => d.ServiceType == typeof(IHostedService)
                                && d.ImplementationType == typeof(TranscriptionProcessingService))
                    .ToList();
                foreach (var descriptor in pollerDescriptors)
                {
                    services.Remove(descriptor);
                }
            }
        });
    }

    /// <summary>
    /// Deletes every generated file under the temp storage tree except the
    /// git-tracked default assets, so each test starts from a clean slate.
    /// </summary>
    public void CleanGeneratedUploads()
    {
        CleanDir(AudioPath);
        CleanDir(ImagesPath);
        CleanDir(TranscriptsPath);

        static void CleanDir(string dir)
        {
            if (!Directory.Exists(dir))
            {
                return;
            }
            foreach (var file in Directory.GetFiles(dir))
            {
                if (!DefaultImageAssets.Contains(Path.GetFileName(file)))
                {
                    File.Delete(file);
                }
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            try
            {
                if (Directory.Exists(StorageRoot))
                {
                    Directory.Delete(StorageRoot, recursive: true);
                }
            }
            catch (IOException)
            {
                // Best-effort cleanup of temp files.
            }
        }
    }
}
