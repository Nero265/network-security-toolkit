using System.Net;

namespace Tests;

internal sealed class StubHttpMessageHandler(Func<int, HttpStatusCode> statusForAttempt) : HttpMessageHandler
{
    public List<string> Bodies { get; } = [];

    // Convenience: the Nth request gets the Nth status; asking for more requests than given throws.
    public static StubHttpMessageHandler FromSequence(params HttpStatusCode[] statuses) =>
        new(attempt => statuses[attempt - 1]);

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
        return new HttpResponseMessage(statusForAttempt(Bodies.Count));
    }
}