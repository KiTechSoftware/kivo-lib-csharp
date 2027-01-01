using KiTechSoftware.Kivo;

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

Check(KivoClient.Read("port = 8080").TryGetProperty("native", out _), "read");
Check(KivoClient.Canonical("port = 8080").TryGetProperty("text", out _), "canonical");
Check(KivoClient.Format("port = 8080", "compact").TryGetProperty("text", out _), "format");
Check(KivoClient.Read("port = [").TryGetProperty("diagnostics", out _), "diagnostics");
Check(KivoClient.Read("name = \"héllo\"").TryGetProperty("native", out _), "UTF-8");
var schema = new { format = "kivo", @inline = "properties { port { type = \"string\" } }" };
Check(KivoClient.Validate("port = 8080", new object[] { schema }).TryGetProperty("diagnostics", out _), "validation");
Check(KivoClient.Execute("invalid JSON").TryGetProperty("error", out _), "request errors");
Console.WriteLine("Kivo C# smoke tests passed.");

