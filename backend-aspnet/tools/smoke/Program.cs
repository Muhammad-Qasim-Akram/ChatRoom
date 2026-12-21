using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Amazon;
using Amazon.S3;
using Amazon.S3.Model;
using Npgsql;

// End-to-end smoke test against a real S3-compatible bucket (Backblaze B2).
// Drives the running API over HTTP + raw WebSocket, and talks to the bucket
// directly via presigned URLs. Prints PASS/FAIL per step and the exact error
// (with the step name) on the first failure. All objects live under one prefix
// and are deleted at the end.

var api = Environment.GetEnvironmentVariable("SMOKE_API") ?? "http://localhost:5080";
var prefix = Environment.GetEnvironmentVariable("SMOKE_PREFIX") ?? $"smoke-{DateTime.UtcNow:yyyyMMddHHmmss}/";
var origin = "http://localhost:3000";

var secrets = LoadSecrets();
var connStr = secrets.GetValueOrDefault("ConnectionStrings:Default") ?? "";
var endpoint = secrets.GetValueOrDefault("Storage:Endpoint") ?? secrets.GetValueOrDefault("Storage:ServiceUrl") ?? "";
var region = secrets.GetValueOrDefault("Storage:Region") ?? "us-east-1";
var bucket = secrets.GetValueOrDefault("Storage:Bucket") ?? "";
var accessKey = secrets.GetValueOrDefault("Storage:AccessKey") ?? "";
var secretKey = secrets.GetValueOrDefault("Storage:SecretKey") ?? "";

var http = new HttpClient { BaseAddress = new Uri(api), Timeout = TimeSpan.FromMinutes(5) };
var rng = new Random(Guid.NewGuid().GetHashCode());
var currentStep = "startup";
int failures = 0;

try
{
    await Step("signing scope (region/service only)", async () =>
    {
        var regionName = region.StartsWith("s3.") ? region[3..] : region;
        var cfg = new AmazonS3Config { ServiceURL = endpoint, ForcePathStyle = true, AuthenticationRegion = regionName };
        using var s3 = new AmazonS3Client(accessKey, secretKey, cfg);
        var url = s3.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = bucket, Key = prefix + "scope-probe", Verb = HttpVerb.GET,
            Expires = DateTime.UtcNow.AddMinutes(5),
        });
        PrintScope("presigned-GET", url);
        try
        {
            var key = prefix + "scope-probe";
            var init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest
            {
                BucketName = bucket, Key = key, ContentType = "application/octet-stream",
            });
            Console.WriteLine($"  direct InitiateMultipartUpload: OK (uploadId present={init.UploadId is not null})");
            await s3.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = bucket, Key = key, UploadId = init.UploadId });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"  direct InitiateMultipartUpload FAILED: {ex.GetType().Name}: {ex.Message}");
        }
    });

    await Step("register users", async () =>
    {
        var a = await Register("smoke_a_" + Short());
        var b = await Register("smoke_b_" + Short());
        var c = await Register("smoke_c_" + Short());
        State.A = a; State.B = b; State.C = c;
        Console.WriteLine($"  userA={a.Username} userB={b.Username} userC={c.Username}");
    });

    await Step("create room (A + B members)", async () =>
    {
        var room = await PostJson(State.A.Token, "/api/chat/rooms/", new
        {
            name = "smoke-room-" + Short(),
            type = "public",
            members = new[] { State.B.Username },
        });
        State.RoomId = room.GetProperty("id").GetInt64();
        State.Slug = room.GetProperty("slug").GetString()!;
        Console.WriteLine($"  roomId={State.RoomId} slug={State.Slug}");
    });

    // 20 MB payload -> 3 parts at 8 MB part size.
    var data = new byte[20 * 1024 * 1024];
    rng.NextBytes(data);
    var sha = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    await Step("init multipart upload (>16 MB)", async () =>
    {
        var init = await PostJson(State.A.Token, "/api/files/init", new
        {
            name = "smoke.bin", size = data.Length, mime = "application/octet-stream",
            room_id = State.RoomId, sha256 = sha,
        });
        State.UploadId = init.GetProperty("upload_id").GetInt64();
        State.PartUrls = new Dictionary<int, string>();
        foreach (var p in init.GetProperty("parts").EnumerateArray())
            State.PartUrls[p.GetProperty("part_number").GetInt32()] = p.GetProperty("url").GetString()!;
        Console.WriteLine($"  uploadId={State.UploadId} parts={State.PartUrls.Count}");
    });

    await Step("kill: upload only part 1 (simulate crash)", async () =>
    {
        var etag = await PutPart(1, data[..(8 * 1024 * 1024)]);
        State.Etags[1] = etag;
        Console.WriteLine($"  part1 etag={etag}");
    });

    await Step("resume: list parts, then upload the rest", async () =>
    {
        var parts = await GetJson(State.A.Token, $"/api/files/{State.UploadId}/parts");
        var listed = parts.GetProperty("parts").EnumerateArray().Select(x => x.GetProperty("part_number").GetInt32()).ToHashSet();
        if (!listed.Contains(1)) throw new Exception("resume: part 1 not listed after crash");
        Console.WriteLine($"  listed parts after resume: [{string.Join(",", listed)}]");

        var p2 = data[(8 * 1024 * 1024)..(16 * 1024 * 1024)];
        var p3 = data[(16 * 1024 * 1024)..];
        State.Etags[2] = await PutPart(2, p2);
        State.Etags[3] = await PutPart(3, p3);
    });

    await Step("complete multipart", async () =>
    {
        // Use the ETags B2 reports via ListParts (authoritative), not the PUT response headers.
        var listed = await GetJson(State.A.Token, $"/api/files/{State.UploadId}/parts");
        var parts = listed.GetProperty("parts").EnumerateArray()
            .Select(x =>
            {
                var ep = x.TryGetProperty("etag", out var e) ? e : x.GetProperty("e_tag");
                return new { part_number = x.GetProperty("part_number").GetInt32(), etag = ep.GetString()! };
            })
            .OrderBy(p => p.part_number).ToArray();
        Console.WriteLine($"  parts in bucket: [{string.Join(",", parts.Select(p => $"{p.part_number}={p.etag}"))}]");
        var body = new { parts = parts.Select(p => new { part_number = p.part_number, etag = p.etag, e_tag = p.etag }) };
        var done = await PostJson(State.A.Token, $"/api/files/{State.UploadId}/complete", body);
        State.FileId = done.GetProperty("file_id").GetInt64();
        Console.WriteLine($"  fileId={State.FileId}");
    });

    await Step("wait for hash verification (status=verified)", async () =>
    {
        var deadline = DateTime.UtcNow.AddSeconds(120);
        while (DateTime.UtcNow < deadline)
        {
            await using var db = new NpgsqlConnection(connStr);
            await db.OpenAsync();
            await using var cmd = new NpgsqlCommand("SELECT status FROM stored_files WHERE id = @id", db);
            cmd.Parameters.AddWithValue("id", State.FileId);
            var status = (string?)await cmd.ExecuteScalarAsync();
            if (status == "verified") { Console.WriteLine("  verified"); return; }
            if (status == "rejected") throw new Exception("file was rejected by verification (hash mismatch)");
            await Task.Delay(2000);
        }
        throw new Exception("timeout waiting for verification");
    });

    await Step("send message with attachment over WebSocket", async () =>
    {
        using var ws = new ClientWebSocket();
        var ticketResponse = await PostJson(State.A.Token, "/api/ws/ticket", new { kind = "chat", room_slug = State.Slug });
        var ticket = ticketResponse.GetProperty("ticket").GetString()!;
        await ws.ConnectAsync(new Uri($"ws://localhost:5080/ws/chat/{State.Slug}/?ticket={Uri.EscapeDataString(ticket)}"), CancellationToken.None);
        var frame = JsonSerializer.Serialize(new
        {
            type = "message", message = "smoke",
            attachments = new[] { new { upload_id = State.UploadId, name = "smoke.bin" } },
        });
        await ws.SendAsync(Encoding.UTF8.GetBytes(frame), WebSocketMessageType.Text, true, CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(20);
        var buf = new byte[8192];
        while (DateTime.UtcNow < deadline)
        {
            var res = await ws.ReceiveAsync(buf, CancellationToken.None);
            var text = Encoding.UTF8.GetString(buf, 0, res.Count);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("type", out var t) && t.GetString() == "message")
            {
                State.MessageId = doc.RootElement.GetProperty("message_id").GetInt64();
                State.AttachmentId = doc.RootElement.GetProperty("attachments")[0].GetProperty("id").GetInt64();
                Console.WriteLine($"  messageId={State.MessageId} attachmentId={State.AttachmentId}");
                return;
            }
        }
        throw new Exception("no message frame received");
    });

    await Step("dedup hit as second user (B)", async () =>
    {
        var init = await PostJson(State.B.Token, "/api/files/init", new
        {
            name = "smoke.bin", size = data.Length, mime = "application/octet-stream",
            room_id = State.RoomId, sha256 = sha,
        });
        if (!init.GetProperty("dedup").GetBoolean()) throw new Exception("expected dedup=true");
        State.DedupUploadId = init.GetProperty("upload_id").GetInt64();
        var proofs = new List<object>();
        foreach (var r in init.GetProperty("ranges").EnumerateArray())
        {
            var off = (int)r.GetProperty("offset").GetInt64();
            var len = r.GetProperty("length").GetInt32();
            proofs.Add(new { offset = off, length = len, sha256 = Sha(data, off, len) });
        }
        await PostJson(State.B.Token, $"/api/files/{State.DedupUploadId}/possession", new { proofs });
        Console.WriteLine($"  dedup uploadId={State.DedupUploadId} possession=200");
    });

    await Step("member download (A)", async () =>
    {
        var dl = await GetJson(State.A.Token, $"/api/files/{State.AttachmentId}/download");
        var url = dl.GetProperty("url").GetString()!;
        var resp = await http.GetAsync(url);
        if (resp.StatusCode != HttpStatusCode.OK) throw new Exception($"download GET {(int)resp.StatusCode}");
        var bytes = await resp.Content.ReadAsByteArrayAsync();
        if (bytes.Length != data.Length) throw new Exception($"size mismatch {bytes.Length} != {data.Length}");
        if (!bytes.AsSpan().SequenceEqual(data)) throw new Exception("content mismatch");
        Console.WriteLine($"  {bytes.Length} bytes, content OK");
    });

    await Step("non-member download rejected (C)", async () =>
    {
        var resp = await SendWithToken(State.C.Token, HttpMethod.Get, $"/api/files/{State.AttachmentId}/download");
        if (resp.StatusCode != HttpStatusCode.NotFound) throw new Exception($"expected 404, got {(int)resp.StatusCode}");
        Console.WriteLine($"  {(int)resp.StatusCode} (404)");
    });

    await Step("CORS preflight (browser -> B2)", async () =>
    {
        // Mint a fresh presigned PUT (unique sha so it is not a dedup hit) + a download URL.
        var corsData = new byte[64 * 1024];
        rng.NextBytes(corsData);
        var corsSha = Convert.ToHexString(SHA256.HashData(corsData)).ToLowerInvariant();
        var init = await PostJson(State.A.Token, "/api/files/init", new
        {
            name = "cors.bin", size = corsData.Length, mime = "application/octet-stream",
            room_id = State.RoomId, sha256 = corsSha,
        });
        var putUrl = init.GetProperty("parts")[0].GetProperty("url").GetString()!;
        var dl = await GetJson(State.A.Token, $"/api/files/{State.AttachmentId}/download");
        var dlUrl = dl.GetProperty("url").GetString()!;
        PrintScope("PUT", putUrl);
        PrintScope("GET", dlUrl);
        await ProbeCors("PUT (UploadPart)", putUrl, "PUT");
        await ProbeCors("GET (Download)", dlUrl, "GET");
    });

    await Step("delete message (A)", async () =>
    {
        var resp = await SendWithToken(State.A.Token, HttpMethod.Delete, $"/api/chat/messages/{State.MessageId}");
        if (resp.StatusCode != HttpStatusCode.OK) throw new Exception($"delete {(int)resp.StatusCode}");
        Console.WriteLine($"  {(int)resp.StatusCode}");
    });

    Console.WriteLine("SMOKE PASSED");
}
catch (Exception ex)
{
    failures++;
    Console.Error.WriteLine($"FAIL at step '{currentStep}': {ex.GetType().Name}: {ex.Message}");
    if (ex.InnerException is { } inner) Console.Error.WriteLine($"  inner: {inner.GetType().Name}: {inner.Message}");
    Console.Error.WriteLine(ex.StackTrace);
}
finally
{
    await CleanupAsync();
}

if (failures > 0) return 1;
return 0;

// ---------------------------------------------------------------------------

async Task Step(string name, Func<Task> body)
{
    currentStep = name;
    Console.WriteLine($"== {name}");
    try { await body(); }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"FAIL at step '{name}': {ex.GetType().Name}: {ex.Message}");
        if (ex.InnerException is { } inner) Console.Error.WriteLine($"  inner: {inner.GetType().Name}: {inner.Message}");
        throw;
    }
}

async Task<(string Username, string Token, long Id)> Register(string username)
{
    var email = username + "@example.com";
    var resp = await http.PostAsJsonAsync("/api/auth/register/", new
    {
        username, email, password = "secret1", password2 = "secret1",
    });
    if (resp.StatusCode != HttpStatusCode.Created)
        throw new Exception($"register {username} -> {(int)resp.StatusCode}: {await resp.Content.ReadAsStringAsync()}");
    var login = await http.PostAsJsonAsync("/api/auth/login/", new { username, password = "secret1" });
    var tok = await login.Content.ReadFromJsonAsync<JsonElement>();
    return (username, tok.GetProperty("access").GetString()!, 0);
}

async Task<JsonElement> PostJson(string token, string path, object body)
{
    using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    var resp = await http.SendAsync(req);
    var text = await resp.Content.ReadAsStringAsync();
    if (resp.StatusCode is < HttpStatusCode.OK or >= HttpStatusCode.MultipleChoices)
        throw new Exception($"POST {path} -> {(int)resp.StatusCode}: {text}");
    return JsonDocument.Parse(text).RootElement;
}

async Task<JsonElement> GetJson(string token, string path)
{
    using var req = new HttpRequestMessage(HttpMethod.Get, path);
    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    var resp = await http.SendAsync(req);
    var text = await resp.Content.ReadAsStringAsync();
    if (resp.StatusCode != HttpStatusCode.OK)
        throw new Exception($"GET {path} -> {(int)resp.StatusCode}: {text}");
    return JsonDocument.Parse(text).RootElement;
}

async Task<HttpResponseMessage> SendWithToken(string token, HttpMethod method, string path)
{
    using var req = new HttpRequestMessage(method, path);
    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    return await http.SendAsync(req);
}

async Task<string> PutPart(int number, byte[] bytes)
{
    var url = State.PartUrls[number];
    using var req = new HttpRequestMessage(HttpMethod.Put, url) { Content = new ByteArrayContent(bytes) };
    var resp = await http.SendAsync(req);
    if (resp.StatusCode != HttpStatusCode.OK)
        throw new Exception($"PUT part {number} -> {(int)resp.StatusCode}: {await resp.Content.ReadAsStringAsync()}");
    if (!resp.Headers.TryGetValues("ETag", out var vals) || vals.FirstOrDefault() is not { } etag)
        throw new Exception($"part {number}: no ETag header");
    return etag.Trim('"');
}

// Print only the signing scope (region/s3/aws4_request) from a presigned URL's
// X-Amz-Credential. Never prints the access key, signature, or the URL itself.
void PrintScope(string label, string url)
{
    var query = new Uri(url).Query; // like "?X-Amz-Credential=...&X-Amz-Signature=..."
    var cred = query.Split('&')
        .Select(s => s.Split('='))
        .FirstOrDefault(p => p[0] == "X-Amz-Credential")?[1];
    cred = cred is null ? null : Uri.UnescapeDataString(cred);
    if (cred is null) { Console.WriteLine($"  {label} scope: <no X-Amz-Credential>"); return; }
    var parts = cred.Split('/');
    // parts: [accessKeyId, date, region, service, aws4_request] -> print from index 2.
    var scope = parts.Length >= 5 ? string.Join("/", parts.Skip(2)) : "<unparseable>";
    Console.WriteLine($"  {label} signing scope: {scope}");
}

async Task ProbeCors(string label, string url, string method)
{
    // Probe the presigned URL exactly as a browser preflight would (Origin + ACRM).
    // The URL itself is never printed.
    using var req = new HttpRequestMessage(HttpMethod.Options, url);
    req.Headers.TryAddWithoutValidation("Origin", origin);
    req.Headers.TryAddWithoutValidation("Access-Control-Request-Method", method);
    req.Headers.TryAddWithoutValidation("Access-Control-Request-Headers", "*");
    var resp = await http.SendAsync(req);
    var acao = resp.Headers.TryGetValues("Access-Control-Allow-Origin", out var o) ? o.FirstOrDefault() : null;
    var acam = resp.Headers.TryGetValues("Access-Control-Allow-Methods", out var m) ? m.FirstOrDefault() : null;
    var acah = resp.Headers.TryGetValues("Access-Control-Allow-Headers", out var h) ? h.FirstOrDefault() : null;
    var aceh = resp.Headers.TryGetValues("Access-Control-Expose-Headers", out var eh) ? eh.FirstOrDefault() : null;
    Console.WriteLine($"  {label}: status={(int)resp.StatusCode}");
    Console.WriteLine($"    Access-Control-Allow-Origin:  {acao ?? "<missing>"}");
    Console.WriteLine($"    Access-Control-Allow-Methods: {acam ?? "<missing>"}");
    Console.WriteLine($"    Access-Control-Allow-Headers: {acah ?? "<missing>"}");
    Console.WriteLine($"    Access-Control-Expose-Headers:{aceh ?? "<missing>"}");
    if (acao != origin)
        Console.Error.WriteLine($"  CORS FAIL: {label} Access-Control-Allow-Origin missing/incorrect (got {acao ?? "<missing>"}); allowed origin is {origin} only — do NOT widen.");
    if (acam is null) Console.Error.WriteLine($"  CORS FAIL: {label} missing Access-Control-Allow-Methods (needs {method}).");
    if (acah is null) Console.Error.WriteLine($"  CORS FAIL: {label} missing Access-Control-Allow-Headers.");
}

async Task CleanupAsync()
{
    Console.WriteLine("== cleanup test objects");
    try
    {
        var regionName = region.StartsWith("s3.") ? region[3..] : region;
        var cfg = new AmazonS3Config
        {
            ServiceURL = endpoint,
            ForcePathStyle = true,
            AuthenticationRegion = regionName,
        };
        using var s3 = new AmazonS3Client(accessKey, secretKey, cfg);

        // Abort leftover in-flight multipart uploads under the test prefix.
        try
        {
            var mpu = await s3.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = bucket, Prefix = prefix });
            // The reduced SDK response exposes the collection only via reflection.
            var uploadsProp = mpu.GetType().GetProperty("Uploads");
            var items = uploadsProp?.GetValue(mpu) as System.Collections.IEnumerable;
            var aborted = 0;
            if (items != null)
            {
                foreach (var it in items)
                {
                    var t = it.GetType();
                    var key = t.GetProperty("Key")?.GetValue(it) as string;
                    var uid = t.GetProperty("UploadId")?.GetValue(it) as string;
                    if (key is null || uid is null) continue;
                    await s3.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = bucket, Key = key, UploadId = uid });
                    aborted++;
                }
            }
            Console.WriteLine($"  aborted {aborted} in-flight multipart upload(s) under prefix");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"  multipart abort FAILED (app key may lack s3_abort or ListMultipartUploads): {ex.GetType().Name}: {ex.Message}");
        }

        var list = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = prefix });
        var keys = list.S3Objects.Select(o => o.Key).ToList();
        Console.WriteLine($"  {keys.Count} object(s) under {prefix}");
        foreach (var batch in keys.Chunk(1000))
        {
            var del = new DeleteObjectsRequest
            {
                BucketName = bucket,
                Objects = batch.Select(k => new KeyVersion { Key = k }).ToList(),
            };
            await s3.DeleteObjectsAsync(del);
        }
        Console.WriteLine("  cleanup done");
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"  cleanup FAILED: {ex.GetType().Name}: {ex.Message}");
    }
}

static string Short() => Guid.NewGuid().ToString("N")[..8];
static string Sha(byte[] d, int off, int len) => Convert.ToHexString(SHA256.HashData(d.AsSpan(off, len))).ToLowerInvariant();

static Dictionary<string, string> LoadSecrets()
{
    var path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Microsoft", "UserSecrets", "chatroom-api-local", "secrets.json");
    var dict = new Dictionary<string, string>();
    if (!File.Exists(path)) return dict;
    using var doc = JsonDocument.Parse(File.ReadAllText(path));
    foreach (var p in doc.RootElement.EnumerateObject())
        dict[p.Name] = p.Value.GetString() ?? "";
    return dict;
}

static class State
{
    public static (string Username, string Token, long Id) A;
    public static (string Username, string Token, long Id) B;
    public static (string Username, string Token, long Id) C;
    public static long RoomId;
    public static string Slug = "";
    public static long UploadId;
    public static Dictionary<int, string> PartUrls = new();
    public static Dictionary<int, string> Etags = new();
    public static long FileId;
    public static long MessageId;
    public static long AttachmentId;
    public static long DedupUploadId;
}
