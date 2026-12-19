using System.Net;
using ChurchWebsite.Api.IntegrationTests.TestInfrastructure;
using FluentAssertions;
using Xunit;

namespace ChurchWebsite.Api.IntegrationTests;

/// <summary>
/// Public episode listing filters. PodcastListView builds the query string from
/// its sidebar (series / speaker / scripture / year / search), so parameter names,
/// match semantics, and result ordering are UI-visible contracts.
/// </summary>
public class PodcastEpisodeFilterTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private static readonly Guid ShepherdId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid WeaknessId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid BaptismId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid SupperId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();

        await TestDb.SeedEpisodeAsync(Factory, ConnectionString, new TestDb.EpisodeSeed
        {
            Id = ShepherdId,
            Title = "The Shepherd's Voice",
            SpeakerTitle = "Elder",
            SpeakerName = "John Miller",
            Description = "Comfort for the flock from the Good Shepherd passage.",
            Scripture = "John 10:1-18",
            SeriesName = "Gospel of John",
            PublishedAt = new DateTime(2026, 11, 1, 14, 0, 0, DateTimeKind.Utc),
            AudioFileName = "shepherds-voice.mp3",
            Tags = ["shepherd", "comfort"],
        });
        await TestDb.SeedEpisodeAsync(Factory, ConnectionString, new TestDb.EpisodeSeed
        {
            Id = WeaknessId,
            Title = "Strength in Weakness",
            SpeakerName = "James Parker",
            Scripture = "2 Corinthians 12:9, and 12:10",
            SeriesName = "Second Corinthians",
            PublishedAt = new DateTime(2026, 10, 4, 14, 0, 0, DateTimeKind.Utc),
            AudioFileName = "strength-in-weakness.mp3",
        });
        await TestDb.SeedEpisodeAsync(Factory, ConnectionString, new TestDb.EpisodeSeed
        {
            Id = BaptismId,
            Title = "Baptism of Christ",
            SpeakerTitle = "Elder",
            SpeakerName = "John Miller",
            Scripture = "Matthew 3:13-17",
            SeriesName = "Gospel of Matthew",
            PublishedAt = new DateTime(2025, 3, 9, 14, 0, 0, DateTimeKind.Utc),
            AudioFileName = "baptism-of-christ.mp3",
        });
        await TestDb.SeedEpisodeAsync(Factory, ConnectionString, new TestDb.EpisodeSeed
        {
            Id = SupperId,
            Title = "The Lord's Supper",
            SpeakerTitle = "Deacon",
            SpeakerName = "Robert Hall",
            PublishedAt = new DateTime(2024, 7, 7, 14, 0, 0, DateTimeKind.Utc),
            AudioFileName = "lords-supper.mp3",
        });
        await TestDb.SeedEpisodeAsync(Factory, ConnectionString, new TestDb.EpisodeSeed
        {
            Title = "Future Conference",
            PublishedAt = DateTime.UtcNow.AddYears(2),
            AudioFileName = "future.mp3",
        });
    }

    private async Task<List<string>> ListTitlesAsync(string query)
    {
        var response = await GetAsync($"/api/podcast/episodes{query}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var episodes = await ReadJsonArrayAsync(response);
        return [.. episodes.Select(e => e!["title"]!.GetValue<string>())];
    }

    [Fact]
    public async Task NoFilters_ReturnsAllPublishedEpisodes_NewestFirst()
    {
        var titles = await ListTitlesAsync("");
        titles.Should().Equal("The Shepherd's Voice", "Strength in Weakness", "Baptism of Christ", "The Lord's Supper");
    }

    [Fact]
    public async Task SeriesFilter_MatchesExactly()
    {
        (await ListTitlesAsync("?series=Gospel%20of%20John")).Should().Equal("The Shepherd's Voice");
        (await ListTitlesAsync("?series=Gospel")).Should().BeEmpty("series is an exact match, not a partial one");
    }

    [Fact]
    public async Task SpeakerFilter_MatchesRawSpeakerNameExactly()
    {
        // The sidebar radio VALUES are raw speakerName strings (labels show speakerDisplay),
        // and the API exact-matches speaker_name — display forms must not be sent (#46).
        (await ListTitlesAsync("?speaker=John%20Miller")).Should().Equal("The Shepherd's Voice", "Baptism of Christ");
        (await ListTitlesAsync("?speaker=Elder.%20John%20Miller")).Should().BeEmpty();
        (await ListTitlesAsync("?speaker=James%20Parker")).Should().Equal("Strength in Weakness");
    }

    [Fact]
    public async Task ScriptureFilter_MatchesPartially_AndSupportsCommaSeparatedList()
    {
        (await ListTitlesAsync("?scripture=John%2010")).Should().Equal("The Shepherd's Voice");
        // PodcastListView joins multiple checked scriptures with commas; the endpoint
        // splits them and ORs partial ILIKE matches (leading '&' tolerated).
        (await ListTitlesAsync("?scripture=John%2010%3A1-18%2C2%20Corinthians%2012%3A9"))
            .Should().Equal("The Shepherd's Voice", "Strength in Weakness");
        (await ListTitlesAsync("?scripture=%26Matthew%203"))
            .Should().Equal("Baptism of Christ");
    }

    [Fact]
    public async Task YearFilter_MatchesPublicationYear()
    {
        (await ListTitlesAsync("?year=2026")).Should().Equal("The Shepherd's Voice", "Strength in Weakness");
        (await ListTitlesAsync("?year=2025")).Should().Equal("Baptism of Christ");
        (await ListTitlesAsync("?year=2020")).Should().BeEmpty();
    }

    [Fact]
    public async Task SearchFilter_MatchesTitleSpeakerAndDescription()
    {
        (await ListTitlesAsync("?search=shepherd")).Should().Equal("The Shepherd's Voice");
        (await ListTitlesAsync("?search=parker")).Should().Equal("Strength in Weakness");
        // "flock" only appears in the description text.
        (await ListTitlesAsync("?search=flock")).Should().Equal("The Shepherd's Voice");
        (await ListTitlesAsync("?search=zzz-no-match")).Should().BeEmpty();
    }

    [Fact]
    public async Task CombinedFilters_Intersect()
    {
        (await ListTitlesAsync("?speaker=John%20Miller&year=2025")).Should().Equal("Baptism of Christ");
        (await ListTitlesAsync("?speaker=John%20Miller&year=2024")).Should().BeEmpty();
    }

    [Fact]
    public async Task SpeakerDisplayVariants_AreFormattedForTheUi()
    {
        var response = await GetAsync("/api/podcast/episodes");
        var episodes = await ReadJsonArrayAsync(response);
        var byTitle = episodes.Select(e => e!.AsObject()).ToDictionary(e => e["title"]!.GetValue<string>());

        byTitle["The Shepherd's Voice"]["speakerDisplay"]!.GetValue<string>().Should().Be("Elder. John Miller");
        byTitle["Strength in Weakness"]["speakerDisplay"]!.GetValue<string>().Should().Be("James Parker");
        byTitle["The Lord's Supper"]["speakerDisplay"]!.GetValue<string>().Should().Be("Deacon. Robert Hall");
    }
}
