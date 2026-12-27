// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Phonograph.Library;

namespace Phonograph.App
{
    public sealed partial class UiBridge
    {
        private readonly SemaphoreSlim _lyricChanges = new(1, 1);
        private bool _exportingLyric;

        private async void ExportLyric(JsonObject msg)
        {
            if (_exportingLyric) return;
            _exportingLyric = true;
            var reply = new JsonObject();
            try
            {
                string path = msg["path"]?.GetValue<string>();
                string id = msg["id"]?.GetValue<string>();
                reply["path"] = path;
                reply["id"] = id;
                MatchItem Current() => _lyricMatches.Current(_onlineOptions, _svc.Engine.CurrentPath ?? _resume?.Path, path, id);
                var match = Current();
                if (match == null)
                {
                    reply["error"] = UiLanguage.T("当前歌词不可导出，请确认已开启导出并重新选择歌词。");
                    return;
                }
                // Leave WebView's message callback before entering a native modal loop.
                await Task.Yield();
                var picker = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = UiLanguage.T("导出 ") + Path.GetFileNameWithoutExtension(path) + (match.Timed ? ".lrc" : ".txt") + UiLanguage.T(" · 选择文件夹"),
                    Multiselect = false
                };
                if (picker.ShowDialog(System.Windows.Window.GetWindow(_web)) != true) return;
                if (!ReferenceEquals(Current(), match))
                {
                    reply["error"] = UiLanguage.T("歌曲或歌词已切换，未导出。");
                    return;
                }
                string directory = picker.FolderName;
                int delay = _onlineOptions?["pins"]?[path]?["offset"]?.GetValue<int>() ?? 0;
                string target = await Task.Run(() => LyricExport.Write(directory, path, match, delay));
                reply["name"] = Path.GetFileName(target);
                // A missing link only affects offline reuse. The chosen export already succeeded.
                try
                {
                    await Task.Run(() => LyricExport.RememberFile(_svc.DataDir, path, target, match, delay));
                    reply["linked"] = true;
                }
                catch (Exception ex) { StartupLog.Write("无法关联导出的歌词 " + ex.GetType().Name); }
            }
            catch (Exception ex)
            {
                StartupLog.Write("导出歌词失败 " + ex.GetType().Name);
                reply["error"] = UiLanguage.T("无法导出歌词，请检查文件夹权限或可用空间。");
            }
            finally
            {
                _exportingLyric = false;
                Post("lyricExported", reply);
            }
        }

        private void SetLyricsFolder(bool clear)
        {
            string folder = null;
            if (!clear)
            {
                var picker = new Microsoft.Win32.OpenFolderDialog { Title = UiLanguage.T("选择存放同名 LRC 的文件夹") };
                if (picker.ShowDialog() != true) return;
                folder = picker.FolderName;
            }
            var cfg = _svc.LoadConfig();
            cfg.LyricsFolder = folder;
            _svc.SaveConfig(cfg);
            var saved = _svc.LoadConfig().LyricsFolder;
            if (folder != saved) Post("error", new JsonObject { ["text"] = UiLanguage.T("无法保存歌词文件夹设置") });
            Post("lyricsFolder", new JsonObject { ["folder"] = saved });
        }

        // Only accept the song currently displayed by this player. Never accept a destination file from JS.
        private async void HandleLyrics(JsonObject msg, bool save)
        {
            string path = _svc.Engine.CurrentPath ?? _resume?.Path;
            string requested = msg["path"]?.GetValue<string>() ?? path;
            var reply = new JsonObject
            {
                ["path"] = requested, ["request"] = msg["request"]?.GetValue<int>(), ["saved"] = save
            };
            if (string.IsNullOrEmpty(path) || !string.Equals(requested, path, StringComparison.OrdinalIgnoreCase))
            {
                reply["error"] = UiLanguage.T("歌曲已切换，请重新选择。");
                Post("lyrics", reply);
                return;
            }
            try
            {
                string folder = _svc.LoadConfig().LyricsFolder;
                // A flat lyric folder cannot distinguish two different songs called e.g. 01.flac.
                if (!string.IsNullOrEmpty(folder))
                {
                    string name = Path.GetFileNameWithoutExtension(path);
                    if (_svc.Library.Tracks.Any(t => !string.Equals(t.Path, path, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(Path.GetFileNameWithoutExtension(t.Path), name, StringComparison.OrdinalIgnoreCase)))
                        folder = null;
                }
                LyricChoice choice = save ? new LyricChoice(msg["text"]?.GetValue<string>(),
                    msg["offset"]?.GetValue<int>() ?? 0, msg["instrumental"]?.GetValue<bool>() ?? false) : null;
                await _lyricChanges.WaitAsync();
                try
                {
                    await Task.Run(() =>
                    {
                        if (save) LyricStore.Save(_svc.DataDir, path, choice);
                        else choice = LyricStore.Get(_svc.DataDir, path);
                    });
                }
                finally { _lyricChanges.Release(); }

                string pin = _onlineOptions?["pins"]?[path]?["id"]?.GetValue<string>();
                int delay = _onlineOptions?["pins"]?[path]?["offset"]?.GetValue<int>() ?? 0;
                bool allowLink = !save && _onlineOptions?["skipLyrics"]?[path]?.GetValue<bool>() != true;
                await Task.Run(() =>
                {
                    // A pinned version wins over other local sources, as in online.js.
                    // An automatic match only fills an empty lyric view.
                    if (allowLink && pin != null && TryLinkedLyric(reply, path, pin, delay)) return;
                    reply["offset"] = choice.Offset;
                    reply["instrumental"] = choice.Instrumental;
                    reply["custom"] = choice.Text != null;
                    reply["text"] = LyricStore.Resolve(path, choice, folder, out string source);
                    reply["source"] = source;
                    if (allowLink && pin == null && !choice.Instrumental && reply["text"] == null)
                        TryLinkedLyric(reply, path, null, 0);
                });
            }
            catch (Exception ex)
            {
                StartupLog.Write("歌词处理失败 " + ex.Message);
                reply["error"] = save ? UiLanguage.T("无法保存歌词，请检查文件和配置目录。") : UiLanguage.T("无法读取歌词，可手动载入。");
            }
            Post("lyrics", reply);
        }

        private bool TryLinkedLyric(JsonObject reply, string path, string pin, int delay)
        {
            var (id, text) = LyricExport.Read(_svc.DataDir, path, pin);
            if (text == null) return false;
            reply["text"] = text;
            reply["onlineId"] = id;
            reply["exported"] = true;
            reply["offset"] = delay;
            reply["source"] = UiLanguage.T("本地文件 · LRCLIB");
            return true;
        }
    }
}
