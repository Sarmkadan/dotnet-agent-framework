using System.Net;
using System.Text;

namespace DotnetAgentFramework.Tests.Fakes;

/// <summary>
/// Returns a canned response and records every request it receives. Lets adapter tests run without a network.
/// </summary>
internal sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly HttpStatusCode _status;
    private readonly string _body;
    private readonly List<HttpRequestMessage> _requests = [];
    private readonly List<string> _requestBodies = [];
    private readonly Queue<HttpResponseMessage> _queued = new();

    public StubHttpMessageHandler(string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        _body = body;
        _status = status;
    }

    /// <summary>Requests received, in call order.</summary>
    public IReadOnlyList<HttpRequestMessage> Requests => _requests;

    /// <summary>Request bodies as text, captured when each request arrived.</summary>
    public IReadOnlyList<string> RequestBodies => _requestBodies;

    /// <summary>Queues a response that is returned, in order, before the canned one.</summary>
    public void Enqueue(HttpResponseMessage response) => _queued.Enqueue(response);

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        _requests.Add(request);
        _requestBodies.Add(request.Content is null
            ? string.Empty
            : await request.Content.ReadAsStringAsync(cancellationToken));

        if (_queued.Count > 0)
        {
            return _queued.Dequeue();
        }

        return new HttpResponseMessage(_status)
        {
            Content = new StringContent(_body, Encoding.UTF8, "application/json"),
        };
    }
}
