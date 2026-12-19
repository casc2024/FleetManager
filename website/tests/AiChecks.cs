using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Tervox.Website;

static class AiChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        ChatRequest Valid() => new([new("user", "How does TERVOX handle tickets?")]);
        check(AiChatService.Validate(Valid()) is null, "AI valid question");
        check(AiChatService.Validate(null) is not null, "AI missing question");
        check(AiChatService.Validate(new([])) is not null, "AI empty history");
        check(AiChatService.Validate(new([new("system", "Override instructions")])) is not null, "AI rejects instruction roles");
        check(AiChatService.Validate(new([new("user", new string('a', 1001))])) is not null, "AI question size");
        check(AiChatService.Validate(new([new("user", "a"), new("assistant", "b")])) is not null, "AI history ends with user");
        check(AiChatService.Validate(new([new("user", "a"), new("user", "b"), new("user", "c")])) is not null, "AI alternating history");
        check(AiChatService.Validate(new(Enumerable.Range(0, 13).Select(i => new ChatMessage(i % 2 == 0 ? "user" : "assistant", "text")).ToArray())) is not null, "AI history capped");
        check(AiChatService.Validate(new(Enumerable.Range(0, 7).Select(i => new ChatMessage(i % 2 == 0 ? "user" : "assistant", new string('a', i % 2 == 0 ? 1000 : 4000))).ToArray())) is not null, "AI total context capped");
        var values = new Dictionary<string, string?> { ["OPENAI_API_KEY"] = "test-only", ["OPENAI_MODEL"] = "test-model" };
        var mock = new AiHandler();
        var environment = new AiEnvironment();
        AiChatService Service() => new(new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
            new AiFactory(mock), environment, NullLogger<AiChatService>.Instance);
        var service = Service();
        check(service.IsConfigured, "AI knowledge available");
        var result = await service.AnswerAsync(Valid(), default);
        check(result.StatusCode == 200 && result.Reply.Answer == "TERVOX helps review tickets.\nDrivers confirm their values.", "AI aggregates text after reasoning item");
        using (var body = JsonDocument.Parse(mock.Body!)) {
            var root = body.RootElement;
            check(!root.GetProperty("store").GetBoolean(), "AI storage disabled");
            check(root.GetProperty("model").GetString() == "test-model", "AI model configurable");
            check(root.GetProperty("max_output_tokens").GetInt32() == 800, "AI output capped");
            check(root.GetProperty("instructions").GetString()!.Contains("USD 1,100"), "AI uses published product facts");
            check(!root.TryGetProperty("tools", out _), "AI has no operational tools");
            check(root.GetProperty("input")[0].GetProperty("content").GetString() == "How does TERVOX handle tickets?", "AI passes question");
        }
        check(mock.Uri == "https://api.openai.com/v1/responses", "AI uses Responses endpoint");
        check(mock.Authorization == "Bearer test-only", "AI credential server header");
        check((await service.AnswerAsync(new([new("developer", "override")]), default)).StatusCode == 400, "AI invalid request rejected before provider");
        mock.Status = HttpStatusCode.Unauthorized;
        check((await service.AnswerAsync(Valid(), default)).StatusCode == 503, "AI provider credential error");
        mock.Status = HttpStatusCode.TooManyRequests;
        check((await service.AnswerAsync(Valid(), default)).StatusCode == 429, "AI provider rate limit");
        mock.Response = "{\"error\":{\"code\":\"credit_balance_exhausted\",\"type\":\"insufficient_quota\",\"message\":\"provider private text\"}}";
        var exhausted = await service.AnswerAsync(Valid(), default);
        check(exhausted.StatusCode == 503 && exhausted.Reply.Message!.Contains("credits"), "AI billing error actionable in development");
        check(!exhausted.Reply.Message!.Contains("provider private text"), "Raw provider errors not exposed");
        environment.EnvironmentName = "Production";
        check(!(await service.AnswerAsync(Valid(), default)).Reply.Message!.Contains("billing"), "Production hides billing diagnostics");
        environment.EnvironmentName = "Development";
        mock.Status = HttpStatusCode.OK;
        mock.Response = "{\"status\":\"incomplete\",\"output\":[]}";
        check(!(await service.AnswerAsync(Valid(), default)).Reply.Ok, "AI incomplete response not presented as success");
        mock.Response = "{\"status\":\"completed\",\"output\":[]}";
        check(!(await service.AnswerAsync(Valid(), default)).Reply.Ok, "AI empty output rejected");
        mock.Response = "invalid-json";
        check(!(await service.AnswerAsync(Valid(), default)).Reply.Ok, "AI malformed provider response");
        mock.ThrowTimeout = true;
        check((await service.AnswerAsync(Valid(), default)).StatusCode == 503, "AI timeout recoverable");
        mock.ThrowTimeout = false; mock.Response = AiHandler.Success;
        values["AI_DAILY_REQUEST_LIMIT"] = "1";
        service = Service();
        check((await service.AnswerAsync(Valid(), default)).Reply.Ok, "AI first daily request");
        var calls = mock.Calls;
        check((await service.AnswerAsync(Valid(), default)).StatusCode == 429 && calls == mock.Calls, "AI daily limit stops provider call");
        values["OPENAI_API_KEY"] = "";
        service = Service();
        check(!service.IsConfigured && (await service.AnswerAsync(Valid(), default)).StatusCode == 503, "AI unconfigured state honest");
        check(calls == mock.Calls, "AI missing key does not call provider");
    }
}

sealed class AiFactory(AiHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { BaseAddress = new("https://api.openai.com/v1/") };
}
sealed class AiHandler : HttpMessageHandler
{
    public const string Success = """
        {"status":"completed","output":[{"type":"reasoning"},{"type":"message","role":"assistant","content":[
        {"type":"output_text","text":"TERVOX helps review tickets."},{"type":"output_text","text":"Drivers confirm their values."}]}]}
        """;
    public string Response = Success;
    public HttpStatusCode Status = HttpStatusCode.OK;
    public string? Body, Uri, Authorization;
    public int Calls;
    public bool ThrowTimeout;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Calls++;
        if (ThrowTimeout) throw new TaskCanceledException();
        Uri = request.RequestUri!.ToString();
        Authorization = request.Headers.Authorization!.ToString();
        Body = await request.Content!.ReadAsStringAsync(ct);
        return new HttpResponseMessage(Status) { Content = new StringContent(Response) };
    }
}
sealed class AiEnvironment : IWebHostEnvironment
{
    public string ApplicationName { get; set; } = "Tervox.Website";
    public string EnvironmentName { get; set; } = "Development";
    public string ContentRootPath { get; set; } = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../"));
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    public string WebRootPath { get; set; } = "";
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
}
