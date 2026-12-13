using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace Meziantou.Prebuilt.Tasks;

/// <summary>Downloads the release files of the <c>PrebuiltTool</c> items to the cache, for the build to copy them next to the application.</summary>
public sealed class DownloadPrebuiltTools : Microsoft.Build.Utilities.Task, ICancelableTask, IDisposable
{
    private readonly CancellationTokenSource _cancellationTokenSource = new();

#pragma warning disable CA1819 // MSBuild binds the item lists to arrays
    /// <summary>The names of the tools, with an optional <c>RuntimeIdentifiers</c> metadata.</summary>
    [Required]
    public ITaskItem[] Tools { get; set; } = [];

    /// <summary>The downloaded files. The <c>RelativePath</c> metadata is the path relative to the folder of the bundled tools.</summary>
    [Output]
    public ITaskItem[] Files { get; private set; } = [];
#pragma warning restore CA1819

    /// <summary>The runtime identifiers of the tools without a <c>RuntimeIdentifiers</c> metadata. Defaults to the one of the current machine.</summary>
    public string? RuntimeIdentifiers { get; set; }

    /// <summary>The folder to store the files in. Defaults to the cache folder of the applications.</summary>
    public string? CacheDirectory { get; set; }

    public void Cancel() => _cancellationTokenSource.Cancel();

    public void Dispose() => _cancellationTokenSource.Dispose();

    public override bool Execute()
    {
        var assets = GetAssets();
        if (Log.HasLoggedErrors)
            return false;

        var cache = new PrebuiltToolCache(string.IsNullOrEmpty(CacheDirectory) ? null : CacheDirectory, httpClient: null, bundledToolsDirectory: null);
        var files = new List<ITaskItem>(assets.Count);
        foreach (var asset in assets)
        {
            try
            {
                Log.LogMessage(MessageImportance.Normal, "Getting {0} {1} from {2} or the cache '{3}'", asset.FileName, asset.Version, asset.DownloadUrl, cache.CacheDirectory);
                var path = cache.GetOrDownloadReleaseFileAsync(asset, _cancellationTokenSource.Token).GetAwaiter().GetResult();

                // TaskItem unescapes its arguments: '%' is the only character that matters in a path
                var file = new TaskItem(Escape(path));
                file.SetMetadata("RelativePath", Escape(PrebuiltToolCache.GetBundledRelativePath(asset)));
                files.Add(file);
            }
            catch (OperationCanceledException) when (_cancellationTokenSource.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException)
            {
                LogError("PREBUILT003", $"Cannot download '{asset.DownloadUrl}' to '{cache.CacheDirectory}': {ex.Message}");
            }
        }

        Files = [.. files];
        return !Log.HasLoggedErrors;
    }

    private List<PrebuiltToolAsset> GetAssets()
    {
        // On win-arm64, a tool can resolve to its win-x64 file: the same file can be found several times
        var assets = new Dictionary<string, PrebuiltToolAsset>(StringComparer.Ordinal);
        foreach (var item in Tools)
        {
            var name = item.ItemSpec;
            var toolName = PrebuiltManifest.Embedded.Entries.FirstOrDefault(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))?.Name;
            if (toolName is null)
            {
                var availableNames = PrebuiltManifest.Embedded.Entries.Select(entry => entry.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase);
                LogError("PREBUILT001", $"The prebuilt tool '{name}' does not exist. Available tools: {string.Join(", ", availableNames)}.");
                continue;
            }

            var tool = new PrebuiltTool(toolName);
            foreach (var runtimeIdentifier in GetRuntimeIdentifiers(item))
            {
                var asset = tool.GetAsset(NormalizeRuntimeIdentifier(runtimeIdentifier));
                if (asset is null)
                {
                    LogError("PREBUILT002", $"The prebuilt tool '{toolName}' is not available for '{runtimeIdentifier}'. Available runtime identifiers: {string.Join(", ", tool.Assets.Select(a => a.RuntimeIdentifier))}. Set the RuntimeIdentifiers metadata of the PrebuiltTool item to choose them.");
                    continue;
                }

                assets.TryAdd(asset.FileName, asset);
            }
        }

        return [.. assets.Values];
    }

    private string[] GetRuntimeIdentifiers(ITaskItem item)
    {
        var runtimeIdentifiers = Split(item.GetMetadata("RuntimeIdentifiers"));
        if (runtimeIdentifiers.Length == 0)
        {
            runtimeIdentifiers = Split(RuntimeIdentifiers);
        }

        return runtimeIdentifiers.Length == 0 ? [PrebuiltTools.CurrentRuntimeIdentifier ?? "the current platform"] : runtimeIdentifiers;

        static string[] Split(string? value) => (value ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    // As at runtime, the Linux files are used on every distribution
    private static string NormalizeRuntimeIdentifier(string runtimeIdentifier)
    {
        const string MuslPrefix = "linux-musl-";
        return runtimeIdentifier.StartsWith(MuslPrefix, StringComparison.OrdinalIgnoreCase) ? "linux-" + runtimeIdentifier[MuslPrefix.Length..] : runtimeIdentifier;
    }

    private static string Escape(string path) => path.Replace("%", "%25", StringComparison.Ordinal);

    private void LogError(string code, string message)
        => Log.LogError(subcategory: null, code, helpKeyword: null, BuildEngine.ProjectFileOfTaskNode, BuildEngine.LineNumberOfTaskNode, BuildEngine.ColumnNumberOfTaskNode, 0, 0, "{0}", message);
}
