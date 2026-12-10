using System.IO.Pipelines;
using System.Net;
using System.Text;

namespace DotnetAgentFramework.Tests.Fakes;

/// <summary>
/// Answers with a Server-Sent Events body that is written over time: each event is written after its delay. When
/// <c>stallAfterLastEvent</c> is true the body is never completed, so the reader waits until it is cancelled.
/// Headers are returned at once, so only the body timing is under test.
/// </summary>
internal sealed class DelayedSseHttpMessageHandler : HttpMessageHandler
{
    private readonly (TimeSpan Delay, string Data)[] _events;
    private readonly bool _stallAfterLastEvent;

    /// <summary>Creates a handler that writes <paramref name="events"/> in order.</summary>
    /// <param name="stallAfterLastEvent">When true the body is left open after the last event instead of ending.</param>
    /// <param name="events">Each event's delay before it is written, and its <c>data:</c> payload.</param>
    public DelayedSseHttpMessageHandler(bool stallAfterLastEvent, params (TimeSpan Delay, string Data)[] events)
    {
        _stallAfterLastEvent = stallAfterLastEvent;
        _events = events;
    }

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var pipe = new Pipe();

        // Fire-and-forget: the writer ends with the body (completed or left open), and failures show up as the
        // reader's exception, so nothing is awaited here.
        _ = WriteEventsAsync(pipe.Writer);

        var content = new StreamContent(pipe.Reader.AsStream());
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/event-stream");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
    }

    private async Task WriteEventsAsync(PipeWriter writer)
    {
        foreach (var (delay, data) in _events)
        {
            await Task.Delay(delay).ConfigureAwait(false);
            await writer.WriteAsync(Encoding.UTF8.GetBytes($"data: {data}\n\n")).ConfigureAwait(false);
        }

        if (!_stallAfterLastEvent)
        {
            await writer.CompleteAsync().ConfigureAwait(false);
        }
    }
}
