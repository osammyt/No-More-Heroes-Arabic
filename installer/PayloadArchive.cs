using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;

namespace NmhArabicInstaller
{
    /// <summary>
    /// Seekable read-only Stream slice over a parent FileStream.
    /// Allows System.IO.Compression.ZipArchive to stream directly from an appended ZIP
    /// inside the running EXE without loading the archive into RAM.
    /// </summary>
    public sealed class SubStream : Stream
    {
        private readonly Stream _baseStream;
        private readonly long _offset;
        private readonly long _length;
        private long _position;
        private readonly bool _leaveOpen;

        public SubStream(Stream baseStream, long offset, long length, bool leaveOpen = false)
        {
            _baseStream = baseStream ?? throw new ArgumentNullException(nameof(baseStream));
            if (offset < 0 || length < 0 || offset + length > baseStream.Length)
                throw new ArgumentOutOfRangeException(nameof(length), "Invalid SubStream bounds.");

            _offset = offset;
            _length = length;
            _position = 0;
            _leaveOpen = leaveOpen;
            _baseStream.Seek(_offset, SeekOrigin.Begin);
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;

        public override long Position
        {
            get => _position;
            set => Seek(value, SeekOrigin.Begin);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            long remaining = _length - _position;
            if (remaining <= 0) return 0;
            if (count > remaining) count = (int)remaining;

            long desiredBasePos = _offset + _position;
            if (_baseStream.Position != desiredBasePos)
                _baseStream.Seek(desiredBasePos, SeekOrigin.Begin);

            int read = _baseStream.Read(buffer, offset, count);
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long target;
            switch (origin)
            {
                case SeekOrigin.Begin:
                    target = offset;
                    break;
                case SeekOrigin.Current:
                    target = _position + offset;
                    break;
                case SeekOrigin.End:
                    target = _length + offset;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(origin));
            }

            if (target < 0 || target > _length)
                throw new IOException("Attempted to seek outside SubStream bounds.");

            _position = target;
            _baseStream.Seek(_offset + _position, SeekOrigin.Begin);
            return _position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_leaveOpen)
            {
                _baseStream.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Reads the appended ZIP payload from the current executable using the fixed 16-byte footer:
    ///   [EOF - 16 .. EOF - 9] = 8 magic bytes "NMHARV1\0"
    ///   [EOF - 8  .. EOF - 1] = Int64 little-endian payload start offset
    /// </summary>
    public sealed class PayloadArchive : IDisposable
    {
        public static readonly byte[] MagicBytes = { 0x4E, 0x4D, 0x48, 0x41, 0x52, 0x56, 0x31, 0x00 }; // "NMHARV1\0"
        public const int FooterSize = 16;

        private readonly FileStream _exeStream;
        private readonly SubStream _subStream;
        private readonly ZipArchive _archive;
        private readonly Dictionary<string, ZipArchiveEntry> _entryMap;

        public long PayloadOffset { get; }
        public long PayloadLength { get; }
        public int EntryCount => _entryMap.Count;

        private PayloadArchive(FileStream exeStream, SubStream subStream, ZipArchive archive, long offset, long length)
        {
            _exeStream = exeStream;
            _subStream = subStream;
            _archive = archive;
            PayloadOffset = offset;
            PayloadLength = length;

            _entryMap = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in _archive.Entries)
            {
                string key = entry.FullName.Replace('\\', '/').TrimStart('/');
                if (!string.IsNullOrEmpty(key) && !key.EndsWith("/"))
                    _entryMap[key] = entry;
            }
        }

        public static string GetCurrentExePath()
        {
            string path = Assembly.GetExecutingAssembly().Location;
            if (string.IsNullOrEmpty(path))
                path = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName ?? "";
            return path;
        }

        public static PayloadArchive OpenSelf()
        {
            return OpenFromFile(GetCurrentExePath());
        }

        public static PayloadArchive OpenFromFile(string exePath)
        {
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
                throw new FileNotFoundException("تعذّر تحديد مسار الملف التنفيذي الحالي للمثبّت.", exePath);

            var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                if (fs.Length < FooterSize + 22)
                    throw new InvalidDataException("ملف المثبّت غير مكتمل أو لا يحتوي على حزمة البيانات الملحقة (NMHARV1).");

                fs.Seek(-FooterSize, SeekOrigin.End);
                byte[] footer = new byte[FooterSize];
                int n = fs.Read(footer, 0, FooterSize);
                if (n != FooterSize)
                    throw new InvalidDataException("تعذّرت قراءة تذييل الحزمة الملحقة.");

                for (int i = 0; i < MagicBytes.Length; i++)
                {
                    if (footer[i] != MagicBytes[i])
                        throw new InvalidDataException("تذييل الحزمة الملحقة غير صالح (توقيع NMHARV1 غير موجود).");
                }

                long payloadOffset = BitConverter.ToInt64(footer, 8);
                long payloadLength = (fs.Length - FooterSize) - payloadOffset;
                if (payloadOffset <= 0 || payloadLength <= 22)
                    throw new InvalidDataException($"إزاحة الحزمة الملحقة غير صالحة (offset={payloadOffset}, length={payloadLength}).");

                var sub = new SubStream(fs, payloadOffset, payloadLength, leaveOpen: false);
                var zip = new ZipArchive(sub, ZipArchiveMode.Read, leaveOpen: false);
                return new PayloadArchive(fs, sub, zip, payloadOffset, payloadLength);
            }
            catch
            {
                fs.Dispose();
                throw;
            }
        }

        public bool HasEntry(string relativePosixPath)
        {
            string key = relativePosixPath.Replace('\\', '/').TrimStart('/');
            return _entryMap.ContainsKey(key);
        }

        public string ReadTextEntry(string relativePosixPath)
        {
            string key = relativePosixPath.Replace('\\', '/').TrimStart('/');
            if (!_entryMap.TryGetValue(key, out var entry))
                throw new FileNotFoundException($"الملف غير موجود داخل الحزمة الملحقة: {key}");

            using (var s = entry.Open())
            using (var reader = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            {
                return reader.ReadToEnd();
            }
        }

        public void ExtractEntryToFile(string relativePosixPath, string destinationPath)
        {
            string key = relativePosixPath.Replace('\\', '/').TrimStart('/');
            if (!_entryMap.TryGetValue(key, out var entry))
                throw new FileNotFoundException($"الملف غير موجود داخل الحزمة الملحقة: {key}");

            string dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            using (var src = entry.Open())
            using (var dst = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 131072))
            {
                src.CopyTo(dst, 131072);
            }
        }

        public void Dispose()
        {
            _archive?.Dispose();
            _subStream?.Dispose();
            _exeStream?.Dispose();
        }
    }
}
