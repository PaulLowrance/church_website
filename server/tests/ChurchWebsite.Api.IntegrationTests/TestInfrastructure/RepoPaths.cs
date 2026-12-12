namespace ChurchWebsite.Api.IntegrationTests.TestInfrastructure;

/// <summary>
/// Locates well-known repository paths from the test assembly's output directory.
/// </summary>
public static class RepoPaths
{
    /// <summary>Absolute path of the repository root (the directory containing <c>server/</c> and <c>app/</c>).</summary>
    public static string Root { get; } = FindRoot();

    /// <summary>
    /// Directory holding the git-tracked default image assets
    /// (<c>bhpbc-header-footer.svg</c>, <c>bhpbc-sermon-placeholder.svg</c>).
    /// Production deployments keep these next to the API's uploads/images folder,
    /// so tests copy them into the temporary test storage to mirror reality.
    /// </summary>
    public static string DefaultImagesDir => Path.Combine(Root, "server", "src", "ChurchWebsite.Api", "uploads", "images");

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "server")) &&
                Directory.Exists(Path.Combine(dir.FullName, "app")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate the repository root (a directory containing 'server' and 'app').");
    }
}
