// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MouseWithoutBorders.Tunnel;

/// <summary>
/// Framing and envelope encoding for the Mouse Jump &lt;-&gt; Mouse Without Borders named pipe tunnel.
/// </summary>
/// <remarks>
/// PoC - happy path only. No authentication, versioning, or hardening.
///
/// Every frame on the pipe (both directions) is:
///   [int32 little-endian length N][byte frame type][N - 1 bytes body]
///
/// This file is shared (linked) between the Mouse Without Borders and Mouse Jump projects.
/// </remarks>
internal static class MouseJumpTunnelProtocol
{
    /// <summary>
    /// Upper bound on a single frame so a corrupt length prefix can't allocate unbounded memory.
    /// </summary>
    public const int MaxFrameLength = 16 * 1024 * 1024;

    public static string GetPipeName(int sessionId)
        => $"PowerToys.MouseWithoutBorders.MouseJumpTunnel.{sessionId}";

    public static async Task WriteFrameAsync(Stream stream, MouseJumpTunnelFrameType frameType, byte[] body, CancellationToken cancellationToken)
    {
        var frame = new byte[sizeof(int) + 1 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length + 1);
        frame[sizeof(int)] = (byte)frameType;
        body.CopyTo(frame, sizeof(int) + 1);
        await stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the next frame, or returns null if the other end closed the pipe.
    /// </summary>
    public static async Task<(MouseJumpTunnelFrameType FrameType, byte[] Body)?> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[sizeof(int)];
        try
        {
            await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        }
        catch (EndOfStreamException)
        {
            return null;
        }

        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length < 1 || length > MaxFrameLength)
        {
            throw new InvalidDataException($"Invalid Mouse Jump tunnel frame length {length}.");
        }

        var frame = new byte[length];
        await stream.ReadExactlyAsync(frame, cancellationToken).ConfigureAwait(false);
        return ((MouseJumpTunnelFrameType)frame[0], frame.AsSpan(1).ToArray());
    }

    /// <summary>
    /// Mouse Jump -> MWB: send <paramref name="payload"/> to the Mouse Jump instances on the
    /// <paramref name="targetMachines"/>. An empty list means "every machine in the MWB matrix".
    /// </summary>
    public static byte[] EncodeRemoteDataRequest(IReadOnlyCollection<string> targetMachines, byte[] payload)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(targetMachines.Count);
            foreach (var targetMachine in targetMachines)
            {
                writer.Write(targetMachine);
            }

            writer.Write(payload.Length);
            writer.Write(payload);
        }

        return stream.ToArray();
    }

    public static (List<string> TargetMachines, byte[] Payload) DecodeRemoteDataRequest(byte[] body)
    {
        using var reader = new BinaryReader(new MemoryStream(body), Encoding.UTF8);
        var count = reader.ReadInt32();
        var targetMachines = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            targetMachines.Add(reader.ReadString());
        }

        var payload = reader.ReadBytes(reader.ReadInt32());
        return (targetMachines, payload);
    }

    /// <summary>
    /// MWB -> Mouse Jump: <paramref name="payload"/> was received from the Mouse Jump instance
    /// on <paramref name="sourceMachine"/>.
    /// </summary>
    public static byte[] EncodeRemoteDataNotification(string sourceMachine, byte[] payload)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(sourceMachine);
            writer.Write(payload.Length);
            writer.Write(payload);
        }

        return stream.ToArray();
    }

    public static (string SourceMachine, byte[] Payload) DecodeRemoteDataNotification(byte[] body)
    {
        using var reader = new BinaryReader(new MemoryStream(body), Encoding.UTF8);
        var sourceMachine = reader.ReadString();
        var payload = reader.ReadBytes(reader.ReadInt32());
        return (sourceMachine, payload);
    }
}
