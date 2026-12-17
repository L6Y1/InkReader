using System.Net;
using System.Text;

namespace InkReader.Speech.Tests;

/// <summary>记录请求并按固定内容回包的假 HTTP 处理器，测试不联网。</summary>
internal sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<RecordedRequest> Requests { get; } = [];

    public sealed record RecordedRequest(string Url, string Body, IReadOnlyDictionary<string, string> Headers);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in request.Headers)
            headers[header.Key] = string.Join(",", header.Value);
        if (request.Content is not null)
            headers["Content-Type"] = request.Content.Headers.ContentType?.ToString() ?? string.Empty;
        Requests.Add(new RecordedRequest(request.RequestUri!.AbsoluteUri, body, headers));
        return respond(request, body);
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}
