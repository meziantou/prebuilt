namespace Meziantou.Prebuilt.Tests;

public sealed class PrebuiltToolTests
{
    [Fact]
    public void CurrentRuntimeIdentifier_IsSupportedPlatform()
    {
        Assert.Contains(PrebuiltTools.CurrentRuntimeIdentifier, new[] { "win-x64", "win-arm64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64" });
    }

    [Fact]
    public void Tool_ExposesVersionAndAssets()
    {
        var manifest = TestManifest.Create(
            ("ffmpeg", "linux-x64", "9.0", TestManifest.Content("linux")),
            ("ffmpeg", "win-x64", "9.0", TestManifest.Content("windows")),
            ("ffprobe", "linux-x64", "9.0", TestManifest.Content("ffprobe")));
        var tool = new PrebuiltTool("ffmpeg", manifest);

        Assert.Equal("9.0", tool.Version);
        Assert.Equal(["linux-x64", "win-x64"], tool.Assets.Select(asset => asset.RuntimeIdentifier));

        var windows = tool.GetAsset("win-x64");
        Assert.NotNull(windows);
        Assert.Same(tool, windows.Tool);
        Assert.Equal("ffmpeg.exe", windows.ExecutableName);
        Assert.Equal(TestManifest.Sha256(TestManifest.Content("windows")), windows.Sha256);
        Assert.Equal(7, windows.Size);

        Assert.Equal("ffmpeg", tool.GetAsset("linux-x64")!.ExecutableName);
        Assert.True(tool.IsSupported("linux-x64"));
        Assert.False(tool.IsSupported("osx-arm64"));
        Assert.Null(tool.GetAsset("osx-arm64"));
    }

    [Fact]
    public void GetAsset_WinArm64_FallsBackToWinX64()
    {
        var manifest = TestManifest.Create(
            ("pngout", "linux-x64", "1.0", TestManifest.Content("linux")),
            ("pngout", "win-x64", "1.0", TestManifest.Content("windows")));
        var tool = new PrebuiltTool("pngout", manifest);

        Assert.Equal("win-x64", tool.GetAsset("win-arm64")?.RuntimeIdentifier);
        Assert.Equal("win-x64", tool.GetAsset("WIN-ARM64", allowEmulation: true)?.RuntimeIdentifier);
        Assert.True(tool.IsSupported("win-arm64"));

        Assert.Null(tool.GetAsset("win-arm64", allowEmulation: false));
        Assert.False(tool.IsSupported("win-arm64", allowEmulation: false));

        // Only Windows on Arm falls back
        Assert.Null(tool.GetAsset("linux-arm64"));
    }

    [Fact]
    public void GetAsset_WinArm64_PrefersNativeBuild()
    {
        var manifest = TestManifest.Create(
            ("ffmpeg", "win-x64", "9.0", TestManifest.Content("x64")),
            ("ffmpeg", "win-arm64", "9.0", TestManifest.Content("arm64")));
        var tool = new PrebuiltTool("ffmpeg", manifest);

        Assert.Equal("win-arm64", tool.GetAsset("win-arm64")?.RuntimeIdentifier);
        Assert.Equal("win-arm64", tool.GetAsset("win-arm64", allowEmulation: false)?.RuntimeIdentifier);
    }

    [Fact]
    public void Tool_NotInRelease_Throws()
    {
        var manifest = TestManifest.Create(("ffmpeg", "linux-x64", "9.0", TestManifest.Content("linux")));
        var tool = new PrebuiltTool("zopfli", manifest);

        Assert.Throws<InvalidOperationException>(() => tool.Version);
    }

    [Fact]
    public void All_ContainsEveryStaticProperty()
    {
        var properties = typeof(PrebuiltTools).GetProperties()
            .Where(property => property.PropertyType == typeof(PrebuiltTool))
            .Select(property => (PrebuiltTool)property.GetValue(obj: null)!)
            .ToList();

        Assert.Equal(properties.Count, PrebuiltTools.All.Count);
        Assert.All(properties, tool => Assert.Contains(tool, PrebuiltTools.All));
        Assert.HasCount(PrebuiltTools.All.Count, PrebuiltTools.All.Select(tool => tool.Name).Distinct(StringComparer.Ordinal));
        Assert.Equal("anim_dump", PrebuiltTools.WebpAnimDump.Name);
        Assert.Equal("avifenc", PrebuiltTools.Avifenc.Name);
        Assert.Equal("avifdec", PrebuiltTools.Avifdec.Name);
        Assert.Equal("cjxl", PrebuiltTools.Cjxl.Name);
        Assert.Equal("djxl", PrebuiltTools.Djxl.Name);
        Assert.Equal("jxlinfo", PrebuiltTools.Jxlinfo.Name);
        Assert.Equal("jxl_from_tree", PrebuiltTools.JxlFromTree.Name);
        Assert.Equal("ssimulacra2", PrebuiltTools.Ssimulacra2.Name);
        Assert.Equal("butteraugli_main", PrebuiltTools.Butteraugli.Name);
        Assert.Equal("jxl-oxide", PrebuiltTools.JxlOxide.Name);
        Assert.Equal("hb-shape", PrebuiltTools.HbShape.Name);
        Assert.Equal("hb-info", PrebuiltTools.HbInfo.Name);
        Assert.Equal("hb-subset", PrebuiltTools.HbSubset.Name);
        Assert.Equal("hb-vector", PrebuiltTools.HbVector.Name);
        Assert.Equal("hb-raster", PrebuiltTools.HbRaster.Name);
        Assert.Equal("woff2_compress", PrebuiltTools.Woff2Compress.Name);
        Assert.Equal("woff2_decompress", PrebuiltTools.Woff2Decompress.Name);
        Assert.Equal("woff2_info", PrebuiltTools.Woff2Info.Name);
        Assert.Equal("opj_compress", PrebuiltTools.OpjCompress.Name);
        Assert.Equal("opj_decompress", PrebuiltTools.OpjDecompress.Name);
        Assert.Equal("opj_dump", PrebuiltTools.OpjDump.Name);
        Assert.Equal("ojph_compress", PrebuiltTools.OjphCompress.Name);
        Assert.Equal("ojph_expand", PrebuiltTools.OjphExpand.Name);
        Assert.Equal("exrheader", PrebuiltTools.ExrHeader.Name);
        Assert.Equal("exrinfo", PrebuiltTools.ExrInfo.Name);
        Assert.Equal("exrmaketiled", PrebuiltTools.ExrMakeTiled.Name);
        Assert.Equal("exrmetrics", PrebuiltTools.ExrMetrics.Name);
        Assert.Equal("exrstdattr", PrebuiltTools.ExrStdAttr.Name);
        Assert.Equal("exrcheck", PrebuiltTools.ExrCheck.Name);
        Assert.Equal("exrmultipart", PrebuiltTools.ExrMultiPart.Name);
        Assert.Equal("exrmultiview", PrebuiltTools.ExrMultiView.Name);
        Assert.Equal("exrenvmap", PrebuiltTools.ExrEnvMap.Name);
        Assert.Equal("exrmakepreview", PrebuiltTools.ExrMakePreview.Name);
        Assert.Equal("exrmanifest", PrebuiltTools.ExrManifest.Name);
        Assert.Equal("exr2aces", PrebuiltTools.Exr2Aces.Name);
        Assert.Equal("exr-from-raw", PrebuiltTools.ExrFromRaw.Name);
        Assert.Equal("exr-to-raw", PrebuiltTools.ExrToRaw.Name);
        Assert.Equal("iso-jpeg", PrebuiltTools.IsoJpeg.Name);
        Assert.Equal("JxrEncApp", PrebuiltTools.JxrEncApp.Name);
        Assert.Equal("JxrDecApp", PrebuiltTools.JxrDecApp.Name);
        Assert.Equal("pvalue", PrebuiltTools.Pvalue.Name);
        Assert.Equal("getinfo", PrebuiltTools.RadianceGetInfo.Name);
        Assert.Equal("pflip", PrebuiltTools.Pflip.Name);
        Assert.Equal("protate", PrebuiltTools.Protate.Name);
        Assert.Equal("ra_xyze", PrebuiltTools.RaXyze.Name);
        Assert.Equal("ra_rgbe", PrebuiltTools.RaRgbe.Name);
        Assert.Equal("ra_ppm", PrebuiltTools.RaPpm.Name);
        Assert.Equal("ra_bmp", PrebuiltTools.RaBmp.Name);
        Assert.Equal("magick", PrebuiltTools.Magick.Name);
        Assert.Equal("psd-tools", PrebuiltTools.PsdTools.Name);
        Assert.Equal("astcenc", PrebuiltTools.Astcenc.Name);
        Assert.Equal("basisu", PrebuiltTools.Basisu.Name);
        Assert.Equal("ktx", PrebuiltTools.Ktx.Name);
        Assert.Equal("toktx", PrebuiltTools.Toktx.Name);
        Assert.Equal("ktx2check", PrebuiltTools.Ktx2Check.Name);
        Assert.Equal("dcraw_emu", PrebuiltTools.DcrawEmu.Name);
        Assert.Equal("raw-identify", PrebuiltTools.RawIdentify.Name);
        Assert.Equal("unprocessed_raw", PrebuiltTools.UnprocessedRaw.Name);
        Assert.Equal("TAppEncoderSCM", PrebuiltTools.HmScmEncoder.Name);
        Assert.Equal("TAppDecoderSCM", PrebuiltTools.HmScmDecoder.Name);
        Assert.Equal("texconv", PrebuiltTools.Texconv.Name);
        Assert.Equal("texdiag", PrebuiltTools.Texdiag.Name);
        Assert.Equal("texassemble", PrebuiltTools.Texassemble.Name);
        Assert.Equal("iccFromXml", PrebuiltTools.IccFromXml.Name);
        Assert.Equal("iccToXml", PrebuiltTools.IccToXml.Name);
        Assert.Equal("iccFromJson", PrebuiltTools.IccFromJson.Name);
        Assert.Equal("iccToJson", PrebuiltTools.IccToJson.Name);
        Assert.Equal("iccDumpProfile", PrebuiltTools.IccDumpProfile.Name);
        Assert.Equal("iccRoundTrip", PrebuiltTools.IccRoundTrip.Name);
        Assert.Equal("iccApplyNamedCmm", PrebuiltTools.IccApplyNamedCmm.Name);
        Assert.Equal("iccApplyToLink", PrebuiltTools.IccApplyToLink.Name);
        Assert.Equal("opencv-oracle", PrebuiltTools.OpenCvOracle.Name);
        Assert.Equal("oiiotool", PrebuiltTools.OiioTool.Name);
        Assert.Equal("iinfo", PrebuiltTools.Iinfo.Name);
        Assert.Equal("dng_validate", PrebuiltTools.DngValidate.Name);
        Assert.Equal("x265", PrebuiltTools.X265.Name);
        Assert.Equal("kvazaar", PrebuiltTools.Kvazaar.Name);
        Assert.Equal("dec265", PrebuiltTools.Dec265.Name);
        Assert.Equal("heif-enc", PrebuiltTools.HeifEnc.Name);
        Assert.Equal("heif-dec", PrebuiltTools.HeifDec.Name);
        Assert.Equal("heif-info", PrebuiltTools.HeifInfo.Name);
        Assert.Equal("TAppEncoder", PrebuiltTools.HmEncoder.Name);
        Assert.Equal("TAppDecoder", PrebuiltTools.HmDecoder.Name);
        Assert.Equal("qpdf", PrebuiltTools.Qpdf.Name);
        Assert.Equal("mutool", PrebuiltTools.Mutool.Name);
        Assert.Equal("pdftoppm", PrebuiltTools.Pdftoppm.Name);
        Assert.Equal("pdftotext", PrebuiltTools.Pdftotext.Name);
        Assert.Equal("pdffonts", PrebuiltTools.Pdffonts.Name);
        Assert.Equal("pdfinfo", PrebuiltTools.Pdfinfo.Name);
        Assert.Equal("pdfsig", PrebuiltTools.Pdfsig.Name);
        Assert.Equal("TestGrammar", PrebuiltTools.ArlingtonTestGrammar.Name);
        Assert.Equal("verapdf", PrebuiltTools.VeraPdf.Name);
        Assert.Equal("pdfium_test", PrebuiltTools.PdfiumTest.Name);
        Assert.Equal("zint", PrebuiltTools.Zint.Name);
        Assert.Equal("ZXingReader", PrebuiltTools.ZXingReader.Name);
        Assert.Equal("zbarimg", PrebuiltTools.ZBarImg.Name);
        Assert.Equal("7zz", PrebuiltTools.SevenZip.Name);
        Assert.Equal("unrar", PrebuiltTools.Unrar.Name);
        Assert.Equal("zpaq", PrebuiltTools.Zpaq.Name);
        Assert.Equal("pngquant", PrebuiltTools.Pngquant.Name);
        Assert.Equal("mozjpeg-cjpeg", PrebuiltTools.MozjpegCjpeg.Name);
        Assert.Equal("mozjpeg-jpegtran", PrebuiltTools.MozjpegJpegtran.Name);
    }

    public static bool IsManifestEmbedded => PrebuiltManifest.IsEmbedded;

    // Runs when the tests are built with -p:PrebuiltManifestPath=<path> (CI does it with the real release manifest)
    [Fact(SkipUnless = nameof(IsManifestEmbedded), Skip = "No manifest embedded, build with -p:PrebuiltManifestPath=<path>")]
    public void EmbeddedManifest_MatchesStaticProperties()
    {

        var manifestToolNames = PrebuiltManifest.Embedded.Entries.Select(entry => entry.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var propertyToolNames = PrebuiltTools.All.Select(tool => tool.Name).Order(StringComparer.Ordinal);
        Assert.Equal(propertyToolNames, manifestToolNames);

        Assert.All(PrebuiltTools.All, tool =>
        {
            Assert.NotEmpty(tool.Assets);
            Assert.NotEmpty(tool.Version);
        });
    }
}
