// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Phonograph.App;

public sealed partial class UiBridge
{
    private static readonly string SourceCheckExe = Path.Combine(
        AppContext.BaseDirectory, "sourcecheck", "Phonograph.SourceCheck.Desktop.exe");
    private bool _startingSourceCheck;

    // Only a deliberate library request may open the companion with no arguments.
    // A stale selection must never silently broaden the scope to the whole library.
    private async void OpenSourceCheck(JsonObject request)
    {
        if (_disposed || _startingSourceCheck) return;
        _startingSourceCheck = true;
        void Fail(string text) => Post("sourceCheckError", new JsonObject { ["text"] = text });
        try
        {
            var launch = new ProcessStartInfo(SourceCheckExe)
            {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(SourceCheckExe)
            };
            launch.Environment["PHONOGRAPH_UI_LANGUAGE"] = UiLanguage.Code;
            launch.Environment["PHONOGRAPH_PROFILE"] = _svc.DataDir;
            if (request["scope"]?.GetValue<string>() == "tracks")
            {
                if (request["paths"] is not JsonArray paths || paths.Count == 0)
                {
                    Fail(UiLanguage.T("请先选择歌曲"));
                    return;
                }
                var allowed = _svc.Library.Tracks.Select(t => t.Path).ToHashSet(StringComparer.Ordinal);
                var selected = new HashSet<string>(StringComparer.Ordinal);
                int length = SourceCheckExe.Length + 3;
                foreach (var item in paths)
                {
                    string path = item?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(path) || !allowed.Contains(path) ||
                        !Path.IsPathFullyQualified(path) || Path.GetPathRoot(path)?.Length != 3 ||
                        path.AsSpan(2).Contains(':') || path != Path.GetFullPath(path))
                    {
                        Fail(UiLanguage.T("请选择当前资料库中的本地歌曲"));
                        return;
                    }
                    if (!selected.Add(path)) continue;
                    length += path.Length + 3; // space and quotes, Windows limit is 32767 characters
                    if (length >= 32767)
                    {
                        Fail(UiLanguage.T("所选路径总长超限，请分批选择，或在设置的资料库页分析全部歌曲"));
                        return;
                    }
                    launch.ArgumentList.Add(path);
                }
            }
            else if (request["scope"]?.GetValue<string>() != "library" || request.ContainsKey("paths"))
            {
                Fail(UiLanguage.T("请选择歌曲或整个资料库"));
                return;
            }

            string failure = await Task.Run(() =>
            {
                if (!File.Exists(SourceCheckExe)) return UiLanguage.T("未找到音源分析工具");
                var checkedDrives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string path in launch.ArgumentList)
                {
                    string root = Path.GetPathRoot(path);
                    if (checkedDrives.Add(root) && new DriveInfo(root).DriveType is not
                        (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
                        return UiLanguage.T("音源分析仅支持本地文件");
                    if (!File.Exists(path)) return UiLanguage.T("部分歌曲文件已不可用，请重新选择");
                }
                using var process = Process.Start(launch);
                return process == null ? UiLanguage.T("无法启动音源分析工具") : null;
            });
            if (failure != null) Fail(failure);
        }
        catch (Exception ex)
        {
            StartupLog.Write("音源分析启动失败 " + ex.GetType().Name);
            Fail(UiLanguage.T("无法打开音源分析，请检查工具和所选文件"));
        }
        finally { _startingSourceCheck = false; }
    }
}
