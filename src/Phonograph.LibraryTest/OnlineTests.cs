// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Phonograph.App;

internal static class OnlineTests
{
    private sealed class Fixture(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public readonly List<Uri> Requests = new();
        public string Agent;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Requests.Add(request.RequestUri);
            Agent = request.Headers.UserAgent.ToString();
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Ok(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    private static async Task<bool> Fails(Func<Task> action)
    {
        try { await action(); return false; }
        catch (CatalogError) { return true; }
    }
    internal static async Task Run(Action<bool,string> check)
    {
        const string words = """
          [{"id":4,"trackName":"Blue","artistName":"R","albumName":"A","duration":101,"plainLyrics":"plain"},
           {"id":5,"trackName":"Blue (Live)","artistName":"R","albumName":"A","duration":101,"syncedLyrics":"[00:01.00]version"},
           {"id":6,"trackName":"Blue","artistName":"Other","albumName":"A","duration":101,"syncedLyrics":"[00:02.00]cover"},
           {"id":7,"trackName":"Blue","artistName":"R","albumName":"B","duration":101,"syncedLyrics":"[00:00.00]other"},
           {"id":8,"trackName":"Blue","artistName":"R","albumName":"A","duration":105,"syncedLyrics":"[00:00.00]longer"},
           {"id":9,"trackName":"Ｂlue","artistName":"r","albumName":"A","duration":99,"syncedLyrics":"[00:03.20]correct"},
           {"id":10,"trackName":"Blue","artistName":"R","albumName":"A","duration":100,"instrumental":true,"plainLyrics":"none"},
           {"id":11,"trackName":"Blue","duration":99}]
          """;
        const string group="5c071644-1317-4f8e-91ed-399c010d6b3c";
        var q=new MatchQuery("Blue","R","A",100);
        var none=CancellationToken.None;
        var lyrics=new Fixture(_=>Ok(words));
        using var c=new OnlineCatalog(lyrics,"https://example.org/Phonograph");
        var hits=await c.FindLyrics(q,none);
        check(hits.Length==6 && hits.Count(x=>x.Exact)==1 && hits[0].Id=="9","online conservative version, duration, artist, album and NFKC");
        check(hits.Take(5).All(x=>x.Timed) && hits.Last().Id=="4","manual lyrics put all timed versions before plain alternatives");
        check(hits.Single(x=>x.Id=="4").Text=="plain" && !hits.Single(x=>x.Id=="4").Timed,"online plain preview available");
        check(lyrics.Requests[0].AbsoluteUri=="https://lrclib.net/api/search?track_name=Blue&artist_name=R&album_name=A"
              && lyrics.Agent.StartsWith("Phonograph/") && lyrics.Agent.EndsWith(" (https://example.org/Phonograph)"),
              "lyrics query metadata only, build version and public contact in client ID");
        check(await Fails(()=>c.FindLyrics(q with {Title=@"C:\Music\folder\song"},none)) && lyrics.Requests.Count==1,"reject path before lookup");
        check(await Fails(()=>c.FindLyrics(q with {Artist="test@example.com"},none)) && lyrics.Requests.Count==1,"reject contact info");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var starts = new List<long>();
        using var paced = new OnlineCatalog(new Fixture(_ => {
            starts.Add(clock.ElapsedMilliseconds);
            return Ok("[]");
        }));
        await Task.WhenAll(paced.FindLyrics(q,none),paced.FindLyrics(q,none,77));
        check(starts.Count==2 && starts[1]-starts[0]>=670,"LRCLIB search and pinned records share a rate limit");
        var pin=new Fixture(_=>Ok("""{"id":77,"trackName":"Test","plainLyrics":"sample"}"""));
        using var p=new OnlineCatalog(pin);
        check((await p.FindLyrics(q,none,77)).Single().Id=="77" && pin.Requests[0].PathAndQuery=="/api/get/77","pin lookup by ID only");
        var disagree=new Fixture(_=>Ok("""{"id":76,"trackName":"Wrong","plainLyrics":"discard"}"""));
        using var badPin=new OnlineCatalog(disagree);
        check(!(await badPin.FindLyrics(q,none,77)).Any(),"ignore changed pinned id");
        var groupLookup=new Fixture(_=>Ok("""
          {"release-groups":[{"title":"A","artist-credit":[{"name":"R"}],"first-release-date":"2018-02-07","id":"5c071644-1317-4f8e-91ed-399c010d6b3c"},
          {"title":"A","artist-credit":[{"name":"R"}],"id":"invalid"},
          {"title":"A","artist-credit":[{"name":"B"}],"id":"aca75344-b632-4034-a896-a3932ae91fbe"}]}
          """));
        using var mb=new OnlineCatalog(groupLookup);
        var albums=await mb.FindCovers(q,none);
        check(albums.Length==2 && albums[0].Year=="2018" && albums[0].Id==group && albums[0].Exact && !albums[1].Exact,"cover exact credit and album");
        check(!groupLookup.Requests[0].Query.Contains("Blue") && groupLookup.Requests[0].Host=="musicbrainz.org","no title for album query");
        check((await mb.FindCovers(q with {Title="Second"},none))[0].Id==group && groupLookup.Requests.Count==1,"reuse album results on next track");
        var recording=new Fixture(_=>Ok("""
          {"recordings":[{"title":"Blue","length":101500,"artist-credit":[{"name":"R"}],
           "releases":[{"title":"A","release-group":{"id":"5c071644-1317-4f8e-91ed-399c010d6b3c"}},
           {"title":"A","release-group":{"id":"5c071644-1317-4f8e-91ed-399c010d6b3c"}}]}]}
          """));
        using var rec=new OnlineCatalog(recording);
        var alt=(await rec.FindCovers(q with {Album=""},none)).Single();
        check(!alt.Exact && alt.Album=="A" && alt.Seconds==101.5 && recording.Requests.Single().AbsolutePath.Contains("recording"),"missing album uses recording search, deduplicated manual results");
        var busy=new Fixture(_=>new HttpResponseMessage(HttpStatusCode.TooManyRequests){Headers={ RetryAfter=new RetryConditionHeaderValue(TimeSpan.FromSeconds(90)) }});
        using var limit=new OnlineCatalog(busy);
        check(await Fails(()=>limit.FindLyrics(q,none)) && await Fails(()=>limit.FindLyrics(q,none)) && busy.Requests.Count==1,"honor retry-after without resending");
        var art=new Fixture(r=>r.RequestUri.Host=="coverartarchive.org" ?
            new HttpResponseMessage(HttpStatusCode.TemporaryRedirect){Headers={ Location=new Uri("https://ia42.archive.org/demo.jpg") }}:
            new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent([255,216,255,192,0,8,8,0,10,0,10,1,255,217])});
        using var caa=new OnlineCatalog(art);
        check((await caa.Picture(group,none)).StartsWith("data:image/jpeg;base64,") && art.Requests[0].PathAndQuery=="/release-group/"+group+"/front-500","only CAA group thumbnail and archive redirect");
        check((await caa.Picture(group,none)).Length>0 && art.Requests.Count==2,"reuse artwork in memory");
        check(await Fails(()=>caa.Picture("../fake",none)) && art.Requests.Count==2,"artwork group id validation");
        foreach(var target in new[]{"https://archive.org.invalid/p","http://archive.org/p","https://127.0.0.1/p","https://archive.org:8443/p"}){
            var foreign=new Fixture(_=>new HttpResponseMessage(HttpStatusCode.Found){Headers={Location=new Uri(target)}});
            using var restricted=new OnlineCatalog(foreign);
            check(await Fails(()=>restricted.Picture(group,none)) && foreign.Requests.Count==1,"reject art redirect "+target);
        }
        using var html=new OnlineCatalog(new Fixture(_=>Ok("<svg onload='demo'/>")));
        check(await Fails(()=>html.Picture(group,none)),"reject active content as artwork");
        using var large=new OnlineCatalog(new Fixture(_=>new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(new byte[1500001])}));
        check(await Fails(()=>large.Picture(group,none)),"artwork byte limit");
        using var huge=new OnlineCatalog(new Fixture(_=>new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent([255,216,255,192,0,8,8,255,255,0,100,1,255,217])}));
        check(await Fails(()=>huge.Picture(group,none)),"artwork decoded dimension limit");
        using var token=new CancellationTokenSource();
        token.Cancel();
        bool stopped=false;
        try { await c.FindLyrics(q,token.Token); } catch(OperationCanceledException){stopped=true;}
        check(stopped && lyrics.Requests.Count==1,"cancelled before lookup");
    }
}
