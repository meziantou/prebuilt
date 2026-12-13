namespace Meziantou.Prebuilt.Tests;

/// <summary>The tools that a build copied next to the application.</summary>
public sealed class BundledToolsTests
{
    private const UnixFileMode ReadOnlyMode = UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    private static readonly byte[] ToolContent = TestManifest.Content("tool content");

    private static string AddBundledFile(string directory, PrebuiltToolAsset asset, byte[] content)
    {
        var path = Path.Combine(directory, PrebuiltToolCache.GetBundledRelativePath(asset));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    [Fact]
    public void BundledToolsDirectory_IsNextToTheApplication()
    {
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "prebuilt-tools"), PrebuiltToolCache.BundledToolsDirectory);
    }

    [Fact]
    public async Task GetOrDownloadAsync_UsesTheBundledExecutable()
    {
        using var cacheDirectory = new TemporaryDirectory();
        using var bundledDirectory = new TemporaryDirectory();
        using var handler = new FakeHttpMessageHandler();
        using var httpClient = new HttpClient(handler);
        var asset = new PrebuiltTool("ffmpeg", TestManifest.Create(("ffmpeg", "linux-x64", "9.0", ToolContent))).Assets[0];
        var bundledPath = AddBundledFile(bundledDirectory.FullPath, asset, ToolContent);
        if (!OperatingSystem.IsWindows())
        {
            // As when the application is built on Windows
            File.SetUnixFileMode(bundledPath, ReadOnlyMode);
        }

        var cache = new PrebuiltToolCache(cacheDirectory.FullPath, httpClient, bundledDirectory.FullPath);
        var path = await cache.GetOrDownloadAsync(asset, TestContext.Current.CancellationToken);

        Assert.Equal(bundledPath, path);
        Assert.Equal(0, handler.RequestCount);
        Assert.Empty(cacheDirectory.GetFiles());
        if (!OperatingSystem.IsWindows())
        {
            Assert.True(File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute));
        }
    }

    [Fact]
    public async Task GetOrDownloadAsync_DownloadsWhenAnotherBuildIsBundled()
    {
        using var cacheDirectory = new TemporaryDirectory();
        using var bundledDirectory = new TemporaryDirectory();
        var otherContent = TestManifest.Content("another build");
        var otherAsset = new PrebuiltTool("ffmpeg", TestManifest.Create(("ffmpeg", "linux-x64", "9.0", otherContent))).Assets[0];
        AddBundledFile(bundledDirectory.FullPath, otherAsset, otherContent);

        var asset = new PrebuiltTool("ffmpeg", TestManifest.Create(("ffmpeg", "linux-x64", "9.0", ToolContent))).Assets[0];
        using var handler = new FakeHttpMessageHandler();
        handler.Add(asset.DownloadUrl, ToolContent);
        using var httpClient = new HttpClient(handler);
        var cache = new PrebuiltToolCache(cacheDirectory.FullPath, httpClient, bundledDirectory.FullPath);

        Assert.Equal(cache.GetPath(asset), await cache.GetOrDownloadAsync(asset, TestContext.Current.CancellationToken));
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task GetOrDownloadAsync_ExtractsTheBundledArchiveToTheCache()
    {
        using var cacheDirectory = new TemporaryDirectory();
        using var bundledDirectory = new TemporaryDirectory();
        using var handler = new FakeHttpMessageHandler();
        using var httpClient = new HttpClient(handler);
        var archive = TestManifest.TarGz(("verapdf", "launcher", null), ("lib/app.jar", "jar", null));
        var asset = new PrebuiltTool("verapdf", TestManifest.CreateArchives(("verapdf", "linux-x64", "1.30.3", archive))).Assets[0];
        AddBundledFile(bundledDirectory.FullPath, asset, archive);

        var cache = new PrebuiltToolCache(cacheDirectory.FullPath, httpClient, bundledDirectory.FullPath);
        var path = await cache.GetOrDownloadAsync(asset, TestContext.Current.CancellationToken);

        Assert.Equal(cache.GetPath(asset), path);
        Assert.Equal(0, handler.RequestCount);
        Assert.Equal("jar", await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(path)!, "lib", "app.jar"), TestContext.Current.CancellationToken));
        Assert.Single(bundledDirectory.GetFiles());
    }

    [Fact]
    public async Task GetOrDownloadAsync_RejectsACorruptedBundledArchive()
    {
        using var cacheDirectory = new TemporaryDirectory();
        using var bundledDirectory = new TemporaryDirectory();
        var archive = TestManifest.TarGz(("verapdf", "launcher", null));
        var asset = new PrebuiltTool("verapdf", TestManifest.CreateArchives(("verapdf", "linux-x64", "1.30.3", archive))).Assets[0];
        var bundledPath = AddBundledFile(bundledDirectory.FullPath, asset, archive[..^1]);

        var cache = new PrebuiltToolCache(cacheDirectory.FullPath, httpClient: null, bundledDirectory.FullPath);
        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => cache.GetOrDownloadAsync(asset, TestContext.Current.CancellationToken));

        Assert.Contains(bundledPath, exception.Message, StringComparison.Ordinal);
        Assert.Empty(cacheDirectory.GetFiles());
    }

    [Fact]
    public async Task GetOrDownloadReleaseFileAsync_KeepsTheArchive()
    {
        using var cacheDirectory = new TemporaryDirectory();
        var archive = TestManifest.TarGz(("verapdf", "launcher", null));
        var asset = new PrebuiltTool("verapdf", TestManifest.CreateArchives(("verapdf", "linux-x64", "1.30.3", archive))).Assets[0];
        using var handler = new FakeHttpMessageHandler();
        handler.Add(asset.DownloadUrl, archive);
        using var httpClient = new HttpClient(handler);
        var cache = new PrebuiltToolCache(cacheDirectory.FullPath, httpClient, bundledToolsDirectory: null);

        var releaseFile = await cache.GetOrDownloadReleaseFileAsync(asset, TestContext.Current.CancellationToken);
        Assert.Equal(releaseFile, await cache.GetOrDownloadReleaseFileAsync(asset, TestContext.Current.CancellationToken));

        Assert.Equal(1, handler.RequestCount);
        Assert.Equal(archive, await File.ReadAllBytesAsync(releaseFile, TestContext.Current.CancellationToken));
        Assert.False(cache.IsCached(asset));
        Assert.Equal([releaseFile], cacheDirectory.GetFiles());
    }

    [Fact]
    public void PreferBundledAsset_UsesTheToolsOfAnEmulatedProcess()
    {
        using var bundledDirectory = new TemporaryDirectory();
        var tool = new PrebuiltTool("ffmpeg", TestManifest.Create(("ffmpeg", "osx-x64", "9.0", TestManifest.Content("x64")), ("ffmpeg", "osx-arm64", "9.0", TestManifest.Content("arm64"))));
        var x64 = tool.GetAsset("osx-x64")!;
        var arm64 = tool.GetAsset("osx-arm64")!;
        var cache = new PrebuiltToolCache("cache", httpClient: null, bundledDirectory.FullPath);

        Assert.Same(arm64, cache.PreferBundledAsset(arm64, tool, "osx-x64"));

        AddBundledFile(bundledDirectory.FullPath, x64, ToolContent);
        Assert.Same(x64, cache.PreferBundledAsset(arm64, tool, "osx-x64"));
        Assert.Same(arm64, cache.PreferBundledAsset(arm64, tool, "osx-arm64"));

        AddBundledFile(bundledDirectory.FullPath, arm64, ToolContent);
        Assert.Same(arm64, cache.PreferBundledAsset(arm64, tool, "osx-x64"));
    }
}
