// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using MessagePack;

namespace MouseWithoutBorders.Core;

/// <summary>
/// PoC: the Mouse Jump tunnel entry in <see cref="ConnectionCapabilities"/>.
/// </summary>
/// <remarks>
/// This is MWB's coarse gate only - whether tunnel traffic may flow to / from this machine at all.
/// Anything finer (e.g. "screenshots allowed, jumps not") is enforced by Mouse Jump itself, which
/// negotiates its own protocol end to end through the tunnel.
/// </remarks>
[MessagePackObject]
public sealed class MouseJumpTunnelCapability
{
    /// <summary>
    /// Gets or sets the tunnel framing version. Affects parsing, so it can only go up while a socket is open.
    /// </summary>
    [Key(0)]
    public int Version { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether this machine may start remote jumps / send tunnel data towards the remote.
    /// </summary>
    [Key(1)]
    public bool AllowInitiate { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether this machine accepts tunnel data (and being jumped onto) from the remote.
    /// </summary>
    [Key(2)]
    public bool AllowReceive { get; set; }

    public override string ToString()
        => $"v{Version} initiate={AllowInitiate} receive={AllowReceive}";
}
