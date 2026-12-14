using System.Buffers;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Meziantou.Prebuilt;

/// <summary>Downloads tools to a local folder and reuses them on the next calls.</summary>
/// <remarks>
/// Each file is stored at <c>&lt;CacheDirectory&gt;/&lt;tool&gt;/&lt;version&gt;-&lt;rid&gt;-&lt;sha256 prefix&gt;/&lt;executable&gt;</c>,
/// so different versions or builds never collide. A file is downloaded to a temporary file in the same folder,
/// checked against the expected size and SHA-256, and only then moved to its final path.
/// An archive (<see cref="PrebuiltToolAsset.IsArchive"/>) is extracted to a temporary folder once checked, and that
/// folder is then moved to the folder of the executable: the executable exists only once every file is in place.
/// Concurrent calls for the same file in the same process share a single download.
/// Nothing is downloaded for a tool that was copied next to the application at build time with a <c>PrebuiltTool</c>
/// MSBuild item: see <see cref="BundledToolsDirectory"/>.
/// </remarks>
public sealed class PrebuiltToolCache
{
    private const int BufferSize = 81920;

    // In-flight downloads, keyed by final path, shared by all the instances that use the same cache folder
    private static readonly Dictionary<string, PendingDownload> PendingDownloads = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private const UnixFileMode ReadAndExecuteMode =
        UnixFileMode.UserRead | UnixFileMode.UserExecute |
        UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private readonly HttpClient _httpClient;
    private readonly string? _bundledToolsDirectory;

    /// <summary>Initializes a new instance of the <see cref="PrebuiltToolCache"/> class.</summary>
    /// <param name="cacheDirectory">The folder to store the tools in. Defaults to <see cref="DefaultCacheDirectory"/>.</param>
    /// <param name="httpClient">
    /// The client used to download the tools. It must follow the redirection responses: the GitHub release download URLs
    /// redirect to the storage that serves the files. Defaults to a shared instance that follows them.
    /// </param>
    public PrebuiltToolCache(string? cacheDirectory = null, HttpClient? httpClient = null)
        : this(cacheDirectory, httpClient, BundledToolsDirectory)
    {
    }

    internal PrebuiltToolCache(string? cacheDirectory, HttpClient? httpClient, string? bundledToolsDirectory)
    {
        _bundledToolsDirectory = bundledToolsDirectory;
        CacheDirectory = Path.GetFullPath(cacheDirectory ?? DefaultCacheDirectory);
        _httpClient = httpClient ?? SharedHttpClient.InstanceWithAutoRedirect;
    }

    // Declared before Default: static initializers run in textual order
    /// <summary>Gets the default cache folder: <c>Meziantou.Prebuilt</c> in the local application data folder.</summary>
    public static string DefaultCacheDirectory { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "Meziantou.Prebuilt");

    /// <summary>Gets the folder of the tools copied next to the application at build time: <c>prebuilt-tools</c> in <see cref="AppContext.BaseDirectory"/>. The folder may not exist.</summary>
    /// <remarks>
    /// The <c>PrebuiltTool</c> MSBuild items of the application fill it. Every cache looks there before it downloads a file.
    /// An executable is used from there; an archive (<see cref="PrebuiltToolAsset.IsArchive"/>) is extracted to the cache folder on first use.
    /// </remarks>
    public static string BundledToolsDirectory { get; } = Path.Combine(AppContext.BaseDirectory, "prebuilt-tools");

    /// <summary>Gets a cache stored in <see cref="DefaultCacheDirectory"/>.</summary>
    public static PrebuiltToolCache Default { get; } = new();

    internal HttpClient HttpClient => _httpClient;

    /// <summary>Gets the full path of the cache folder.</summary>
    public string CacheDirectory { get; }

    /// <summary>Gets the full path where the file is stored once downloaded. The file may not exist.</summary>
    /// <remarks>For an archive, it is the path of the executable it holds; the other files of the archive are in the same folder.</remarks>
    public string GetPath(PrebuiltToolAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);

        return Path.Combine(CacheDirectory, asset.Tool.Name, GetFolderName(asset), asset.ExecutableName);
    }

    /// <summary>Gets the path of the release file in <see cref="BundledToolsDirectory"/>, relative to that folder. An archive is kept as is.</summary>
    internal static string GetBundledRelativePath(PrebuiltToolAsset asset)
        => Path.Combine(asset.Tool.Name, GetFolderName(asset), asset.IsArchive ? asset.FileName : asset.ExecutableName);

    private static string GetFolderName(PrebuiltToolAsset asset) => asset.Version + "-" + asset.RuntimeIdentifier + "-" + asset.Sha256[..16];

    /// <summary>Indicates whether the file is already in the cache folder. <see cref="BundledToolsDirectory"/> is not taken into account.</summary>
    public bool IsCached(PrebuiltToolAsset asset) => File.Exists(GetPath(asset));

    /// <summary>Downloads the tool for a runtime identifier, unless it is already in the cache.</summary>
    /// <param name="tool">The tool.</param>
    /// <param name="runtimeIdentifier">The runtime identifier (e.g. <c>linux-x64</c>). Defaults to <see cref="PrebuiltTools.CurrentRuntimeIdentifier"/>.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The full path of the executable.</returns>
    /// <exception cref="PlatformNotSupportedException">The tool is not available for the runtime identifier.</exception>
    /// <remarks>On <c>win-arm64</c>, the <c>win-x64</c> file is downloaded when the tool is not built for <c>win-arm64</c>.</remarks>
    public Task<string> GetOrDownloadAsync(PrebuiltTool tool, string? runtimeIdentifier = null, CancellationToken cancellationToken = default)
        => GetOrDownloadAsync(tool, runtimeIdentifier, allowEmulation: true, cancellationToken);

    /// <summary>Downloads the tool for a runtime identifier, unless it is already in the cache.</summary>
    /// <param name="tool">The tool.</param>
    /// <param name="runtimeIdentifier">The runtime identifier (e.g. <c>linux-x64</c>). Defaults to <see cref="PrebuiltTools.CurrentRuntimeIdentifier"/>.</param>
    /// <param name="allowEmulation">On <c>win-arm64</c>, whether to download the <c>win-x64</c> file when the tool is not built for <c>win-arm64</c>.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The full path of the executable.</returns>
    /// <exception cref="PlatformNotSupportedException">The tool is not available for the runtime identifier.</exception>
    public Task<string> GetOrDownloadAsync(PrebuiltTool tool, string? runtimeIdentifier, bool allowEmulation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tool);

        var asset = tool.GetAsset(runtimeIdentifier, allowEmulation);
        if (runtimeIdentifier is null && allowEmulation)
        {
            asset = PreferBundledAsset(asset, tool, PrebuiltTools.ProcessRuntimeIdentifier);
        }

        if (asset is null)
        {
            var rid = runtimeIdentifier ?? PrebuiltTools.CurrentRuntimeIdentifier ?? "the current platform";
            throw new PlatformNotSupportedException($"The tool '{tool.Name}' is not available for {rid}. Available runtime identifiers: {string.Join(", ", tool.Assets.Select(a => a.RuntimeIdentifier))}.");
        }

        return GetOrDownloadAsync(asset, cancellationToken);
    }

    /// <summary>
    /// An application built for x64 that runs on an Arm64 machine through emulation comes with the x64 tools:
    /// they are used rather than downloading the Arm64 ones.
    /// </summary>
    internal PrebuiltToolAsset? PreferBundledAsset(PrebuiltToolAsset? asset, PrebuiltTool tool, string? processRuntimeIdentifier)
    {
        if (processRuntimeIdentifier is null || (asset is not null && GetBundledFile(asset) is not null))
            return asset;

        var processAsset = tool.GetAsset(processRuntimeIdentifier);
        return processAsset is not null && GetBundledFile(processAsset) is not null ? processAsset : asset;
    }

    /// <summary>Downloads the file, unless it is already in the cache or in <see cref="BundledToolsDirectory"/>.</summary>
    /// <returns>The full path of the executable.</returns>
    /// <exception cref="InvalidDataException">The downloaded file does not match the expected size or SHA-256.</exception>
    /// <remarks>
    /// Concurrent calls for the same file share a single download. Cancelling one call does not cancel the download
    /// for the other callers; the download is cancelled only once every caller waiting for it has been cancelled.
    /// </remarks>
    public Task<string> GetOrDownloadAsync(PrebuiltToolAsset asset, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asset);

        if (!asset.IsArchive && GetBundledFile(asset) is { } bundledPath && TryMakeExecutable(bundledPath))
            return Task.FromResult(bundledPath);

        return GetOrDownloadAsync(asset, GetPath(asset), extractArchive: true, cancellationToken);
    }

    /// <summary>Downloads the release file, unless it is already in the cache. Contrary to <see cref="GetOrDownloadAsync(PrebuiltToolAsset, CancellationToken)"/>, an archive is not extracted.</summary>
    /// <returns>The full path of the release file.</returns>
    internal Task<string> GetOrDownloadReleaseFileAsync(PrebuiltToolAsset asset, CancellationToken cancellationToken)
    {
        // Next to the folder the archive is extracted to
        var path = asset.IsArchive ? Path.Combine(CacheDirectory, asset.Tool.Name, GetFolderName(asset) + ".tar.gz") : GetPath(asset);
        return GetOrDownloadAsync(asset, path, extractArchive: false, cancellationToken);
    }

    private string? GetBundledFile(PrebuiltToolAsset asset)
    {
        if (_bundledToolsDirectory is null)
            return null;

        var path = Path.Combine(_bundledToolsDirectory, GetBundledRelativePath(asset));
        return File.Exists(path) ? path : null;
    }

    // The execute permission is lost when the application is built on Windows. It cannot be set back
    // when the folder of the application is read-only: the tool is then copied to the cache folder.
    private static bool TryMakeExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
            return true;

        try
        {
            var mode = File.GetUnixFileMode(path);
            if ((mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == UnixFileMode.None)
            {
                File.SetUnixFileMode(path, mode | ReadAndExecuteMode);
            }

            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task<string> GetOrDownloadAsync(PrebuiltToolAsset asset, string path, bool extractArchive, CancellationToken cancellationToken)
    {
        // A file only gets to its final path once its checksum has been validated
        if (File.Exists(path))
            return path;

        cancellationToken.ThrowIfCancellationRequested();

        PendingDownload download;
        lock (PendingDownloads)
        {
            if (!PendingDownloads.TryGetValue(path, out download!))
            {
                download = new PendingDownload();
                PendingDownloads.Add(path, download);
                download.Task = Task.Run(() => DownloadToCacheAsync(asset, path, extractArchive, download), CancellationToken.None);
            }

            download.WaiterCount++;
        }

        try
        {
            await download.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return path;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var cancelDownload = false;
            lock (PendingDownloads)
            {
                download.WaiterCount--;
                if (download.WaiterCount == 0 && PendingDownloads.TryGetValue(path, out var current) && current == download)
                {
                    // Nobody is waiting for this download anymore. The next caller starts a new one.
                    PendingDownloads.Remove(path);
                    cancelDownload = true;
                }
            }

            if (cancelDownload)
            {
                download.Cancel();
            }

            throw;
        }
    }

    private async Task DownloadToCacheAsync(PrebuiltToolAsset asset, string path, bool extractArchive, PendingDownload download)
    {
        try
        {
            // The previous download may have completed between the caller's check and the registration of this download
            if (File.Exists(path))
                return;

            var cancellationToken = download.CancellationToken;
            var directory = Path.GetDirectoryName(path)!;
            if (asset.IsArchive && extractArchive)
            {
                await DownloadArchiveToCacheAsync(asset, path, directory, cancellationToken).ConfigureAwait(false);
                return;
            }

            Directory.CreateDirectory(directory);

            var tempPath = Path.Combine(directory, Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                await DownloadAsync(asset, tempPath, cancellationToken).ConfigureAwait(false);

                if (!OperatingSystem.IsWindows() && !asset.IsArchive)
                {
                    File.SetUnixFileMode(tempPath, ReadAndExecuteMode | UnixFileMode.UserWrite);
                }

                try
                {
                    File.Move(tempPath, path, overwrite: false);
                }
                catch (IOException) when (File.Exists(path))
                {
                    // Another process downloaded the same file concurrently. Both files have the same checksum.
                }
            }
            finally
            {
                TryDeleteFile(tempPath);
            }
        }
        finally
        {
            lock (PendingDownloads)
            {
                if (PendingDownloads.TryGetValue(path, out var current) && current == download)
                {
                    PendingDownloads.Remove(path);
                }
            }

            download.Dispose();
        }
    }

    private async Task DownloadArchiveToCacheAsync(PrebuiltToolAsset asset, string path, string directory, CancellationToken cancellationToken)
    {
        // The archive and its extracted files go next to the final folder, which only appears once complete
        var parent = Path.GetDirectoryName(directory)!;
        Directory.CreateDirectory(parent);
        var uniqueName = Path.GetFileName(directory) + "." + Guid.NewGuid().ToString("N");
        var archivePath = Path.Combine(parent, uniqueName + ".tar.gz.tmp");
        var extractPath = Path.Combine(parent, uniqueName + ".tmp");
        try
        {
            await DownloadAsync(asset, archivePath, cancellationToken).ConfigureAwait(false);

            Directory.CreateDirectory(extractPath);
            var archive = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.Asynchronous);
            await using (archive.ConfigureAwait(false))
            {
                var decompressed = new GZipStream(archive, CompressionMode.Decompress);
                await using (decompressed.ConfigureAwait(false))
                {
                    // Entries whose path goes outside of the folder are rejected
                    await TarFile.ExtractToDirectoryAsync(decompressed, extractPath, overwriteFiles: false, cancellationToken).ConfigureAwait(false);
                }
            }

            var extractedExecutable = Path.Combine(extractPath, asset.ExecutableName);
            if (!File.Exists(extractedExecutable))
                throw new InvalidDataException($"The archive '{asset.DownloadUrl}' has no '{asset.ExecutableName}' at its root.");

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(extractedExecutable, File.GetUnixFileMode(extractedExecutable) | ReadAndExecuteMode);
            }

            // A folder without the executable is what an interrupted older version could leave
            if (Directory.Exists(directory) && !File.Exists(path))
            {
                TryDeleteDirectory(directory);
            }

            try
            {
                Directory.Move(extractPath, directory);
            }
            catch (IOException) when (File.Exists(path))
            {
                // Another process extracted the same archive concurrently. Both have the same checksum.
            }
        }
        finally
        {
            TryDeleteFile(archivePath);
            TryDeleteDirectory(extractPath);
        }
    }

    private async Task DownloadAsync(PrebuiltToolAsset asset, string destinationPath, CancellationToken cancellationToken)
    {
        if (GetBundledFile(asset) is { } bundledPath)
        {
            var bundledFile = new FileStream(bundledPath, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.Asynchronous);
            await using (bundledFile.ConfigureAwait(false))
            {
                await CopyAndVerifyAsync(asset, bundledFile, bundledPath, destinationPath, cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        using var response = await _httpClient.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (source.ConfigureAwait(false))
        {
            await CopyAndVerifyAsync(asset, source, asset.DownloadUrl.ToString(), destinationPath, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task CopyAndVerifyAsync(PrebuiltToolAsset asset, Stream source, string sourceName, string destinationPath, CancellationToken cancellationToken)
    {
        var destination = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous);
        await using (destination.ConfigureAwait(false))
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            try
            {
                long totalBytes = 0;
                int bytesRead;
                while ((bytesRead = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    totalBytes += bytesRead;
                    if (totalBytes > asset.Size)
                        throw new InvalidDataException($"The file '{sourceName}' is larger than the expected {asset.Size} bytes.");

                    hash.AppendData(buffer, 0, bytesRead);
                    await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                }

                if (totalBytes != asset.Size)
                    throw new InvalidDataException($"The file '{sourceName}' has {totalBytes} bytes, expected {asset.Size} bytes.");
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            var actualSha256 = Convert.ToHexString(hash.GetHashAndReset());
            if (!string.Equals(actualSha256, asset.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"The SHA-256 of '{sourceName}' is {actualSha256}, expected {asset.Sha256}.");
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class PendingDownload : IDisposable
    {
        private readonly CancellationTokenSource _cancellationTokenSource = new();

        public Task Task { get; set; } = Task.CompletedTask;

        // Guarded by PendingDownloads
        public int WaiterCount { get; set; }

        public CancellationToken CancellationToken => _cancellationTokenSource.Token;

        public void Cancel()
        {
            try
            {
                _cancellationTokenSource.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The download completed in the meantime
            }
        }

        public void Dispose() => _cancellationTokenSource.Dispose();
    }
}
