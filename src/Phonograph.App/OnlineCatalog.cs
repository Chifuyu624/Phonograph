// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Phonograph.App;

// No filesystem paths, playback objects, credentials or arbitrary URLs cross this boundary.
internal sealed record MatchQuery(string Title, string Artist, string Album, double Seconds = 0);
internal sealed record MatchItem(string Id, string Title, string Artist, string Album,
    double Seconds = 0, string Text = null, bool Timed = false, string Year = null, bool Exact = false);
internal sealed class CatalogError(string message) : Exception(message);

internal sealed class OnlineCatalog : IDisposable
{
    private const string Lyrics = "https://lrclib.net/api/";
    private const string Music = "https://musicbrainz.org/ws/2/";
    private readonly HttpClient _http;
    private readonly Pace _lyrics, _music, _art;
    private readonly Dictionary<string, MatchItem[]> _albums = new();
    private readonly Dictionary<Guid, string> _pictures = new();
    private static readonly Regex Stamp = new(@"\[\d{1,3}:[0-5]\d(?:[.:]\d{1,3})?\]", RegexOptions.CultureInvariant);

    public OnlineCatalog(HttpMessageHandler handler = null, string contact = null)
    {
        _http = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        }) { Timeout = Timeout.InfiniteTimeSpan };
        string about = string.IsNullOrWhiteSpace(contact) ? "Windows local development build" : contact;
        var assembly = typeof(OnlineCatalog).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? assembly.GetName().Version?.ToString() ?? "dev";
        version = Regex.Replace(version.Split('+')[0], @"[^A-Za-z0-9.-]", "-");
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"Phonograph/{version} ({about})");
        // Identified, unregistered clients get about 90 requests/minute per IP.
        // Leave headroom for other traffic and never delay the first request.
        _lyrics = new Pace(750);
        _music = new Pace(1100);
        _art = new Pace(400);
    }
    public void Dispose() => _http.Dispose();

    // Serialize requests per provider, including redirects and response reads. After a 429/503
    // fail fast during the server's backoff window instead of accumulating a queue of retries.
    private sealed class Pace(int gap)
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private long _next, _retry;
        public async Task<byte[]> Run(Func<Task<byte[]>> read, CancellationToken token)
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                long now = Environment.TickCount64;
                if (_retry > now) throw new CatalogError("服务繁忙，请稍后再试");
                if (_next > now) await Task.Delay((int)(_next - now), token).ConfigureAwait(false);
                return await read().ConfigureAwait(false);
            }
            finally { _next = Environment.TickCount64 + gap; _gate.Release(); }
        }
        public void Busy(HttpResponseMessage response)
        {
            var after = response.Headers.RetryAfter;
            var delay = after?.Delta ?? (after?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromSeconds(15);
            _retry = Environment.TickCount64 + (long)Math.Max(1000, delay.TotalMilliseconds) + Random.Shared.Next(100, 700);
            throw new CatalogError("服务繁忙，请稍后再试");
        }
    }

    private static bool ArtHost(Uri url) => url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort &&
        url.UserInfo.Length == 0 && (url.Host == "coverartarchive.org" || url.Host == "archive.org" ||
        url.Host.EndsWith(".archive.org", StringComparison.OrdinalIgnoreCase));

    private Task<byte[]> Read(string address, Pace pace, int limit, CancellationToken token) =>
        pace.Run(async () =>
        {
            Uri url = new(address);
            bool retried = false;
            for (int hop = 0; hop < 6; hop++)
            {
                using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                int code = (int)response.StatusCode;
                if (code == 404) return null;
                // MusicBrainz occasionally returns a one-second global load-shedding window.
                // Only retry one short, explicit 503 backoff, without releasing the provider gate.
                if (!retried && pace == _music && code == 503 && response.Headers.RetryAfter?.Delta is TimeSpan retry &&
                    retry.TotalSeconds is >= 1 and <= 3)
                {
                    retried = true;
                    await Task.Delay(retry + TimeSpan.FromMilliseconds(Random.Shared.Next(300, 850)), token).ConfigureAwait(false);
                    continue;
                }
                if (code == 429 || code == 503) pace.Busy(response);
                if (code is 301 or 302 or 303 or 307 or 308 && pace == _art &&
                    response.Headers.Location is Uri target && Uri.TryCreate(url, target, out var next) && ArtHost(next))
                {
                    url = next;
                    continue;
                }
                if (code != 200) throw new CatalogError("服务暂不可用，请稍后再试");
                if (response.Content.Headers.ContentLength > limit) throw new CatalogError("在线内容过大");
                using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                using var bytes = new MemoryStream();
                var block = new byte[16384];
                int n;
                while ((n = await input.ReadAsync(block, token).ConfigureAwait(false)) > 0)
                {
                    if (bytes.Length + n > limit) throw new CatalogError("在线内容过大");
                    bytes.Write(block, 0, n);
                }
                return bytes.ToArray();
            }
            throw new CatalogError("封面地址无效");
        }, token);

    internal static string Field(string value)
    {
        string s = (value ?? "").Trim();
        if (s.Length > 150 || s.Any(char.IsControl) || s.Contains('\\') || s.Contains(":/") ||
            s.StartsWith('/') || s.Contains('@'))
            throw new CatalogError("请只填写歌曲信息，勿输入路径、网址或邮箱");
        return s;
    }

    private static string Key(string s) => new((s ?? "").Normalize(NormalizationForm.FormKC)
        .Where(c => !char.IsWhiteSpace(c) && !"·‐‑−-._，,、'’「」“”()（）【】".Contains(c)).Select(char.ToUpperInvariant).ToArray());
    private static bool Same(string x, string y) => Key(x) is { Length: > 0 } a && a == Key(y);
    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString().Trim() : "";
    private static string Label(JsonElement e, string name) => Str(e, name) is { Length: <= 300 } s ? s : "";
    private static IEnumerable<JsonElement> Many(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();
    private static double Duration(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) && n is > 0 and < 86400000 ? n : 0;
    private static string Enc(string s) => Uri.EscapeDataString(s);
    private static string Term(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";

    public async Task<MatchItem[]> FindLyrics(MatchQuery q, CancellationToken token, long pinnedId = 0)
    {
        string url;
        if (pinnedId > 0) url = Lyrics + "get/" + pinnedId;
        else
        {
            string title = Field(q.Title), artist = Field(q.Artist), album = Field(q.Album);
            if (title.Length == 0) throw new CatalogError("请填写歌名");
            url = Lyrics + "search?track_name=" + Enc(title) + (artist.Length == 0 ? "" : "&artist_name=" + Enc(artist))
                + (album.Length == 0 ? "" : "&album_name=" + Enc(album));
        }
        var raw = await Read(url, _lyrics, 4_000_000, token).ConfigureAwait(false);
        if (raw == null) return [];
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        var candidates = new List<MatchItem>();
        void Add(JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("id", out var key) ||
                key.ValueKind != JsonValueKind.Number || !key.TryGetInt64(out long id) || id <= 0 ||
                (pinnedId > 0 && id != pinnedId) || (e.TryGetProperty("instrumental", out var flag) && flag.ValueKind == JsonValueKind.True))
                return;
            string title = Label(e, "trackName"), artist = Label(e, "artistName"), album = Label(e, "albumName");
            string text = Str(e, "syncedLyrics");
            bool timed = Stamp.IsMatch(text);
            if (!timed) text = Str(e, "plainLyrics");
            if (title.Length == 0 || text.Length == 0 || text.Contains('\0') || Encoding.UTF8.GetByteCount(text) > 262144) return;
            double seconds = Duration(e, "duration");
            bool exact = timed && Same(q.Title, title) && Same(q.Artist, artist) &&
                (string.IsNullOrWhiteSpace(q.Album) || Same(q.Album, album)) &&
                q.Seconds > 0 && seconds > 0 && Math.Abs(seconds - q.Seconds) <= 2;
            candidates.Add(new MatchItem(id.ToString(), title, artist, album, seconds, text, timed, Exact: exact));
        }
        if (pinnedId > 0) Add(root);
        else foreach (var e in root.EnumerateArray()) Add(e);
        // Preview a timed version first, but keep plain alternatives for the right
        // recording. Automatic matching still requires one unique exact match.
        return candidates.DistinctBy(x => x.Id).OrderByDescending(x => x.Exact).ThenByDescending(x => x.Timed)
            .ThenByDescending(x => Same(q.Title, x.Title)).ThenByDescending(x => Same(q.Artist, x.Artist))
            .ThenByDescending(x => Same(q.Album, x.Album))
            .ThenBy(x => q.Seconds > 0 ? Math.Abs(x.Seconds - q.Seconds) : 0).Take(20).ToArray();
    }

    private static string Credit(JsonElement e) => string.Concat(Many(e, "artist-credit")
        .Select(c => Label(c, "name") + (c.TryGetProperty("joinphrase", out var j) && j.ValueKind == JsonValueKind.String ? j.GetString() : "")));

    public async Task<MatchItem[]> FindCovers(MatchQuery q, CancellationToken token)
    {
        string album = Field(q.Album), artist = Field(q.Artist);
        bool byAlbum = album.Length > 0;
        string name = byAlbum ? album : Field(q.Title);
        if (name.Length == 0) throw new CatalogError("请填写专辑名或歌名");
        string query = (byAlbum ? "releasegroup:" : "recording:") + Term(name) +
            (artist.Length > 0 ? " AND artist:" + Term(artist) : "");
        string url = Music + (byAlbum ? "release-group/" : "recording/") + "?query=" + Enc(query) + "&fmt=json&limit=12";
        token.ThrowIfCancellationRequested();
        if (byAlbum)
            lock (_albums) if (_albums.TryGetValue(url, out var previous)) return previous;
        var raw = await Read(url, _music, 2_500_000, token).ConfigureAwait(false);
        if (raw == null) return [];
        using var doc = JsonDocument.Parse(raw);
        var result = new List<MatchItem>();
        void Add(JsonElement group, string credit, string recording, double duration, string fallbackTitle)
        {
            if (group.ValueKind != JsonValueKind.Object || !Guid.TryParseExact(Str(group, "id"), "D", out var id)) return;
            string title = Label(group, "title");
            if (title.Length == 0) title = fallbackTitle;
            if (title.Length == 0 || credit.Length > 300) return;
            string date = Label(group, "first-release-date");
            result.Add(new MatchItem(id.ToString("D"), recording, credit, title, duration,
                Year: date.Length >= 4 ? date[..4] : "", Exact: byAlbum && Same(album, title) && Same(artist, credit)));
        }
        foreach (var e in Many(doc.RootElement, byAlbum ? "release-groups" : "recordings"))
        {
            if (byAlbum) Add(e, Credit(e), "", 0, "");
            else foreach (var release in Many(e, "releases").Take(8))
            {
                if (release.TryGetProperty("release-group", out var group))
                    Add(group, Credit(e), Label(e, "title"), Duration(e, "length") / 1000, Label(release, "title"));
            }
        }
        var ordered = result.DistinctBy(x => x.Id).OrderByDescending(x => x.Exact)
            .ThenByDescending(x => Same(artist, x.Artist)).ThenByDescending(x => Same(name, byAlbum ? x.Album : x.Title))
            .ThenBy(x => q.Seconds > 0 ? Math.Abs(x.Seconds - q.Seconds) : 0).Take(10).ToArray();
        if (byAlbum && ordered.Length != 0) lock (_albums)
        {
            if (_albums.Count >= 32) _albums.Remove(_albums.Keys.First());
            _albums[url] = ordered;
        }
        return ordered;
    }

    // Limit decoded dimensions as well as compressed size before the WebView allocates a bitmap.
    private static string Thumbnail(ReadOnlySpan<byte> bytes)
    {
        static bool Size(uint n) => n is > 0 and <= 2400;
        if (bytes.Length >= 24 && bytes.StartsWith(new byte[] {137,80,78,71,13,10,26,10}) &&
            bytes[12..16].SequenceEqual("IHDR"u8) && Size(BinaryPrimitives.ReadUInt32BigEndian(bytes[16..])) &&
            Size(BinaryPrimitives.ReadUInt32BigEndian(bytes[20..]))) return "png";
        if (bytes.Length < 12 || bytes[0] != 255 || bytes[1] != 216) return null;
        for (int p = 2; p + 8 < bytes.Length; )
        {
            if (bytes[p++] != 255) break;
            while (p + 8 < bytes.Length && bytes[p] == 255) p++;
            byte marker = bytes[p++];
            if (marker is 0xda or 0xd9 || p + 7 > bytes.Length) break;
            int length = BinaryPrimitives.ReadUInt16BigEndian(bytes[p..]);
            if (length < 2 || length > bytes.Length - p) break;
            if (marker is 0xc0 or 0xc1 or 0xc2 && length >= 8 &&
                Size(BinaryPrimitives.ReadUInt16BigEndian(bytes[(p+3)..])) &&
                Size(BinaryPrimitives.ReadUInt16BigEndian(bytes[(p+5)..]))) return "jpeg";
            p += length;
        }
        return null;
    }

    public async Task<string> Picture(string groupId, CancellationToken token)
    {
        if (!Guid.TryParseExact(groupId, "D", out var id)) throw new CatalogError("封面编号无效");
        token.ThrowIfCancellationRequested();
        lock (_pictures) if (_pictures.TryGetValue(id, out var previous)) return previous;
        var bytes = await Read($"https://coverartarchive.org/release-group/{id:D}/front-500", _art, 1_500_000, token).ConfigureAwait(false);
        if (bytes == null) throw new CatalogError("这个版本没有封面，请试试其他版本");
        string type = Thumbnail(bytes);
        if (type == null) throw new CatalogError("无法识别这张封面");
        string picture = $"data:image/{type};base64," + Convert.ToBase64String(bytes);
        // Keep a small session-only cache so playing an album doesn't redownload its front cover.
        lock (_pictures)
        {
            while (_pictures.Count >= 24 || _pictures.Values.Sum(s => s.Length) + picture.Length > 4_000_000)
                _pictures.Remove(_pictures.Keys.First());
            _pictures[id] = picture;
        }
        return picture;
    }
}
