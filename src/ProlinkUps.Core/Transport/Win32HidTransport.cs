using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using ProlinkUps.Core.Models;

namespace ProlinkUps.Core.Transport;

/// <summary>
/// Native Win32 USB HID transport for Voltronic / INNO TECH (VID_0665 PID_5161) UPS bridges.
/// Uses overlapped WriteFile/ReadFile with pinned buffers and unmanaged NativeOverlapped
/// for 9-byte interrupt reports (0x00 report ID + 8 payload bytes).
/// </summary>
public sealed class Win32HidTransport : IUpsTransport
{
    private const int MaxPacketLogEntries = 200;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private readonly object _logLock = new();
    private readonly Queue<PacketLogEntry> _packetLog = new();

    private SafeFileHandle? _handle;
    private HidDeviceInfo? _device;
    private volatile bool _disposed;

    public bool IsConnected => !_disposed && _handle is { IsInvalid: false, IsClosed: false };
    public HidDeviceInfo? ConnectedDevice => _device;

    public IReadOnlyList<PacketLogEntry> RecentPackets
    {
        get
        {
            lock (_logLock)
            {
                return _packetLog.ToArray();
            }
        }
    }

    public event Action<PacketLogEntry>? PacketLogged;

    public IReadOnlyList<HidDeviceInfo> EnumerateMatchingDevices(int vendorId, int productId)
    {
        var results = new List<HidDeviceInfo>();
        HidD_GetHidGuid(out var hidGuid);

        var deviceInfoSet = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (deviceInfoSet == IntPtr.Zero || deviceInfoSet == new IntPtr(-1))
            return results;

        try
        {
            var interfaceData = new SP_DEVICE_INTERFACE_DATA
            {
                cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>()
            };

            for (uint index = 0; SetupDiEnumDeviceInterfaces(deviceInfoSet, IntPtr.Zero, ref hidGuid, index, ref interfaceData); index++)
            {
                SetupDiGetDeviceInterfaceDetail(deviceInfoSet, ref interfaceData, IntPtr.Zero, 0, out var requiredSize, IntPtr.Zero);
                if (requiredSize == 0)
                    continue;

                var detailBuffer = Marshal.AllocHGlobal((int)requiredSize);
                try
                {
                    Marshal.WriteInt32(detailBuffer, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(deviceInfoSet, ref interfaceData, detailBuffer, requiredSize, out _, IntPtr.Zero))
                        continue;

                    var devicePath = Marshal.PtrToStringUni(IntPtr.Add(detailBuffer, 4));
                    if (string.IsNullOrEmpty(devicePath))
                        continue;

                    using var queryHandle = CreateFile(
                        devicePath,
                        0,
                        FILE_SHARE_READ | FILE_SHARE_WRITE,
                        IntPtr.Zero,
                        OPEN_EXISTING,
                        0,
                        IntPtr.Zero);

                    if (queryHandle.IsInvalid)
                        continue;

                    var attrs = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                    if (!HidD_GetAttributes(queryHandle, ref attrs))
                        continue;

                    if (attrs.VendorID != vendorId || attrs.ProductID != productId)
                        continue;

                    var mfgSb = new StringBuilder(256);
                    var prodSb = new StringBuilder(256);
                    HidD_GetManufacturerString(queryHandle, mfgSb, mfgSb.Capacity * 2);
                    HidD_GetProductString(queryHandle, prodSb, prodSb.Capacity * 2);

                    ushort usagePage = 0, usage = 0, inLen = 9, outLen = 9, featLen = 0;
                    if (HidD_GetPreparsedData(queryHandle, out var preparsed))
                    {
                        try
                        {
                            if (HidP_GetCaps(preparsed, out var caps) >= 0)
                            {
                                usagePage = caps.UsagePage;
                                usage = caps.Usage;
                                inLen = caps.InputReportByteLength;
                                outLen = caps.OutputReportByteLength;
                                featLen = caps.FeatureReportByteLength;
                            }
                        }
                        finally
                        {
                            HidD_FreePreparsedData(preparsed);
                        }
                    }

                    results.Add(new HidDeviceInfo(
                        devicePath,
                        attrs.VendorID,
                        attrs.ProductID,
                        attrs.VersionNumber,
                        mfgSb.ToString().Trim(),
                        prodSb.ToString().Trim(),
                        usagePage,
                        usage,
                        inLen,
                        outLen,
                        featLen));
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuffer);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(deviceInfoSet);
        }

        return results
            .OrderByDescending(d => d.UsagePage == 0xFF00)
            .ThenByDescending(d => d.InputReportLength == 9 && d.OutputReportLength == 9)
            .ToList();
    }

    public async Task<bool> ConnectAsync(int vendorId, int productId, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed)
                return false;

            DisconnectInternal();

            var devices = EnumerateMatchingDevices(vendorId, productId);
            if (devices.Count == 0)
                return false;

            foreach (var dev in devices)
            {
                var handle = CreateFile(
                    dev.DevicePath,
                    GENERIC_READ | GENERIC_WRITE,
                    FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    FILE_FLAG_OVERLAPPED,
                    IntPtr.Zero);

                if (handle.IsInvalid)
                {
                    var err = Marshal.GetLastWin32Error();
                    LogPacket("SYS", "CONNECT", dev.DevicePath, string.Empty, false, $"CreateFile error {err}: {new Win32Exception(err).Message}");
                    handle.Dispose();
                    continue;
                }

                _handle = handle;
                _device = dev;
                HidD_FlushQueue(_handle);
                LogPacket("SYS", "CONNECT", $"{dev.Manufacturer} {dev.Product} (VID_{dev.VendorId:X4}&PID_{dev.ProductId:X4})", string.Empty, true);
                return true;
            }

            return false;
        }
        finally
        {
            SafeReleaseIoLock();
        }
    }

    public void Disconnect()
    {
        if (_disposed)
            return;

        // Cancel any in-flight overlapped I/O so acquiring _ioLock succeeds promptly
        CancelPendingIo();

        var acquired = false;
        try
        {
            acquired = _ioLock.Wait(2000);
            if (acquired)
                DisconnectInternal();
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            if (acquired)
                SafeReleaseIoLock();
        }
    }

    private void CancelPendingIo()
    {
        var handle = _handle;
        if (handle is { IsInvalid: false, IsClosed: false })
        {
            try
            {
                CancelIoEx(handle, IntPtr.Zero);
            }
            catch
            {
            }
        }
    }

    private void DisconnectInternal()
    {
        if (_handle != null)
        {
            _handle.Dispose();
            _handle = null;
        }
        _device = null;
    }

    private void SafeReleaseIoLock()
    {
        try
        {
            _ioLock.Release();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public async Task<string> SendCommandAsync(
        string command,
        bool expectResponse = true,
        int timeoutMs = 1500,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrEmpty(command))
            throw new ArgumentException("Command cannot be empty.", nameof(command));

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!IsConnected || _handle == null || _device == null)
                throw new IOException("UPS HID device is not connected.");

            HidD_FlushQueue(_handle);

            var cleanCommand = command.TrimEnd('\r', '\n');
            var payload = Encoding.ASCII.GetBytes(cleanCommand + "\r");
            var outLen = Math.Max(2, (int)_device.OutputReportLength);
            var chunkSize = outLen - 1;

            var txHexParts = new List<string>();
            for (var offset = 0; offset < payload.Length; offset += chunkSize)
            {
                var report = new byte[outLen];
                report[0] = 0x00; // Default HID Report ID
                var count = Math.Min(chunkSize, payload.Length - offset);
                Array.Copy(payload, offset, report, 1, count);

                txHexParts.Add(BitConverter.ToString(report).Replace("-", " "));
                WriteOverlapped(_handle, report, 800, ct);

                if (offset + chunkSize < payload.Length)
                    await Task.Delay(20, ct).ConfigureAwait(false);
            }

            LogPacket("TX", cleanCommand, cleanCommand + "\\r", string.Join(" | ", txHexParts), true);

            if (!expectResponse)
                return string.Empty;

            var inLen = Math.Max(2, (int)_device.InputReportLength);
            var deadline = Environment.TickCount64 + Math.Max(250, timeoutMs);
            var asciiBuilder = new StringBuilder();
            var rxHexParts = new List<string>();

            while (Environment.TickCount64 < deadline)
            {
                ct.ThrowIfCancellationRequested();
                var remaining = (int)Math.Max(50, Math.Min(400, deadline - Environment.TickCount64));

                var readBuf = new byte[inLen];
                var bytesRead = ReadOverlapped(_handle, readBuf, remaining, ct);
                if (bytesRead <= 0)
                    continue;

                rxHexParts.Add(BitConverter.ToString(readBuf, 0, bytesRead).Replace("-", " "));

                var reachedCr = false;
                for (var i = 1; i < bytesRead; i++)
                {
                    var b = readBuf[i];
                    if (b == 0x00)
                        continue;

                    if (b == 0x0D) // '\r'
                    {
                        reachedCr = true;
                        break;
                    }

                    if (b >= 0x20 && b <= 0x7E)
                        asciiBuilder.Append((char)b);
                }

                if (reachedCr)
                    break;
            }

            var response = asciiBuilder.ToString().Trim();
            LogPacket(
                "RX",
                cleanCommand,
                string.IsNullOrEmpty(response) ? "<timeout/empty>" : response,
                string.Join(" | ", rxHexParts),
                !string.IsNullOrEmpty(response));

            return response;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException)
        {
            LogPacket("ERR", command, ex.Message, string.Empty, false, ex.Message);
            DisconnectInternal();
            throw;
        }
        finally
        {
            SafeReleaseIoLock();
        }
    }

    private static void WriteOverlapped(SafeFileHandle handle, byte[] buffer, int timeoutMs, CancellationToken ct)
    {
        using var waitEvent = new ManualResetEvent(false);
        var pinnedBuf = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        var overlappedPtr = AllocOverlapped(waitEvent.SafeWaitHandle.DangerousGetHandle());
        try
        {
            var ok = WriteFile(handle, pinnedBuf.AddrOfPinnedObject(), (uint)buffer.Length, out _, overlappedPtr);
            if (ok)
                return;

            var err = Marshal.GetLastWin32Error();
            if (err != ERROR_IO_PENDING)
                ThrowHidIoException("WriteFile", err);

            var signaled = WaitHandle.WaitAny(new[] { waitEvent, ct.WaitHandle }, timeoutMs);
            if (signaled == WaitHandle.WaitTimeout)
            {
                CancelIoEx(handle, overlappedPtr);
                // Always wait for kernel I/O completion before unpinning buffer and freeing NativeOverlapped
                GetOverlappedResult(handle, overlappedPtr, out _, true);
                throw new TimeoutException("HID WriteFile timed out.");
            }
            if (signaled == 1)
            {
                CancelIoEx(handle, overlappedPtr);
                GetOverlappedResult(handle, overlappedPtr, out _, true);
                ct.ThrowIfCancellationRequested();
            }

            if (!GetOverlappedResult(handle, overlappedPtr, out _, false))
                ThrowHidIoException("WriteFile GetOverlappedResult", Marshal.GetLastWin32Error());
        }
        finally
        {
            Marshal.FreeHGlobal(overlappedPtr);
            pinnedBuf.Free();
        }
    }

    private static int ReadOverlapped(SafeFileHandle handle, byte[] buffer, int timeoutMs, CancellationToken ct)
    {
        using var waitEvent = new ManualResetEvent(false);
        var pinnedBuf = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        var overlappedPtr = AllocOverlapped(waitEvent.SafeWaitHandle.DangerousGetHandle());
        try
        {
            var ok = ReadFile(handle, pinnedBuf.AddrOfPinnedObject(), (uint)buffer.Length, out var bytesRead, overlappedPtr);
            if (ok)
                return (int)bytesRead;

            var err = Marshal.GetLastWin32Error();
            if (err != ERROR_IO_PENDING)
                ThrowHidIoException("ReadFile", err);

            var signaled = WaitHandle.WaitAny(new[] { waitEvent, ct.WaitHandle }, timeoutMs);
            if (signaled == WaitHandle.WaitTimeout)
            {
                CancelIoEx(handle, overlappedPtr);
                GetOverlappedResult(handle, overlappedPtr, out _, true);
                return 0;
            }
            if (signaled == 1)
            {
                CancelIoEx(handle, overlappedPtr);
                GetOverlappedResult(handle, overlappedPtr, out _, true);
                ct.ThrowIfCancellationRequested();
            }

            if (!GetOverlappedResult(handle, overlappedPtr, out bytesRead, false))
            {
                var ovErr = Marshal.GetLastWin32Error();
                if (ovErr == ERROR_OPERATION_ABORTED)
                    return 0;
                ThrowHidIoException("ReadFile GetOverlappedResult", ovErr);
            }

            return (int)bytesRead;
        }
        finally
        {
            Marshal.FreeHGlobal(overlappedPtr);
            pinnedBuf.Free();
        }
    }

    private static IntPtr AllocOverlapped(IntPtr eventHandle)
    {
        var size = Marshal.SizeOf<NativeOverlapped>();
        var ptr = Marshal.AllocHGlobal(size);
        var ov = new NativeOverlapped { EventHandle = eventHandle };
        Marshal.StructureToPtr(ov, ptr, fDeleteOld: false);
        return ptr;
    }

    private static void ThrowHidIoException(string op, int win32Error)
    {
        var msg = new Win32Exception(win32Error).Message;
        throw new IOException($"{op} failed (Win32 error {win32Error}: {msg}).");
    }

    private void LogPacket(string direction, string context, string ascii, string hex, bool success, string? error = null)
    {
        var entry = new PacketLogEntry(DateTimeOffset.UtcNow, direction, context, ascii, hex, success, error);
        lock (_logLock)
        {
            _packetLog.Enqueue(entry);
            while (_packetLog.Count > MaxPacketLogEntries)
                _packetLog.Dequeue();
        }
        PacketLogged?.Invoke(entry);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        CancelPendingIo();

        var acquired = false;
        try
        {
            acquired = _ioLock.Wait(2000);
            DisconnectInternal();
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            if (acquired)
            {
                SafeReleaseIoLock();
                _ioLock.Dispose();
            }
        }
    }

    #region Win32 P/Invoke

    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_OVERLAPPED = 0x40000000;
    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
    private const int ERROR_IO_PENDING = 997;
    private const int ERROR_OPERATION_ABORTED = 995;

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [DllImport("hid.dll")]
    private static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll")]
    private static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll")]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll")]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [DllImport("hid.dll")]
    private static extern bool HidD_FlushQueue(SafeFileHandle hidDeviceObject);

    [DllImport("hid.dll", CharSet = CharSet.Unicode)]
    private static extern bool HidD_GetManufacturerString(SafeFileHandle hidDeviceObject, StringBuilder buffer, int bufferLength);

    [DllImport("hid.dll", CharSet = CharSet.Unicode)]
    private static extern bool HidD_GetProductString(SafeFileHandle hidDeviceObject, StringBuilder buffer, int bufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(
        SafeFileHandle hFile,
        IntPtr lpBuffer,
        uint nNumberOfBytesToWrite,
        out uint lpNumberOfBytesWritten,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(
        SafeFileHandle hFile,
        IntPtr lpBuffer,
        uint nNumberOfBytesToRead,
        out uint lpNumberOfBytesRead,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetOverlappedResult(
        SafeFileHandle hFile,
        IntPtr lpOverlapped,
        out uint lpNumberOfBytesTransferred,
        bool bWait);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(SafeFileHandle hFile, IntPtr lpOverlapped);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize, out uint requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    #endregion
}
