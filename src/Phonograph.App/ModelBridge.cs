// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Phonograph.App;

public sealed partial class UiBridge
{
    private readonly ModelService _models;
    private CancellationTokenSource _asking;
    private int _requestId;
    private bool _editingService;
    private readonly string _modelSubmit = Guid.NewGuid().ToString("N");

    // Keep billable requests out of the general plugin command API. The page
    // takes this private sender before loading plugins. No API key enters JS.
    internal Task InstallModelSenderAsync() => _web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync($$"""
        (()=>{
          if(window!==top || location.origin!=='https://phonograph.local')return;
          const post=chrome.webview.postMessage.bind(chrome.webview),json=JSON.stringify;
          window.submitSongRequest=(event,id,text,revision)=>{
            if(!event.isTrusted || event.type!=='click' || event.currentTarget?.id!=='askSend')return false;
            post(json({cmd:'modelAsk',id,text,revision,submit:'{{_modelSubmit}}'}));
            return true;
          };
        })();
        """);

    private void PushModelStatus(string notice = null)
    {
        var status = new JsonObject();
        try
        {
            var profile = _models.Read();
            status["enabled"] = profile.Enabled;
            if (profile.Enabled)
            {
                status["model"] = profile.Model;
                status["host"] = ModelService.Address(profile.Endpoint).Authority;
                status["revision"] = profile.Revision;
            }
        }
        catch { notice = UiLanguage.T("无法读取此用户的模型配置，请重新设置。"); }
        if (notice != null) status["message"] = notice;
        Post("modelStatus", status);
    }

    // WebView callbacks must unwind before a modal WPF window starts a nested message loop.
    private void HandleModelCommand(string cmd, JsonObject msg)
    {
        if (cmd == "modelStatus") { PushModelStatus(); return; }
        if (cmd == "modelSettings")
        {
            if (_editingService || _asking != null) return;
            _editingService = true;
            _dispatcher.BeginInvoke(new Action(EditModel));
            return;
        }

        int id = msg["id"]?.GetValue<int>() ?? 0;
        if (cmd == "modelCancel")
        {
            if (id == _requestId) _asking?.Cancel();
            return;
        }
        if (cmd != "modelAsk" || id <= 0 || msg["submit"]?.GetValue<string>() != _modelSubmit) return;
        if (_asking != null || _editingService)
        {
            Post("modelReply", new JsonObject { ["id"] = id, ["error"] = UiLanguage.T("请先完成上一次操作。") });
            return;
        }
        string text = msg["text"]?.GetValue<string>() ?? "";
        string revision = msg["revision"]?.GetValue<string>();
        _requestId = id;
        var pending = _asking = new CancellationTokenSource();
        _dispatcher.BeginInvoke(new Action(() => _ = AskModel(id, text, revision, pending)));
    }

    private void EditModel()
    {
        string notice = null;
        try
        {
            if (_disposed) return;
            ModelService.Profile old;
            try { old = _models.Read(); }
            catch { old = ModelService.Blank; }
            var edit = ModelDialogs.Edit(Window.GetWindow(_web), old == ModelService.Blank || old.Enabled,
                old.Endpoint, old.Model, old.Key.Length > 0);
            if (edit != null && !_disposed)
            {
                var next = _models.Save(old, edit);
                notice = next.Enabled ? UiLanguage.T("模型配置已保存。") : UiLanguage.T("模型服务已关闭。");
            }
        }
        catch (ModelService.Problem e) { notice = e.Message; }
        catch { notice = UiLanguage.T("模型设置未保存，请检查本机配置目录。"); }
        finally
        {
            _editingService = false;
            if (!_disposed) PushModelStatus(notice);
        }
    }

    private async Task AskModel(int id, string text, string revision, CancellationTokenSource pending)
    {
        var result = new JsonObject { ["id"] = id };
        try
        {
            if (_disposed) return;
            var answer = await _models.AskAsync(text, revision, pending.Token);
            if (answer == null || pending.IsCancellationRequested) result["cancelled"] = true;
            else result["fields"] = answer;
        }
        catch (Exception) when (pending.IsCancellationRequested) { result["cancelled"] = true; }
        catch (OperationCanceledException) { result["error"] = UiLanguage.T("服务响应超时，可以试试本地解析。"); }
        catch (ModelService.Problem e) { result["error"] = e.Message; }
        catch (HttpRequestException) { result["error"] = UiLanguage.T("无法连接模型服务，请检查地址和网络。"); }
        catch { result["error"] = UiLanguage.T("模型请求失败，请检查服务配置。"); }
        finally
        {
            _asking = null;
            pending.Dispose();
            if (!_disposed)
            {
                PushModelStatus();
                Post("modelReply", result);
            }
        }
    }
}
