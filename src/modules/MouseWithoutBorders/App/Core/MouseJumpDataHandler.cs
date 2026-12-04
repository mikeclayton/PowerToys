// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

namespace MouseWithoutBorders.Core;

/// <summary>
/// PoC: handles <see cref="Tunnel.MouseJumpTunnelFrameType.MouseJumpLocalData"/> frames - requests
/// from the local Mouse Jump process for the local MWB instance to act on (e.g. "switch control to
/// this machine and put the cursor at x, y" when a remote Mouse Jump asks us to jump here).
/// </summary>
internal static class MouseJumpDataHandler
{
    internal static void HandleLocalData(MouseJumpTunnelConnection connection, byte[] payload)
    {
        // Not implemented yet - the local LPC calls (e.g. move cursor) will be decoded and
        // dispatched here. Replies go back via connection.Send(MouseJumpLocalData, ...).
        Logger.LogDebug($"{nameof(MouseJumpDataHandler)}: received {payload.Length} bytes of local data (not handled yet).");
    }
}
