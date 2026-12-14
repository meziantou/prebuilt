using System.Formats.Tar;
using System.IO.Compression;

namespace Meziantou.Prebuilt.Tests;

/// <summary>Builds projects with <c>PrebuiltTool</c> items.</summary>
public sealed class PrebuiltToolItemTests(PackageFixture fixture) : IClassFixture<PackageFixture>
{
    // On Windows, concurrent builds fail when they download the same layer of the base image: the .NET SDK shares a folder between them
    private static readonly SemaphoreSlim ContainerLock = new(1, 1);

    private const string BothTools = """
        <ItemGroup>
          <PrebuiltTool Include="zopfli" />
          <PrebuiltTool Include="verapdf" />
        </ItemGroup>
        """;

    private static string CurrentRuntimeIdentifier => PrebuiltTools.CurrentRuntimeIdentifier!;

    private Task<string> RunAsync(string folder, params string[] arguments) => RunAsync(folder, offline: false, arguments);

    private async Task<string> RunAsync(string folder, bool offline, params string[] arguments)
    {
        var (exitCode, output) = await fixture.RunDotnetAsync(folder, offline, arguments);
        Assert.True(exitCode == 0, output);
        return output;
    }

    /// <summary>The tool names and runtime identifiers of the files next to an application.</summary>
    private static string[] GetBundledTools(string folder)
    {
        var tools = Path.Combine(folder, "prebuilt-tools");
        if (!Directory.Exists(tools))
            return [];

        return [.. Directory.GetFiles(tools, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(tools, path).Split(Path.DirectorySeparatorChar))
            .Select(parts => parts[0] + " " + string.Join('-', parts[1].Split('-')[1..^1]) + " " + parts[2])
            .Order(StringComparer.Ordinal)];
    }

    private static string ExecutableName(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    private async Task AssertUsesBundledToolsAsync(string folder, string applicationFolder)
    {
        var cache = Path.Combine(folder, "runtime-cache-" + Guid.NewGuid().ToString("N")[..8]);
        var output = await RunAsync(folder, offline: true, Path.Combine(applicationFolder, "app.dll"), cache);
        var paths = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Assert.Equal(2, paths.Length);
        Assert.StartsWith("prebuilt-tools", Path.GetRelativePath(Path.GetFullPath(applicationFolder), paths[0].Replace("/private/var/", "/var/", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.StartsWith(cache, paths[1], StringComparison.Ordinal);
        Assert.Equal("jar", await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(paths[1])!, "lib", "app.jar"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Build_Publish_Clean()
    {
        var folder = fixture.CreateSolutionFolder();
        var project = PackageFixture.CreateApplication(folder, BothTools);
        string[] expected = [$"verapdf {CurrentRuntimeIdentifier} verapdf-{CurrentRuntimeIdentifier}.tar.gz", $"zopfli {CurrentRuntimeIdentifier} {ExecutableName("zopfli")}"];

        await RunAsync(project, "build", "--output", "out");
        Assert.Equal(expected, GetBundledTools(Path.Combine(project, "out")));
        await AssertUsesBundledToolsAsync(folder, Path.Combine(project, "out"));

        // The files come from the cache
        await RunAsync(project, offline: true, "build", "--no-incremental", "--no-restore");

        await RunAsync(project, "publish", "--no-build", "-c", "Debug", "--output", "published");
        Assert.Equal(expected, GetBundledTools(Path.Combine(project, "published")));
        await AssertUsesBundledToolsAsync(folder, Path.Combine(project, "published"));

        await RunAsync(project, "clean");
        Assert.Empty(Directory.GetFiles(Path.Combine(project, "bin"), "*zopfli*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Run_DownloadsTheToolsThatAreNotBundled()
    {
        var folder = fixture.CreateSolutionFolder();
        var project = PackageFixture.CreateApplication(folder, "");
        await RunAsync(project, "build", "--output", "out");
        string[] arguments = [Path.Combine(project, "out", "app.dll"), Path.Combine(folder, "runtime-cache")];

        // Also checks that the other tests would notice a download
        Assert.NotEqual(0, (await fixture.RunDotnetAsync(folder, offline: true, arguments)).ExitCode);

        await RunAsync(folder, arguments);
    }

    [Fact]
    public async Task Publish_UsesTheRuntimeIdentifierOfTheProject()
    {
        var folder = fixture.CreateSolutionFolder();
        var project = PackageFixture.CreateApplication(folder, BothTools);

        await RunAsync(project, "publish", "-r", "linux-musl-x64", "--no-self-contained", "-p:UseAppHost=false", "--output", "published");

        Assert.Equal(["verapdf linux-x64 verapdf-linux-x64.tar.gz", "zopfli linux-x64 zopfli"], GetBundledTools(Path.Combine(project, "published")));
    }

    [Fact]
    public async Task Publish_SingleFile()
    {
        var folder = fixture.CreateSolutionFolder();
        var project = PackageFixture.CreateApplication(folder, BothTools);

        await RunAsync(project, "publish", "-r", CurrentRuntimeIdentifier, "--no-self-contained", "-p:PublishSingleFile=true", "-p:IncludeAllContentForSelfExtract=true", "--output", "published");

        Assert.Equal(2, GetBundledTools(Path.Combine(project, "published")).Length);
        Assert.False(File.Exists(Path.Combine(project, "published", "app.dll")));
    }

    [Fact]
    public async Task Build_RuntimeIdentifiersOfTheItemAndOfTheProject()
    {
        var folder = fixture.CreateSolutionFolder();
        var project = PackageFixture.CreateApplication(folder, """
            <PropertyGroup>
              <RuntimeIdentifiers>linux-x64;linux-arm64</RuntimeIdentifiers>
            </PropertyGroup>
            <ItemGroup>
              <PrebuiltTool Include="zopfli" />
              <PrebuiltTool Include="pngout" RuntimeIdentifiers="win-x64; win-arm64" />
            </ItemGroup>
            """);

        await RunAsync(project, "build", "--output", "out");

        // The win-x64 file of pngout is also the one of win-arm64
        Assert.Equal(["pngout win-x64 pngout.exe", "zopfli linux-arm64 zopfli", "zopfli linux-x64 zopfli"], GetBundledTools(Path.Combine(project, "out")));
    }

    [Fact]
    public async Task Build_CopiesTheToolsOfAReferencedProject()
    {
        var folder = fixture.CreateSolutionFolder();
        PackageFixture.CreateProject(folder, "library", "", BothTools, "public class C { }");
        var project = PackageFixture.CreateApplication(folder, """<ItemGroup><ProjectReference Include="../library/library.csproj" /></ItemGroup>""");

        await RunAsync(project, "build");
        await RunAsync(project, "publish", "--output", "published");

        Assert.Equal(2, GetBundledTools(Path.Combine(project, "bin", "Debug", $"net{Environment.Version.Major}.0")).Length);
        await AssertUsesBundledToolsAsync(folder, Path.Combine(project, "published"));

        // MSBuild builds the library without the runtime identifier
        var runtimeIdentifier = CurrentRuntimeIdentifier == "linux-x64" ? "linux-arm64" : "linux-x64";
        await RunAsync(project, "publish", "-r", runtimeIdentifier, "--no-self-contained", "-p:UseAppHost=false", "--output", "published-rid");
        Assert.Equal([$"verapdf {runtimeIdentifier} verapdf-{runtimeIdentifier}.tar.gz", $"zopfli {runtimeIdentifier} zopfli"], GetBundledTools(Path.Combine(project, "published-rid")));

        // Only the application needs the files
        Assert.False(Directory.Exists(Path.Combine(folder, "library", "bin", "Debug", $"net{Environment.Version.Major}.0", "prebuilt-tools")));
    }

    [Fact]
    public async Task Build_ApplicationThatReferencesAnApplication()
    {
        var folder = fixture.CreateSolutionFolder();
        PackageFixture.CreateApplication(folder, BothTools, name: "other");
        var project = PackageFixture.CreateApplication(folder, BothTools + """<ItemGroup><ProjectReference Include="../other/other.csproj" /></ItemGroup>""");

        await RunAsync(project, "publish", "--output", "published");

        await AssertUsesBundledToolsAsync(folder, Path.Combine(project, "published"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("-p:ContainerRuntimeIdentifier=linux-arm64")]
    [InlineData("-p:ContainerRuntimeIdentifiers=\"linux-x64;linux-arm64\"")]
    public async Task PublishContainer(string argument)
    {
        var folder = fixture.CreateSolutionFolder();
        var properties = argument.Contains("Identifiers", StringComparison.Ordinal) ? "<PropertyGroup><RuntimeIdentifiers>linux-x64;linux-arm64</RuntimeIdentifiers></PropertyGroup>" : "";
        var project = PackageFixture.CreateApplication(folder, properties + BothTools);
        var archive = Path.Combine(folder, "image.tar");

        // Writes the image to a file: it does not need Docker
        await ContainerLock.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            await RunAsync(project, ["publish", "-t:PublishContainer", "-p:ContainerArchiveOutputPath=" + archive, .. argument.Length == 0 ? Array.Empty<string>() : [argument]]);
        }
        finally
        {
            ContainerLock.Release();
        }

        string[] runtimeIdentifiers = properties.Length > 0
            ? ["linux-arm64", "linux-x64"]
            : [argument.Length > 0 ? "linux-arm64" : "linux-" + CurrentRuntimeIdentifier.Split('-')[1]];
        var files = await GetContainerToolsAsync(archive);
        Assert.Equal(
            runtimeIdentifiers.SelectMany(rid => new[] { $"verapdf/1.30.3+abc-{rid} verapdf-{rid}.tar.gz", $"zopfli/1.0.3-{rid} zopfli" }).Order(StringComparer.Ordinal),
            files.Select(file => file.Name).Order(StringComparer.Ordinal));

        // The user of the image does not own the files: the application cannot set the permission
        Assert.All(files, file => Assert.True(file.Mode.HasFlag(UnixFileMode.OtherRead)));
        Assert.All(files.Where(file => file.Name.EndsWith(" zopfli", StringComparison.Ordinal)), file => Assert.True(file.Mode.HasFlag(UnixFileMode.OtherExecute)));
    }

    /// <summary>The files in the prebuilt-tools folders of the layers of an image.</summary>
    private static async Task<List<(string Name, UnixFileMode Mode)>> GetContainerToolsAsync(string archive)
    {
        var files = new List<(string, UnixFileMode)>();
        await using var stream = File.OpenRead(archive);
        await using var reader = new TarReader(stream);
        while (await reader.GetNextEntryAsync(copyData: true, TestContext.Current.CancellationToken) is { } entry)
        {
            // The layers are compressed tar files; the other files are JSON
            if (entry.DataStream is not { Length: > 2 } data || data.ReadByte() != 0x1f || data.ReadByte() != 0x8b)
                continue;

            data.Position = 0;
            await using var layer = new GZipStream(data, CompressionMode.Decompress);
            await using var layerReader = new TarReader(layer);
            while (await layerReader.GetNextEntryAsync(copyData: false, TestContext.Current.CancellationToken) is { } file)
            {
                var parts = file.Name.Trim('/').Split('/');
                if (file.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile && parts is ["app", "prebuilt-tools", var tool, var version, var name])
                {
                    files.Add(($"{tool}/{version[..version.LastIndexOf('-')]} {name}", file.Mode));
                }
            }
        }

        return files;
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("<ItemGroup><PrebuiltTool Include=\"zopfli\" /></ItemGroup>", "-p:PrebuiltToolsDownload=false")]
    public async Task Build_DoesNothingWithoutItemsOrWhenDisabled(string items, string argument)
    {
        var folder = fixture.CreateSolutionFolder();
        var project = PackageFixture.CreateApplication(folder, items);

        await RunAsync(project, ["build", "--output", "out", .. argument.Length == 0 ? Array.Empty<string>() : [argument]]);

        Assert.Empty(GetBundledTools(Path.Combine(project, "out")));
        Assert.False(Directory.Exists(Path.Combine(folder, "build-cache")));
    }

    [Theory]
    [InlineData("<PrebuiltTool Include=\"unknown\" />", "error PREBUILT001: The prebuilt tool 'unknown' does not exist. Available tools: oxipng, pngout, verapdf, zopfli.")]
    [InlineData("<PrebuiltTool Include=\"pngout\" RuntimeIdentifiers=\"linux-x64\" />", "error PREBUILT002: The prebuilt tool 'pngout' is not available for 'linux-x64'. Available runtime identifiers: win-x64.")]
    [InlineData("<PrebuiltTool Include=\"oxipng\" RuntimeIdentifiers=\"linux-x64\" />", "error PREBUILT003: Cannot download 'http://localhost:")]
    public async Task Build_ReportsErrors(string item, string expectedError)
    {
        var folder = fixture.CreateSolutionFolder();
        var project = PackageFixture.CreateApplication(folder, $"<ItemGroup>{item}</ItemGroup>");

        var (exitCode, output) = await fixture.RunDotnetAsync(project, "build");

        Assert.NotEqual(0, exitCode);
        Assert.Contains(expectedError, output, StringComparison.Ordinal);
    }
}
