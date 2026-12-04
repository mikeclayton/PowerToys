// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

namespace MouseWithoutBorders.Core;

/// <summary>
/// PoC: the message types carried in a <see cref="MessageEnvelope"/> (protocol version 2).
/// </summary>
/// <remarks>
/// Only messages MWB itself acts on belong here. Never reuse or renumber a value; receivers skip
/// types they don't know.
/// </remarks>
internal enum ExtendedMessageType : ushort
{
    /// <summary>
    /// Payload is a MessagePack-serialized <see cref="Core.ConnectionCapabilities"/>.
    /// </summary>
    ConnectionCapabilities = 1,

    /// <summary>
    /// Payload is opaque Mouse Jump data - MWB never looks inside it, just hands it to the local
    /// Mouse Jump process. Mouse Jump owns that protocol (and its versioning) end to end.
    /// </summary>
    MouseJumpTunnelData = 2,
}
