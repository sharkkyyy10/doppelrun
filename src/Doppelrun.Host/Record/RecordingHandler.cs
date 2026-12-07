using Doppelrun.Contracts;
using Doppelrun.Core.Match;
using Doppelrun.Core.Normalize;

namespace Doppelrun.Host.Record;

/// <summary>
/// Added to every <c>IHttpClientFactory</c> client of the primary. For sampled requests it records each call and
/// its response on the tape; otherwise it passes the call through untouched.
/// </summary>
internal sealed class RecordingHandler : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var tape = TapeBuilder.Current;
        if (tape is null || tape.Overflowed || request.RequestUri is null)
        {
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }

        var sequence = tape.NextSequence();
        byte[] requestBody = [];
        if (request.Content is not null)
        {
            requestBody = await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var copy = new ByteArrayContent(requestBody);
            foreach (var h in request.Content.Headers)
            {
                copy.Headers.TryAddWithoutValidation(h.Key, h.Value);
            }

            request.Content = copy;
        }

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (body.Length > tape.MaxBodyBytes || requestBody.Length > tape.MaxBodyBytes)
        {
            tape.MarkOverflow();
            return response;
        }

        var headers = response.Headers.Concat(response.Content.Headers)
            .SelectMany(h => h.Value.Select(v => new Header(h.Key, v)))
            .ToList();
        var record = new IoRecord
        {
            Key = IoKeys.Http(request.Method.Method, request.RequestUri, requestBody),
            RawText = request.RequestUri.ToString(),
            Sequence = sequence,
            RequestBody = requestBody,
            Status = (int)response.StatusCode,
            ResponseHeaders = headers,
            ResponseBody = body,
        };
        tape.Add(record, [HttpIntents.Create(request.Method.Method, request.RequestUri, requestBody, 0)]);
        return response;
    }
}
