// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Phonograph.App;

public sealed partial class UiBridge
{
    private string _languageScript;
    private bool _languageChanging;

    internal async Task InstallLanguageAsync()
    {
        UiLanguage.Use(UiLanguage.Preference(_svc.DataDir));
        _languageScript = await _web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(UiLanguage.Script(UiLanguage.Code));
    }

    private async void ChangeLanguage(string code)
    {
        if (_disposed || _languageChanging || !UiLanguage.Supported(code) || code == UiLanguage.Code) return;
        _languageChanging = true;
        var core = _web.CoreWebView2;
        string next = null;
        try
        {
            next = await core.AddScriptToExecuteOnDocumentCreatedAsync(UiLanguage.Script(code));
            if (_disposed) return;
            var path = Path.Combine(_svc.DataDir, "language.txt");
            File.WriteAllText(path+".tmp",code);
            File.Move(path+".tmp",path,true);
            core.RemoveScriptToExecuteOnDocumentCreated(_languageScript);
            _languageScript = next;
            UiLanguage.Use(code);
            core.Reload();
        }
        catch (Exception ex)
        {
            StartupLog.Write("Language: "+ex.GetType().Name);
            if (_disposed) return;
            if (next != null && next != _languageScript) core.RemoveScriptToExecuteOnDocumentCreated(next);
            Post("languageError",new JsonObject());
        }
        finally { _languageChanging = false; }
    }
}
