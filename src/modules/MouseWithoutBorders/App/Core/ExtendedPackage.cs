// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Threading;

using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

/// <summary>
/// PoC: framing for "extended" packages (protocol version 2) - a 64-byte package followed by a
/// variable-length extension. See doc/specs/mwb-protocol-version.md.
/// </summary>
/// <remarks>
/// * Bytes 60..63 of the 64-byte package hold the extension length (unused by any existing field -
///   MachineName occupies 28..59).
/// * The extension is zero-padded to a multiple of the AES block size, otherwise the final partial
///   block would sit in the sender's CryptoStream until the next write.
/// * Extended packages must only be sent on sockets whose remote advertised ProtocolVersion >= 2 -
///   an older peer would misread the extension as more packages.
/// </remarks>
internal static class ExtendedPackage
{
    internal const int ExtensionLengthOffset = 60;
    internal const int CipherBlockSize = 16;

    /// <summary>
    /// Every receiver that advertises ProtocolVersion >= 2 accepts extensions at least this big,
    /// so ConnectionCapabilities can be sent before MaxExtensionSize is known.
    /// </summary>
    internal const int BaselineMaxExtensionSize = 64 * 1024;

    /// <summary>
    /// Sends <paramref name="data"/> plus <paramref name="extension"/> on one specific socket.
    /// </summary>
    internal static void Send(TcpSk tcp, DATA data, byte[] extension)
    {
        Debug.Assert(data.IsBigPackage, "Extended packages must be 64-byte packages.");

        var bytes = data.Bytes;
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(ExtensionLengthOffset), extension.Length);
        data.Bytes = bytes;

        var padded = new byte[PadToCipherBlock(extension.Length)];
        extension.CopyTo(padded, 0);

        SendOnSocket(tcp, data, padded);
    }

    /// <summary>
    /// Sends a package (and optional raw extension bytes) on one specific socket, rather than to
    /// every socket for a machine like <see cref="Common.SkSend"/> does.
    /// </summary>
    internal static void SendOnSocket(TcpSk tcp, DATA data, byte[] extension = null)
    {
        var sk = Common.Sk;
        if (sk == null)
        {
            return;
        }

        data.Id = Interlocked.Increment(ref Package.PackageID);
        data.Src = ID.NONE; // filled in with the local machine id by TcpSend
        data.Des = (ID)tcp.MachineId;

        // same lock SkSend holds, so nothing else is written between the package and its extension
        lock (sk.TcpSocketsLock)
        {
            _ = sk.TcpSend(tcp, data, extension);
        }
    }

    /// <summary>
    /// Reads the extension that follows <paramref name="data"/> off the socket's stream. Must be called
    /// for every extended package received, whether or not it's wanted, or the stream goes out of step.
    /// Throws if the extension can't be read - the stream can't be recovered, so the socket loop
    /// closes the connection and MWB reconnects.
    /// </summary>
    internal static byte[] ReadExtension(DATA data, TcpSk tcp, int maxLength)
    {
        var length = BinaryPrimitives.ReadInt32LittleEndian(data.Bytes.AsSpan(ExtensionLengthOffset));
        if (length < 0 || length > maxLength)
        {
            throw new InvalidDataException($"{nameof(ExtendedPackage)}: invalid extension length {length} for {data.Type} (max {maxLength}).");
        }

        var padded = new byte[PadToCipherBlock(length)];
        if (tcp?.DecryptedStream is null || tcp.DecryptedStream.ReadEx(padded, 0, padded.Length) != padded.Length)
        {
            throw new IOException($"{nameof(ExtendedPackage)}: failed to read the extension for {data.Type}.");
        }

        return padded.AsSpan(0, length).ToArray();
    }

    private static int PadToCipherBlock(int length)
        => (length + CipherBlockSize - 1) / CipherBlockSize * CipherBlockSize;
}
