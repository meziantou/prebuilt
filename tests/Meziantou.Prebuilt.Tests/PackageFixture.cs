using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace Meziantou.Prebuilt.Tests;

/// <summary>Packs Meziantou.Prebuilt with a manifest of small files served by a local HTTP server, and builds projects that reference the package.</summary>
public sealed class PackageFixture : IAsyncLifetime
{
    private const string PackageVersion = "1.2.3-test";

    private readonly TemporaryDirectory _directory = new();
    private readonly ConcurrentDictionary<string, byte[]> _files = new(StringComparer.Ordinal);
    private readonly HttpListener _listener = new();
    private Task _server = Task.CompletedTask;
    private string _repositoryRoot = "";

    public async ValueTask InitializeAsync()
    {
        _repositoryRoot = FindRepositoryRoot();
        var baseUrl = StartServer();

        var executable = TestManifest.Content("fake zopfli");
        var archive = TestManifest.TarGz(("verapdf", "launcher", null), ("verapdf.exe", "launcher", null), ("lib/app.jar", "jar", null));
        var tools = new List<Dictionary<string, object>>();
        foreach (var runtimeIdentifier in new[] { "linux-arm64", "linux-x64", "osx-arm64", "osx-x64", "win-arm64", "win-x64" })
        {
            AddTool("zopfli", runtimeIdentifier, "1.0.3", runtimeIdentifier.StartsWith("win-", StringComparison.Ordinal) ? ".exe" : "", executable);
            AddTool("verapdf", runtimeIdentifier, "1.30.3+abc", ".tar.gz", archive);
        }

        AddTool("pngout", "win-x64", "1.0.0", ".exe", executable);

        // In the manifest, but not on the server
        AddTool("oxipng", "linux-x64", "10.0.0", "", executable);
        _files.TryRemove("oxipng-linux-x64", out _);

        var manifestPath = Path.Combine(_directory.FullPath, "prebuilt-tools.json");
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["releaseVersion"] = PackageVersion,
            ["downloadBaseUrl"] = baseUrl,
            ["tools"] = tools,
        }));

        // A copy of the sources: the tests may run while the solution is being built
        var repositoryCopy = Path.Combine(_directory.FullPath, "repository");
        CopySources(Path.Combine(_repositoryRoot, "src"), Path.Combine(repositoryCopy, "src"));
        foreach (var file in new[] { "global.json", ".editorconfig" })
        {
            File.Copy(Path.Combine(_repositoryRoot, file), Path.Combine(repositoryCopy, file));
        }

        var result = await RunDotnetAsync(repositoryCopy, "pack", Path.Combine("src", "Meziantou.Prebuilt"), "--output", Path.Combine(_directory.FullPath, "packages"), "-p:Version=" + PackageVersion, "-p:PrebuiltManifestPath=" + manifestPath);
        Assert.True(result.ExitCode == 0, result.Output);

        void AddTool(string name, string runtimeIdentifier, string version, string extension, byte[] content)
        {
            var fileName = name + "-" + runtimeIdentifier + extension;
            _files[fileName] = content;
            tools.Add(new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["name"] = name,
                ["runtimeIdentifier"] = runtimeIdentifier,
                ["version"] = version,
                ["fileName"] = fileName,
                ["size"] = content.Length,
                ["sha256"] = TestManifest.Sha256(content),
            });
        }
    }

    public async ValueTask DisposeAsync()
    {
        _listener.Stop();
        await _server;
        _listener.Close();
        _directory.Dispose();
    }

    /// <summary>Creates an empty folder whose projects restore the package that was packed.</summary>
    internal string CreateSolutionFolder()
    {
        var folder = Path.Combine(_directory.FullPath, "projects", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        File.Copy(Path.Combine(_repositoryRoot, "global.json"), Path.Combine(folder, "global.json"));
        new XDocument(
            new XElement("configuration",
                new XElement("packageSources",
                    new XElement("clear"),
                    new XElement("add", new XAttribute("key", "local"), new XAttribute("value", Path.Combine(_directory.FullPath, "packages"))),
                    new XElement("add", new XAttribute("key", "nuget"), new XAttribute("value", "https://api.nuget.org/v3/index.json")))))
            .Save(Path.Combine(folder, "nuget.config"));
        return folder;
    }

    /// <summary>Creates an application that prints the paths of zopfli and verapdf.</summary>
    internal static string CreateApplication(string solutionFolder, string projectContent, string name = "app")
        => CreateProject(solutionFolder, name, "<OutputType>Exe</OutputType>", projectContent, """
            using Meziantou.Prebuilt;

            var cache = new PrebuiltToolCache(args[0]);
            foreach (var tool in new[] { PrebuiltTools.Zopfli, PrebuiltTools.VeraPdf })
                System.Console.WriteLine(await cache.GetOrDownloadAsync(tool));
            """);

    internal static string CreateProject(string solutionFolder, string name, string properties, string projectContent, string code)
    {
        var folder = Path.Combine(solutionFolder, name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "Program.cs"), code);
        File.WriteAllText(Path.Combine(folder, name + ".csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net{Environment.Version.Major}.0</TargetFramework>
                <PrebuiltToolsCacheDirectory>../build-cache</PrebuiltToolsCacheDirectory>
                {properties}
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Meziantou.Prebuilt" Version="{PackageVersion}" />
              </ItemGroup>
              {projectContent}
            </Project>
            """);
        return folder;
    }

    internal Task<(int ExitCode, string Output)> RunDotnetAsync(string workingDirectory, params string[] arguments)
        => RunDotnetAsync(workingDirectory, offline: false, arguments);

    /// <param name="workingDirectory">The folder to run the command in.</param>
    /// <param name="offline">Whether every HTTP request of the command must fail.</param>
    /// <param name="arguments">The arguments of <c>dotnet</c>.</param>
    internal async Task<(int ExitCode, string Output)> RunDotnetAsync(string workingDirectory, bool offline, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("dotnet", arguments)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        // Set by "dotnet test" for its own version of MSBuild
        foreach (var name in startInfo.Environment.Keys.Where(name => name.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            startInfo.Environment.Remove(name);
        }

        // Takes precedence over the configuration files: the package must not end up in the folder of the machine
        startInfo.Environment["NUGET_PACKAGES"] = Path.Combine(_directory.FullPath, "global-packages");

        if (offline)
        {
            startInfo.Environment["HTTP_PROXY"] = "http://127.0.0.1:1";
            startInfo.Environment["HTTPS_PROXY"] = "http://127.0.0.1:1";
            startInfo.Environment.Remove("NO_PROXY");
        }

        // No process left that uses the temporary files
        startInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        startInfo.Environment["UseSharedCompilation"] = "false";
        startInfo.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";

        using var process = Process.Start(startInfo)!;
        var output = new StringBuilder();
        process.OutputDataReceived += AppendLine;
        process.ErrorDataReceived += AppendLine;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        return (process.ExitCode, output.ToString());

        void AppendLine(object sender, DataReceivedEventArgs e)
        {
            if (e.Data is not null)
            {
                lock (output)
                {
                    output.AppendLine(e.Data);
                }
            }
        }
    }

    private string StartServer()
    {
        int port;
        using (var socket = new TcpListener(IPAddress.Loopback, 0))
        {
            socket.Start();
            port = ((IPEndPoint)socket.LocalEndpoint).Port;
        }

        var baseUrl = $"http://localhost:{port}/";
        _listener.Prefixes.Add(baseUrl);
        _listener.Start();
        _server = Task.Run(ServeAsync);
        return baseUrl;
    }

    private async Task ServeAsync()
    {
        while (true)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
            {
                return;
            }

            var fileName = context.Request.Url!.AbsolutePath.TrimStart('/');
            using var response = context.Response;
            if (_files.TryGetValue(fileName, out var content))
            {
                response.ContentLength64 = content.Length;
                await response.OutputStream.WriteAsync(content);
            }
            else
            {
                response.StatusCode = (int)HttpStatusCode.NotFound;
            }
        }
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Meziantou.Prebuilt.slnx")))
                return directory.FullName;
        }

        throw new InvalidOperationException("The root of the repository was not found.");
    }

    private static void CopySources(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.GetDirectories(source))
        {
            var name = Path.GetFileName(directory);
            if (name is not ("bin" or "obj"))
            {
                CopySources(directory, Path.Combine(destination, name));
            }
        }
    }
}
