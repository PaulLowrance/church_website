using System.Net;
using System.Xml.Linq;
using ChurchWebsite.Api.IntegrationTests.TestInfrastructure;
using FluentAssertions;
using Xunit;

namespace ChurchWebsite.Api.IntegrationTests;

/// <summary>
/// Public RSS feed (GET /podcast/rss) consumed by podcast apps. Channel metadata
/// is config-driven (multi-organization deployability); transcripts may appear
/// ONLY as a download link in the item description, never inline.
/// </summary>
public class PodcastRssTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private static readonly XNamespace Itunes = "http://www.itunes.com/dtds/podcast-1.0.dtd";

    private static readonly Guid TranscriptedId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid PlainId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();

        var transcriptPath = await TestDb.WriteTranscriptFileAsync(
            Factory, "shepherds-voice-transcript.txt",
            "Beloved brethren, the full transcript text that must never appear inline in the feed.");

        await TestDb.SeedEpisodeAsync(Factory, ConnectionString, new TestDb.EpisodeSeed
        {
            Id = TranscriptedId,
            Title = "The Shepherd's Voice",
            SpeakerTitle = "Elder",
            SpeakerName = "John Miller",
            Description = "A sermon on John 10.",
            SeriesName = "Gospel of John",
            PublishedAt = new DateTime(2026, 11, 1, 14, 0, 0, DateTimeKind.Utc),
            AudioFileName = "shepherds-voice.mp3",
            TranscriptStatus = "completed",
            TranscriptFilePath = transcriptPath,
            Tags = ["shepherd", "comfort"],
        });
        await TestDb.SeedEpisodeAsync(Factory, ConnectionString, new TestDb.EpisodeSeed
        {
            Id = PlainId,
            Title = "Strength in Weakness",
            SpeakerName = "James Parker",
            PublishedAt = new DateTime(2026, 10, 4, 14, 0, 0, DateTimeKind.Utc),
            AudioFileName = "strength-in-weakness.mp3",
        });
        await TestDb.SeedEpisodeAsync(Factory, ConnectionString, new TestDb.EpisodeSeed
        {
            Title = "Future Conference",
            PublishedAt = DateTime.UtcNow.AddDays(30),
            AudioFileName = "future.mp3",
        });
    }

    private async Task<XDocument> GetFeedAsync()
    {
        var response = await GetAsync("/podcast/rss");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/rss+xml");
        var xml = await response.Content.ReadAsStringAsync();
        return XDocument.Parse(xml);
    }

    [Fact]
    public async Task Feed_ChannelMetadata_ComesFromConfiguration()
    {
        var feed = await GetFeedAsync();
        var channel = feed.Root!.Element("channel")!;

        feed.Root!.Name.LocalName.Should().Be("rss");
        feed.Root.Attribute("version")!.Value.Should().Be("2.0");
        channel.Element("title")!.Value.Should().Be(ChurchWebsiteApiFactory.TestPodcastTitle);
        channel.Element("link")!.Value.Should().Be(ChurchWebsiteApiFactory.TestPodcastBaseUrl);
        channel.Element("description")!.Value.Should().Be(ChurchWebsiteApiFactory.TestPodcastDescription);
        channel.Element("language")!.Value.Should().Be("en-us");
        channel.Element(Itunes + "author")!.Value.Should().Be(ChurchWebsiteApiFactory.TestPodcastAuthor);
        channel.Element(Itunes + "category")!.Value.Should().Be("Religion & Spirituality");
        channel.Element(Itunes + "explicit")!.Value.Should().Be("clean");
        var lastBuildDate = channel.Element("lastBuildDate")!.Value;
        DateTime.Parse(lastBuildDate).ToUniversalTime().Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task Feed_IncludesOnlyPublishedEpisodes_NewestFirst()
    {
        var feed = await GetFeedAsync();
        var items = feed.Root!.Element("channel")!.Elements("item").ToList();

        items.Should().HaveCount(2);
        items[0].Element("title")!.Value.Should().Be("The Shepherd's Voice");
        items[1].Element("title")!.Value.Should().Be("Strength in Weakness");
    }

    [Fact]
    public async Task Feed_ItemFields_MatchThePodcastAppsExpectations()
    {
        var feed = await GetFeedAsync();
        var item = feed.Root!.Element("channel")!.Elements("item").First();

        item.Element("guid")!.Value.Should().Be($"{ChurchWebsiteApiFactory.TestPodcastBaseUrl}/podcast/episodes/{TranscriptedId}");

        var pubDate = item.Element("pubDate")!.Value;
        DateTime.Parse(pubDate).ToUniversalTime().Should().Be(new DateTime(2026, 11, 1, 14, 0, 0, DateTimeKind.Utc));
        pubDate.Should().EndWith("GMT", "pubDate must be RFC-1123 for podcast clients");

        var enclosure = item.Element("enclosure")!;
        enclosure.Attribute("url")!.Value.Should().Be($"{ChurchWebsiteApiFactory.TestPodcastBaseUrl}/uploads/audio/shepherds-voice.mp3");
        enclosure.Attribute("length")!.Value.Should().Be(new FileInfo(Path.Combine(Factory.AudioPath, "shepherds-voice.mp3")).Length.ToString());
        enclosure.Attribute("type")!.Value.Should().Be("audio/mpeg");

        // itunes:author appears twice on items with a speaker: channel author + speaker.
        item.Elements(Itunes + "author").Select(e => e.Value)
            .Should().Contain(["John Miller"]);

        // Tags become extra <category> elements alongside the channel category.
        item.Elements("category").Select(e => e.Value)
            .Should().Contain(["shepherd", "comfort"]);
    }

    [Fact]
    public async Task Feed_TranscriptAppearsOnlyAsDownloadLink_NeverInline()
    {
        var feed = await GetFeedAsync();
        var item = feed.Root!.Element("channel")!.Elements("item").First();
        var description = item.Element("description")!.Value;

        description.Should().StartWith("A sermon on John 10.");
        description.Should().Contain($"Transcript (download): {ChurchWebsiteApiFactory.TestPodcastBaseUrl}/uploads/transcripts/shepherds-voice-transcript.txt");
        description.Should().NotContain("the full transcript text", "transcript body must never be inlined into the feed");

        // itunes:summary mirrors the description.
        item.Element(Itunes + "summary")!.Value.Should().Be(description);
    }

    [Fact]
    public async Task Feed_ItemWithoutDescriptionOrTranscript_FallsBackToTitle()
    {
        var feed = await GetFeedAsync();
        var item = feed.Root!.Element("channel")!.Elements("item").Skip(1).First();

        item.Element("title")!.Value.Should().Be("Strength in Weakness");
        item.Element("description")!.Value.Should().Be("Strength in Weakness");
        item.Element("description")!.Value.Should().NotContain("Transcript");
    }

    [Fact]
    public async Task Feed_EnclosureAudioAndTranscriptUrls_AreServable()
    {
        var feed = await GetFeedAsync();
        var item = feed.Root!.Element("channel")!.Elements("item").First();

        var enclosureUrl = item.Element("enclosure")!.Attribute("url")!.Value;
        var relativeAudio = new Uri(enclosureUrl).AbsolutePath;
        (await GetAsync(relativeAudio)).StatusCode.Should().Be(HttpStatusCode.OK);

        var description = item.Element("description")!.Value;
        var transcriptUrl = description.Substring(description.IndexOf("Transcript (download): ", StringComparison.Ordinal) + "Transcript (download): ".Length);
        var relativeTranscript = new Uri(transcriptUrl.Trim()).AbsolutePath;
        var transcriptResponse = await GetAsync(relativeTranscript);
        transcriptResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        (await transcriptResponse.Content.ReadAsStringAsync()).Should().Contain("Beloved brethren");
    }
}
