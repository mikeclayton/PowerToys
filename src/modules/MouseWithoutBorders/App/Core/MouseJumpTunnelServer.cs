// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

using MouseWithoutBorders.Class;
using MouseWithoutBorders.Tunnel;

namespace MouseWithoutBorders.Core;

/// <summary>
/// PoC: tunnels opaque Mouse Jump payloads between the local Mouse Jump process (over a named
/// pipe) and the Mouse Jump processes on other machines (over the existing MWB TCP sockets).
/// </summary>
/// <remarks>
/// Happy path only - known gaps that need a proper design:
/// * The pipe is open to any authenticated user on the machine; there's no check that the
///   client is Mouse Jump (the upcoming signed-binary pipe verification should be used instead).
/// * There are no settings yet - see ConnectionNegotiation.ComputeLocalCapabilities.
/// * Payloads are sent synchronously on the same sockets as mouse / keyboard traffic, and the
///   socket lock is held while each chunk is written, so large payloads (e.g. screenshots)
///   compete with input. ExtendedMessaging's chunk size is the knob for that trade-off.
/// * Incomplete messages are never expired.
///
/// Each payload is sent as a single ExtendedMessageType.MouseJumpTunnelData message (see
/// <see cref="ExtendedMessaging"/>) on one socket to the target machine whose
/// <see cref="ConnectionInfo.CanSendRemoteJump"/> is true - never to ID.ALL, as older peers can't
/// parse extended messages. MWB never looks inside the payload: Mouse Jump owns that protocol.
/// </remarks>
internal static class MouseJumpTunnelServer
{
    private static readonly ConcurrentDictionary<MouseJumpTunnelConnection, byte> Connections = new();

    internal static void Start(CancellationToken cancellationToken)
    {
        var pipeName = MouseJumpTunnelProtocol.GetPipeName(Process.GetCurrentProcess().SessionId);

        // PoC: same ACL as IpcChannel.StartIpcServer - any authenticated user can connect.
        var pipeSecurity = new PipeSecurity();
        pipeSecurity.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
            AccessControlType.Allow));

        _ = Task.Run(
            async () =>
            {
                Logger.Log($"{nameof(MouseJumpTunnelServer)}: listening on pipe '{pipeName}'.");
                while (!cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        var pipe = NamedPipeServerStreamAcl.Create(
                            pipeName,
                            PipeDirection.InOut,
                            NamedPipeServerStream.MaxAllowedServerInstances,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous,
                            0,
                            0,
                            pipeSecurity);
                        await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                        Logger.Log($"{nameof(MouseJumpTunnelServer)}: Mouse Jump client connected.");

                        var connection = new MouseJumpTunnelConnection(pipe);
                        Connections.TryAdd(connection, 0);
                        _ = Task.Run(async () =>
                        {
                            await connection.RunAsync(HandleFrame, cancellationToken).ConfigureAwait(false);
                            Connections.TryRemove(connection, out _);
                            connection.Dispose();
                            Logger.Log($"{nameof(MouseJumpTunnelServer)}: Mouse Jump client disconnected.");
                        });
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception e)
                    {
                        Logger.Log(e);
                    }
                }
            },
            cancellationToken);
    }

    /// <summary>
    /// Handles a frame that the local Mouse Jump process sent to us over the pipe.
    /// </summary>
    private static void HandleFrame(MouseJumpTunnelConnection connection, MouseJumpTunnelFrameType frameType, byte[] body)
    {
        switch (frameType)
        {
            case MouseJumpTunnelFrameType.MouseJumpLocalData:
                MouseJumpDataHandler.HandleLocalData(connection, body);
                break;

            case MouseJumpTunnelFrameType.MouseJumpRemoteData:
                var (targetMachines, payload) = MouseJumpTunnelProtocol.DecodeRemoteDataRequest(body);
                SendRemoteData(targetMachines, payload);
                break;

            default:
                Logger.Log($"{nameof(MouseJumpTunnelServer)}: unknown frame type {frameType}.");
                break;
        }
    }

    /// <summary>
    /// Sends <paramref name="payload"/> to the Mouse Jump instances on <paramref name="targetMachines"/>,
    /// or every machine we're allowed to send to if the list is empty.
    /// </summary>
    internal static void SendRemoteData(IReadOnlyCollection<string> targetMachines, byte[] payload)
    {
        var sockets = GetConnectedSockets();

        var targets = targetMachines.Count == 0
            ? sockets.Where(t => t.ConnectionInfo.CanSendRemoteJump).Select(t => (ID)t.MachineId).Distinct().ToList()
            : targetMachines.Select(ResolveTarget).Where(id => id != ID.NONE).ToList();

        foreach (var target in targets)
        {
            // loopback - lets the whole round trip be exercised on a single machine
            if (target == Common.MachineID)
            {
                DeliverRemoteDataToLocalClients(Common.MachineName.Trim(), payload);
                continue;
            }

            // one socket per message - MWB may have several sockets to the same machine
            var tcp = sockets.FirstOrDefault(t => t.MachineId == (uint)target && t.ConnectionInfo.CanSendRemoteJump);
            if (tcp == null)
            {
                Logger.LogDebug($"{nameof(MouseJumpTunnelServer)}: no socket to {target} allows Remote Jump, dropping payload.");
                continue;
            }

            SendRemoteDataPackages(tcp, payload);
        }
    }

    private static List<TcpSk> GetConnectedSockets()
    {
        var sk = Common.Sk;
        if (sk == null)
        {
            return new List<TcpSk>();
        }

        lock (sk.TcpSocketsLock)
        {
            return sk.TcpSockets
                .Where(t => t?.BackingSocket != null && t.Status == SocketStatus.Connected)
                .ToList();
        }
    }

    private static ID ResolveTarget(string targetMachine)
    {
        if (string.Equals(targetMachine, Common.MachineName?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return Common.MachineID;
        }

        var id = MachineStuff.IdFromName(targetMachine);
        if (id == ID.NONE)
        {
            Logger.Log($"{nameof(MouseJumpTunnelServer)}: unknown target machine '{targetMachine}', dropping payload.");
        }

        return id;
    }

    private static void SendRemoteDataPackages(TcpSk tcp, byte[] payload)
    {
        try
        {
            ExtendedMessaging.Send(tcp, ExtendedMessageType.MouseJumpTunnelData, payload);
        }
        catch (Exception e)
        {
            Logger.Log($"{nameof(MouseJumpTunnelServer)}: failed to send {payload.Length} bytes to {tcp.MachineName}: {e.Message}");
        }
    }

    /// <summary>
    /// Called on the socket's receive thread when a complete MouseJumpTunnelData message arrives.
    /// </summary>
    internal static void ReceiveTunnelData(TcpSk tcp, byte[] payload)
    {
        // the sender's view of our policy may be stale - enforce our own (per socket)
        if (!tcp.ConnectionInfo.CanReceiveRemoteJump)
        {
            Logger.LogDebug($"{nameof(MouseJumpTunnelServer)}: Remote Jump not allowed from {tcp.MachineName}, dropping {payload.Length} bytes.");
            return;
        }

        var sourceMachine = MachineStuff.NameFromID((ID)tcp.MachineId)?.Trim() ?? tcp.MachineName;
        DeliverRemoteDataToLocalClients(sourceMachine, payload);
    }

    private static void DeliverRemoteDataToLocalClients(string sourceMachine, byte[] payload)
    {
        if (Connections.IsEmpty)
        {
            Logger.LogDebug($"{nameof(MouseJumpTunnelServer)}: no Mouse Jump client connected, dropping payload from {sourceMachine}.");
            return;
        }

        var body = MouseJumpTunnelProtocol.EncodeRemoteDataNotification(sourceMachine, payload);
        foreach (var connection in Connections.Keys)
        {
            connection.Send(MouseJumpTunnelFrameType.MouseJumpRemoteData, body);
        }
    }
}
