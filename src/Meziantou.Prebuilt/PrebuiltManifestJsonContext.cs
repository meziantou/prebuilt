using System.Text.Json.Serialization;

namespace Meziantou.Prebuilt;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(PrebuiltManifestModel))]
internal sealed partial class PrebuiltManifestJsonContext : JsonSerializerContext;
