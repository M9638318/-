using System.Net;

namespace Osmium.Core.Network;

/// <summary>
/// An unauthenticated peer announcement received on the local network.
/// A LanPeer is discovery metadata only; it must never be treated as proof of identity.
/// </summary>
public sealed record LanPeer(
    string DeviceId,
    string DeviceName,
    string Platform,
    string Role,
    IPAddress Address,
    DateTimeOffset LastSeenUtc,
    int ProtocolVersion)
{
    public string EndpointLabel => $"{Address} · {Platform}";
}
