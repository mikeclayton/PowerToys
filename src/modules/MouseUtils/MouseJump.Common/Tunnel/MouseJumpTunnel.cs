// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System.Text;

using ManagedCommon;

namespace MouseJump.Common.Tunnel;

/// <summary>
/// PoC: Mouse Jump's end of the remote-jump tunnel, plus a throwaway ping / pong message
/// that proves a payload serialized here can be decoded by Mouse Jump on another machine.
/// </summary>
/// <remarks>
/// Payload format (opaque to MWB): [byte message type][message body].
/// Real messages (get screen topology, capture screenshot, move cursor) will be added here.
/// </remarks>
public static class MouseJumpTunnel
{
    public static MouseJumpTunnelClient Client { get; } = new();

    public static void Start(CancellationToken cancellationToken)
    {
        Client.RemoteDataReceived += OnRemoteDataReceived;
        Client.LocalDataReceived += payload =>
            Logger.LogInfo($"{nameof(MouseJumpTunnel)}: received {payload.Length} bytes of local data from MWB.");
        Client.Start(cancellationToken);
    }

    /// <summary>
    /// Sends a ping to Mouse Jump on every machine in the MWB matrix; each one replies with a pong.
    /// </summary>
    public static void BroadcastPing()
    {
        Client.SendRemoteData(Array.Empty<string>(), Encode(MessageType.Ping, $"ping from {Environment.MachineName} at {DateTime.Now:O}"));
    }

    private static void OnRemoteDataReceived(string sourceMachine, byte[] payload)
    {
        var (messageType, text) = Decode(payload);
        Logger.LogInfo($"{nameof(MouseJumpTunnel)}: received {messageType} from '{sourceMachine}': {text}");

        switch (messageType)
        {
            case MessageType.Ping:
                Client.SendRemoteData(new[] { sourceMachine }, Encode(MessageType.Pong, $"pong from {Environment.MachineName} in reply to '{text}'"));
                break;
        }
    }

    private static byte[] Encode(MessageType messageType, string text)
    {
        return [(byte)messageType, .. Encoding.UTF8.GetBytes(text)];
    }

    private static (MessageType MessageType, string Text) Decode(byte[] payload)
    {
        return payload.Length == 0
            ? (MessageType.Unknown, string.Empty)
            : ((MessageType)payload[0], Encoding.UTF8.GetString(payload, 1, payload.Length - 1));
    }

    private enum MessageType : byte
    {
        Unknown = 0,
        Ping = 1,
        Pong = 2,
    }
}
