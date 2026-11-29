using System.Net.Http.Headers;
using System.Text.Json;
using HamzetWasl.Application.Common;
using HamzetWasl.Application.Contracts.Auth;
using HamzetWasl.Application.Contracts.Help;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HamzetWasl.IntegrationTests;

/// <summary>v2.11: the endpoints of the product report (paths, methods and field names) next to the original routes.</summary>
[Collection("Api")]
public class ReportContractTests(ApiFixture fixture)
{
    private HttpClient Client => fixture.AnonymousClient;
    private string Suffix { get; } = Guid.NewGuid().ToString("N")[..10];
    private static readonly HttpMethod Patch = new("PATCH");

    private HttpClient Authed(string accessToken)
    {
        var client = fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://localhost") });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client;
    }

    private string Email(string prefix) => $"{prefix}{Suffix}@example.com";
    private static string Phone() => $"010{DateTime.UtcNow.Ticks % 100_000_000:D8}";

    private async Task<AuthResponse> Register(string role, string name, string email, string phone) =>
        await Client.RegisterVerifiedAsync(fixture.Messages, new
        {
            role,
            name = role is "association" or "company" ? null : name,
            organizationName = role is "association" or "company" ? name : null,
            email, phone, password = "Passw0rd!2026", confirmPassword = "Passw0rd!2026", termsAccepted = true, policyVersion = "1.0"
        });

    private async Task<HttpClient> AdminClient()
    {
        var (_, data, _) = await Client.PostAsync<AuthResponse>("/api/v1/auth/login",
            new { emailOrPhone = "admin@hamzetwasl.local", password = "Admin@12345" });
        return Authed(data!.AccessToken);
    }

    [Fact]
    public async Task Onboarding_otp_gives_a_token_that_registers_a_volunteer_at_once()
    {
        var phone = Phone();
        var email = Email("ob");
        var send = await Client.PostAsync<object?>("/api/v1/auth/onboarding/otp/send", new { channel = "phone", target = phone });
        Assert.Equal(204, send.Status);
        var code = fixture.Messages.LastCode;

        var bad = await Client.PostAsync<JsonElement>("/api/v1/auth/onboarding/otp/verify", new { target = phone, code = "000000" == code ? "111111" : "000000" });
        Assert.Equal(422, bad.Status);

        var ok = await Client.PostAsync<JsonElement>("/api/v1/auth/onboarding/otp/verify", new { target = phone, code });
        Assert.Equal(200, ok.Status);
        var token = ok.Data.GetProperty("verification_token").GetString();
        Assert.False(string.IsNullOrEmpty(token));

        var reg = await Client.PostAsync<AuthResponse>("/api/v1/auth/register/volunteer", new
        {
            full_name = "Report Volunteer", email, phone, password = "Passw0rd!2026", confirm_password = "Passw0rd!2026",
            agreed_terms = true, otp_verification_token = token
        });
        Assert.Equal(201, reg.Status);
        Assert.Equal("volunteer", reg.Data.Role);

        // Login accepts the report's field names.
        var login = await Client.PostAsync<AuthResponse>("/api/v1/auth/login", new { email, password = "Passw0rd!2026", remember = true });
        Assert.Equal(200, login.Status);

        // Without a token the sign-up falls back to the pending ticket and a code.
        var pending = await Client.PostAsync<JsonElement>("/api/v1/auth/register/disabled-user", new
        {
            display_name = "Report Seeker", email = Email("rs"), phone = Phone(), password = "Passw0rd!2026", confirm_password = "Passw0rd!2026", agreed_terms = true
        });
        Assert.Equal(200, pending.Status);
        Assert.False(string.IsNullOrEmpty(pending.Data.GetProperty("registration_ticket").GetString()));
    }

    [Fact]
    public async Task Tools_phrases_and_me_settings_follow_the_report()
    {
        var du = Authed((await Register("disabled_user", "Phrase User", Email("ph"), Phone())).AccessToken);
        var add = await du.PostAsync<JsonElement>("/api/v1/tools/phrases", new { text = "محتاج مساعدة" });
        Assert.Equal(201, add.Status);
        var id = add.Data.GetProperty("phraseId").GetGuid();
        var list = await du.GetAsync<JsonElement>("/api/v1/tools/phrases");
        Assert.Equal(1, list.Data.GetArrayLength());
        Assert.Equal(204, (await du.DeleteAsync<object?>($"/api/v1/tools/phrases/{id}")).Status);
        Assert.Equal(404, (await du.DeleteAsync<object?>($"/api/v1/tools/phrases/{id}")).Status);

        var me = await du.GetAsync<JsonElement>("/api/v1/me");
        Assert.Equal(200, me.Status);
        Assert.Equal("disabled_user", me.Data.GetProperty("user").GetProperty("role").GetString());

        var settings = await du.SendAsync<JsonElement>(Patch, "/api/v1/me/settings", new { bio = "نبذة جديدة" });
        Assert.Equal(200, settings.Status);
        Assert.Equal("نبذة جديدة", settings.Data.GetProperty("bio").GetString());

        // A volunteer cannot use the phrases (disabled user only).
        var vol = Authed((await Register("volunteer", "No Phrase", Email("np"), Phone())).AccessToken);
        Assert.Equal(403, (await vol.GetAsync<object?>("/api/v1/tools/phrases")).Status);
    }

    [Fact]
    public async Task Help_flow_runs_on_the_report_paths_and_the_safety_report_suspends_the_user()
    {
        var du = Authed((await Register("disabled_user", "Contract Seeker", Email("cs"), Phone())).AccessToken);
        var volAuth = await Register("volunteer", "Contract Volunteer", Email("cv"), Phone());
        var vol = Authed(volAuth.AccessToken);

        var created = await du.PostAsync<HelpRequestDto>("/api/v1/help-requests",
            new { help_mode = "online", approximate_area = "القاهرة", urgency = "normal", description = "مساعدة " + Suffix });
        Assert.Equal(201, created.Status);
        var rid = created.Data.RequestId;

        var offer = await vol.PostAsync<HelpOfferDto>($"/api/v1/help-requests/{rid}/offers", new { message = "أنا جاهز" });
        Assert.Equal(201, offer.Status);

        // A second offer by the same volunteer is refused.
        Assert.Equal(409, (await vol.PostAsync<HelpOfferDto>($"/api/v1/help-requests/{rid}/offers", new { message = "تاني" })).Status);

        Assert.Equal(200, (await du.PostAsync<object?>($"/api/v1/help-requests/{rid}/offers/{offer.Data.OfferId}/select")).Status);
        // No conversation before the volunteer confirms.
        Assert.NotEqual(200, (await du.GetAsync<object?>($"/api/v1/conversations/{rid}")).Status);
        Assert.Equal(200, (await vol.PostAsync<object?>($"/api/v1/help-requests/{rid}/assignment/respond", new { accept = true })).Status);

        var sent = await du.PostAsync<HelpMessageDto>($"/api/v1/conversations/{rid}/messages", new { text_body = "أهلا" });
        Assert.Equal(201, sent.Status);
        var msgs = await vol.GetAsync<List<HelpMessageDto>>($"/api/v1/conversations/{rid}");
        Assert.Single(msgs.Data);

        // Safety report at any stage, listed under "my reports", resolved by an admin with suspension.
        var report = await du.PostAsync<MySafetyReportDto>("/api/v1/safety-reports", new { reported_user_id = volAuth.UserId, request_id = rid, description = "تصرف غير لائق" });
        Assert.Equal(201, report.Status);
        var mine = await du.GetAsync<List<MySafetyReportDto>>("/api/v1/safety-reports/me");
        Assert.Contains(mine.Data, r => r.ReportId == report.Data.ReportId);

        var admin = await AdminClient();
        var resolve = await admin.SendAsync<object?>(Patch, $"/api/v1/admin/safety-reports/{report.Data.ReportId}/resolve", new { resolution = "تم", suspend_user = true });
        Assert.Equal(204, resolve.Status);
        var afterLogin = await Client.PostAsync<AuthResponse>("/api/v1/auth/login", new { emailOrPhone = Email("cv"), password = "Passw0rd!2026" });
        Assert.NotEqual(200, afterLogin.Status);

        var overview = await admin.GetAsync<JsonElement>("/api/v1/admin/overview");
        Assert.Equal(200, overview.Status);
        var audits = await admin.GetAsync<JsonElement>("/api/v1/admin/audits?page=1&limit=5");
        Assert.Equal(200, audits.Status);
    }

    [Fact]
    public async Task Lookups_are_public_and_uploads_need_a_session_and_validate_their_input()
    {
        var uploader = Authed((await Register("disabled_user", "Uploader", Email("up"), Phone())).AccessToken);
        var lookups = await Client.GetAsync<JsonElement>("/api/v1/meta/lookups");
        Assert.Equal(200, lookups.Status);
        foreach (var key in new[] { "need_types", "accommodations", "skills", "cities", "governorates", "facility_types", "interest_fields", "suggested_skills", "employment_types", "work_arrangements", "days" })
            Assert.True(lookups.Data.TryGetProperty(key, out _), key);

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46]) { Headers = { ContentType = new MediaTypeHeaderValue("image/jpeg") } }, "file", "logo.jpg");
        form.Add(new StringContent("logo"), "purpose");
        var response = await uploader.PostAsync("/api/v1/uploads", form);
        Assert.Equal(System.Net.HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("file_id", body);

        // Anonymous callers are refused (F-02).
        using var anonForm = new MultipartFormDataContent();
        anonForm.Add(new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46]) { Headers = { ContentType = new MediaTypeHeaderValue("image/jpeg") } }, "file", "logo.jpg");
        anonForm.Add(new StringContent("logo"), "purpose");
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await Client.PostAsync("/api/v1/uploads", anonForm)).StatusCode);

        using var badForm = new MultipartFormDataContent();
        badForm.Add(new ByteArrayContent([1, 2, 3]), "file", "x.jpg");
        badForm.Add(new StringContent("unknown"), "purpose");
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await uploader.PostAsync("/api/v1/uploads", badForm)).StatusCode);
    }

    [Fact]
    public async Task Volunteer_days_and_the_places_obstacles_are_available_on_the_report_paths()
    {
        var vol = Authed((await Register("volunteer", "Days Volunteer", Email("dv"), Phone())).AccessToken);
        var patched = await vol.SendAsync<JsonElement>(Patch, "/api/v1/volunteer/me", new { weekly_hours = 6, days = new[] { "monday", "friday" } });
        Assert.Equal(200, patched.Status);
        var me = await vol.GetAsync<JsonElement>("/api/v1/volunteer/me");
        Assert.Equal(200, me.Status);
        Assert.Equal(2, me.Data.GetProperty("days").GetArrayLength());
        Assert.Equal(422, (await vol.SendAsync<JsonElement>(Patch, "/api/v1/volunteer/me", new { days = new[] { "funday" } })).Status);

        var places = await Client.GetAsync<JsonElement>("/api/v1/places");
        Assert.Equal(200, places.Status);
        foreach (var place in places.Data.GetProperty("items").EnumerateArray())
            Assert.True(place.TryGetProperty("obstacles", out _));
    }

    [Fact]
    public async Task Reset_password_works_with_the_code_alone()
    {
        var email = Email("rp");
        await Register("disabled_user", "Reset User", email, Phone());
        Assert.Equal(204, (await Client.PostAsync<object?>("/api/v1/auth/forgot-password", new { email })).Status);
        // The email is sent by a background worker now (F-15), so wait for it.
        var mail = string.Empty;
        for (var i = 0; i < 50 && mail.Length == 0; i++)
        {
            mail = fixture.Messages.LastEmailBodyTo(email);
            if (mail.Length == 0) await Task.Delay(100);
        }
        var m = System.Text.RegularExpressions.Regex.Match(mail, @"<strong>(.+?)</strong>");
        Assert.True(m.Success);
        var token = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value);

        var bad = await Client.PostAsync<object?>("/api/v1/auth/reset-password", new { token = "x.y", password = "NewPassw0rd!2026", confirm_password = "NewPassw0rd!2026" });
        Assert.Equal(400, bad.Status);
        var ok = await Client.PostAsync<object?>("/api/v1/auth/reset-password", new { token, password = "NewPassw0rd!2026", confirm_password = "NewPassw0rd!2026" });
        Assert.Equal(204, ok.Status);
        var login = await Client.PostAsync<AuthResponse>("/api/v1/auth/login", new { emailOrPhone = email, password = "NewPassw0rd!2026" });
        Assert.Equal(200, login.Status);
    }

    [Fact]
    public async Task Conversation_websocket_admits_only_the_two_parties_and_relays_messages()
    {
        var duAuth = await Register("disabled_user", "WS Seeker", Email("wsd"), Phone());
        var volAuth = await Register("volunteer", "WS Volunteer", Email("wsv"), Phone());
        var strangerAuth = await Register("volunteer", "WS Stranger", Email("wss"), Phone());
        var du = Authed(duAuth.AccessToken);
        var vol = Authed(volAuth.AccessToken);

        var created = await du.PostAsync<HelpRequestDto>("/api/v1/help-requests",
            new { help_mode = "online", approximate_area = "القاهرة", urgency = "normal", description = "مساعدة " + Suffix });
        var rid = created.Data.RequestId;
        var offer = await vol.PostAsync<HelpOfferDto>($"/api/v1/help-requests/{rid}/offers", new { message = "أنا جاهز" });
        Assert.Equal(200, (await du.PostAsync<object?>($"/api/v1/help-requests/{rid}/offers/{offer.Data.OfferId}/select")).Status);
        Assert.Equal(200, (await vol.PostAsync<object?>($"/api/v1/help-requests/{rid}/assignment/respond", new { accept = true })).Status);

        async Task<string> Receive(System.Net.WebSockets.WebSocket ws)
        {
            var buf = new byte[16384];
            var r = await ws.ReceiveAsync(buf, new CancellationTokenSource(TimeSpan.FromSeconds(15)).Token);
            return System.Text.Encoding.UTF8.GetString(buf, 0, r.Count);
        }

        var wsClient = fixture.Factory.Server.CreateWebSocketClient();
        var uri = new Uri($"ws://localhost/ws/conversations/{rid}?access_token={duAuth.AccessToken}");
        using var socket = await wsClient.ConnectAsync(uri, CancellationToken.None);
        Assert.Contains("history", await Receive(socket));
        await socket.SendAsync(System.Text.Encoding.UTF8.GetBytes("{\"text_body\":\"hello over ws\"}"),
            System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None);
        Assert.Contains("hello over ws", await Receive(socket));
        var msgs = await vol.GetAsync<List<HelpMessageDto>>($"/api/v1/conversations/{rid}");
        Assert.Contains(msgs.Data, x => x.Text == "hello over ws");

        // A third user is closed with policy violation.
        using var outsider = await wsClient.ConnectAsync(new Uri($"ws://localhost/ws/conversations/{rid}?access_token={strangerAuth.AccessToken}"), CancellationToken.None);
        var buf2 = new byte[1024];
        var closed = await outsider.ReceiveAsync(buf2, new CancellationTokenSource(TimeSpan.FromSeconds(15)).Token);
        Assert.Equal(System.Net.WebSockets.WebSocketMessageType.Close, closed.MessageType);
        Assert.Equal(System.Net.WebSockets.WebSocketCloseStatus.PolicyViolation, closed.CloseStatus);

        // Without a token the upgrade is refused.
        await Assert.ThrowsAnyAsync<Exception>(() => wsClient.ConnectAsync(new Uri($"ws://localhost/ws/conversations/{rid}"), CancellationToken.None));
    }

    [Fact]
    public async Task Uploads_are_limited_to_30_per_hour_per_user()
    {
        var token = (await Register("disabled_user", "Quota User", Email("qu"), Phone())).AccessToken;
        // The shared host lifts the upload quota for the suite, so this test runs its own host with the real 30 per hour.
        using var quotaHost = new HamzetWaslWebApplicationFactory(fixture.ConnectionString,
            new Dictionary<string, string?> { ["RateLimiting:UploadPermitLimit"] = "30" });
        var uploader = quotaHost.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://localhost") });
        uploader.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var last = System.Net.HttpStatusCode.Created;
        for (var n = 0; n < 31; n++)
        {
            using var form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46]) { Headers = { ContentType = new MediaTypeHeaderValue("image/jpeg") } }, "file", "logo.jpg");
            form.Add(new StringContent("logo"), "purpose");
            last = (await uploader.PostAsync("/api/v1/uploads", form)).StatusCode;
            if (n < 30) Assert.Equal(System.Net.HttpStatusCode.Created, last);
        }

        Assert.Equal(System.Net.HttpStatusCode.TooManyRequests, last);
    }

    [Fact]
    public Task Kestrel_limits_cap_request_bodies_at_1_MB()
    {
        // The in-memory test server does not enforce Kestrel limits, so the configured values are checked.
        var limits = fixture.Factory.Services
            .GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>>().Value.Limits;
        Assert.Equal(1024 * 1024, limits.MaxRequestBodySize);
        Assert.Equal(32 * 1024, limits.MaxRequestHeadersTotalSize);
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Conversation_websocket_closes_on_a_message_over_8_KB()
    {
        var duAuth = await Register("disabled_user", "WS Big Seeker", Email("wbd"), Phone());
        var volAuth = await Register("volunteer", "WS Big Volunteer", Email("wbv"), Phone());
        var du = Authed(duAuth.AccessToken);
        var vol = Authed(volAuth.AccessToken);
        var created = await du.PostAsync<HelpRequestDto>("/api/v1/help-requests",
            new { help_mode = "online", approximate_area = "القاهرة", urgency = "normal", description = "مساعدة " + Suffix });
        var rid = created.Data.RequestId;
        var offer = await vol.PostAsync<HelpOfferDto>($"/api/v1/help-requests/{rid}/offers", new { message = "أنا جاهز" });
        Assert.Equal(200, (await du.PostAsync<object?>($"/api/v1/help-requests/{rid}/offers/{offer.Data.OfferId}/select")).Status);
        Assert.Equal(200, (await vol.PostAsync<object?>($"/api/v1/help-requests/{rid}/assignment/respond", new { accept = true })).Status);

        var wsClient = fixture.Factory.Server.CreateWebSocketClient();
        using var socket = await wsClient.ConnectAsync(new Uri($"ws://localhost/ws/conversations/{rid}?access_token={duAuth.AccessToken}"), CancellationToken.None);
        var buf = new byte[16384];
        await socket.ReceiveAsync(buf, new CancellationTokenSource(TimeSpan.FromSeconds(15)).Token); // history
        var big = System.Text.Encoding.UTF8.GetBytes("{\"text_body\":\"" + new string('a', 9000) + "\"}");
        await socket.SendAsync(big, System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None);
        System.Net.WebSockets.WebSocketReceiveResult r;
        do { r = await socket.ReceiveAsync(buf, new CancellationTokenSource(TimeSpan.FromSeconds(15)).Token); }
        while (r.MessageType != System.Net.WebSockets.WebSocketMessageType.Close);
        Assert.Equal(System.Net.WebSockets.WebSocketCloseStatus.MessageTooBig, r.CloseStatus);
    }

    [Fact]
    public async Task Private_files_get_a_10_minute_link_only_for_the_owner_or_an_admin_and_are_not_cached()
    {
        var owner = Authed((await Register("disabled_user", "File Owner", Email("fo"), Phone())).AccessToken);
        var other = Authed((await Register("disabled_user", "File Other", Email("fx"), Phone())).AccessToken);

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46]) { Headers = { ContentType = new MediaTypeHeaderValue("image/jpeg") } }, "file", "id.jpg");
        form.Add(new StringContent("id_front"), "purpose");
        var response = await owner.PostAsync("/api/v1/uploads", form);
        Assert.Equal(System.Net.HttpStatusCode.Created, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = body.RootElement.GetProperty("data");
        var key = data.GetProperty("file_id").GetString()!;

        var fresh = await owner.GetAsync<JsonElement>("/api/v1/files/link?key=" + Uri.EscapeDataString(key));
        Assert.Equal(200, fresh.Status);
        var url = fresh.Data.GetProperty("url").GetString()!;
        var expires = fresh.Data.GetProperty("expires_at").GetDateTime();
        Assert.True(expires <= DateTime.UtcNow.AddMinutes(10).AddSeconds(5));

        Assert.Equal(403, (await other.GetAsync<JsonElement>("/api/v1/files/link?key=" + Uri.EscapeDataString(key))).Status);
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await Client.GetAsync("/api/v1/files/link?key=" + Uri.EscapeDataString(key))).StatusCode);
        var admin = await AdminClient();
        Assert.Equal(200, (await admin.GetAsync<JsonElement>("/api/v1/files/link?key=" + Uri.EscapeDataString(key))).Status);

        var file = await Client.GetAsync(url);
        Assert.Equal(System.Net.HttpStatusCode.OK, file.StatusCode);
        Assert.Contains("no-store", file.Headers.CacheControl?.ToString());
        Assert.Contains("private", file.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Parallel_wrong_otp_guesses_cannot_get_past_the_attempt_limit()
    {
        var phone = Phone();
        var send = await Client.PostAsync<object?>("/api/v1/auth/onboarding/otp/send", new { channel = "phone", target = phone });
        Assert.Equal(204, send.Status);
        var code = fixture.Messages.LastCode;
        var wrong = "000000" == code ? "111111" : "000000";

        var burst = await Task.WhenAll(Enumerable.Range(0, 25).Select(_ =>
            Client.PostAsync<JsonElement>("/api/v1/auth/onboarding/otp/verify", new { target = phone, code = wrong })));
        Assert.All(burst, r => Assert.Equal(422, r.Status));

        // The limit held, so even the right code is refused now.
        var ok = await Client.PostAsync<JsonElement>("/api/v1/auth/onboarding/otp/verify", new { target = phone, code });
        Assert.Equal(422, ok.Status);
    }

    [Fact]
    public async Task Forgot_password_answers_the_same_for_known_and_unknown_addresses_with_similar_timing()
    {
        var email = Email("fp");
        await Register("disabled_user", "Timing User", email, Phone());
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var known = await Client.PostAsync<object?>("/api/v1/auth/forgot-password", new { email });
        var knownMs = sw.ElapsedMilliseconds;
        sw.Restart();
        var unknown = await Client.PostAsync<object?>("/api/v1/auth/forgot-password", new { email = Email("nobody") });
        var unknownMs = sw.ElapsedMilliseconds;
        Assert.Equal(204, known.Status);
        Assert.Equal(204, unknown.Status);
        Assert.True(knownMs >= 350 && unknownMs >= 350, $"{knownMs} / {unknownMs}");
    }

    [Theory]
    [InlineData("/api/v1/auth/login", "{\"emailOrPhone\":\"\",\"password\":\"\"}", "password")]
    [InlineData("/api/v1/auth/forgot-password", "{\"email\":\"not-an-email\"}", "email")]
    [InlineData("/api/v1/auth/reset-password", "{\"token\":\"x\",\"newPassword\":\"short\",\"confirmPassword\":\"other\"}", "newPassword")]
    public async Task Validation_failures_use_the_VALIDATION_ERROR_envelope_with_camelCase_fields(string url, string json, string field)
    {
        var response = await Client.PostAsync(url, new StringContent(json, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(body.RootElement.GetProperty("success").GetBoolean());
        var error = body.RootElement.GetProperty("error");
        Assert.Equal("VALIDATION_ERROR", error.GetProperty("code").GetString());
        Assert.True(error.GetProperty("fields").TryGetProperty(field, out var messages));
        Assert.True(messages.GetArrayLength() >= 1);
    }

    [Fact]
    public async Task Help_requests_and_chat_refuse_users_who_are_not_a_party_to_them()
    {
        var owner = Authed((await Register("disabled_user", "IDOR Owner", Email("io"), Phone())).AccessToken);
        var stranger = Authed((await Register("disabled_user", "IDOR Stranger", Email("is"), Phone())).AccessToken);
        var volunteer = Authed((await Register("volunteer", "IDOR Volunteer", Email("iv"), Phone())).AccessToken);

        var created = await owner.PostAsync<HelpRequestDto>("/api/v1/help-requests",
            new { help_mode = "online", approximate_area = "القاهرة", urgency = "normal", description = "طلب خاص " + Suffix });
        var rid = created.Data.RequestId;

        // Another requester cannot read or change someone else's request.
        Assert.Equal(403, (await stranger.GetAsync<JsonElement>($"/api/v1/help/requests/{rid}")).Status);
        Assert.Equal(403, (await stranger.GetAsync<JsonElement>($"/api/v1/help/requests/{rid}/matches")).Status);
        foreach (var action in new[] { "cancel", "complete", "start" })
        {
            var r = await stranger.PostAsync<object?>($"/api/v1/help/requests/{rid}/{action}");
            Assert.True(r.Status is 403 or 404 or 400 or 422, $"{action}: {r.Status}");
        }
        Assert.NotEqual(200, (await stranger.GetAsync<JsonElement>($"/api/v1/help/requests/{rid}/messages")).Status);
        Assert.NotEqual(200, (await volunteer.GetAsync<JsonElement>($"/api/v1/help/requests/{rid}/messages")).Status);
        Assert.NotEqual(200, (await stranger.PostAsync<object?>($"/api/v1/help/requests/{rid}/messages", new { text = "hi" })).Status);

        // The request is still untouched for its owner.
        Assert.Equal(200, (await owner.GetAsync<JsonElement>($"/api/v1/help/requests/{rid}")).Status);

        // A conversation id nobody belongs to is not readable.
        Assert.Equal(404, (await stranger.GetAsync<JsonElement>($"/api/v1/chat/conversations/{Guid.NewGuid()}/messages")).Status);
    }
}
