using System.Net;
using System.Net.Http;
using System.Text;

namespace Osmium.Core.Services;

/// <summary>Fails cloud/API requests locally without DNS resolution or network I/O.</summary>
internal sealed class LanOnlyHttpMessageHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const string body = "{\"ok\":false,\"code\":503,\"message\":\"Cloud services are disabled in Osmium LAN Edition.\"}";
        var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        {
            RequestMessage = request,
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        return Task.FromResult(response);
    }
}
