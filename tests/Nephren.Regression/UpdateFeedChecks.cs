using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using Nephren.Core;

internal static class UpdateFeedChecks
{
    private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> respond) : HttpMessageHandler
    {
        internal int FeedCalls, ApiCalls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.Host == "api.github.com") ApiCalls++; else FeedCalls++;
            return Task.FromResult(respond(request));
        }
    }
    private static byte[] Releases() => Encoding.UTF8.GetBytes(new JsonArray(Release("0.3.0",false),Release("0.4.0-preview.1",true)).ToJsonString());
    private static JsonObject Release(string version, bool preview) => new()
    {
        ["tag_name"]="v"+version,["draft"]=false,["prerelease"]=preview,["body"]="版本说明",
        ["assets"]=new JsonArray(new JsonObject { ["name"]=$"Nephren-{version}-win-x64.zip",["state"]="uploaded",["size"]=123,
            ["digest"]="sha256:"+new string('a',64),["browser_download_url"]=$"{GitHubUpdates.ReleasesPage}/download/v{version}/Nephren-{version}-win-x64.zip" })
    };
    private static HttpResponseMessage Response(HttpStatusCode status, byte[]? body = null) => new(status) { Content=new ByteArrayContent(body ?? []) };
    internal static void CacheAndFallback(string root)
    {
        var instant = new DateTimeOffset(2026,12,2,0,0,0,TimeSpan.Zero); byte[] data = Releases(); byte[] feed = UpdateFeed.Build(data,instant);
        Assert(GitHubUpdates.SelectRelease(UpdateFeed.ReadReleases(feed),"0.2.0",false)?.Version=="0.3.0","Static feed omitted the stable channel.");
        bool failFeed = false;
        using var handler = new Handler(request =>
        {
            if (request.RequestUri!.Host=="api.github.com") return Response(HttpStatusCode.OK,data);
            if(failFeed) return Response(HttpStatusCode.OK,"{\"schemaVersion\":99}"u8.ToArray());
            if(request.Headers.Contains("If-None-Match")) return Response(HttpStatusCode.NotModified);
            var response=Response(HttpStatusCode.OK,feed); response.Headers.ETag=new("\"feed1\""); return response;
        });
        using var client = new HttpClient(handler); var service = new GitHubUpdates(client,root,()=>instant);
        UpdateCheckResult Check(bool include=true,bool manual=false) => service.CheckDetailedAsync("0.2.0",include,manual).GetAwaiter().GetResult();
        Assert(Check().Release?.Version=="0.4.0-preview.1" && handler.ApiCalls==0,"Feed success still called the rate-limited API.");
        Assert(Check(false,true).FromCache && handler.FeedCalls==1,"Rapid manual checks ignored cache or lost channel selection.");
        instant=instant.AddSeconds(61); var notModified=Check(true,true); Assert(!notModified.FromCache && handler.FeedCalls==2,"Conditional refresh did not reuse cached payload.");
        var restarted=new GitHubUpdates(client,root,()=>instant); Assert(restarted.CheckDetailedAsync("0.2.0",false).Result.Release?.Version=="0.3.0" && handler.FeedCalls==2,"Persisted cache lost release channels.");
        instant=instant.AddHours(7); failFeed=true;
        Assert(Check().Release?.Version=="0.4.0-preview.1" && handler.ApiCalls==1,"Malformed feed did not fall back to API.");
        File.WriteAllText(Path.Combine(root,"update-check-v1.json"),"{broken");
        var damaged=new GitHubUpdates(client,root,()=>instant); Assert(damaged.CheckDetailedAsync("0.2.0",true).Result.Release is not null,"Broken cache prevented a fresh check.");
    }
    internal static void RateLimits(string root)
    {
        var instant=new DateTimeOffset(2026,12,2,0,0,0,TimeSpan.Zero); var reset=instant.AddHours(1); bool fail=true;
        using var handler=new Handler(request =>
        {
            if(request.RequestUri!.Host!="api.github.com") return Response(HttpStatusCode.NotFound);
            if(!fail) return Response(HttpStatusCode.OK,Releases());
            var response=Response(HttpStatusCode.Forbidden,"{\"message\":\"API rate limit exceeded\"}"u8.ToArray());
            response.Headers.Add("x-ratelimit-remaining","0"); response.Headers.Add("x-ratelimit-reset",reset.ToUnixTimeSeconds().ToString()); return response;
        });
        using var client=new HttpClient(handler); var service=new GitHubUpdates(client,root,()=>instant);
        var result=service.CheckDetailedAsync("0.2.0",true).Result;
        Assert(result.Release is null && result.Problem?.Contains("额度")==true && result.RetryAt==reset,"403 was not translated into a rate-limit status.");
        instant=instant.AddMinutes(2); var reopened=new GitHubUpdates(client,root,()=>instant); reopened.CheckDetailedAsync("0.2.0",true,true).GetAwaiter().GetResult();
        Assert(handler.ApiCalls==1,"Restart retried the API before its reset time.");
        instant=reset.AddSeconds(1); fail=false; Assert(reopened.CheckDetailedAsync("0.2.0",true,true).Result.Release is not null && handler.ApiCalls==2,"Rate-limit recovery never retried.");
        instant=instant.AddHours(7); fail=true; var stale=reopened.CheckDetailedAsync("0.2.0",true,true).Result;
        Assert(stale.FromCache && stale.Release is not null && stale.Problem is not null,"Rate-limit failure discarded previously verified release metadata.");
        using var cancel=new CancellationTokenSource(); cancel.Cancel();
        try { reopened.CheckDetailedAsync("0.2.0",true,true,cancel.Token).GetAwaiter().GetResult(); throw new InvalidOperationException("Canceled check ran."); } catch(OperationCanceledException) { }
        using var secondary=new HttpClient(new Handler(request =>
        {
            if(request.RequestUri!.Host!="api.github.com") return Response(HttpStatusCode.BadGateway);
            var response=Response(HttpStatusCode.TooManyRequests); response.Headers.RetryAfter=new(TimeSpan.FromMinutes(3)); return response;
        }));
        var limited=new GitHubUpdates(secondary,null,()=>instant).CheckDetailedAsync("0.2.0",true).Result;
        Assert(limited.RetryAt==instant.AddMinutes(3),"429 Retry-After was ignored.");
    }
}
