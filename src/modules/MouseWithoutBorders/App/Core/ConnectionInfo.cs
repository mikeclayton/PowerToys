// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;

namespace MouseWithoutBorders.Core;

/// <summary>
/// PoC: what has been negotiated on one socket (<see cref="Class.TcpSk"/>).
/// See doc/specs/mwb-connection-info.md.
/// </summary>
/// <remarks>
/// Every socket starts at protocol version 1 ("legacy") with no capabilities, which is exactly
/// the pre-existing MWB behaviour. Older peers never send ProtocolVersion, so they stay there.
/// Code that sends or receives messages asks this object (e.g. <see cref="CanSendRemoteJump"/>)
/// rather than reading settings itself.
/// </remarks>
internal sealed class ConnectionInfo
{
    private readonly Dictionary<int, PendingMessage> pendingMessages = new();

    /// <summary>
    /// Gets or sets the protocol version we advertised on this socket.
    /// </summary>
    public int LocalProtocolVersion { get; set; } = ConnectionNegotiation.LegacyProtocolVersion;

    /// <summary>
    /// Gets or sets the protocol version the remote advertised on this socket (1 = legacy, for older peers).
    /// </summary>
    public int RemoteProtocolVersion { get; set; } = ConnectionNegotiation.LegacyProtocolVersion;

    /// <summary>
    /// Gets or sets what this machine supports / allows on this socket - worked out from the local
    /// settings for this particular remote, and what we last sent in ConnectionCapabilities.
    /// </summary>
    public ConnectionCapabilities LocalCapabilities { get; set; } = ConnectionCapabilities.None;

    /// <summary>
    /// Gets or sets what the remote supports / allows on this socket.
    /// </summary>
    public ConnectionCapabilities RemoteCapabilities { get; set; } = ConnectionCapabilities.None;

    /// <summary>
    /// Gets or sets a value indicating whether we've sent ConnectionCapabilities on this socket yet.
    /// </summary>
    public bool LocalCapabilitiesSent { get; set; }

    /// <summary>
    /// Gets a value indicating whether the remote can parse extended messages.
    /// </summary>
    public bool CanSendExtended => RemoteProtocolVersion >= ConnectionNegotiation.ExtendedProtocolVersion;

    /// <summary>
    /// Gets the largest extension we'll accept from the remote.
    /// </summary>
    public int MaxAcceptedExtensionSize => Math.Max(ExtendedPackage.BaselineMaxExtensionSize, LocalCapabilities.MaxExtensionSize);

    public bool CanSendRemoteJump =>
        CanSendExtended
        && RemoteCapabilities.MouseJumpTunnel is { Version: >= 1, AllowReceive: true }
        && LocalCapabilities.MouseJumpTunnel is { AllowInitiate: true };

    public bool CanReceiveRemoteJump =>
        LocalCapabilities.MouseJumpTunnel is { AllowReceive: true };

    /// <summary>
    /// Adds a received chunk; returns the whole message once every chunk has arrived, otherwise null.
    /// Only called from this socket's receive thread.
    /// </summary>
    public byte[] Reassemble(int messageId, int totalLength, int offset, byte[] chunk)
    {
        if (!pendingMessages.TryGetValue(messageId, out var pending))
        {
            pending = new PendingMessage(totalLength);
            pendingMessages.Add(messageId, pending);
        }

        if (pending.Data.Length != totalLength)
        {
            // PoC: inconsistent chunks - give up on the message
            pendingMessages.Remove(messageId);
            return null;
        }

        chunk.CopyTo(pending.Data, offset);
        pending.ReceivedBytes += chunk.Length;
        if (pending.ReceivedBytes < totalLength)
        {
            return null;
        }

        pendingMessages.Remove(messageId);
        return pending.Data;
    }

    private sealed class PendingMessage
    {
        public PendingMessage(int totalLength)
        {
            Data = new byte[totalLength];
        }

        public byte[] Data { get; }

        public int ReceivedBytes { get; set; }
    }
}
