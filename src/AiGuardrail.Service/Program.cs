using AiGuardrail.Core;
using AiGuardrail.Service;

// ai-guardrail.exe: background service in the user context. No UI; the manager talks to it over the pipe.
var paths = AppPaths.Default();
ServiceSettings settings;
try
{
    paths.EnsureCreated();
    settings = ServiceSettings.Load(paths.SettingsFile);
}
catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"ai-guardrail: {ex.Message}");
    return 1;
}

// One service per user and data root.
var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
    System.Text.Encoding.UTF8.GetBytes(paths.Root.ToUpperInvariant())), 0, 8);
using var single = new Mutex(initiallyOwned: true, $"AiGuardrail-Service-{hash}", out var created);
if (!created)
{
    Console.Error.WriteLine("ai-guardrail: the service is already running.");
    return 0;
}

try
{
    var app = ServiceHost.Build(new ServiceHostOptions { Paths = paths, Settings = settings }, args);
    await app.RunAsync();
    return 0;
}
catch (IOException ex)
{
    // Typical: port already in use by another OTLP collector.
    Console.Error.WriteLine($"ai-guardrail: cannot start the intake: {ex.Message}");
    return 1;
}
