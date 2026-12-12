using Testcontainers.PostgreSql;
using Xunit;

namespace ChurchWebsite.Api.IntegrationTests.TestInfrastructure;

public static class TestCollections
{
    public const string Api = "Api";
    public const string Pipeline = "Pipeline";
}

/// <summary>
/// Shared fixture for endpoint tests: one throwaway PostgreSQL 16 container and one
/// API host with the transcription background poller DISABLED (statuses only change
/// when a test changes them).
/// </summary>
public class ApiFixture : IAsyncLifetime, ITestFixture
{
    private PostgreSqlContainer? _db;

    public string ConnectionString { get; private set; } = string.Empty;
    public ChurchWebsiteApiFactory Factory { get; private set; } = null!;
    public FakeTranscriptionService Transcription => Factory.Transcription;

    public async Task InitializeAsync()
    {
        _db = new PostgreSqlBuilder()
            .WithImage("postgres:16")
            .WithDatabase("church_website_itests")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();
        await _db.StartAsync();

        ConnectionString = _db.GetConnectionString();
        Factory = new ChurchWebsiteApiFactory(ConnectionString, runTranscriptionPoller: false);

        // Touching Services builds and starts the host, which runs DbInitializer
        // (schema creation + admin/home seeding) before any test executes.
        _ = Factory.Services;
    }

    public async Task DisposeAsync()
    {
        Factory?.Dispose();
        if (_db is not null)
        {
            await _db.DisposeAsync();
        }
    }
}

/// <summary>
/// Fixture for transcription pipeline tests: same as <see cref="ApiFixture"/> but the
/// real <c>TranscriptionProcessingService</c> background poller runs against the
/// <see cref="FakeTranscriptionService"/> (poll interval overridden to 1 second).
/// </summary>
public class PipelineFixture : IAsyncLifetime, ITestFixture
{
    private PostgreSqlContainer? _db;

    public string ConnectionString { get; private set; } = string.Empty;
    public ChurchWebsiteApiFactory Factory { get; private set; } = null!;
    public FakeTranscriptionService Transcription => Factory.Transcription;

    public async Task InitializeAsync()
    {
        _db = new PostgreSqlBuilder()
            .WithImage("postgres:16")
            .WithDatabase("church_website_itests_pipeline")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();
        await _db.StartAsync();

        ConnectionString = _db.GetConnectionString();
        Factory = new ChurchWebsiteApiFactory(ConnectionString, runTranscriptionPoller: true);
        _ = Factory.Services;
    }

    public async Task DisposeAsync()
    {
        Factory?.Dispose();
        if (_db is not null)
        {
            await _db.DisposeAsync();
        }
    }
}

[CollectionDefinition(TestCollections.Api)]
public class ApiCollection : ICollectionFixture<ApiFixture> { }

[CollectionDefinition(TestCollections.Pipeline)]
public class PipelineCollection : ICollectionFixture<PipelineFixture> { }
