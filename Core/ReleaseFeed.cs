using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Threading.Tasks;

namespace InspectionPhotoRepair.Core;

internal static class ReleaseFeed
{
    private const string Repository = "zjkl19/InspectionPhotoRepair";
    internal const string Endpoint = "https://api.github.com/repos/" + Repository + "/releases/latest";
    internal const string Releases = "https://github.com/" + Repository + "/releases/";

    [DataContract]
    private sealed class Release
    {
        [DataMember(Name = "tag_name", IsRequired = true)] public string Tag { get; set; }
        [DataMember(Name = "draft", IsRequired = true)] public bool Draft { get; set; }
        [DataMember(Name = "prerelease", IsRequired = true)] public bool Prerelease { get; set; }
    }

    internal static HttpClient CreateClient(HttpMessageHandler handler = null)
    {
        var client = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        })
        {
            Timeout = TimeSpan.FromSeconds(8),
            MaxResponseContentBufferSize = 512 * 1024
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("InspectionPhotoRepair");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    internal static async Task<Version> LatestAsync(HttpClient client, CancellationToken token)
    {
        using var response = await client.GetAsync(Endpoint, token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Forbidden || (int)response.StatusCode == 429)
            throw new RateLimitException();
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException("无法获取 GitHub 发布信息，请稍后再试。");

        using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        var release = (Release)new DataContractJsonSerializer(typeof(Release)).ReadObject(stream);
        token.ThrowIfCancellationRequested();
        // Never launch a URL from the response. Only accept this project's stable vX.Y.Z tags.
        var tag = release?.Tag;
        if (string.IsNullOrEmpty(tag) || release.Draft || release.Prerelease || tag[0] != 'v' ||
            !Version.TryParse(tag.Substring(1), out var version) || version.Build < 0 ||
            version.Revision >= 0 || "v" + version != tag)
            throw new InvalidDataException("未识别到正式版标签。");
        return version;
    }

    internal sealed class RateLimitException : HttpRequestException { }
}
