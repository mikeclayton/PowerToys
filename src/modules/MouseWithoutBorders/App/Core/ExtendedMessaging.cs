// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;

using MessagePack;
using MessagePack.Resolvers;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

/// <summary>
/// PoC: protocol version 2 messaging - MessagePack <see cref="MessageEnvelope"/>s, chunked into
/// <see cref="PackageType.ExtendedMessage"/> extended packages on a single socket.
/// See doc/specs/mwb-protocol-version.md.
/// </summary>
/// <remarks>
/// The 64-byte part of each <see cref="PackageType.ExtendedMessage"/> package holds:
///   [16..19] message id (per sender, per socket)
///   [20..23] total serialized envelope length
///   [24..27] byte offset of this chunk within the envelope
///   [60..63] extension (chunk) length - see <see cref="ExtendedPackage"/>
/// All chunks of a message go on the same socket, so reassembly is per socket.
/// </remarks>
internal static class ExtendedMessaging
{
    internal const int MaxMessageSize = 64 * 1024 * 1024;

    private const int MessageIdOffset = 16;
    private const int TotalLengthOffset = 20;
    private const int ChunkOffsetOffset = 24;

    /// <summary>
    /// Caps how long the socket lock is held per chunk, so input packages can get through between chunks.
    /// </summary>
    private const int DefaultChunkSize = 4096;

    // the remote holds the shared key, but its bytes are still treated as hostile input
    private static readonly MessagePackSerializerOptions SerializerOptions =
        MessagePackSerializerOptions.Standard
            .WithResolver(StandardResolver.Instance)
            .WithSecurity(MessagePackSecurity.UntrustedData);

    private static int lastMessageId;

    internal static byte[] Serialize<T>(T value)
        => MessagePackSerializer.Serialize(value, SerializerOptions);

    internal static T Deserialize<T>(byte[] bytes)
        => MessagePackSerializer.Deserialize<T>(bytes, SerializerOptions);

    /// <summary>
    /// Sends a message on one specific socket. Callers must have checked the remote can take it
    /// (at minimum <see cref="ConnectionInfo.CanSendExtended"/>).
    /// </summary>
    internal static void Send(TcpSk tcp, ExtendedMessageType messageType, byte[] payload, uint correlationId = 0)
    {
        var message = Serialize(new MessageEnvelope
        {
            MessageType = (ushort)messageType,
            CorrelationId = correlationId,
            Payload = payload,
        });

        // before the remote's capabilities arrive, only the baseline is guaranteed
        var remoteMax = tcp.ConnectionInfo.RemoteCapabilities.MaxExtensionSize;
        var chunkSize = Math.Min(DefaultChunkSize, remoteMax > 0 ? remoteMax : ExtendedPackage.BaselineMaxExtensionSize);

        var messageId = Interlocked.Increment(ref lastMessageId);
        var offset = 0;
        do
        {
            var length = Math.Min(chunkSize, message.Length - offset);

            var header = new byte[Package.PACKAGE_SIZE_EX];
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(MessageIdOffset), messageId);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(TotalLengthOffset), message.Length);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(ChunkOffsetOffset), offset);
            var package = new DATA(header) { Type = PackageType.ExtendedMessage };

            ExtendedPackage.Send(tcp, package, message.AsSpan(offset, length).ToArray());

            offset += length;
        }
        while (offset < message.Length);

        Logger.LogDebug($"{nameof(ExtendedMessaging)}: sent {messageType} ({message.Length} bytes) to {tcp.MachineName}.");
    }

    /// <summary>
    /// Called on the socket's receive thread for every <see cref="PackageType.ExtendedMessage"/>
    /// package, whoever it's addressed to - the extension must always be read off the stream or
    /// the following packages will be misread.
    /// </summary>
    internal static void ReceiveChunk(DATA package, TcpSk tcp)
    {
        var info = tcp?.ConnectionInfo;
        if (info == null || info.LocalProtocolVersion < ConnectionNegotiation.ExtendedProtocolVersion)
        {
            // we never said we could parse extended packages on this socket, so we can't skip the extension
            throw new InvalidDataException($"{nameof(ExtendedMessaging)}: unexpected {nameof(PackageType.ExtendedMessage)}.");
        }

        var chunk = ExtendedPackage.ReadExtension(package, tcp, info.MaxAcceptedExtensionSize);

        var bytes = package.Bytes;
        var messageId = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(MessageIdOffset));
        var totalLength = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(TotalLengthOffset));
        var offset = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(ChunkOffsetOffset));

        if (totalLength < 0 || totalLength > MaxMessageSize || offset < 0 || offset > totalLength - chunk.Length)
        {
            Logger.Log($"{nameof(ExtendedMessaging)}: invalid chunk header (offset {offset}, length {chunk.Length}, total {totalLength}), dropping.");
            return;
        }

        if (package.Des != Common.MachineID && package.Des != ID.ALL)
        {
            return;
        }

        var message = info.Reassemble(messageId, totalLength, offset, chunk);
        if (message == null)
        {
            return;
        }

        MessageEnvelope envelope;
        try
        {
            envelope = Deserialize<MessageEnvelope>(message);
        }
        catch (MessagePackSerializationException e)
        {
            Logger.Log($"{nameof(ExtendedMessaging)}: invalid message from {tcp.MachineName}: {e.Message}");
            return;
        }

        Dispatch(tcp, envelope);
    }

    private static void Dispatch(TcpSk tcp, MessageEnvelope envelope)
    {
        switch ((ExtendedMessageType)envelope.MessageType)
        {
            case ExtendedMessageType.ConnectionCapabilities:
                ConnectionNegotiation.ReceiveConnectionCapabilities(tcp, envelope.Payload);
                break;

            case ExtendedMessageType.MouseJumpTunnelData:
                MouseJumpTunnelServer.ReceiveTunnelData(tcp, envelope.Payload);
                break;

            default:
                // a newer peer - skip what we don't understand
                Logger.LogDebug($"{nameof(ExtendedMessaging)}: skipping unknown message type {envelope.MessageType} from {tcp.MachineName}.");
                break;
        }
    }
}
