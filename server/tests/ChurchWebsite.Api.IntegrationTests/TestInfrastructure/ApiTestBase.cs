using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Xunit;

namespace ChurchWebsite.Api.IntegrationTests.TestInfrastructure;

/// <summary>Common surface shared by <see cref="ApiFixture"/> and <see cref="PipelineFixture"/>.</summary>
public interface ITestFixture
{
    string ConnectionString { get; }
    ChurchWebsiteApiFactory Factory { get; }
    FakeTranscriptionService Transcription { get; }
}

/// <summary>
/// Shared plumbing for integration tests. Resets the database and file storage
/// before every test, then logs in as the seeded superadmin so
/// <see cref="AdminToken"/> is ready to use.
/// </summary>
public abstract class ApiTestBaseCore<TFixture> : IAsyncLifetime where TFixture : ITestFixture
{
    protected TFixture Fixture { get; }
    protected ChurchWebsiteApiFactory Factory => Fixture.Factory;
    protected FakeTranscriptionService FakeTranscription => Fixture.Transcription;
    protected string ConnectionString => Fixture.ConnectionString;
    protected HttpClient Client { get; private set; } = null!;
    protected string AdminToken { get; private set; } = string.Empty;

    protected ApiTestBaseCore(TFixture fixture)
    {
        Fixture = fixture;
    }

    public virtual async Task InitializeAsync()
    {
        await TestDb.ResetAsync(ConnectionString);
        Factory.CleanGeneratedUploads();
        FakeTranscription.Reset();
        Client = Factory.CreateClient();
        AdminToken = await LoginAsync(TestDb.AdminUsername, TestDb.AdminPassword);
    }

    public virtual Task DisposeAsync()
    {
        Client?.Dispose();
        return Task.CompletedTask;
    }

    // ---- auth helpers ----

    protected async Task<string> LoginAsync(string username, string password)
    {
        var response = await Client.PostAsJsonAsync("/api/auth/login", new { username, password });
        response.EnsureSuccessStatusCode();
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        return json["token"]!.GetValue<string>();
    }

    protected Task<HttpResponseMessage> GetAsync(string url, string? token = null) =>
        SendAsync(HttpMethod.Get, url, token);

    protected Task<HttpResponseMessage> DeleteAsync(string url, string? token = null) =>
        SendAsync(HttpMethod.Delete, url, token);

    protected Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string? token = null, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        if (content is not null)
        {
            request.Content = content;
        }
        return Client.SendAsync(request);
    }

    protected Task<HttpResponseMessage> PostJsonAsync(string url, object? body, string? token = null) =>
        SendAsync(HttpMethod.Post, url, token, JsonContent.Create(body));

    protected Task<HttpResponseMessage> PutJsonAsync(string url, object? body, string? token = null) =>
        SendAsync(HttpMethod.Put, url, token, JsonContent.Create(body));

    /// <summary>Sends a multipart form (episode create/update, image upload).</summary>
    protected Task<HttpResponseMessage> SendFormAsync(HttpMethod method, string url, MultipartFormDataContent form, string? token = null) =>
        SendAsync(method, url, token, form);

    // ---- json helpers ----

    protected static async Task<JsonObject> ReadJsonObjectAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        var node = JsonNode.Parse(body);
        node.Should().NotBeNull($"expected a JSON body but got: {body}");
        return node!.AsObject();
    }

    protected static async Task<JsonArray> ReadJsonArrayAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        var node = JsonNode.Parse(body);
        node.Should().NotBeNull($"expected a JSON body but got: {body}");
        return node!.AsArray();
    }

    /// <summary>
    /// Reads the FastEndpoints 400 error payload ({ errors: { key: [messages] } })
    /// that the UI surfaces via <c>err.response.data.errors</c>.
    /// </summary>
    protected static async Task<List<string>> ReadErrorMessagesAsync(HttpResponseMessage response)
    {
        var json = await ReadJsonObjectAsync(response);
        var messages = new List<string>();
        if (json["errors"] is JsonObject errors)
        {
            foreach (var kvp in errors)
            {
                if (kvp.Value is JsonArray array)
                {
                    messages.AddRange(array.Select(v => v?.GetValue<string>() ?? string.Empty));
                }
                else
                {
                    messages.Add(kvp.Value?.ToString() ?? string.Empty);
                }
            }
        }
        if (json["message"] is { } message)
        {
            messages.Add(message.GetValue<string>());
        }
        return messages;
    }

    /// <summary>
    /// Asserts the episode DTO exposes every camelCase property the Vue UI reads
    /// (PodcastListView, SermonDetailView, PodcastAdminView, PodcastEditView, HomeView hero).
    /// </summary>
    protected static void AssertEpisodeDtoContract(JsonNode? dto)
    {
        dto.Should().NotBeNull();
        var obj = dto!.AsObject();
        var required = new[]
        {
            "id", "title", "speakerTitle", "speakerName", "speakerDisplay",
            "description", "scripture", "seriesName",
            "audioUrl", "audioFileName", "coverImageUrl", "audioFileSize", "audioContentType",
            "publishedAt", "createdAt",
            "transcriptStatus", "transcriptUrl", "transcriptError",
            "summaryStatus", "summaryError", "tags",
        };
        foreach (var property in required)
        {
            obj.ContainsKey(property).Should().BeTrue($"the UI reads '{property}' from the episode DTO");
        }
    }

    /// <summary>GETs an episode DTO and fails on non-success status.</summary>
    protected async Task<JsonObject> GetEpisodeDtoAsync(Guid id, string? token = null)
    {
        var response = await GetAsync($"/api/podcast/episodes/{id}", token);
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        return await ReadJsonObjectAsync(response);
    }

    protected static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}

/// <summary>Base for endpoint tests (transcription poller disabled).</summary>
[Collection(TestCollections.Api)]
public abstract class ApiTestBase(ApiFixture fixture) : ApiTestBaseCore<ApiFixture>(fixture);

/// <summary>Base for transcription pipeline tests (poller enabled, fake service).</summary>
[Collection(TestCollections.Pipeline)]
public abstract class PipelineTestBase(PipelineFixture fixture) : ApiTestBaseCore<PipelineFixture>(fixture);
