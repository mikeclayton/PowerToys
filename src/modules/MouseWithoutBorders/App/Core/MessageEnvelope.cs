// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using MessagePack;

namespace MouseWithoutBorders.Core;

/// <summary>
/// PoC: the outer MessagePack object for every protocol version 2 message.
/// </summary>
/// <remarks>
/// The payload stays as raw bytes so a receiver can look at <see cref="MessageType"/> first and
/// skip types it doesn't know, rather than failing to deserialize them. Never reuse or renumber
/// a key; new keys must be optional.
/// </remarks>
[MessagePackObject]
public sealed class MessageEnvelope
{
    /// <summary>
    /// Gets or sets the <see cref="ExtendedMessageType"/> of <see cref="Payload"/>.
    /// </summary>
    [Key(0)]
    public ushort MessageType { get; set; }

    /// <summary>
    /// Gets or sets an id that pairs a response with its request (0 = not a request / response).
    /// </summary>
    [Key(1)]
    public uint CorrelationId { get; set; }

    [Key(2)]
    public byte[] Payload { get; set; } = System.Array.Empty<byte>();
}
