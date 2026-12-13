using InspectionPhotoRepair;
using InspectionPhotoRepair.Core;
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using static Regression;

internal static class UpdateChecks
{
    internal sealed class Feed : HttpMessageHandler
    {
        internal string Response = Payload("v99.10.0");
        internal int Calls;
        internal HttpStatusCode Code = HttpStatusCode.OK;
        internal readonly TaskCompletionSource<bool> Started = new();
        internal bool Wait;
        internal bool ValidRequest;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            ValidRequest = request.Method == HttpMethod.Get && request.RequestUri.AbsoluteUri == ReleaseFeed.Endpoint
                && request.Headers.Authorization == null && request.Content == null
                && request.Headers.UserAgent.ToString() == "InspectionPhotoRepair";
            Started.TrySetResult(true);
            if (Wait) await Task.Delay(Timeout.Infinite, token);
            if (Response == null) throw new HttpRequestException("offline");
            return new HttpResponseMessage(Code) { Content = new StringContent(Response) };
        }
    }

    internal static string Payload(string tag) =>
        "{\"tag_name\":\"" + tag + "\",\"draft\":false,\"prerelease\":false,\"html_url\":\"file:///not-a-release\"}";

    internal static async Task Run()
    {
        var temp = Path.Combine("artifacts", "updates-" + Guid.NewGuid().ToString("N"));
        var first = new Feed();
        using (var state = new UpdateSettings(temp, first))
        {
            Assert(state.AutoCheck && !state.Available, "default check");
            await state.CheckAsync(true);
            Assert(first.ValidRequest && first.Calls == 1 && state.ShowNotice, "first run");
            Assert(state.ReleasePage == "https://github.com/zjkl19/InspectionPhotoRepair/releases/tag/v99.10.0", "release link");
            state.Dismiss();
            Assert(!state.ShowNotice && state.Available, "dismiss");
            state.AutoCheck = false;
        }
        var feed = new Feed();
        using (var state = new UpdateSettings(temp, feed))
        {
            await state.CheckAsync(true);
            Assert(!state.AutoCheck && feed.Calls == 0, "opt-out");
            feed.Response = Payload(App.VersionLabel);
            await state.CheckAsync(false);
            Assert(feed.Calls == 1 && !state.Available && state.Status.Contains("已是最新"), "manual when disabled");
            feed.Response = Payload("v0.99.9");
            await state.CheckAsync(false);
            Assert(!state.Available && state.Status.Contains("已是最新"), "no downgrade");
            foreach (string json in new[] { "garbage", "{}", "null", Payload("v1.1.0-beta"),
                Payload("v99.1.0/extra"), Payload("v99.1.0").Replace("false", "true"),
                Payload("v99.1.0").Replace("prerelease\":false", "prerelease\":true"), null })
            {
                feed.Response = json;
                await state.CheckAsync(false);
                Assert(!state.Available && state.CanCheck && !state.Status.Contains("已是最新"), "invalid response: " + json);
            }
            feed.Code = (HttpStatusCode)429;
            feed.Response = Payload("v99.1.0");
            await state.CheckAsync(false);
            Assert(!state.Available && state.CanCheck && state.Status.Contains("限制"), "rate limit");
            state.AutoCheck = true;
        }
        var slow = new Feed { Wait = true };
        using (var state = new UpdateSettings(temp, slow))
        {
            Assert(state.AutoCheck, "re-enabled");
            var task = state.CheckAsync(true);
            await slow.Started.Task;
            await state.CheckAsync(false);
            Assert(!state.CanCheck && slow.Calls == 1, "concurrent requests");
            state.AutoCheck = false;
            await task;
            Assert(state.CanCheck && !state.ShowNotice, "auto check cancellation");
        }
        Console.WriteLine("Update checks passed: settings, opt-out, manual, stable tags, trusted links, failures, cancellation");
    }

    internal static async Task CheckLive(string expected)
    {
        using var client = ReleaseFeed.CreateClient();
        var latest = await ReleaseFeed.LatestAsync(client, CancellationToken.None);
        Console.WriteLine($"Anonymous GitHub latest: v{latest}, running {App.VersionLabel}");
        Assert("v" + latest == expected, "Unexpected live version");
    }
}
