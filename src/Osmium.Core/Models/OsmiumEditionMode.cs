namespace Osmium.Core.Models;

/// <summary>Build-time edition policy. LAN Edition never starts cloud account/signaling/update traffic.</summary>
public static class OsmiumEditionMode
{
    /// <summary>True for the distributed LAN-only branch. Do not expose this as a user preference.</summary>
    public const bool IsLanOnly = true;

    public const string DisplayName = "Osmium LAN Edition";
}
