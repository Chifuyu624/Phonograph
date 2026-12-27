// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Phonograph.Library;

namespace Phonograph.App;

public sealed partial class UiBridge
{
    private readonly Dictionary<string, CancellationTokenSource> _onlineRequests = new();
    private JsonObject _onlineOptions;
    private readonly LyricMatches _lyricMatches = new();
    private OnlineCatalog _catalog;
    private static readonly JsonSerializerOptions MatchJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private void CancelOnline(string slot)
    {
        if (_onlineRequests.Remove(slot, out var pending)) pending.Cancel();
    }

    private static string ProjectLink()
    {
        var url = typeof(UiBridge).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "ProjectUrl")?.Value;
        return Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https" &&
            u.UserInfo.Length == 0 && u.Query.Length == 0 && !url.Contains('(') && !url.Contains(')') ? u.AbsoluteUri : null;
    }

    private async void OnlineMatch(JsonObject msg)
    {
        string slot = msg["slot"]?.GetValue<string>();
        if (slot is not ("lookup" or "cover" or "lyrics")) return;
        CancelOnline(slot);
        string job = msg["job"]?.GetValue<string>();
        if (job == "cancel") return;
        string path = msg["path"]?.GetValue<string>();
        var reply = new JsonObject { ["request"] = msg["request"]?.GetValue<int>(), ["slot"] = slot, ["path"] = path };
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(22));
        var token = source.Token;
        MatchItem[] lyrics = null;
        _onlineRequests[slot] = source;
        try
        {
            var track = _svc.Library.Tracks.Find(t => t.Path == path);
            if (track == null) throw new CatalogError("这首歌已不在资料库");
            bool current = _svc.Engine.CurrentPath == path;
            double duration = current ? _svc.Engine.Duration.TotalSeconds : _resume?.Path == path ? _resume.Duration : 0;
            bool manual = slot == "lookup";
            if (manual && job is not ("lyrics" or "cover" or "image")) throw new CatalogError("请重新选择");
            if (!manual && job != slot && !(slot == "lyrics" && job == "pin")) throw new CatalogError("请重新选择");
            long pinned = 0;
            if (!manual)
            {
                if (job == "pin")
                {
                    string id = _onlineOptions?["pins"]?[path]?["id"]?.GetValue<string>();
                    if (!long.TryParse(id, out pinned) || pinned <= 0) throw new CatalogError("没有已选的歌词");
                }
                else
                {
                    string option = slot == "lyrics" ? "autoLyrics" : "autoCover";
                    if (!current || _onlineOptions?[option]?.GetValue<bool>() != true) throw new CatalogError("自动匹配未启用");
                }
            }
            var client = _catalog ??= new OnlineCatalog(contact: ProjectLink());
            string image = msg["id"]?.GetValue<string>();
            var query = new MatchQuery(msg["title"]?.GetValue<string>(), msg["artist"]?.GetValue<string>(),
                msg["album"]?.GetValue<string>(), duration);
            // This work has no dependency on an audio callback. Never use the scanner's fallback
            // fields for background requests: they may have been inferred from folder names.
            await Task.Run(async () =>
            {
                if (job == "image")
                {
                    reply["picture"] = await client.Picture(image, token);
                    return;
                }
                if (!manual && pinned == 0)
                {
                    var tags = TagReader.Read(path);
                    string artist = job == "cover" && !string.IsNullOrWhiteSpace(tags.AlbumArtist) ? tags.AlbumArtist : tags.Artist;
                    if (string.IsNullOrWhiteSpace(artist) || artist is "未知艺术家" or "Various Artists" or "群星" ||
                        (job == "lyrics" && (string.IsNullOrWhiteSpace(tags.Title) || duration <= 0)) ||
                        (job == "cover" && (string.IsNullOrWhiteSpace(tags.Album) || tags.Album == "未知专辑"))) return;
                    query = new MatchQuery(OnlineCatalog.Field(tags.Title), OnlineCatalog.Field(artist), OnlineCatalog.Field(tags.Album), duration);
                }
                var items = job == "cover" ? await client.FindCovers(query, token) : await client.FindLyrics(query, token, pinned);
                if (!manual && pinned == 0)
                {
                    if (items.Count(x => x.Exact) != 1) return;
                    var match = items.First(x => x.Exact);
                    if (job == "cover") reply["picture"] = await client.Picture(match.Id, token);
                    items = [match];
                }
                token.ThrowIfCancellationRequested();
                if (job is "lyrics" or "pin") lyrics = items;
                reply["items"] = JsonSerializer.SerializeToNode(items, MatchJson);
            }, token);
        }
        catch (CatalogError e) { reply["error"] = e.Message; }
        catch (OperationCanceledException) { reply["error"] = "连接超时，请稍后重试"; }
        catch (JsonException) { reply["error"] = "服务返回的内容无法解析"; }
        catch (Exception) { reply["error"] = "无法连接服务，请检查网络后重试"; }
        if (_onlineRequests.TryGetValue(slot, out var active) && active == source)
        {
            _onlineRequests.Remove(slot);
            if (lyrics != null && reply["error"] == null)
                _lyricMatches.Remember(path, slot == "lookup" ? slot : job, lyrics);
            // Keep serialization of the bounded lyric/image preview off the WebView dispatcher.
            await Task.Run(() => Post("online", reply));
        }
    }
}
