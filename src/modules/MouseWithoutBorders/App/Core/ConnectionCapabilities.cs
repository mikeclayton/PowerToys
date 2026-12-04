// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;

using MessagePack;

namespace MouseWithoutBorders.Core;

/// <summary>
/// PoC: what one side supports / allows on a socket. Sent as an
/// <see cref="ExtendedMessageType.ConnectionCapabilities"/> message once the remote has advertised
/// ProtocolVersion >= 2, and again whenever it changes. Each one is a complete snapshot.
/// See doc/specs/mwb-connection-capabilities.md.
/// </summary>
/// <remarks>
/// Integer keys: never reuse or renumber them, and new members must be optional - older peers
/// ignore keys they don't know, and missing keys deserialize as defaults.
/// </remarks>
[MessagePackObject]
public sealed class ConnectionCapabilities
{
    public static ConnectionCapabilities None => new();

    /// <summary>
    /// Gets or sets the largest extension this side accepts (0 = not known yet - use the baseline).
    /// </summary>
    [Key(0)]
    public int MaxExtensionSize { get; set; }

    /// <summary>
    /// Gets or sets the Mouse Jump tunnel capability, or null if not supported.
    /// </summary>
    [Key(1)]
    public MouseJumpTunnelCapability MouseJumpTunnel { get; set; }

    /// <summary>
    /// Applies the "versions can only go up" rule against the previous capabilities from the same
    /// socket: a feature version never goes down, and a feature that's been advertised can't be
    /// removed - a missing one is kept but disabled.
    /// </summary>
    public ConnectionCapabilities WithMonotonicVersions(ConnectionCapabilities previous)
    {
        var tunnel = MouseJumpTunnel;
        if (previous.MouseJumpTunnel is { } previousTunnel)
        {
            tunnel = tunnel is null
                ? new MouseJumpTunnelCapability { Version = previousTunnel.Version }
                : new MouseJumpTunnelCapability
                {
                    Version = Math.Max(tunnel.Version, previousTunnel.Version),
                    AllowInitiate = tunnel.AllowInitiate,
                    AllowReceive = tunnel.AllowReceive,
                };
        }

        return new ConnectionCapabilities
        {
            MaxExtensionSize = Math.Max(MaxExtensionSize, previous.MaxExtensionSize),
            MouseJumpTunnel = tunnel,
        };
    }

    public bool IsSameAs(ConnectionCapabilities other)
        => ExtendedMessaging.Serialize(this).AsSpan().SequenceEqual(ExtendedMessaging.Serialize(other));

    public override string ToString()
        => $"MaxExtensionSize={MaxExtensionSize}, MouseJumpTunnel={MouseJumpTunnel?.ToString() ?? "(none)"}";
}
