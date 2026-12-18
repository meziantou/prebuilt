using System.Diagnostics;
using System.Runtime.InteropServices;
using Meziantou.Prebuilt;

// Meziantou.Prebuilt.Tool <tool> [arguments]: downloads the tool, unless it is in the cache, and runs it
// with the arguments, the standard streams and the exit code of the tool.
if (args is [] or ["-h" or "--help" or "-?"])
{
    WriteUsage(args.Length == 0 ? Console.Error : Console.Out);
    return args.Length == 0 ? 1 : 0;
}

if (args is ["--version"])
{
    Console.Out.WriteLine(PrebuiltTools.ReleaseVersion);
    return 0;
}

if (args is ["--list"])
{
    foreach (var tool in PrebuiltTools.All.Where(IsInRelease).OrderBy(tool => tool.Name, StringComparer.OrdinalIgnoreCase))
    {
        var suffix = tool.IsSupported() ? "" : " (not available for " + (PrebuiltTools.CurrentRuntimeIdentifier ?? "this platform") + ")";
        Console.Out.WriteLine(tool.Name + " " + tool.Version + suffix);
    }

    return 0;
}

var printPath = args is ["--path", _];
var toolName = printPath ? args[1] : args[0];
if (toolName.StartsWith('-'))
{
    Console.Error.WriteLine("Unknown option '" + toolName + "'.");
    WriteUsage(Console.Error);
    return 1;
}

var prebuiltTool = FindTool(toolName);
if (prebuiltTool is null)
{
    Console.Error.WriteLine("Unknown tool '" + toolName + "'. Run 'Meziantou.Prebuilt.Tool --list' to list the tools.");
    return 1;
}

var asset = prebuiltTool.GetAsset();
if (asset is null)
{
    Console.Error.WriteLine(prebuiltTool.Name + " is not available for " + (PrebuiltTools.CurrentRuntimeIdentifier ?? RuntimeInformation.RuntimeIdentifier) + ".");
    return 1;
}

if (!PrebuiltToolCache.Default.IsCached(asset))
{
    Console.Error.WriteLine("Downloading " + asset.FileName + " (" + prebuiltTool.Name + " " + prebuiltTool.Version + ")...");
}

string executablePath;
try
{
    executablePath = await prebuiltTool.GetOrDownloadAsync();
}
catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
{
    Console.Error.WriteLine("Cannot download " + prebuiltTool.Name + ": " + ex.Message);
    return 1;
}

if (printPath)
{
    Console.Out.WriteLine(executablePath);
    return 0;
}

var startInfo = new ProcessStartInfo(executablePath)
{
    UseShellExecute = false,
};

foreach (var argument in args.AsSpan(1))
{
    startInfo.ArgumentList.Add(argument);
}

// Ctrl+C (and Ctrl+\) go to every process of the console or of the foreground process group, so the
// tool gets them too: let it handle them, and exit with its exit code once it does.
using var sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, context => context.Cancel = true);
using var sigquit = PosixSignalRegistration.Create(PosixSignal.SIGQUIT, context => context.Cancel = true);

using var process = Process.Start(startInfo);
if (process is null)
{
    Console.Error.WriteLine("Cannot start " + executablePath + ".");
    return 1;
}

await process.WaitForExitAsync();
return process.ExitCode;

static PrebuiltTool? FindTool(string name)
{
    var tools = PrebuiltTools.All.Where(IsInRelease).ToArray();
    return tools.FirstOrDefault(tool => string.Equals(tool.Name, name, StringComparison.Ordinal))
        ?? tools.FirstOrDefault(tool => string.Equals(tool.Name, name, StringComparison.OrdinalIgnoreCase));
}

// A tool of the API that the embedded manifest does not list (built from another commit) has no file.
static bool IsInRelease(PrebuiltTool tool)
{
    try
    {
        return tool.Assets.Count > 0;
    }
    catch (InvalidOperationException)
    {
        return false;
    }
}

static void WriteUsage(TextWriter writer)
{
    writer.WriteLine("Usage:");
    writer.WriteLine("  Meziantou.Prebuilt.Tool <tool> [arguments]   Download the tool if needed, and run it with the arguments");
    writer.WriteLine("  Meziantou.Prebuilt.Tool --path <tool>        Download the tool if needed, and print the path of its executable");
    writer.WriteLine("  Meziantou.Prebuilt.Tool --list               List the tools of the release, with their version");
    writer.WriteLine("  Meziantou.Prebuilt.Tool --version            Print the release version");
    writer.WriteLine();
    writer.WriteLine("Example:");
    writer.WriteLine("  Meziantou.Prebuilt.Tool ffmpeg -i input.mp4 output.mkv");
}
