// Copyright (c) 2026 Vellocet Corporation. All rights reserved.
// SPDX-License-Identifier: LicenseRef-Vellocet-Proprietary

using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Vellocet.Central;

// The only persisted value is the 32-byte desktop token. No filesystem fallback.
internal static unsafe partial class DesktopCredential
{
    private const string Service = "com.vellocetsoftware.central";
    private const string Account = "desktop";
    private const int Size = 32;

    internal static string? Read()
    {
        if (OperatingSystem.IsWindows())
        {
            if (!CredRead(Service, 1, 0, out var entry))
                return Marshal.GetLastPInvokeError() == 1168 ? null : throw Unavailable();
            try { return Encode(entry->Blob, entry->Size); }
            finally { CredFree(entry); }
        }
        if (!OperatingSystem.IsMacOS()) throw Unavailable();
        var status = Find(out var length, out var data, out var item);
        if (status == -25300) return null;
        if (status != 0) throw Unavailable();
        try { return Encode(data, length); }
        finally
        {
            _ = SecKeychainItemFreeContent(0, data);
            CFRelease(item);
        }
    }

    private static string Encode(byte* data, uint length) =>
        length == Size ? Convert.ToHexString(new ReadOnlySpan<byte>(data, Size)) : throw Unavailable();

    internal static void Save(string? token)
    {
        Span<byte> bytes = stackalloc byte[Size];
        if (token != null && (token.Length != Size * 2 ||
            Convert.FromHexString(token, bytes, out _, out _) != System.Buffers.OperationStatus.Done))
            throw new InvalidDataException("Invalid desktop token.");
        try
        {
            fixed (byte* value = bytes)
            {
                if (OperatingSystem.IsWindows())
                {
                    if (token == null)
                    {
                        if (!CredDelete(Service, 1, 0) && Marshal.GetLastPInvokeError() != 1168) throw Unavailable();
                        return;
                    }
                    fixed (char* name = Service, user = Account)
                    {
                        var entry = new Credential { Type = 1, Target = name, User = user, Size = Size, Blob = value, Persist = 2 };
                        if (!CredWrite(&entry, 0)) throw Unavailable();
                    }
                    return;
                }
                if (!OperatingSystem.IsMacOS()) throw Unavailable();
                var status = Find(out _, out var previous, out var item);
                if (status == -25300)
                {
                    if (token != null && SecKeychainAddGenericPassword(0, Service.Length, Service,
                        Account.Length, Account, Size, value, 0) != 0) throw Unavailable();
                    return;
                }
                if (status != 0) throw Unavailable();
                _ = SecKeychainItemFreeContent(0, previous);
                try
                {
                    if ((token == null ? SecKeychainItemDelete(item) :
                        SecKeychainItemModifyAttributesAndData(item, 0, Size, value)) != 0) throw Unavailable();
                }
                finally { CFRelease(item); }
            }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static IOException Unavailable() => new("Could not access the system credential store.");

    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public uint Flags, Type;
        public char* Target, Comment;
        public long LastWritten;
        public uint Size;
        public byte* Blob;
        public uint Persist, AttributeCount;
        public nint Attributes, Alias;
        public char* User;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredRead(string target, uint type, uint flags, out Credential* entry);
    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredWrite(Credential* entry, uint flags);
    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDelete(string target, uint type, uint flags);
    [LibraryImport("advapi32.dll")]
    private static partial void CredFree(Credential* entry);

    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private static int Find(out uint length, out byte* data, out nint item) =>
        SecKeychainFindGenericPassword(0, Service.Length, Service, Account.Length, Account, out length, out data, out item);

    [LibraryImport(Security, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SecKeychainFindGenericPassword(nint chain, int serviceSize, string service,
        int accountSize, string account, out uint length, out byte* data, out nint item);
    [LibraryImport(Security, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SecKeychainAddGenericPassword(nint chain, int serviceSize, string service,
        int accountSize, string account, uint length, byte* data, nint item);
    [LibraryImport(Security)]
    private static partial int SecKeychainItemModifyAttributesAndData(nint item, nint attributes, uint length, byte* data);
    [LibraryImport(Security)]
    private static partial int SecKeychainItemDelete(nint item);
    [LibraryImport(Security)]
    private static partial int SecKeychainItemFreeContent(nint attributes, byte* data);
    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static partial void CFRelease(nint item);
}
