using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace BackgroundNwcExport
{
    /// <summary>
    /// Reads the Revit year from an .rvt without Revit. An .rvt is an OLE compound file;
    /// its "BasicFileInfo" stream holds the version as UTF-16 text.
    /// </summary>
    public static class RvtFile
    {
        private const uint EndOfChain = 0xFFFFFFFE;

        public static int ReadYear(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new BinaryReader(stream))
                return FindYear(new CompoundFile(reader).ReadStream("BasicFileInfo"));
        }

        private static int FindYear(byte[] info)
        {
            // The text can start on an odd byte, so try both alignments.
            for (int start = 0; start < 2; start++)
            {
                string text = Encoding.Unicode.GetString(info, start, (info.Length - start) / 2 * 2);
                Match match = Regex.Match(text, @"Format:\s*(20\d\d)");
                if (!match.Success) match = Regex.Match(text, @"Autodesk Revit[^\d]{0,20}(20\d\d)");
                if (match.Success) return int.Parse(match.Groups[1].Value);
            }
            throw new InvalidDataException("The Revit version was not found in the file.");
        }

        private sealed class CompoundFile
        {
            private readonly BinaryReader _reader;
            private readonly int _sectorSize;
            private readonly int _miniSectorSize;
            private readonly uint _miniCutoff;
            private readonly uint _directoryStart;
            private readonly uint _miniFatStart;
            private readonly List<uint> _fatSectors = new List<uint>();
            private readonly Dictionary<uint, uint[]> _fatCache = new Dictionary<uint, uint[]>();

            public CompoundFile(BinaryReader reader)
            {
                _reader = reader;
                if (reader.ReadUInt64() != 0xE11AB1A1E011CFD0) throw new InvalidDataException("Not a Revit file.");
                _sectorSize = 1 << U16(30);
                _miniSectorSize = 1 << U16(32);
                _directoryStart = U32(48);
                _miniCutoff = U32(56);
                _miniFatStart = U32(60);

                for (int i = 0; i < 109; i++) AddFatSector(U32(76 + i * 4));
                int perSector = _sectorSize / 4;
                uint difat = U32(68);
                uint left = U32(72);
                while (difat < EndOfChain && left-- > 0)
                {
                    uint[] block = Table(difat);
                    for (int i = 0; i < perSector - 1; i++) AddFatSector(block[i]);
                    difat = block[perSector - 1];
                }
            }

            public byte[] ReadStream(string name)
            {
                uint rootStart = 0;
                foreach (uint sector in Chain(_directoryStart))
                {
                    byte[] block = Sector(sector);
                    for (int at = 0; at + 128 <= block.Length; at += 128)
                    {
                        int type = block[at + 66];
                        uint start = BitConverter.ToUInt32(block, at + 116);
                        long size = BitConverter.ToUInt32(block, at + 120);
                        if (type == 5) rootStart = start;
                        int nameBytes = BitConverter.ToUInt16(block, at + 64);
                        if (type != 2 || nameBytes < 2 || nameBytes > 64) continue;
                        if (Encoding.Unicode.GetString(block, at, nameBytes - 2) != name) continue;
                        return size < _miniCutoff ? ReadMini(rootStart, start, (int)size) : ReadNormal(start, (int)size);
                    }
                }
                throw new InvalidDataException("Not a Revit file.");
            }

            private byte[] ReadNormal(uint start, int size)
            {
                var result = new MemoryStream();
                foreach (uint sector in Chain(start)) result.Write(Sector(sector), 0, _sectorSize);
                result.SetLength(size);
                return result.ToArray();
            }

            private byte[] ReadMini(uint rootStart, uint start, int size)
            {
                List<uint> container = new List<uint>(Chain(rootStart));
                List<uint> miniFat = new List<uint>(Chain(_miniFatStart));
                var result = new MemoryStream();
                int perSector = _sectorSize / 4;
                uint mini = start;
                while (mini < EndOfChain && result.Length < size)
                {
                    long offset = (long)mini * _miniSectorSize;
                    byte[] sector = Sector(container[(int)(offset / _sectorSize)]);
                    result.Write(sector, (int)(offset % _sectorSize), _miniSectorSize);
                    mini = Table(miniFat[(int)(mini / perSector)])[mini % perSector];
                }
                result.SetLength(size);
                return result.ToArray();
            }

            private IEnumerable<uint> Chain(uint sector)
            {
                int perSector = _sectorSize / 4;
                for (long guard = 0; sector < EndOfChain - 1; guard++)
                {
                    if (guard > (long)_fatSectors.Count * perSector) throw new InvalidDataException("Damaged file.");
                    yield return sector;
                    sector = Table(_fatSectors[(int)(sector / perSector)])[sector % perSector];
                }
            }

            private void AddFatSector(uint sector) { if (sector < EndOfChain - 1) _fatSectors.Add(sector); }

            private uint[] Table(uint sector)
            {
                if (_fatCache.TryGetValue(sector, out uint[] table)) return table;
                byte[] block = Sector(sector);
                table = new uint[block.Length / 4];
                Buffer.BlockCopy(block, 0, table, 0, block.Length);
                return _fatCache[sector] = table;
            }

            private byte[] Sector(uint sector)
            {
                _reader.BaseStream.Position = ((long)sector + 1) * _sectorSize;
                byte[] block = _reader.ReadBytes(_sectorSize);
                if (block.Length < _sectorSize) Array.Resize(ref block, _sectorSize);
                return block;
            }

            private ushort U16(long at) { _reader.BaseStream.Position = at; return _reader.ReadUInt16(); }
            private uint U32(long at) { _reader.BaseStream.Position = at; return _reader.ReadUInt32(); }
        }
    }
}
