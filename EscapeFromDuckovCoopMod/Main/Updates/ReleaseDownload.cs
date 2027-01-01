using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using DuckovCoop.Update;
using Newtonsoft.Json.Linq;

namespace EscapeFromDuckovCoopMod;

// Never touch Unity, the active mod, or a save from the download worker.
internal sealed class ReleaseDownload
{
    private const string Repo = "Escape-From-Duckov-Coop-Mod-Preview-Fork";
    private const string GitHub = "Ren-Pen/" + Repo;
    private const string Gitee = "xiaozhengyu/" + Repo;
    private readonly bool _github;
    private readonly string _current;
    internal readonly string DirectoryPath;
    internal string ZipPath => Path.Combine(DirectoryPath, "update.zip");
    internal volatile string Version;
    internal volatile int Percent = -1;
    internal string Digest { get; private set; }
    private Uri _asset;
    internal bool HasUpdate => _asset != null;

    internal ReleaseDownload(bool github, string current, string directory)
    {
        _github = github;
        _current = current;
        DirectoryPath = directory;
    }

    private HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DuckovCoop-Unofficial/" + _current);
        return client;
    }

    // A check only reads release metadata. Keep the selected URL and digest together
    // so the download always matches the version the player saw in the panel.
    internal async Task CheckAsync(CancellationToken cancellation)
    {
        _asset = null;
        Version = Digest = null;
        using var client = CreateClient();
        var api = _github ? "https://api.github.com/repos/" + GitHub : "https://gitee.com/api/v5/repos/" + Gitee;
        using var metadata = new MemoryStream();
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            await Fetch(client, new Uri(api + "/releases/latest"), metadata, 1024 * 1024, false, timeout.Token);
        }
        cancellation.ThrowIfCancellationRequested();
        _asset = SelectAsset(JObject.Parse(Encoding.UTF8.GetString(metadata.ToArray())));
    }

    internal async Task DownloadAsync(CancellationToken cancellation)
    {
        var asset = _asset ?? throw new InvalidOperationException("No update selected.");
        cancellation.ThrowIfCancellationRequested();
        using var client = CreateClient();
        Directory.CreateDirectory(DirectoryPath);
        try
        {
            Percent = 0;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            using (var file = new FileStream(ZipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                timeout.CancelAfter(TimeSpan.FromMinutes(10));
                await Fetch(client, asset, file, UpdatePackage.MaxBytes, true, timeout.Token);
            }
            Percent = 100;
            cancellation.ThrowIfCancellationRequested();
            UpdatePackage.Verify(ZipPath, Digest, Version);
            cancellation.ThrowIfCancellationRequested();
        }
        catch
        {
            Discard();
            throw;
        }
    }

    internal void Discard()
    {
        if (Percent < 0) return;
        try
        {
            File.Delete(ZipPath);
            Directory.Delete(DirectoryPath, false);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal Uri SelectAsset(JObject release)
    {
        var tag = (string)release["tag_name"];
        if ((bool?)release["prerelease"] != false || (bool?)release["draft"] == true ||
            tag == null || !Regex.IsMatch(tag, @"\AUnofficial-v[0-9]{1,8}\.[0-9]{1,8}\.[0-9]{1,8}\z"))
            throw new InvalidDataException("Unexpected release tag.");
        var version = tag.Substring("Unofficial-v".Length);
        var parsed = new System.Version(version);
        if (parsed.ToString() != version) throw new InvalidDataException("Non-canonical version.");
        if (parsed <= new System.Version(_current)) return null;

        // Both services also expose source archives. Never use the first ZIP, a
        // URL from the release body, or an arbitrary asset supplied by a host.
        var filename = "EscapeFromDuckovCoopMod-" + tag + ".zip";
        var asset = (release["assets"] as JArray)?.OfType<JObject>()
            .SingleOrDefault(x => (string)x["name"] == filename);
        var repo = _github ? "https://github.com/" + GitHub : "https://gitee.com/" + Gitee;
        var expected = repo + "/releases/download/" + tag + "/" + filename;
        if (asset == null || (string)asset["browser_download_url"] != expected)
            throw new InvalidDataException("Release asset missing or not mirrored yet.");

        var match = _github
            ? Regex.Match((string)asset["digest"] ?? "", @"\Asha256:([a-fA-F0-9]{64})\z")
            : Regex.Match((string)release["body"] ?? "", @"(?:\A|\n)SHA-256: ([a-fA-F0-9]{64})\s*\z");
        if (!match.Success) throw new InvalidDataException("Release checksum unavailable.");
        Digest = match.Groups[1].Value;
        Version = version;
        return new Uri(expected);
    }

    private bool AllowedRedirect(Uri target)
    {
        if (target.Scheme != Uri.UriSchemeHttps || !target.IsDefaultPort || target.UserInfo.Length != 0) return false;
        return _github
            ? target.Host == "release-assets.githubusercontent.com" || target.Host == "github.com"
            : target.Host == "foruda.gitee.com" || target.Host == "gitee.com";
    }

    private async Task Fetch(HttpClient client, Uri url, Stream output, int limit, bool zip, CancellationToken token)
    {
        for (var hop = 0; hop <= 4; hop++)
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
            if (zip && (int)response.StatusCode is 301 or 302 or 303 or 307 or 308 &&
                response.Headers.Location != null)
            {
                url = new Uri(url, response.Headers.Location);
                if (!AllowedRedirect(url)) throw new InvalidDataException("Unexpected download redirect.");
                continue;
            }

            if (response.StatusCode != HttpStatusCode.OK)
                throw new HttpRequestException("Release server HTTP " + (int)response.StatusCode);
            long? size = response.Content.Headers.ContentLength;
            if (size > limit) throw new InvalidDataException("Oversized response.");
            using var stream = await response.Content.ReadAsStreamAsync();
            using var abort = token.Register(stream.Dispose);
            var buffer = new byte[65536];
            int count;
            while ((count = await stream.ReadAsync(buffer, 0, buffer.Length, token)) != 0)
            {
                if (output.Length + count > limit) throw new InvalidDataException("Response exceeded the limit.");
                output.Write(buffer, 0, count);
                if (zip && size > 0) Percent = Math.Min(99, (int)(100L * output.Length / size.Value));
            }
            if (size.HasValue && size != output.Length) throw new InvalidDataException("Incomplete response.");
            return;
        }
        throw new HttpRequestException("Too many download redirects.");
    }
}
