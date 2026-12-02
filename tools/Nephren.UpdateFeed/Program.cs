using System.Text.Json.Nodes;
using Nephren.Core;

if (args is ["--check", string current])
{
    using var handler = new TrackedRequests(); using var client = new HttpClient(handler);
    var result = await new GitHubUpdates(client).CheckDetailedAsync(current, true);
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { version=result.Release?.Version, result.CheckedAt, result.FromCache, result.RetryAt, result.Problem, requests=handler.Addresses }));
    if (result.Problem is not null) Environment.ExitCode = 1;
    return;
}
if (args is not [string input, string output]) throw new ArgumentException("Usage: Nephren.UpdateFeed releases.json win-x64.json");
var source = JsonNode.Parse(File.ReadAllText(input)) as JsonArray ?? throw new InvalidDataException("Expected release array.");
var flattened = new JsonArray();
foreach (var item in source)
    if (item is JsonArray page) foreach (var release in page) flattened.Add(release!.DeepClone());
    else flattened.Add(item!.DeepClone());
byte[] feed = UpdateFeed.Build(System.Text.Encoding.UTF8.GetBytes(flattened.ToJsonString()), DateTimeOffset.UtcNow);
File.WriteAllBytes(output, feed);
Console.WriteLine($"Generated {output} ({feed.Length} bytes).");

internal sealed class TrackedRequests : DelegatingHandler
{
    internal List<string> Addresses { get; } = [];
    internal TrackedRequests() : base(new HttpClientHandler()) { }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    { Addresses.Add(request.RequestUri!.AbsoluteUri); return base.SendAsync(request,cancellationToken); }
}
