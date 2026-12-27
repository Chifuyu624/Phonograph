// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

// Only UI strings pass through this catalog. Names, paths, tags and audio
// measurements keep their original representation across language changes.
internal static class UiLanguage
{
    private static readonly string[] Codes = ["zh-CN","en","zh-TW","ja","ko"];
    private static readonly Lazy<Dictionary<string,string[]>> Rows =
        new(() => JsonSerializer.Deserialize<Dictionary<string,string[]>>(Read("Strings.json"))!);
    internal static string Code { get; private set; } = Codes[0];
    internal static bool Supported(string? code) => Array.IndexOf(Codes,code) >= 0;

    internal static string Read(string resource)
    {
        using var stream = typeof(UiLanguage).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidDataException(resource);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal static string Preference(string folder)
    {
        try
        {
            var code = File.ReadAllText(Path.Combine(folder,"language.txt")).Trim();
            if (Supported(code)) return code;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {}
        return Codes[0];
    }

    internal static void Use(string? code) => Code = Supported(code) ? code! : Codes[0];

    internal static string T(string key)
    {
        int i = Array.IndexOf(Codes,Code)-1;
        return i >= 0 && Rows.Value.TryGetValue(key,out var row) ? row[i] : key;
    }

    // Default escaping keeps the serialized data safe inside a standalone HTML report.
    internal static string Script(string code)
    {
        int i = Array.IndexOf(Codes,code)-1;
        var labels = new Dictionary<string,string>();
        if (i >= 0) foreach (var pair in Rows.Value) labels[pair.Key] = pair.Value[i];
        return "globalThis.phonographLocale=" + JsonSerializer.Serialize(new {code,labels}) + ";";
    }
}
