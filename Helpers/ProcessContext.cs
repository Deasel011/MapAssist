using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MapAssist.Helpers
{
    public class ProcessContext : IDisposable
    {
        public int OpenContextCount = 1;
        private static readonly NLog.Logger _log = NLog.LogManager.GetCurrentClassLogger();
        private Process _process;
        private IntPtr _handle;
        private IntPtr _baseAddr;
        private int _moduleSize;
        private bool _disposedValue;

        public ProcessContext(Process process)
        {
            _process = process;
            _handle = WindowsExternal.OpenProcess((uint)WindowsExternal.ProcessAccessFlags.VirtualMemoryRead, false, _process.Id);
            _baseAddr = _process.MainModule.BaseAddress;
            _moduleSize = _process.MainModule.ModuleMemorySize;
        }

        public IntPtr Handle { get => _handle; }
        public IntPtr BaseAddr { get => _baseAddr; }
        public int ModuleSize { get => _moduleSize; }
        public int ProcessId { get => _process.Id; }

        public byte[] ReadModuleMemory()
        {
            const int chunkSize = 0x100000;
            const int pageSize = 0x1000;
            var result = new byte[_moduleSize];

            if (WindowsExternal.ReadProcessMemory(_handle, _baseAddr, result, _moduleSize, out _))
            {
                return result;
            }

            var chunkBuf = new byte[chunkSize];
            var pageBuf = new byte[pageSize];
            for (var offset = 0; offset < _moduleSize; offset += chunkSize)
            {
                var len = Math.Min(chunkSize, _moduleSize - offset);
                if (WindowsExternal.ReadProcessMemory(_handle, IntPtr.Add(_baseAddr, offset), chunkBuf, len, out _))
                {
                    Buffer.BlockCopy(chunkBuf, 0, result, offset, len);
                    continue;
                }

                for (var pageOff = offset; pageOff < offset + len; pageOff += pageSize)
                {
                    var pageLen = Math.Min(pageSize, _moduleSize - pageOff);
                    if (WindowsExternal.ReadProcessMemory(_handle, IntPtr.Add(_baseAddr, pageOff), pageBuf, pageLen, out _))
                    {
                        Buffer.BlockCopy(pageBuf, 0, result, pageOff, pageLen);
                    }
                }
            }

            return result;
        }

        private bool TryResolveModuleRva(int rva, Pattern pattern, out IntPtr address)
        {
            if (rva <= 0 || rva >= _moduleSize)
            {
                _log.Info($"Pattern resolved out-of-range RVA 0x{rva:X} for {pattern}");
                address = IntPtr.Zero;
                return false;
            }

            address = IntPtr.Add(_baseAddr, rva);
            return true;
        }

        private static bool TryReadInt32FromBuffer(byte[] buffer, int index, out int value)
        {
            if (buffer == null || index < 0 || index + sizeof(int) > buffer.Length)
            {
                value = 0;
                return false;
            }

            value = BitConverter.ToInt32(buffer, index);
            return true;
        }

        public IntPtr GetUnitHashtableOffset(byte[] buffer)
        {
            var pattern = new Pattern("48 03 C7 49 8B 8C C6");
            var idx = FindPatternIndex(buffer, pattern);
            if (idx < 0 || !TryReadInt32FromBuffer(buffer, idx + 7, out var offsetAddressToInt))
            {
                _log.Info($"Failed to find pattern {pattern}");
                return IntPtr.Zero;
            }

            return TryResolveModuleRva(offsetAddressToInt, pattern, out var addr) ? addr : IntPtr.Zero;
        }

        public IntPtr GetExpansionOffset(byte[] buffer)
        {
            var pattern = new Pattern("48 8B 05 ? ? ? ? 48 8B D9 F3 0F 10 50");
            var idx = FindPatternIndex(buffer, pattern);
            if (idx < 0 || !TryReadInt32FromBuffer(buffer, idx + 3, out var offsetAddressToInt))
            {
                _log.Info($"Failed to find pattern {pattern}");
                return IntPtr.Zero;
            }

            return TryResolveModuleRva(idx + 7 + offsetAddressToInt, pattern, out var addr) ? addr : IntPtr.Zero;
        }

        public IntPtr GetGameNameOffset(byte[] buffer)
        {
            var pattern = new Pattern("44 88 25 ? ? ? ? 66 44 89 25 ? ? ? ?");
            var idx = FindPatternIndex(buffer, pattern);
            if (idx < 0 || !TryReadInt32FromBuffer(buffer, idx + 3, out var offsetAddressToInt))
            {
                _log.Info($"Failed to find pattern {pattern}");
                return IntPtr.Zero;
            }

            return TryResolveModuleRva(idx - 0x121 + offsetAddressToInt, pattern, out var addr) ? addr : IntPtr.Zero;
        }

        public IntPtr GetMenuDataOffset(byte[] buffer)
        {
            // D2R 1.6.84219+: points to UI.Map (MenuData + 0x0A), so MenuData base (InGame at 0x00) is -0x0A.
            var pattern = new Pattern("40 84 ED 0F 94 05");
            var idx = FindPatternIndex(buffer, pattern);
            if (idx >= 0 && TryReadInt32FromBuffer(buffer, idx + 6, out var uiMapDisp))
            {
                var menuBaseRva = idx + 10 + uiMapDisp - 0x0A;
                if (TryResolveModuleRva(menuBaseRva, pattern, out var addr))
                {
                    return addr;
                }
            }

            // Fallback for older D2R builds
            var legacyPattern = new Pattern("48 89 45 B7 4C 8D 35 ? ? ? ?");
            idx = FindPatternIndex(buffer, legacyPattern);
            if (idx < 0 || !TryReadInt32FromBuffer(buffer, idx + 7, out var legacyDisp))
            {
                _log.Info($"Failed to find pattern {pattern}");
                return IntPtr.Zero;
            }

            return TryResolveModuleRva(idx + 11 + legacyDisp, legacyPattern, out var legacyAddr) ? legacyAddr : IntPtr.Zero;
        }

        public IntPtr GetRosterDataOffset(byte[] buffer)
        {
            var pattern = new Pattern("02 45 33 D2 4D 8B");
            var idx = FindPatternIndex(buffer, pattern);
            if (idx < 3 || !TryReadInt32FromBuffer(buffer, idx - 3, out var offsetAddressToInt))
            {
                _log.Info($"Failed to find pattern {pattern}");
                return IntPtr.Zero;
            }

            return TryResolveModuleRva(idx + 1 + offsetAddressToInt, pattern, out var addr) ? addr : IntPtr.Zero;
        }

        public IntPtr GetInteractedNpcOffset(byte[] buffer)
        {
            var pattern = new Pattern("43 01 84 31 ? ? ? ?");
            var idx = FindPatternIndex(buffer, pattern);
            if (idx < 0 || !TryReadInt32FromBuffer(buffer, idx + 4, out var offsetAddressToInt))
            {
                _log.Info($"Failed to find pattern {pattern}");
                return IntPtr.Zero;
            }

            return TryResolveModuleRva(offsetAddressToInt + 0x1D4, pattern, out var addr) ? addr : IntPtr.Zero;
        }

        public IntPtr GetLastHoverObjectOffset(byte[] buffer)
        {
            var pattern = new Pattern("C6 84 C2 ? ? ? ? ? 48 8B 74 24");
            var idx = FindPatternIndex(buffer, pattern);
            if (idx < 0 || !TryReadInt32FromBuffer(buffer, idx + 3, out var offsetAddressToInt))
            {
                _log.Info($"Failed to find pattern {pattern}");
                return IntPtr.Zero;
            }

            return TryResolveModuleRva(offsetAddressToInt - 1, pattern, out var addr) ? addr : IntPtr.Zero;
        }

        public IntPtr GetPetsOffset(byte[] buffer)
        {
            var pattern = new Pattern("48 8B 05 ? ? ? ? 48 89 41 30 89 59 08");
            var idx = FindPatternIndex(buffer, pattern);
            if (idx < 0 || !TryReadInt32FromBuffer(buffer, idx + 3, out var offsetAddressToInt))
            {
                _log.Info($"Failed to find pattern {pattern}");
                return IntPtr.Zero;
            }

            return TryResolveModuleRva(idx + 7 + offsetAddressToInt, pattern, out var addr) ? addr : IntPtr.Zero;
        }

        public T[] Read<T>(IntPtr address, int count) where T : struct
        {
            if (count <= 0) return new T[0];

            var sz = Marshal.SizeOf<T>();
            var buf = new byte[sz * count];
            var handle = GCHandle.Alloc(buf, GCHandleType.Pinned);
            try
            {
                if (address != IntPtr.Zero)
                {
                    WindowsExternal.ReadProcessMemory(_handle, address, buf, buf.Length, out _);
                }

                var result = new T[count];

                // Optimisation when reading byte sized things.
                if (sz == 1)
                {
                    Buffer.BlockCopy(buf, 0, result, 0, buf.Length);
                    return result;
                }

                for (var i = 0; i < count; i++)
                {
                    result[i] = (T)Marshal.PtrToStructure(handle.AddrOfPinnedObject() + (i * sz), typeof(T));
                }

                return result;
            }
            finally
            {
                handle.Free();
            }
        }

        public T Read<T>(IntPtr address) where T : struct => Read<T>(address, 1)[0];

        public int FindPatternIndex(byte[] buffer, Pattern pattern)
        {
            if (buffer == null) return -1;

            for (var i = 0; i < buffer.Length; i++)
            {
                if (pattern.Match(buffer, i))
                {
                    return i;
                }
            }
            return -1;
        }

        public IntPtr FindPattern(byte[] buffer, Pattern pattern)
        {
            var idx = FindPatternIndex(buffer, pattern);
            return idx >= 0 ? IntPtr.Add(_baseAddr, idx) : IntPtr.Zero;
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!_disposedValue)
            {
                _disposedValue = true;

                if (disposing)
                {
                    // TODO: dispose managed state (managed objects)
                }

                if (_handle != IntPtr.Zero)
                {
                    WindowsExternal.CloseHandle(_handle);
                }

                //_process = null;
                _handle = IntPtr.Zero;
            }
        }

        // // TODO: override finalizer only if 'Dispose(bool disposing)' has code to free unmanaged resources
        // ~ProcessContext()
        // {
        //     // Do not change this code. Put cleanup code in 'Dispose(bool disposing)' method
        //     Dispose(disposing: false);
        // }

        public void Dispose()
        {
            if (--OpenContextCount > 0)
            {
                return;
            }

            // Do not change this code. Put cleanup code in 'Dispose(bool disposing)' method
            Dispose(disposing: true);
        }
    }
}
