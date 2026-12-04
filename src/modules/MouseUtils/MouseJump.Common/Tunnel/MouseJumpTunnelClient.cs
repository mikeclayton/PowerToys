// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System.Diagnostics;
using System.IO.Pipes;
using System.Threading.Channels;

using ManagedCommon;
using MouseWithoutBorders.Tunnel;

namespace MouseJump.Common.Tunnel;

/// <summary>
/// PoC: client end of the Mouse Jump &lt;-&gt; Mouse Without Borders named pipe tunnel.
/// Mouse Jump always connects to MWB, never the other way round.
/// </summary>
/// <remarks>
/// Happy path only - reconnects on a fixed interval if MWB isn't running or the pipe drops,
/// and silently drops anything sent while disconnected.
/// </remarks>
public sealed class MouseJumpTunnelClient
{
    private static readonly TimeSpan ReconnectInterval = TimeSpan.FromSeconds(5);

    private readonly Channel<(MouseJumpTunnelFrameType FrameType, byte[] Body)> outgoing =
        Channel.CreateUnbounded<(MouseJumpTunnelFrameType FrameType, byte[] Body)>(new UnboundedChannelOptions { SingleReader = true });

    private volatile NamedPipeClientStream? pipe;

    /// <summary>
    /// Raised (on a background thread) when MWB sends us a local data frame.
    /// </summary>
    public event Action<byte[]>? LocalDataReceived;

    /// <summary>
    /// Raised (on a background thread) when Mouse Jump on another machine sends us data.
    /// Arguments are the source machine name and the payload.
    /// </summary>
    public event Action<string, byte[]>? RemoteDataReceived;

    public bool IsConnected => this.pipe?.IsConnected ?? false;

    /// <summary>
    /// Sends a payload to the local Mouse Without Borders instance.
    /// </summary>
    public void SendLocalData(byte[] payload)
    {
        this.Send(MouseJumpTunnelFrameType.MouseJumpLocalData, payload);
    }

    /// <summary>
    /// Sends a payload to Mouse Jump on the given machines, or every machine in the
    /// MWB matrix if <paramref name="targetMachines"/> is empty.
    /// </summary>
    public void SendRemoteData(IReadOnlyCollection<string> targetMachines, byte[] payload)
    {
        this.Send(
            MouseJumpTunnelFrameType.MouseJumpRemoteData,
            MouseJumpTunnelProtocol.EncodeRemoteDataRequest(targetMachines, payload));
    }

    private void Send(MouseJumpTunnelFrameType frameType, byte[] body)
    {
        if (!this.IsConnected)
        {
            Logger.LogWarning($"{nameof(MouseJumpTunnelClient)}: not connected to Mouse Without Borders, dropping {frameType}.");
            return;
        }

        _ = this.outgoing.Writer.TryWrite((frameType, body));
    }

    public void Start(CancellationToken cancellationToken)
    {
        _ = Task.Run(() => this.ReadLoopAsync(cancellationToken), cancellationToken);
        _ = Task.Run(() => this.WriteLoopAsync(cancellationToken), cancellationToken);
    }

    private async Task ReadLoopAsync(CancellationToken cancellationToken)
    {
        var pipeName = MouseJumpTunnelProtocol.GetPipeName(Process.GetCurrentProcess().SessionId);
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
                this.pipe = client;
                Logger.LogInfo($"{nameof(MouseJumpTunnelClient)}: connected to '{pipeName}'.");

                while (!cancellationToken.IsCancellationRequested)
                {
                    var frame = await MouseJumpTunnelProtocol.ReadFrameAsync(client, cancellationToken).ConfigureAwait(false);
                    if (frame is null)
                    {
                        break;
                    }

                    this.HandleFrame(frame.Value.FrameType, frame.Value.Body);
                }

                this.pipe = null;
                Logger.LogInfo($"{nameof(MouseJumpTunnelClient)}: disconnected from '{pipeName}'.");
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                this.pipe = null;
                Logger.LogError($"{nameof(MouseJumpTunnelClient)}: {ex}");
            }

            await Task.Delay(ReconnectInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private void HandleFrame(MouseJumpTunnelFrameType frameType, byte[] body)
    {
        switch (frameType)
        {
            case MouseJumpTunnelFrameType.MouseJumpLocalData:
                this.LocalDataReceived?.Invoke(body);
                break;

            case MouseJumpTunnelFrameType.MouseJumpRemoteData:
                var (sourceMachine, payload) = MouseJumpTunnelProtocol.DecodeRemoteDataNotification(body);
                this.RemoteDataReceived?.Invoke(sourceMachine, payload);
                break;

            default:
                Logger.LogWarning($"{nameof(MouseJumpTunnelClient)}: unknown frame type {frameType}.");
                break;
        }
    }

    private async Task WriteLoopAsync(CancellationToken cancellationToken)
    {
        await foreach (var (frameType, body) in this.outgoing.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                var current = this.pipe;
                if (current is null)
                {
                    continue;
                }

                await MouseJumpTunnelProtocol.WriteFrameAsync(current, frameType, body, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Logger.LogError($"{nameof(MouseJumpTunnelClient)}: {ex}");
            }
        }
    }
}
