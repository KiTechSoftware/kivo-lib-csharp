using System.Text.Json;

namespace KiTechSoftware.Kivo;

/// <summary>Managed Kivo 1.0 processing. Responses contain native values or diagnostics.</summary>
public static class KivoClient
{
    public static JsonElement Execute(string request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Engine.Execute(request);
    }
    public static JsonElement Read(string source) => Execute(JsonSerializer.Serialize(new { operation = "read", source }));
    public static JsonElement Canonical(string source) => Execute(JsonSerializer.Serialize(new { operation = "canonical", source }));
    public static JsonElement Format(string source, string mode = "standard") =>
        Execute(JsonSerializer.Serialize(new { operation = "format", source, mode }));
    public static JsonElement Validate(string source, object[] schemas, string mapping = "") =>
        Execute(JsonSerializer.Serialize(new { operation = "validate", source, schemas, mapping }));
}
