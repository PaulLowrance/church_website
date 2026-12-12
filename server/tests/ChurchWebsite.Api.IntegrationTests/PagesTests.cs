using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ChurchWebsite.Api.IntegrationTests.TestInfrastructure;
using FluentAssertions;
using Xunit;

namespace ChurchWebsite.Api.IntegrationTests;

/// <summary>
/// Page CRUD + visibility contract. The UI depends on:
/// GET /api/pages/nav returning [{ slug, navTitle }] (NavMenu),
/// GET /api/pages/{slug} returning { title, body, contentType, isPublished } (HomeView/PageEditorView),
/// GET /api/pages returning the admin table columns (AdminView),
/// POST/PUT accepting the exact payloads PageCreateView/PageEditorView send,
/// and 404s for unpublished pages viewed anonymously.
/// </summary>
public class PagesTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private static object CreatePayload(
        string title = "About Us",
        string body = "<p>About our church.</p>",
        string? slug = null,
        string contentType = "wysiwyg",
        bool isPublished = true,
        bool showInNav = true,
        string? navTitle = null) => new
    {
        slug,
        title,
        body,
        contentType,
        isPublished,
        showInNav,
        navTitle,
    };

    private async Task<string> CreatePageAsync(object payload)
    {
        var response = await PostJsonAsync("/api/pages", payload, AdminToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await ReadJsonObjectAsync(response);
        return json["slug"]!.GetValue<string>();
    }

    // ---- listing (AdminView table) ----

    [Fact]
    public async Task GetAllPages_WithoutToken_Returns401()
    {
        var response = await GetAsync("/api/pages");
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GetAllPages_AsAdmin_ReturnsUiTableColumnsForEveryPage()
    {
        await CreatePageAsync(CreatePayload(title: "Visit Us", body: "<p>Visit.</p>", contentType: "markdown"));
        await CreatePageAsync(CreatePayload(title: "Draft Notes", body: "<p>Hidden.</p>", isPublished: false, showInNav: false));

        var response = await GetAsync("/api/pages", AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var pages = await ReadJsonArrayAsync(response);
        pages.Count.Should().Be(3); // seeded home + two created

        foreach (var page in pages)
        {
            var obj = page!.AsObject();
            foreach (var property in new[] { "slug", "title", "contentType", "isPublished", "showInNav", "navTitle" })
            {
                obj.ContainsKey(property).Should().BeTrue($"the AdminView table reads '{property}'");
            }
        }

        var draft = pages.Select(p => p!.AsObject()).Single(p => p["title"]!.GetValue<string>() == "Draft Notes");
        draft["isPublished"]!.GetValue<bool>().Should().BeFalse();
        draft["showInNav"]!.GetValue<bool>().Should().BeFalse();
    }

    // ---- nav (NavMenu) ----

    [Fact]
    public async Task GetNavPages_Anonymous_ReturnsOnlyPublishedNavPagesOrderedByTitle()
    {
        await TestDb.SeedPageAsync(ConnectionString, new TestDb.PageSeed
        {
            Slug = "about-us", Title = "About Us", NavTitle = "About", Body = "<p>About.</p>",
        });
        await TestDb.SeedPageAsync(ConnectionString, new TestDb.PageSeed
        {
            Slug = "visit-us", Title = "Visit Us", NavTitle = "Visit", Body = "<p>Visit.</p>",
        });
        await TestDb.SeedPageAsync(ConnectionString, new TestDb.PageSeed
        {
            Slug = "community", Title = "Community", Body = "<p>Community.</p>", ShowInNav = false,
        });
        await TestDb.SeedPageAsync(ConnectionString, new TestDb.PageSeed
        {
            Slug = "draft", Title = "A Draft Page", Body = "<p>Draft.</p>", IsPublished = false,
        });

        var response = await GetAsync("/api/pages/nav");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var nav = await ReadJsonArrayAsync(response);

        // ORDER BY title: About Us, Visit Us, Welcome to Our Church (seeded home).
        nav.Select(n => n!["slug"]!.GetValue<string>())
            .Should().ContainInOrder("about-us", "visit-us", "home");
        nav.Count.Should().Be(3); // community (hidden) and draft (unpublished) excluded

        foreach (var item in nav)
        {
            var obj = item!.AsObject();
            obj.ContainsKey("slug").Should().BeTrue("the NavMenu routes by slug");
            obj.ContainsKey("navTitle").Should().BeTrue("the NavMenu labels buttons with navTitle");
        }
        nav[0]!["navTitle"]!.GetValue<string>().Should().Be("About");
    }

    // ---- create ----

    [Fact]
    public async Task CreatePage_AsAdmin_ReturnsSlugAndTitle_AndPageIsRetrievable()
    {
        var slug = await CreatePageAsync(CreatePayload(title: "Our Beliefs", body: "<p>We believe...</p>"));

        slug.Should().Be("our-beliefs");

        var get = await GetAsync($"/api/pages/{slug}");
        get.StatusCode.Should().Be(HttpStatusCode.OK);
        var page = await ReadJsonObjectAsync(get);
        page["title"]!.GetValue<string>().Should().Be("Our Beliefs");
        page["body"]!.GetValue<string>().Should().Be("<p>We believe...</p>");
    }

    [Fact]
    public async Task CreatePage_WithoutToken_Returns401()
    {
        var response = await PostJsonAsync("/api/pages", CreatePayload());
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task CreatePage_WithoutTitle_Returns400WithErrorsPayload()
    {
        var response = await PostJsonAsync("/api/pages", CreatePayload(title: "  "), AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var messages = await ReadErrorMessagesAsync(response);
        messages.Should().Contain(m => m.Contains("Title is required", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CreatePage_WithoutBody_Returns400WithErrorsPayload()
    {
        var response = await PostJsonAsync("/api/pages", CreatePayload(body: ""), AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var messages = await ReadErrorMessagesAsync(response);
        messages.Should().Contain(m => m.Contains("Body content is required", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("Beliefs & Practices!", "beliefs-practices")]
    [InlineData("  Services   Schedule  ", "services-schedule")]
    [InlineData("---Odd---Trim---", "odd-trim")]
    [InlineData("Ünïcödé Tïtle", "ncd-ttle")] // non a-z0-9 chars are stripped after lowercasing
    public async Task CreatePage_GeneratesSlugFromTitle(string title, string expectedSlug)
    {
        var slug = await CreatePageAsync(CreatePayload(title: title, body: "<p>Body.</p>"));
        slug.Should().Be(expectedSlug);
    }

    [Fact]
    public async Task CreatePage_HonorsExplicitSlug()
    {
        var slug = await CreatePageAsync(CreatePayload(title: "Any Title", slug: "custom-slug", body: "<p>Body.</p>"));
        slug.Should().Be("custom-slug");
    }

    [Fact]
    public async Task CreatePage_DuplicateSlug_Returns400()
    {
        await CreatePageAsync(CreatePayload(title: "Unique Page", body: "<p>One.</p>"));

        var response = await PostJsonAsync("/api/pages", CreatePayload(title: "Unique Page", body: "<p>Two.</p>"), AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var messages = await ReadErrorMessagesAsync(response);
        messages.Should().Contain(m => m.Contains("already exists", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CreatePage_NavTitleDefaultsToTitle_TruncatedTo25Chars()
    {
        // NOTE: keep the slug under 50 chars (pages.slug is VARCHAR(50)).
        // Titles longer than ~50 chars currently produce an over-length slug and a
        // 500 from the DB — a known API edge-case bug, reported separately.
        var longTitle = "A Page Title That Is Definitely Longer Than 25";
        longTitle.Length.Should().BeLessThanOrEqualTo(50);

        var slug = await CreatePageAsync(CreatePayload(title: longTitle, body: "<p>Body.</p>", navTitle: null));

        var response = await GetAsync("/api/pages", AdminToken);
        var pages = await ReadJsonArrayAsync(response);
        var created = pages.Select(p => p!.AsObject()).Single(p => p["slug"]!.GetValue<string>() == slug);
        created["navTitle"]!.GetValue<string>().Should().Be(longTitle[..25]);
    }

    [Fact]
    public async Task CreatePage_OmittingIsPublished_DefaultsToUnpublished_AndAnonGets404()
    {
        // CreatePageRequest.IsPublished defaults to false — the UI always sends an
        // explicit value, but the default must stay "hidden" for safety.
        var response = await PostJsonAsync("/api/pages", new
        {
            title = "Not Published Yet",
            body = "<p>Secret.</p>",
            showInNav = true,
        }, AdminToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var slug = (await ReadJsonObjectAsync(response))["slug"]!.GetValue<string>();

        (await GetAsync($"/api/pages/{slug}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var nav = await ReadJsonArrayAsync(await GetAsync("/api/pages/nav"));
        nav.Select(n => n!["slug"]!.GetValue<string>()).Should().NotContain(slug);
    }

    // ---- single page visibility ----

    [Fact]
    public async Task GetPage_Published_AnonymousGetsUiFields()
    {
        var response = await GetAsync("/api/pages/home");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var page = await ReadJsonObjectAsync(response);
        page["title"]!.GetValue<string>().Should().Be("Welcome to Our Church");
        page["body"]!.GetValue<string>().Should().Contain("This is the home page");
        page["contentType"]!.GetValue<string>().Should().Be("wysiwyg");
        page["isPublished"]!.GetValue<bool>().Should().BeTrue();
    }

    [Fact]
    public async Task GetPage_Unpublished_AnonymousGets404_AdminGets200WithFlag()
    {
        var slug = await CreatePageAsync(CreatePayload(title: "Draft Page", body: "<p>Draft.</p>", isPublished: false));

        (await GetAsync($"/api/pages/{slug}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var adminResponse = await GetAsync($"/api/pages/{slug}", AdminToken);
        adminResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var page = await ReadJsonObjectAsync(adminResponse);
        // HomeView shows the orange "not public" banner based on this flag.
        page["isPublished"]!.GetValue<bool>().Should().BeFalse();
    }

    [Fact]
    public async Task GetPage_MissingSlug_Returns404()
    {
        (await GetAsync("/api/pages/does-not-exist")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task MarkdownPage_RoundTripsContentTypeAndBody()
    {
        var slug = await CreatePageAsync(CreatePayload(
            title: "Markdown Page",
            body: "# Heading\n\n**bold text**",
            contentType: "markdown"));

        var response = await GetAsync($"/api/pages/{slug}");
        var page = await ReadJsonObjectAsync(response);
        page["contentType"]!.GetValue<string>().Should().Be("markdown");
        page["body"]!.GetValue<string>().Should().Be("# Heading\n\n**bold text**");
    }

    // ---- update ----

    [Fact]
    public async Task UpdatePage_AsAdmin_UpdatesEveryField()
    {
        var slug = await CreatePageAsync(CreatePayload(title: "Old Title", body: "<p>Old.</p>"));

        // Exact payload shape PageEditorView sends.
        var response = await PutJsonAsync($"/api/pages/{slug}", new
        {
            slug,
            title = "New Title",
            body = "<p>New body.</p>",
            contentType = "markdown",
            isPublished = false,
            showInNav = false,
            navTitle = "Short Nav",
        }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var updated = await ReadJsonObjectAsync(response);
        updated["slug"]!.GetValue<string>().Should().Be(slug);
        updated["title"]!.GetValue<string>().Should().Be("New Title");
        updated["body"]!.GetValue<string>().Should().Be("<p>New body.</p>");
        updated["contentType"]!.GetValue<string>().Should().Be("markdown");
        updated["isPublished"]!.GetValue<bool>().Should().BeFalse();
        updated["showInNav"]!.GetValue<bool>().Should().BeFalse();
        updated["navTitle"]!.GetValue<string>().Should().Be("Short Nav");

        // Persisted, and now hidden from anonymous readers + nav.
        (await GetAsync($"/api/pages/{slug}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var nav = await ReadJsonArrayAsync(await GetAsync("/api/pages/nav"));
        nav.Select(n => n!["slug"]!.GetValue<string>()).Should().NotContain(slug);
    }

    [Fact]
    public async Task UpdatePage_WithoutToken_Returns401()
    {
        var slug = await CreatePageAsync(CreatePayload());
        var response = await PutJsonAsync($"/api/pages/{slug}", new { slug, title = "X", body = "Y", contentType = "wysiwyg", isPublished = true, showInNav = true, navTitle = "X" });
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task UpdatePage_MissingSlug_Returns404()
    {
        var response = await PutJsonAsync("/api/pages/does-not-exist", new
        {
            slug = "does-not-exist", title = "X", body = "Y", contentType = "wysiwyg", isPublished = true, showInNav = true, navTitle = "X",
        }, AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task UpdatePage_BlankNavTitle_FallsBackToTruncatedTitle()
    {
        var slug = await CreatePageAsync(CreatePayload(title: "Original", body: "<p>Body.</p>", navTitle: "Custom"));

        var longTitle = "An Updated Title Longer Than Twenty-Five Characters";
        var response = await PutJsonAsync($"/api/pages/{slug}", new
        {
            slug, title = longTitle, body = "<p>Body.</p>", contentType = "wysiwyg", isPublished = true, showInNav = true, navTitle = "",
        }, AdminToken);

        var updated = await ReadJsonObjectAsync(response);
        updated["navTitle"]!.GetValue<string>().Should().Be(longTitle[..25]);
    }

    // ---- delete ----

    [Fact]
    public async Task DeletePage_AsAdmin_Returns204_AndPageIsGone()
    {
        var slug = await CreatePageAsync(CreatePayload(title: "Temp Page", body: "<p>Temp.</p>"));

        var delete = await DeleteAsync($"/api/pages/{slug}", AdminToken);
        delete.StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await GetAsync($"/api/pages/{slug}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await DeleteAsync($"/api/pages/{slug}", AdminToken)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DeletePage_WithoutToken_Returns401()
    {
        var slug = await CreatePageAsync(CreatePayload());
        (await DeleteAsync($"/api/pages/{slug}")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task DeletePage_MissingSlug_Returns404()
    {
        (await DeleteAsync("/api/pages/does-not-exist", AdminToken)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
