using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace VioletToolBox.Core.Firehose
{
    /// <summary>
    /// libusb-1.0 backed <see cref="IUsbTransport"/>. The native library is resolved by
    /// platform at runtime (Windows <c>libusb-1.0.dll</c>, macOS <c>libusb-1.0.dylib</c>,
    /// Linux <c>libusb-1.0.so.0</c>); a missing runtime library surfaces a clear Chinese
    /// error instead of a raw <see cref="DllNotFoundException"/>.
    /// </summary>
    public sealed class LibUsbTransport : IUsbTransport
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct LibUsbDeviceDescriptor
        {
            public byte bLength;
            public byte bDescriptorType;
            public ushort bcdUSB;
            public byte bDeviceClass;
            public byte bDeviceSubClass;
            public byte bDeviceProtocol;
            public byte bMaxPacketSize0;
            public ushort idVendor;
            public ushort idProduct;
            public ushort bcdDevice;
            public byte iManufacturer;
            public byte iProduct;
            public byte iSerialNumber;
            public byte bNumConfigurations;
        }

        private delegate int InitDelegate(out IntPtr ctx);
        private delegate void ExitDelegate(IntPtr ctx);
        private delegate nint GetDeviceListDelegate(IntPtr ctx, out IntPtr list);
        private delegate void FreeDeviceListDelegate(IntPtr list, int unrefDevices);
        private delegate int GetDeviceDescriptorDelegate(IntPtr device, out LibUsbDeviceDescriptor descriptor);
        private delegate int OpenDelegate(IntPtr device, out IntPtr handle);
        private delegate void CloseDelegate(IntPtr handle);
        private delegate int ClaimInterfaceDelegate(IntPtr handle, int interfaceNumber);
        private delegate int BulkTransferDelegate(IntPtr handle, byte endpoint, byte[] data, int length,
            out int transferred, int timeout);
        private delegate int ControlTransferDelegate(IntPtr handle, byte requestType, byte request,
            ushort value, ushort index, byte[]? data, ushort length, int timeout);
        private delegate int GetStringDescriptorDelegate(IntPtr handle, byte descriptorIndex, byte[] data, int length);

        private readonly IntPtr _library;
        private readonly InitDelegate _init;
        private readonly ExitDelegate _exit;
        private readonly GetDeviceListDelegate _getDeviceList;
        private readonly FreeDeviceListDelegate _freeDeviceList;
        private readonly GetDeviceDescriptorDelegate _getDeviceDescriptor;
        private readonly OpenDelegate _open;
        private readonly CloseDelegate _close;
        private readonly ClaimInterfaceDelegate _claimInterface;
        private readonly BulkTransferDelegate _bulkTransfer;
        private readonly ControlTransferDelegate _controlTransfer;
        private readonly GetStringDescriptorDelegate _getStringDescriptor;

        private IntPtr _ctx;
        private IntPtr _deviceList;
        private IntPtr _handle;
        private bool _disposed;

        public bool IsOpen => _handle != IntPtr.Zero;

        public LibUsbTransport()
        {
            var candidates = CandidateLibraryPaths();
            Exception? lastError = null;
            foreach (var candidate in candidates)
            {
                try
                {
                    _library = NativeLibrary.Load(candidate);
                    break;
                }
                catch (Exception ex) when (ex is DllNotFoundException or InvalidOperationException or BadImageFormatException)
                {
                    lastError = ex;
                }
            }

            if (_library == IntPtr.Zero)
            {
                // macOS does not ship libusb, so a distributed bundle has to carry its own copy.
                var searched = string.Join("、", candidates);
                var message = $"未加载到 libusb-1.0 运行库（已查找 {searched}），请安装 libusb 或随包提供该运行库";
                throw lastError is null
                    ? new EdlTransportException(message)
                    : new EdlTransportException(message, lastError);
            }

            _init = GetExport<InitDelegate>("libusb_init");
            _exit = GetExport<ExitDelegate>("libusb_exit");
            _getDeviceList = GetExport<GetDeviceListDelegate>("libusb_get_device_list");
            _freeDeviceList = GetExport<FreeDeviceListDelegate>("libusb_free_device_list");
            _getDeviceDescriptor = GetExport<GetDeviceDescriptorDelegate>("libusb_get_device_descriptor");
            _open = GetExport<OpenDelegate>("libusb_open");
            _close = GetExport<CloseDelegate>("libusb_close");
            _claimInterface = GetExport<ClaimInterfaceDelegate>("libusb_claim_interface");
            _bulkTransfer = GetExport<BulkTransferDelegate>("libusb_bulk_transfer");
            _controlTransfer = GetExport<ControlTransferDelegate>("libusb_control_transfer");
            _getStringDescriptor = GetExport<GetStringDescriptorDelegate>("libusb_get_string_descriptor_ascii");
        }

        /// <summary>
        /// Library paths in probe order: the copy shipped next to the executable first, the
        /// macOS bundle framework directory second, then the bare name the OS resolver owns.
        /// macOS has no system libusb, so the bundled copy is the expected case there.
        /// </summary>
        private static List<string> CandidateLibraryPaths()
        {
            var root = AppContext.BaseDirectory;
            var candidates = new List<string>(4);

            if (OperatingSystem.IsMacOS())
            {
                candidates.Add(Path.Combine(root, "libusb-1.0.dylib"));
                candidates.Add(Path.GetFullPath(Path.Combine(root, "..", "Frameworks", "libusb-1.0.dylib")));
            }
            else if (OperatingSystem.IsLinux())
            {
                candidates.Add(Path.Combine(root, "libusb-1.0.so.0"));
            }
            else if (OperatingSystem.IsWindows())
            {
                candidates.Add(Path.Combine(root, "libusb-1.0.dll"));
            }

            candidates.Add(OperatingSystem.IsWindows() ? "libusb-1.0.dll"
                : OperatingSystem.IsMacOS() ? "libusb-1.0.dylib"
                : "libusb-1.0.so.0");
            return candidates;
        }

        private T GetExport<T>(string symbol) where T : Delegate
        {
            IntPtr address;
            try
            {
                address = NativeLibrary.GetExport(_library, symbol);
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException or InvalidOperationException)
            {
                throw new EdlTransportException($"libusb 导出函数缺失：{symbol}，请检查 libusb 安装版本", ex);
            }
            return Marshal.GetDelegateForFunctionPointer<T>(address);
        }

        /// <summary>
        /// Counts devices matching the vendor/product pair without opening them. Used by
        /// platforms that enumerate EDL ports through libusb instead of a Windows COM scan.
        /// </summary>
        public static int CountDevices(ushort vendorId, ushort productId)
        {
            using var probe = new LibUsbTransport();
            var initResult = probe._init(out var ctx);
            if (initResult < 0)
                throw new EdlTransportException($"libusb 初始化失败（错误码 {initResult}）");

            try
            {
                var count = probe._getDeviceList(ctx, out var list);
                if (count < 0)
                    throw new EdlTransportException("枚举 USB 设备失败，无法读取设备列表");

                try
                {
                    var matched = 0;
                    for (var i = 0; i < (int)count; i++)
                    {
                        var device = Marshal.ReadIntPtr(list, i * IntPtr.Size);
                        if (probe._getDeviceDescriptor(device, out var descriptor) != 0) continue;
                        if (descriptor.idVendor == vendorId && descriptor.idProduct == productId)
                            matched++;
                    }
                    return matched;
                }
                finally
                {
                    if (list != IntPtr.Zero) probe._freeDeviceList(list, 1);
                }
            }
            finally
            {
                probe._exit(ctx);
            }
        }

        public void Open(ushort vendorId, ushort productId, string? serial, int timeoutMs)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var initResult = _init(out _ctx);
            if (initResult < 0)
            {
                _ctx = IntPtr.Zero;
                throw new EdlTransportException($"libusb 初始化失败（错误码 {initResult}）");
            }

            IntPtr list = IntPtr.Zero;
            try
            {
                nint listCount = _getDeviceList(_ctx, out list);
                if (listCount < 0)
                    throw new EdlTransportException("枚举 USB 设备失败，无法读取设备列表");

                IntPtr matchedDevice = IntPtr.Zero;
                byte serialIndex = 0;
                for (var i = 0; i < (int)listCount; i++)
                {
                    var device = Marshal.ReadIntPtr(list, i * IntPtr.Size);
                    if (_getDeviceDescriptor(device, out var descriptor) != 0) continue;
                    if (descriptor.idVendor != vendorId || descriptor.idProduct != productId) continue;
                    matchedDevice = device;
                    serialIndex = descriptor.iSerialNumber;
                    break;
                }

                if (matchedDevice == IntPtr.Zero)
                    throw new EdlTransportException($"未找到 {vendorId:X4}:{productId:X4} 的 EDL 设备，请确认设备已进入 9008 模式并重新连接");

                var openResult = _open(matchedDevice, out _handle);
                if (openResult < 0)
                {
                    _handle = IntPtr.Zero;
                    throw new EdlTransportException($"打开 EDL 设备失败（错误码 {openResult}），可能缺少设备访问权限");
                }

                if (!string.IsNullOrWhiteSpace(serial))
                {
                    var actualSerial = ReadSerial(serialIndex);
                    if (!string.Equals(actualSerial, serial.Trim(), StringComparison.OrdinalIgnoreCase))
                        throw new EdlTransportException($"序列号不匹配：请求 {serial.Trim()}，设备 {actualSerial ?? "无序列号"}");
                }

                var claimResult = _claimInterface(_handle, 0);
                if (claimResult < 0)
                    throw new EdlTransportException($"占用设备接口失败（错误码 {claimResult}），请关闭其它占用该设备的程序后重试");
            }
            catch
            {
                Close();
                if (list != IntPtr.Zero)
                {
                    _freeDeviceList(list, 1);
                    list = IntPtr.Zero;
                }
                if (_ctx != IntPtr.Zero)
                {
                    _exit(_ctx);
                    _ctx = IntPtr.Zero;
                }
                throw;
            }
            finally
            {
                if (list != IntPtr.Zero) _freeDeviceList(list, 1);
            }
        }

        private string? ReadSerial(byte descriptorIndex)
        {
            if (descriptorIndex == 0) return null;
            var buffer = new byte[256];
            var len = _getStringDescriptor(_handle, descriptorIndex, buffer, buffer.Length);
            if (len <= 0) return null;
            return System.Text.Encoding.ASCII.GetString(buffer, 0, len).Trim();
        }

        public int ControlTransfer(byte requestType, byte request, ushort value, ushort index,
            byte[]? buffer, ushort length, int timeoutMs)
        {
            RequireOpen();
            var transferred = _controlTransfer(_handle, requestType, request, value, index, buffer, length, timeoutMs);
            if (transferred < 0)
                throw new EdlTransportException($"USB 控制传输失败（错误码 {transferred}）");
            return transferred;
        }

        public int BulkWrite(byte endpoint, byte[] buffer, int length, int timeoutMs)
        {
            RequireOpen();
            ArgumentNullException.ThrowIfNull(buffer);
            if (length < 0 || length > buffer.Length)
                throw new ArgumentOutOfRangeException(nameof(length));

            if (length == 0)
            {
                // A zero-length bulk transfer is the ZLP itself, not a no-op.
                var zlpResult = _bulkTransfer(_handle, endpoint, Array.Empty<byte>(), 0, out _, timeoutMs);
                if (zlpResult < 0)
                    throw new EdlTransportException($"USB 批量写入失败（错误码 {zlpResult}）");
                return 0;
            }

            var total = 0;
            while (total < length)
            {
                byte[] slice;
                if (total == 0)
                {
                    slice = buffer;
                }
                else
                {
                    slice = new byte[length - total];
                    Buffer.BlockCopy(buffer, total, slice, 0, slice.Length);
                }

                var result = _bulkTransfer(_handle, endpoint, slice, length - total, out var transferred, timeoutMs);
                if (result < 0)
                    throw new EdlTransportException($"USB 批量写入失败（错误码 {result}）");
                if (transferred <= 0)
                    throw new EdlTransportException("USB 批量写入未完成");
                total += transferred;
            }
            return total;
        }

        public int BulkRead(byte endpoint, byte[] buffer, int length, int timeoutMs)
        {
            RequireOpen();
            var result = _bulkTransfer(_handle, endpoint, buffer, length, out var transferred, timeoutMs);
            if (result == -7)
                throw new EdlTransportException("USB 批量读取超时（错误码 -7）");
            if (result < 0)
                throw new EdlTransportException($"USB 批量读取失败（错误码 {result}）");
            return transferred;
        }

        private void RequireOpen()
        {
            if (_handle == IntPtr.Zero)
                throw new EdlTransportException("USB 设备尚未打开");
        }

        public void Close()
        {
            if (_handle != IntPtr.Zero)
            {
                _close(_handle);
                _handle = IntPtr.Zero;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Close();
            if (_deviceList != IntPtr.Zero)
            {
                _freeDeviceList(_deviceList, 1);
                _deviceList = IntPtr.Zero;
            }
            if (_ctx != IntPtr.Zero)
            {
                _exit(_ctx);
                _ctx = IntPtr.Zero;
            }
            NativeLibrary.Free(_library);
        }
    }
}
