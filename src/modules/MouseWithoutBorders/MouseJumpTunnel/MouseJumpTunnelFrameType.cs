// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

namespace MouseWithoutBorders.Tunnel;

/// <summary>
/// Frame types exchanged over the local named pipe between Mouse Jump (client)
/// and Mouse Without Borders (server).
/// </summary>
/// <remarks>
/// PoC: this file is shared (linked) between the Mouse Without Borders and Mouse Jump projects.
/// </remarks>
internal enum MouseJumpTunnelFrameType : byte
{
    /// <summary>
    /// Data for the *local* Mouse Without Borders instance to process itself (e.g. an LPC
    /// call such as "move the cursor"), or a response from the local instance back to Mouse Jump.
    /// It never leaves the local machine.
    /// Mouse Jump -> MWB body: the opaque payload.
    /// MWB -> Mouse Jump body: the opaque payload.
    /// </summary>
    MouseJumpLocalData = 1,

    /// <summary>
    /// Opaque data that Mouse Without Borders tunnels to (or has received from) Mouse Jump
    /// on a remote machine. MWB doesn't inspect the payload.
    /// Mouse Jump -> MWB body: target machine names + payload (see <see cref="MouseJumpTunnelProtocol.EncodeRemoteDataRequest"/>).
    /// MWB -> Mouse Jump body: source machine name + payload (see <see cref="MouseJumpTunnelProtocol.EncodeRemoteDataNotification"/>).
    /// </summary>
    MouseJumpRemoteData = 2,
}
