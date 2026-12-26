// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Phonograph.App;

internal static partial class Program
{
    private const string Key = "synthetic-private-key-for-test";
    private const string Prompt = "独自夜归，来十首轻松的歌";
    private const string Endpoint = "https://example.invalid/v1/chat/completions";
    private static int checks;
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        checks++;
    }

    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Contains("--dialogs")) DialogTests();
        else ServiceTests().GetAwaiter().GetResult();
        Console.WriteLine($"PASS {checks} request checks");
    }

    private static string Body(string content, string finish_reason = "stop") =>
        JsonSerializer.Serialize(new { choices = new[] { new { finish_reason, message = new { content } } } });

    private sealed class Fake : HttpMessageHandler
    {
        public int Calls;
        public string Reply = Body("{\"limit\":10,\"moods\":[\"relaxed\"]}");
        public HttpStatusCode Code = HttpStatusCode.OK;
        public bool Wait;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            if (Wait) await Task.Delay(-1, token);
            if (Calls == 1)
            {
                Check(request.RequestUri.AbsoluteUri == Endpoint && request.Method == HttpMethod.Post, "destination");
                Check(request.Headers.Authorization?.ToString() == "Bearer " + Key, "credential");
                using var json = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
                var root = json.RootElement;
                Check(root.EnumerateObject().Count() == 4 && !root.GetProperty("stream").GetBoolean() &&
                    root.GetProperty("model").GetString() == "test" && root.GetProperty("max_tokens").GetInt32() == 1024, "request fields");
                var messages = root.GetProperty("messages");
                Check(messages.GetArrayLength() == 2 && messages[0].GetProperty("role").GetString() == "system" &&
                    messages[1].GetProperty("role").GetString() == "user" &&
                    messages[1].GetProperty("content").GetString() == Prompt && !root.ToString().Contains(Key), "message isolation");
            }
            return new HttpResponseMessage(Code) { Content = new StringContent(Reply) };
        }
    }

    private static async Task Reject(Func<Task> call, string name)
    {
        try { await call(); }
        catch (ModelService.Problem e) { Check(!e.Message.Contains(Key), name); return; }
        throw new Exception("accepted " + name);
    }

    private static async Task ServiceTests()
    {
        string dir = Directory.CreateTempSubdirectory("Phonograph-requests-").FullName;
        try
        {
            var fake = new Fake();
            using var client = new HttpClient(fake);
            var service = new ModelService(dir, client);
            Task<System.Text.Json.Nodes.JsonObject> Ask(string text = Prompt) => service.AskAsync(text, service.Read().Revision, default);
            var edit = new ModelEdit(true, Endpoint, "test", Key, false);
            await Reject(() => Ask(), "off by default");
            Check(!Directory.EnumerateFiles(dir).Any() && fake.Calls == 0, "disabled profile writes nothing");
            foreach (string bad in new[] { "", "http://example.invalid", "https://a@host", "https://a.b?key=x", "https://a.b#abc",
                "https://bad host", "https://a.b/\r\n", "file:///temp", "http://localhost.example.invalid" })
            {
                try { ModelService.Address(bad); throw new Exception("invalid URL accepted"); }
                catch (ModelService.Problem) { checks++; }
            }
            foreach (var addr in new[] { Endpoint, "http://localhost:8888/api", "http://127.0.0.1", "http://[::1]" })
                Check(ModelService.Address(addr).IsAbsoluteUri, "valid URL");
            foreach (var invalid in new[] { edit with { Model = "" }, edit with { ApiKey = "x\r\nX: bad" } })
            {
                try { service.Save(ModelService.Blank, invalid); throw new Exception("invalid profile accepted"); }
                catch (ModelService.Problem) { checks++; }
            }
            var saved = service.Save(ModelService.Blank, edit);
            Check(service.Read() == saved && !saved.ToString().Contains(Key) && !edit.ToString().Contains(Key), "protected settings roundtrip");
            Check(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dir,"model-service.dat"))).Contains(Key), "no key in clear");
            await Reject(() => Ask(new string('a', 401)), "oversize prompt");
            await Reject(() => Ask("   "), "empty prompt");
            try { await service.AskAsync(Prompt, saved.Revision, new CancellationToken(true)); throw new Exception("not cancelled"); }
            catch (OperationCanceledException) { Check(fake.Calls == 0, "cancel before sending"); }
            await Reject(() => service.AskAsync(Prompt, "", default), "missing revision");
            var legacy = JsonSerializer.SerializeToUtf8Bytes(new { saved.Revision, saved.Enabled, saved.Endpoint, saved.Model, saved.Key,
                DailyLimit = 1, Day = DateOnly.FromDateTime(DateTime.Now), Count = 1 });
            var protectedFile = System.Security.Cryptography.ProtectedData.Protect(legacy,
                Encoding.UTF8.GetBytes("Phonograph:playlist-requests:v1"), System.Security.Cryptography.DataProtectionScope.CurrentUser);
            File.WriteAllBytes(Path.Combine(dir,"model-service.dat"),protectedFile);
            Check(service.Read() == saved, "existing profile with exhausted quota is usable");
            var answer = await Ask();
            Check(answer["limit"].GetValue<int>() == 10 && answer["moods"][0].GetValue<string>() == "relaxed", "normal completion");
            fake.Code = HttpStatusCode.Unauthorized;
            fake.Reply = Key;
            await Reject(() => Ask(), "unauthorized response suppressed");
            Check(File.ReadAllBytes(Path.Combine(dir,"model-service.dat")).SequenceEqual(protectedFile), "requests do not rewrite settings");
            var updated = service.Save(saved, edit with { ApiKey = "", Model = "alternate" });
            Check(updated.Key == Key && updated.Revision != saved.Revision, "edit preserves key and updates revision");
            await Reject(() => service.AskAsync(Prompt, saved.Revision, default), "profile changed before sending");
            Check(fake.Calls == 2, "stale preview never sent");
            fake.Code = HttpStatusCode.OK;
            fake.Reply = Body("\u0060\u0060\u0060json\n{\"liked\":true,\"genres\":[\"Rock\"],\"notes\":[\"提示\"]}\n\u0060\u0060\u0060");
            Check((await Ask())["liked"].GetValue<bool>(), "code fence");
            foreach (var malformed in new[] { "bad json", "[]", "{\"limit\":0}", "{\"order\":\"other\"}", "{\"limit\":\"5\"}",
                "{\"rating\":9}", "{\"days\":-2}", "{\"excludeLive\":1}", "{\"moods\":[\"sad\",\"happy\",\"positive\"]}",
                "{\"moods\":[\"loud\"]}", "{\"genres\":[null]}", "{\"notes\":[\"x\\ny\"]}", "{\"limit\":1,\"limit\":2}",
                "{\"cmd\":\"play\"}", "{\"paths\":[]}", "{\"limit\":1.1}" })
            {
                fake.Reply = Body(malformed);
                await Reject(() => Ask(), malformed);
            }
            foreach (var bad in new[] { "{}", Body("{}", "length"), new string('x', 65537), "{\"choices\":[]}" })
            {
                fake.Reply = bad;
                await Reject(() => Ask(), "invalid response");
            }
            fake.Wait = true;
            using var cancel = new CancellationTokenSource();
            var pending = service.AskAsync(Prompt, updated.Revision, cancel.Token);
            cancel.Cancel();
            try { await pending; throw new Exception("not cancelled"); }
            catch (OperationCanceledException) { Check(service.Read() == updated, "cancel during request"); }
            var cleared = service.Save(service.Read(), edit with { ApiKey = "", Endpoint = "https://new.invalid" });
            Check(cleared.Key == "", "changing host drops key");
            var again = service.Save(cleared, edit);
            Check(service.Save(again, edit with { ClearKey = true }).Key == "", "explicit key removal");
            await Loopback(dir);
        }
        finally
        {
            foreach (var name in new[] { "model-service.dat", "model-service.dat.tmp", "model-service.dat.lock" })
                File.Delete(Path.Combine(dir, name));
            Directory.Delete(dir);
        }
    }

    // Exercise the same HTTP stack as the player, without a provider or actual credentials.
    private static async Task Loopback(string dir)
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var url = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/v1/chat/completions";
        var service = new ModelService(dir);
        var local = service.Save(service.Read(), new ModelEdit(true, url, "local", "", true));
        using var deadline = new CancellationTokenSource(10000);
        foreach (bool redirect in new[] { false, true })
        {
            var response = service.AskAsync(Prompt, local.Revision, deadline.Token);
            using var client = await server.AcceptTcpClientAsync(deadline.Token);
            using var stream = client.GetStream();
            string header = "";
            var b = new byte[1];
            while(!header.EndsWith("\r\n\r\n") && header.Length < 8192 && await stream.ReadAsync(b, deadline.Token) == 1)
                header += (char)b[0];
            Check(header.StartsWith("POST /v1/chat/completions ") && !header.Contains("Authorization:", StringComparison.OrdinalIgnoreCase),
                "anonymous local POST");
            int length = int.Parse(header.Split("\r\n").Single(s=>s.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase)).Split(':')[1]);
            var payload = new byte[length];
            await stream.ReadExactlyAsync(payload, deadline.Token);
            using var request = JsonDocument.Parse(payload);
            Check(request.RootElement.GetProperty("messages")[1].GetProperty("content").GetString() == Prompt, "loopback payload");
            var bytes = Encoding.UTF8.GetBytes(Body("{\"rating\":4}"));
            var status = redirect ? "307 Temporary Redirect\r\nLocation: "+url+"/moved" : "200 OK";
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n"), deadline.Token);
            await stream.WriteAsync(bytes, deadline.Token);
            if (redirect) await Reject(() => response, "redirect");
            else Check((await response)["rating"].GetValue<int>() == 4, "loopback result");
            Check(!server.Pending(), "no automatic retry");
        }
    }
}
