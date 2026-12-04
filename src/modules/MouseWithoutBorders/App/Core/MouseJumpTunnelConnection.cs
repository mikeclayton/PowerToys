// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

using MouseWithoutBorders.Tunnel;

namespace MouseWithoutBorders.Core;

/// <summary>
/// PoC: one connected Mouse Jump client on the tunnel named pipe.
/// </summary>
internal sealed class MouseJumpTunnelConnection : IDisposable
{
    private readonly NamedPipeServerStream pipe;

    // writes are queued so frames reach Mouse Jump in the order they were sent,
    // and so socket receive threads never block on the pipe
    private readonly Channel<(MouseJumpTunnelFrameType FrameType, byte[] Body)> outgoing =
        Channel.CreateUnbounded<(MouseJumpTunnelFrameType FrameType, byte[] Body)>(new UnboundedChannelOptions { SingleReader = true });

    internal MouseJumpTunnelConnection(NamedPipeServerStream pipe)
    {
        this.pipe = pipe;
    }

    internal void Send(MouseJumpTunnelFrameType frameType, byte[] body)
    {
        _ = outgoing.Writer.TryWrite((frameType, body));
    }

    internal async Task RunAsync(Action<MouseJumpTunnelConnection, MouseJumpTunnelFrameType, byte[]> frameHandler, CancellationToken cancellationToken)
    {
        using var linkedTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var writerTask = Task.Run(() => WriteLoopAsync(linkedTokenSource.Token), CancellationToken.None);

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var frame = await MouseJumpTunnelProtocol.ReadFrameAsync(pipe, cancellationToken).ConfigureAwait(false);
                if (frame is null)
                {
                    break;
                }

                frameHandler(this, frame.Value.FrameType, frame.Value.Body);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Logger.Log(e);
        }
        finally
        {
            outgoing.Writer.TryComplete();
            linkedTokenSource.Cancel();
            try
            {
                await writerTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private async Task WriteLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var (frameType, body) in outgoing.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                await MouseJumpTunnelProtocol.WriteFrameAsync(pipe, frameType, body, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Logger.Log(e);
        }
    }

    public void Dispose()
    {
        pipe.Dispose();
    }
}
