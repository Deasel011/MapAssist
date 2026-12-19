using MapAssist.Structs;
using MapAssist.Types;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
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
        private string _fileVersion;
        private uint _peTimeDateStamp;
        private uint _peSizeOfImage;
        private string _peBuildId;
        private bool _disposedValue;

        public sealed class StaticVersionOffsets
        {
            public int UnitHashTableRva { get; set; }
            public int MenuDataRva { get; set; }
            public int RosterDataRva { get; set; }
            public uint? ExpectedTimeDateStamp { get; set; }
            public uint? ExpectedSizeOfImage { get; set; }
        }

        // Verified static RVAs for D2R 3.x builds whose .text pages are encrypted on demand at runtime.
        // Cross-checked against fabiohaertel/D2MH (scan_offsets.py / memory.py), d2r-map-overlay (6ad81202-279c000),
        // and the local D2R.exe PE header.
        private static readonly Dictionary<string, StaticVersionOffsets> KnownVersionOffsets = new Dictionary<string, StaticVersionOffsets>(StringComparer.OrdinalIgnoreCase)
        {
            ["3.4.95032"] = new StaticVersionOffsets
            {
                UnitHashTableRva = 0x1EBE5F0,
                MenuDataRva = 0x1ECE2D8,
                RosterDataRva = 0x1ED4900,
                ExpectedTimeDateStamp = 0x6AD81202u,
                ExpectedSizeOfImage = 0x279C000u,
            },
            ["3.3.93847"] = new StaticVersionOffsets
            {
                UnitHashTableRva = 0x1EAD470,
                MenuDataRva = 0x1EBD158,
                RosterDataRva = 0x1EC3780,
            },
        };

        public ProcessContext(Process process)
        {
            _process = process;
            _handle = WindowsExternal.OpenProcess((uint)WindowsExternal.ProcessAccessFlags.VirtualMemoryRead, false, _process.Id);
            _baseAddr = _process.MainModule.BaseAddress;
            _moduleSize = _process.MainModule.ModuleMemorySize;
            _fileVersion = ResolveFileVersion(_process);
            if (TryReadPeIdentity(out var ts, out var soi))
            {
                _peTimeDateStamp = ts;
                _peSizeOfImage = soi;
                _peBuildId = $"{ts:x8}-{soi:x}";
            }
            else
            {
                _peBuildId = string.Empty;
            }
        }

        private static string ResolveFileVersion(Process process)
        {
            try
            {
                var vi = process.MainModule?.FileVersionInfo;
                if (vi == null) return string.Empty;
                if (!string.IsNullOrWhiteSpace(vi.FileVersion))
                {
                    return vi.FileVersion.Trim();
                }
                return $"{vi.FileMajorPart}.{vi.FileMinorPart}.{vi.FileBuildPart}";
            }
            catch
            {
                return string.Empty;
            }
        }

        public IntPtr Handle { get => _handle; }
        public IntPtr BaseAddr { get => _baseAddr; }
        public int ModuleSize { get => _moduleSize; }
        public int ProcessId { get => _process.Id; }
        public string FileVersion { get => _fileVersion; }
        public uint PeTimeDateStamp { get => _peTimeDateStamp; }
        public uint PeSizeOfImage { get => _peSizeOfImage; }
        public string PeBuildId { get => _peBuildId; }
        public string VersionLabel => !string.IsNullOrEmpty(_peBuildId)
            ? (!string.IsNullOrEmpty(_fileVersion) ? $"{_fileVersion} ({_peBuildId})" : _peBuildId)
            : _fileVersion;

        public bool TryGetStaticVersionOffsets(out StaticVersionOffsets offsets)
        {
            var hasPe = _peTimeDateStamp != 0 && _peSizeOfImage != 0;

            // Prefer exact PE (TimeDateStamp, SizeOfImage) match when available.
            if (hasPe)
            {
                foreach (var entry in KnownVersionOffsets.Values)
                {
                    if (entry.ExpectedTimeDateStamp.HasValue && entry.ExpectedSizeOfImage.HasValue
                        && entry.ExpectedTimeDateStamp.Value == _peTimeDateStamp
                        && entry.ExpectedSizeOfImage.Value == _peSizeOfImage)
                    {
                        offsets = entry;
                        return true;
                    }
                }
            }

            if (!string.IsNullOrEmpty(_fileVersion) && KnownVersionOffsets.TryGetValue(_fileVersion, out var byVersion))
            {
                // If this entry pins a PE identity and we read a different PE binary, do not apply stale RVAs.
                if (hasPe && byVersion.ExpectedTimeDateStamp.HasValue && byVersion.ExpectedSizeOfImage.HasValue
                    && (byVersion.ExpectedTimeDateStamp.Value != _peTimeDateStamp
                        || byVersion.ExpectedSizeOfImage.Value != _peSizeOfImage))
                {
                    offsets = null;
                    return false;
                }

                offsets = byVersion;
                return true;
            }

            offsets = null;
            return false;
        }

        public bool TryReadPeIdentity(out uint timeDateStamp, out uint sizeOfImage)
        {
            timeDateStamp = 0;
            sizeOfImage = 0;
            var header = ReadModuleRange(0, 0x1000);
            return TryParsePeIdentityFromHeader(header, out timeDateStamp, out sizeOfImage);
        }

        public static bool TryParsePeIdentityFromHeader(byte[] header, out uint timeDateStamp, out uint sizeOfImage)
        {
            timeDateStamp = 0;
            sizeOfImage = 0;

            if (header == null || header.Length < 0x100 || header[0] != (byte)'M' || header[1] != (byte)'Z')
            {
                return false;
            }

            var peOffset = BitConverter.ToInt32(header, 0x3C);
            if (peOffset < 0 || peOffset + 0x54 > header.Length)
            {
                return false;
            }

            if (header[peOffset] != (byte)'P' || header[peOffset + 1] != (byte)'E' || header[peOffset + 2] != 0 || header[peOffset + 3] != 0)
            {
                return false;
            }

            var optionalHeaderSize = BitConverter.ToUInt16(header, peOffset + 20);
            if (optionalHeaderSize < 60 || peOffset + 24 + 60 > header.Length)
            {
                return false;
            }

            timeDateStamp = BitConverter.ToUInt32(header, peOffset + 8);
            sizeOfImage = BitConverter.ToUInt32(header, peOffset + 24 + 56);
            return timeDateStamp != 0 && sizeOfImage != 0;
        }

        public byte[] ReadModuleRange(int startRva, int length)
        {
            const int chunkSize = 0x100000;
            const int pageSize = 0x1000;

            if (startRva < 0 || length <= 0 || startRva >= _moduleSize)
            {
                return Array.Empty<byte>();
            }

            var actualLen = Math.Min(length, _moduleSize - startRva);
            var result = new byte[actualLen];
            var startAddr = IntPtr.Add(_baseAddr, startRva);

            if (WindowsExternal.ReadProcessMemory(_handle, startAddr, result, actualLen, out _))
            {
                return result;
            }

            var chunkBuf = new byte[chunkSize];
            var pageBuf = new byte[pageSize];
            for (var offset = 0; offset < actualLen; offset += chunkSize)
            {
                var len = Math.Min(chunkSize, actualLen - offset);
                if (WindowsExternal.ReadProcessMemory(_handle, IntPtr.Add(startAddr, offset), chunkBuf, len, out _))
                {
                    Buffer.BlockCopy(chunkBuf, 0, result, offset, len);
                    continue;
                }

                for (var pageOff = offset; pageOff < offset + len; pageOff += pageSize)
                {
                    var pageLen = Math.Min(pageSize, actualLen - pageOff);
                    if (WindowsExternal.ReadProcessMemory(_handle, IntPtr.Add(startAddr, pageOff), pageBuf, pageLen, out _))
                    {
                        Buffer.BlockCopy(pageBuf, 0, result, pageOff, pageLen);
                    }
                }
            }

            return result;
        }

        public byte[] ReadModuleMemory() => ReadModuleRange(0, _moduleSize);

        public bool TryGetSectionRange(string sectionName, out int startRva, out int length)
        {
            startRva = 0;
            length = 0;

            var header = ReadModuleRange(0, 0x1000);
            return TryParseSectionFromPeHeader(header, sectionName, out startRva, out length);
        }

        public bool TryParseSectionFromPeHeader(byte[] header, string sectionName, out int startRva, out int length)
        {
            startRva = 0;
            length = 0;

            if (header == null || header.Length < 0x100 || header[0] != (byte)'M' || header[1] != (byte)'Z')
            {
                return false;
            }

            var peOffset = BitConverter.ToInt32(header, 0x3C);
            if (peOffset < 0 || peOffset + 24 > header.Length)
            {
                return false;
            }

            if (header[peOffset] != (byte)'P' || header[peOffset + 1] != (byte)'E' || header[peOffset + 2] != 0 || header[peOffset + 3] != 0)
            {
                return false;
            }

            var sectionCount = BitConverter.ToUInt16(header, peOffset + 6);
            var optionalHeaderSize = BitConverter.ToUInt16(header, peOffset + 20);
            var sectionsOffset = peOffset + 24 + optionalHeaderSize;

            for (var i = 0; i < sectionCount; i++)
            {
                var entryOff = sectionsOffset + i * 40;
                if (entryOff + 40 > header.Length) break;

                var nameLen = 0;
                while (nameLen < 8 && header[entryOff + nameLen] != 0) nameLen++;
                var name = System.Text.Encoding.ASCII.GetString(header, entryOff, nameLen);

                if (string.Equals(name, sectionName, StringComparison.Ordinal))
                {
                    var vSize = BitConverter.ToInt32(header, entryOff + 8);
                    var va = BitConverter.ToInt32(header, entryOff + 12);
                    if (va > 0 && vSize > 0 && va < _moduleSize)
                    {
                        startRva = va;
                        length = Math.Min(vSize, _moduleSize - va);
                        return true;
                    }
                }
            }

            return false;
        }

        public byte[] ReadDataSectionMemory(out int dataStartRva)
        {
            if (TryGetSectionRange(".data", out dataStartRva, out var dataLen))
            {
                return ReadModuleRange(dataStartRva, dataLen);
            }

            dataStartRva = 0;
            return ReadModuleMemory();
        }

        private bool TryResolveModuleRva(int rva, string label, out IntPtr address)
        {
            if (rva <= 0 || rva >= _moduleSize)
            {
                _log.Info($"Resolved out-of-range RVA 0x{rva:X} for {label}");
                address = IntPtr.Zero;
                return false;
            }

            address = IntPtr.Add(_baseAddr, rva);
            return true;
        }

        private bool TryResolveModuleRva(int rva, Pattern pattern, out IntPtr address)
            => TryResolveModuleRva(rva, pattern.ToString(), out address);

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

        private bool IsLikelyHeapPointer(ulong ptr)
        {
            if (ptr < 0x10000UL || ptr >= 0x7FFFFFFFFFFFUL)
            {
                return false;
            }

            var modStart = (ulong)_baseAddr.ToInt64();
            var modEnd = modStart + (ulong)_moduleSize;
            return ptr < modStart || ptr >= modEnd;
        }

        private bool TryReadBytes(IntPtr address, byte[] buffer, int length)
        {
            if (address == IntPtr.Zero || buffer == null || length <= 0)
            {
                return false;
            }

            return WindowsExternal.ReadProcessMemory(_handle, address, buffer, length, out var bytesRead)
                && bytesRead.ToInt64() == length;
        }

        public IntPtr GetStaticUnitHashtableOffset()
        {
            if (TryGetStaticVersionOffsets(out var v) && v.UnitHashTableRva > 0
                && TryResolveModuleRva(v.UnitHashTableRva, $"static UnitHashTable ({_fileVersion})", out var addr))
            {
                return addr;
            }
            return IntPtr.Zero;
        }

        public IntPtr GetStaticMenuDataOffset()
        {
            if (TryGetStaticVersionOffsets(out var v) && v.MenuDataRva > 0
                && TryResolveModuleRva(v.MenuDataRva, $"static MenuData ({_fileVersion})", out var addr))
            {
                return addr;
            }
            return IntPtr.Zero;
        }

        public IntPtr GetStaticRosterDataOffset()
        {
            if (TryGetStaticVersionOffsets(out var v) && v.RosterDataRva > 0
                && TryResolveModuleRva(v.RosterDataRva, $"static RosterData ({_fileVersion})", out var addr))
            {
                return addr;
            }
            return IntPtr.Zero;
        }

        public IntPtr GetUnitHashtableOffset(byte[] buffer)
        {
            var staticAddr = GetStaticUnitHashtableOffset();
            if (staticAddr != IntPtr.Zero) return staticAddr;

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
            var staticAddr = GetStaticMenuDataOffset();
            if (staticAddr != IntPtr.Zero) return staticAddr;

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
            var staticAddr = GetStaticRosterDataOffset();
            if (staticAddr != IntPtr.Zero) return staticAddr;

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

        /// <summary>
        /// Structural .data scanner for UnitHashTable (6 consecutive 128-pointer tables).
        /// Works when .text pages are encrypted at runtime (D2R 3.x), requires character to be in-game.
        /// </summary>
        public bool TryFindUnitHashTableInData(
            byte[] dataBuf,
            int dataStartRva,
            out IntPtr address,
            out HashSet<uint> playerIds,
            out Dictionary<uint, uint> monsterTxtById)
        {
            address = IntPtr.Zero;
            playerIds = new HashSet<uint>();
            monsterTxtById = new Dictionary<uint, uint>();

            const int buckets = 128;
            const int tableCount = 6;
            const int totalSlots = tableCount * buckets;

            if (dataBuf == null || dataBuf.Length < totalSlots * 8)
            {
                return false;
            }

            var qwordCount = dataBuf.Length / 8;
            var qwords = new ulong[qwordCount];
            var nzPrefix = new int[qwordCount + 1];
            var ptrPrefix = new int[qwordCount + 1];

            for (var i = 0; i < qwordCount; i++)
            {
                var val = BitConverter.ToUInt64(dataBuf, i * 8);
                qwords[i] = val;
                nzPrefix[i + 1] = nzPrefix[i] + (val != 0 ? 1 : 0);
                ptrPrefix[i + 1] = ptrPrefix[i] + (IsLikelyHeapPointer(val) ? 1 : 0);
            }

            var requiredTypes = new[] { 0, 1, 4 }; // Player, Monster, Item
            var unitHeader = new byte[12];
            var maxStart = qwordCount - totalSlots;

            for (var start = 0; start <= maxStart; start++)
            {
                var windowOk = true;
                for (var t = 0; t < tableCount; t++)
                {
                    var s = start + t * buckets;
                    var e = s + buckets;
                    var nz = nzPrefix[e] - nzPrefix[s];
                    var pt = ptrPrefix[e] - ptrPrefix[s];
                    if (nz != pt)
                    {
                        windowOk = false;
                        break;
                    }
                    if ((t == 0 || t == 1 || t == 4) && pt == 0)
                    {
                        windowOk = false;
                        break;
                    }
                }

                if (!windowOk) continue;

                var candidatePlayers = new HashSet<uint>();
                var candidateMonsters = new Dictionary<uint, uint>();
                var verified = true;

                foreach (var t in requiredTypes)
                {
                    for (var bucket = 0; bucket < buckets; bucket++)
                    {
                        var p = qwords[start + t * buckets + bucket];
                        if (p == 0) continue;

                        if (!TryReadBytes(new IntPtr((long)p), unitHeader, 12))
                        {
                            verified = false;
                            break;
                        }

                        var unitType = BitConverter.ToUInt32(unitHeader, 0);
                        var txtFileNo = BitConverter.ToUInt32(unitHeader, 4);
                        var unitId = BitConverter.ToUInt32(unitHeader, 8);

                        if (unitType != (uint)t || (unitId % buckets) != (uint)bucket)
                        {
                            verified = false;
                            break;
                        }

                        if (t == 0)
                        {
                            candidatePlayers.Add(unitId);
                        }
                        else if (t == 1)
                        {
                            candidateMonsters[unitId] = txtFileNo;
                        }
                    }

                    if (!verified) break;
                }

                if (verified && candidatePlayers.Count > 0)
                {
                    var rva = dataStartRva + start * 8;
                    if (TryResolveModuleRva(rva, ".data scan UnitHashTable", out address))
                    {
                        // Walk full bucket chains (via pListNext at +0x158) so chained players/monsters aren't missed.
                        CollectLiveUnitIds(address, out playerIds, out monsterTxtById);
                        if (playerIds.Count == 0)
                        {
                            playerIds = candidatePlayers;
                        }
                        if (monsterTxtById.Count == 0)
                        {
                            monsterTxtById = candidateMonsters;
                        }
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Reads active player UnitIds and monster (UnitId -> TxtFileNo) from an already-resolved UnitHashTable.
        /// Used to seed structural .data scans for RosterData and Pets.
        /// </summary>
        public void CollectLiveUnitIds(
            IntPtr unitHashTableAddr,
            out HashSet<uint> playerIds,
            out Dictionary<uint, uint> monsterTxtById)
        {
            playerIds = new HashSet<uint>();
            monsterTxtById = new Dictionary<uint, uint>();

            if (unitHashTableAddr == IntPtr.Zero) return;

            var unitHeader = new byte[12];
            var nextBuf = new byte[8];

            var playerTable = Read<UnitHashTable>(unitHashTableAddr);
            if (playerTable.UnitTable != null)
            {
                foreach (var ptr in playerTable.UnitTable)
                {
                    if (ptr == IntPtr.Zero) continue;
                    var cur = ptr;
                    var guard = 0;
                    while (cur != IntPtr.Zero && guard++ < 64)
                    {
                        if (!IsLikelyHeapPointer((ulong)cur.ToInt64())) break;
                        if (!TryReadBytes(cur, unitHeader, 12)) break;
                        var unitType = BitConverter.ToUInt32(unitHeader, 0);
                        var unitId = BitConverter.ToUInt32(unitHeader, 8);
                        if (unitType != (uint)UnitType.Player) break;
                        if (unitId != 0 && unitId != uint.MaxValue)
                        {
                            playerIds.Add(unitId);
                        }
                        if (!TryReadBytes(IntPtr.Add(cur, 0x158), nextBuf, 8)) break;
                        var nextPtr = new IntPtr(BitConverter.ToInt64(nextBuf, 0));
                        if (nextPtr == cur) break;
                        cur = nextPtr;
                    }
                }
            }

            var monsterTable = Read<UnitHashTable>(IntPtr.Add(unitHashTableAddr, 128 * 8 * (int)UnitType.Monster));
            if (monsterTable.UnitTable != null)
            {
                foreach (var ptr in monsterTable.UnitTable)
                {
                    if (ptr == IntPtr.Zero) continue;
                    var cur = ptr;
                    var guard = 0;
                    while (cur != IntPtr.Zero && guard++ < 64)
                    {
                        if (!IsLikelyHeapPointer((ulong)cur.ToInt64())) break;
                        if (!TryReadBytes(cur, unitHeader, 12)) break;
                        var unitType = BitConverter.ToUInt32(unitHeader, 0);
                        var txtFileNo = BitConverter.ToUInt32(unitHeader, 4);
                        var unitId = BitConverter.ToUInt32(unitHeader, 8);
                        if (unitType != (uint)UnitType.Monster) break;
                        if (unitId != 0 && unitId != uint.MaxValue)
                        {
                            monsterTxtById[unitId] = txtFileNo;
                        }
                        if (!TryReadBytes(IntPtr.Add(cur, 0x158), nextBuf, 8)) break;
                        var nextPtr = new IntPtr(BitConverter.ToInt64(nextBuf, 0));
                        if (nextPtr == cur) break;
                        cur = nextPtr;
                    }
                }
            }
        }

        private List<(int Rva, ulong TargetPtr)> GetDataPointersOrderedByProximity(byte[] dataBuf, int dataStartRva, IntPtr nearAddr)
        {
            var nearRva = nearAddr != IntPtr.Zero ? (int)(nearAddr.ToInt64() - _baseAddr.ToInt64()) : dataStartRva;
            var qwordCount = dataBuf.Length / 8;
            var candidates = new List<(int Rva, ulong TargetPtr)>();

            for (var i = 0; i < qwordCount; i++)
            {
                var ptr = BitConverter.ToUInt64(dataBuf, i * 8);
                if (IsLikelyHeapPointer(ptr))
                {
                    candidates.Add((dataStartRva + i * 8, ptr));
                }
            }

            candidates.Sort((a, b) => Math.Abs(a.Rva - nearRva).CompareTo(Math.Abs(b.Rva - nearRva)));
            return candidates;
        }

        private static bool IsValidCharacterName(byte[] buffer, int maxLen)
        {
            if (buffer == null || maxLen <= 0 || buffer.Length < maxLen) return false;
            var len = 0;
            while (len < maxLen && buffer[len] != 0)
            {
                var c = buffer[len];
                if (c < 32 || c >= 127) return false;
                len++;
            }
            return len >= 2 && len <= maxLen;
        }

        /// <summary>
        /// Structural .data scanner for RosterData pointer (head of RosterMember linked list).
        /// </summary>
        public bool TryFindRosterDataInData(
            byte[] dataBuf,
            int dataStartRva,
            IntPtr unitHashTableAddr,
            HashSet<uint> playerIds,
            out IntPtr address)
        {
            address = IntPtr.Zero;
            if (dataBuf == null || playerIds == null || playerIds.Count == 0)
            {
                return false;
            }

            var candidates = GetDataPointersOrderedByProximity(dataBuf, dataStartRva, unitHashTableAddr);
            var memberSize = Marshal.SizeOf<RosterMember>();
            var raw = new byte[memberSize];

            foreach (var (rva, targetPtr) in candidates)
            {
                if (!TryReadBytes(new IntPtr((long)targetPtr), raw, memberSize))
                {
                    continue;
                }

                var unitId = BitConverter.ToUInt32(raw, 0x48);
                if (unitId == 0 || unitId == uint.MaxValue || !playerIds.Contains(unitId)) continue;

                var classId = BitConverter.ToUInt32(raw, 0x54);
                var level = BitConverter.ToUInt16(raw, 0x58);
                if (classId >= (uint)PlayerClass.NumberOfPlayerClasses || level < 1 || level > 99) continue;

                if (!IsValidCharacterName(raw, 16)) continue;

                var nextPtr = BitConverter.ToUInt64(raw, 0x148);
                if (nextPtr != 0 && (nextPtr == targetPtr || !IsLikelyHeapPointer(nextPtr))) continue;

                if (TryResolveModuleRva(rva, ".data scan RosterData", out address))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Structural .data scanner for Pets pointer (head of Pet linked list).
        /// Requires at least one active mercenary or summon owned by a player in the unit table.
        /// </summary>
        public bool TryFindPetsInData(
            byte[] dataBuf,
            int dataStartRva,
            IntPtr unitHashTableAddr,
            HashSet<uint> playerIds,
            Dictionary<uint, uint> monsterTxtById,
            out IntPtr address)
        {
            address = IntPtr.Zero;
            if (dataBuf == null || playerIds == null || playerIds.Count == 0
                || monsterTxtById == null || monsterTxtById.Count == 0)
            {
                return false;
            }

            var candidates = GetDataPointersOrderedByProximity(dataBuf, dataStartRva, unitHashTableAddr);
            var petBuf = new byte[0x38];
            var nextBuf = new byte[0x38];

            foreach (var (rva, targetPtr) in candidates)
            {
                if (!TryReadBytes(new IntPtr((long)targetPtr), petBuf, petBuf.Length))
                {
                    continue;
                }

                var txtFileNo = BitConverter.ToUInt32(petBuf, 0x00);
                var petType = BitConverter.ToUInt32(petBuf, 0x04);
                var unitId = BitConverter.ToUInt32(petBuf, 0x08);
                var ownerId = BitConverter.ToUInt32(petBuf, 0x0C);
                var nextPtr = BitConverter.ToUInt64(petBuf, 0x30);

                if (unitId == 0 || unitId == uint.MaxValue || ownerId == 0 || ownerId == uint.MaxValue || petType > 64) continue;
                if (!playerIds.Contains(ownerId)) continue;
                if (!monsterTxtById.TryGetValue(unitId, out var monTxt) || monTxt != txtFileNo) continue;
                if (nextPtr != 0)
                {
                    if (nextPtr == targetPtr || !IsLikelyHeapPointer(nextPtr)) continue;
                    if (!TryReadBytes(new IntPtr((long)nextPtr), nextBuf, nextBuf.Length)) continue;
                    var nextPetType = BitConverter.ToUInt32(nextBuf, 0x04);
                    var nextUnitId = BitConverter.ToUInt32(nextBuf, 0x08);
                    var nextOwnerId = BitConverter.ToUInt32(nextBuf, 0x0C);
                    if (nextPetType > 64 || nextUnitId == 0 || nextUnitId == uint.MaxValue || nextOwnerId == 0 || nextOwnerId == uint.MaxValue) continue;
                }

                if (TryResolveModuleRva(rva, ".data scan Pets", out address))
                {
                    return true;
                }
            }

            return false;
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
