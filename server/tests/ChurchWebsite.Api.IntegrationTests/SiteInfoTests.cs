using System.Net;
using ChurchWebsite.Api.IntegrationTests.TestInfrastructure;
using FluentAssertions;
using Xunit;

namespace ChurchWebsite.Api.IntegrationTests;

/// <summary>
/// Site-info and admin dashboard stubs. PodcastListView renders
/// <c>siteRes.data.churchName</c> into its intro sentence, so the camelCase
/// property name and the config-driven value are part of the UI contract
/// (and the multi-organization deployability promise).
/// </summary>
public class SiteInfoTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    [Fact]
    public async Task GetSiteInfo_Anonymous_ReturnsConfiguredChurchName()
    {
        var response = await GetAsync("/api/site-info");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await ReadJsonObjectAsync(response);
        json["churchName"]!.GetValue<string>().Should().Be(ChurchWebsiteApiFactory.TestChurchName);
    }

    [Fact]
    public async Task GetSiteInfo_ReturnsOnlyTheDocumentedShape()
    {
        var response = await GetAsync("/api/site-info");

        var json = await ReadJsonObjectAsync(response);
        json.Select(kvp => kvp.Key).Should().BeEquivalentTo(["churchName"]);
    }

    [Fact]
    public async Task AdminDashboard_WithAdminToken_ReturnsMessage()
    {
        var response = await GetAsync("/api/admin/dashboard", AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await ReadJsonObjectAsync(response);
        json["message"]!.GetValue<string>().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task AdminDashboard_Anonymous_Returns401()
    {
        var response = await GetAsync("/api/admin/dashboard");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
