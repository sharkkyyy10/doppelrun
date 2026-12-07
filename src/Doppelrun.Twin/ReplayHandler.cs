using System.Net;
using Doppelrun.Core.Match;
using Doppelrun.Core.Normalize;

namespace Doppelrun.Twin;

/// <summary>
/// Primary handler of every <c>IHttpClientFactory</c> client in the candidate. It never reaches the network: each call
/// is answered from the primary's recording of the same request, or with <c>599 Doppelrun-Unrecorded</c>.
/// </summary>
internal sealed class ReplayHandler : HttpMessageHandler
{
    public const int UnrecordedStatus = 599;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        var session = ReplaySession.Current;
        if (session is null || request.RequestUri is null)
        {
            return Unrecorded(request);
        }

        session.AddIntents([HttpIntents.Create(request.Method.Method, request.RequestUri, body, 0)]);
        var key = IoKeys.Http(request.Method.Method, request.RequestUri, body);
        var match = session.Matcher.Match(key, body: body);
        var call = $"Http {key.Verb} {key.Target}";
        if (match.Record is null)
        {
            session.Diverge("unrecorded", call);
            return Unrecorded(request);
        }

        if (match.Kind == MatchKind.BodyMismatch)
        {
            session.Diverge("body_mismatch", call, match.Fields);
        }

        var record = match.Record;
        var response = new HttpResponseMessage((HttpStatusCode)record.Status)
        {
            RequestMessage = request,
            Content = new ByteArrayContent(record.ResponseBody.ToArray()),
        };
        foreach (var h in record.ResponseHeaders)
        {
            if (!response.Headers.TryAddWithoutValidation(h.Name, h.Value))
            {
                response.Content.Headers.TryAddWithoutValidation(h.Name, h.Value);
            }
        }

        return response;
    }

    private static HttpResponseMessage Unrecorded(HttpRequestMessage request) => new((HttpStatusCode)UnrecordedStatus)
    {
        ReasonPhrase = "Doppelrun-Unrecorded",
        RequestMessage = request,
        Content = new ByteArrayContent([]),
    };
}
