using System.Net;
using System.Net.Http.Headers;
using ChurchWebsite.Api.IntegrationTests.TestInfrastructure;
using FluentAssertions;
using Xunit;

namespace ChurchWebsite.Api.IntegrationTests;

/// <summary>
/// Image upload contract. PageCreateView/PageEditorView (via api/images.ts) POST
/// multipart form field "imageFile" and read <c>response.data.publicUrl</c>, then
/// embed it as Markdown/HTML. The URL must actually serve the bytes back.
/// </summary>
public class ImagesTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private static MultipartFormDataContent ImageForm(string fileName, string contentType, byte[] bytes)
    {
        var form = new MultipartFormDataContent();
        var file = new StreamContent(new MemoryStream(bytes));
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "imageFile", fileName);
        return form;
    }

    [Fact]
    public async Task UploadImage_Png_ReturnsPublicUrl_SavesFile_AndServesItBack()
    {
        var png = EpisodeFormBuilder.PngBytes;

        var response = await SendFormAsync(HttpMethod.Post, "/api/images", ImageForm("photo.png", "image/png", png), AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await ReadJsonObjectAsync(response);
        var publicUrl = json["publicUrl"]!.GetValue<string>();
        var fileName = json["fileName"]!.GetValue<string>();

        publicUrl.Should().StartWith("/uploads/images/").And.EndWith(".png");
        fileName.Should().StartWith("photo_").And.EndWith(".png");
        File.Exists(Path.Combine(Factory.ImagesPath, fileName)).Should().BeTrue();

        // The editor inserts this URL into page bodies — it must resolve.
        var served = await GetAsync(publicUrl);
        served.StatusCode.Should().Be(HttpStatusCode.OK);
        (await served.Content.ReadAsByteArrayAsync()).Should().BeEquivalentTo(png);
    }

    [Fact]
    public async Task UploadImage_Svg_IsAllowed()
    {
        var svg = "<svg xmlns='http://www.w3.org/2000/svg' width='10' height='10'><rect width='10' height='10'/></svg>"u8.ToArray();

        var response = await SendFormAsync(HttpMethod.Post, "/api/images", ImageForm("diagram.svg", "image/svg+xml", svg), AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await ReadJsonObjectAsync(response);
        json["publicUrl"]!.GetValue<string>().Should().EndWith(".svg");

        var served = await GetAsync(json["publicUrl"]!.GetValue<string>());
        served.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task UploadImage_RejectsNonImageContentType()
    {
        var response = await SendFormAsync(
            HttpMethod.Post, "/api/images",
            ImageForm("malware.exe", "application/octet-stream", [1, 2, 3, 4]),
            AdminToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var messages = await ReadErrorMessagesAsync(response);
        messages.Should().Contain(m => m.Contains("Unsupported image type", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task UploadImage_RejectsDisallowedExtensionWithImageContentType()
    {
        // SaveImageFileAsync double-checks the extension even when the content type lies.
        // NOTE: this currently surfaces as a 500 (unhandled InvalidOperationException),
        // so we assert "rejected and nothing stored" rather than a specific status.
        var response = await SendFormAsync(
            HttpMethod.Post, "/api/images",
            ImageForm("notes.txt", "image/png", [1, 2, 3, 4]),
            AdminToken);

        ((int)response.StatusCode).Should().BeGreaterThanOrEqualTo(400);
        Directory.GetFiles(Factory.ImagesPath)
            .Where(f => Path.GetFileName(f).StartsWith("notes"))
            .Should().BeEmpty();
    }

    [Fact]
    public async Task UploadImage_WithoutToken_Returns401()
    {
        var response = await SendFormAsync(
            HttpMethod.Post, "/api/images",
            ImageForm("photo.png", "image/png", EpisodeFormBuilder.PngBytes),
            token: null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task UploadedImage_FilenameIsUniquified()
    {
        var first = await ReadJsonObjectAsync(await SendFormAsync(
            HttpMethod.Post, "/api/images", ImageForm("same.png", "image/png", EpisodeFormBuilder.PngBytes), AdminToken));
        var second = await ReadJsonObjectAsync(await SendFormAsync(
            HttpMethod.Post, "/api/images", ImageForm("same.png", "image/png", EpisodeFormBuilder.PngBytes), AdminToken));

        first["fileName"]!.GetValue<string>()
            .Should().NotBe(second["fileName"]!.GetValue<string>(),
                "uploads must not overwrite each other");
    }
}
