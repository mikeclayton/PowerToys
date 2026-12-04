// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;

using MessagePack;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

/// <summary>
/// PoC: per-socket protocol version and capabilities negotiation.
/// See doc/specs/mwb-protocol-version.md and doc/specs/mwb-connection-capabilities.md.
/// </summary>
/// <remarks>
/// 1. When a socket becomes trusted, send ProtocolVersion on it.
/// 2. When the remote's ProtocolVersion arrives with version >= 2, send ConnectionCapabilities on it.
/// 3. Whenever local settings change, call <see cref="AnnounceCapabilities"/> to resend
///    ConnectionCapabilities on every socket where the value changed.
/// Older peers never send ProtocolVersion, so steps 2 and 3 never happen for them.
/// </remarks>
internal static class ConnectionNegotiation
{
    /// <summary>
    /// The pre-existing MWB protocol. Implied for any peer that never sends ProtocolVersion.
    /// </summary>
    internal const int LegacyProtocolVersion = 1;

    /// <summary>
    /// Adds extended packages and the MessagePack message envelope (ExtendedMessage).
    /// </summary>
    internal const int ExtendedProtocolVersion = 2;

    /// <summary>
    /// The highest protocol version this build can parse.
    /// </summary>
    internal const int SupportedProtocolVersion = ExtendedProtocolVersion;

    private const int ProtocolVersionOffset = 16;

    internal static void OnSocketTrusted(TcpSk tcp)
    {
        tcp.ConnectionInfo.LocalProtocolVersion = SupportedProtocolVersion;

        var buffer = new byte[Package.PACKAGE_SIZE_EX];
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(ProtocolVersionOffset), SupportedProtocolVersion);
        var package = new DATA(buffer) { Type = PackageType.ProtocolVersion };

        // must stay a 32-byte package so older peers stay in step with the stream
        System.Diagnostics.Debug.Assert(!package.IsBigPackage, "ProtocolVersion must be a 32-byte package.");

        try
        {
            ExtendedPackage.SendOnSocket(tcp, package);
            Logger.LogDebug($"{nameof(ConnectionNegotiation)}: sent ProtocolVersion {SupportedProtocolVersion} to {tcp.MachineName}.");
        }
        catch (Exception e)
        {
            Logger.Log(e);
        }
    }

    internal static void ReceiveProtocolVersion(DATA package, TcpSk tcp)
    {
        if (tcp == null)
        {
            return;
        }

        var info = tcp.ConnectionInfo;
        var version = BinaryPrimitives.ReadInt32LittleEndian(package.Bytes.AsSpan(ProtocolVersionOffset));

        // versions can only go up while the socket is open
        info.RemoteProtocolVersion = Math.Max(info.RemoteProtocolVersion, version);
        Logger.LogDebug($"{nameof(ConnectionNegotiation)}: {tcp.MachineName} advertised ProtocolVersion {version}.");

        if (info.CanSendExtended && !info.LocalCapabilitiesSent)
        {
            SendCapabilities(tcp, force: true);
        }
    }

    internal static void ReceiveConnectionCapabilities(TcpSk tcp, byte[] payload)
    {
        var info = tcp.ConnectionInfo;

        ConnectionCapabilities capabilities;
        try
        {
            capabilities = ExtendedMessaging.Deserialize<ConnectionCapabilities>(payload) ?? ConnectionCapabilities.None;
        }
        catch (MessagePackSerializationException e)
        {
            Logger.Log($"{nameof(ConnectionNegotiation)}: invalid ConnectionCapabilities from {tcp.MachineName}: {e.Message}");
            return;
        }

        info.RemoteCapabilities = capabilities.WithMonotonicVersions(info.RemoteCapabilities);
        Logger.LogDebug($"{nameof(ConnectionNegotiation)}: {tcp.MachineName} advertised {info.RemoteCapabilities}.");
    }

    /// <summary>
    /// Recalculates every socket's local capabilities and resends ConnectionCapabilities on the
    /// ones that changed. Call this whenever a setting that affects capabilities changes.
    /// </summary>
    internal static void AnnounceCapabilities()
    {
        var sk = Common.Sk;
        if (sk == null)
        {
            return;
        }

        List<TcpSk> sockets;
        lock (sk.TcpSocketsLock)
        {
            sockets = new List<TcpSk>(sk.TcpSockets);
        }

        foreach (var tcp in sockets)
        {
            if (tcp?.BackingSocket != null && tcp.Status == SocketStatus.Connected && tcp.ConnectionInfo.CanSendExtended)
            {
                SendCapabilities(tcp, force: false);
            }
        }
    }

    private static void SendCapabilities(TcpSk tcp, bool force)
    {
        var info = tcp.ConnectionInfo;
        var local = ComputeLocalCapabilities(tcp.MachineName);
        if (!force && local.IsSameAs(info.LocalCapabilities))
        {
            return;
        }

        // update before sending so our receive checks reflect what we're about to advertise
        info.LocalCapabilities = local;
        info.LocalCapabilitiesSent = true;

        try
        {
            ExtendedMessaging.Send(tcp, ExtendedMessageType.ConnectionCapabilities, ExtendedMessaging.Serialize(local));
            Logger.LogDebug($"{nameof(ConnectionNegotiation)}: sent {local} to {tcp.MachineName}.");
        }
        catch (Exception e)
        {
            Logger.Log(e);
        }
    }

    /// <summary>
    /// Works out what this machine supports / allows on a connection to <paramref name="remoteMachineName"/>.
    /// This is the one place settings (and, later, per-remote allow lists) turn into capabilities.
    /// </summary>
    private static ConnectionCapabilities ComputeLocalCapabilities(string remoteMachineName)
    {
        // PoC: there are no Remote Jump settings yet, so allow everything with everyone.
        _ = remoteMachineName;
        return new ConnectionCapabilities
        {
            MaxExtensionSize = ExtendedPackage.BaselineMaxExtensionSize,
            MouseJumpTunnel = new MouseJumpTunnelCapability
            {
                Version = 1,
                AllowInitiate = true,
                AllowReceive = true,
            },
        };
    }
}
