// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using NAudio.Wave;

namespace Phonograph.Audio
{
    /// <summary>libFLAC outputs signed, planar integer samples. Only change their packing.</summary>
    internal sealed class FlacPcmReader : WaveStream
    {
        private readonly object _gate = new();
        private readonly DecoderHandle _decoder;
        private WaveFormat _format;
        private int _sourceBits;
        private byte[] _block = Array.Empty<byte>();
        private int[] _channel = Array.Empty<int>();
        private int _offset, _available;
        private long _position;
        private Exception _failure;

        public override WaveFormat WaveFormat => _format;
        internal int SourceBits => _sourceBits;
        public override long Length { get; }

        public FlacPcmReader(string path)
        {
            _decoder = new DecoderHandle(OnFrame, OnError);
            try
            {
                int status = Api.Init(_decoder, path, _decoder.Write, IntPtr.Zero, _decoder.Error, IntPtr.Zero);
                if (status != 0) throw new IOException($"无法打开 FLAC 文件 (libFLAC {status})");
                Check(Api.ReadMetadata(_decoder));
                ulong frames = Api.TotalSamples(_decoder);
                // Local files without a sample count need an independent duration estimate.
                if (frames == 0) throw new NotSupportedException("FLAC 未记录采样总数");
                NextBlock();
                Length = checked((long)frames * _format.BlockAlign);
            }
            catch
            {
                _decoder.Dispose();
                throw;
            }
        }

        public override long Position
        {
            get { lock (_gate) return _position; }
            set
            {
                lock (_gate)
                {
                    ObjectDisposedException.ThrowIf(_decoder.IsClosed, this);
                    long sample = Math.Clamp(value, 0, Length) / BlockAlign;
                    long target = sample * BlockAlign;
                    if (target == _position && _failure == null) return;
                    _failure = null;
                    _offset = _available = 0;
                    // seek_absolute can deliver a partial block *during* this call.
                    if (target < Length) Check(Api.Seek(_decoder, (ulong)sample));
                    _position = target;
                }
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_decoder.IsClosed, this);
                int size = (int)Math.Min(count, Length - _position);
                for (int copied = 0; copied < size;)
                {
                    if (_available == 0) NextBlock();
                    int n = Math.Min(_available, size - copied);
                    Buffer.BlockCopy(_block, _offset, buffer, offset + copied, n);
                    copied += n;
                    _offset += n;
                    _available -= n;
                    _position += n;
                }
                return size;
            }
        }

        private void NextBlock()
        {
            Check(Api.ProcessSingle(_decoder));
            if (_available == 0) throw new EndOfStreamException("FLAC 音频提前结束");
        }

        private void Check(int result)
        {
            if (_failure != null) throw _failure;
            if (result == 0) throw new InvalidDataException("FLAC 解码或定位失败");
        }

        // No managed exception may cross the native callback boundary.
        private void OnError(IntPtr decoder, int status, IntPtr context) =>
            _failure ??= new InvalidDataException($"FLAC 数据错误 (libFLAC {status})");

        private int OnFrame(IntPtr decoder, IntPtr frame, IntPtr channels, IntPtr context)
        {
            try
            {
                // First five 32-bit fields of FLAC__FrameHeader. Use the actual
                // frame length here, since the first block after a seek can be short.
                int samples = Marshal.ReadInt32(frame, 0);
                int rate = Marshal.ReadInt32(frame, 4);
                int count = Marshal.ReadInt32(frame, 8);
                int bits = Marshal.ReadInt32(frame, 16);
                if (samples is < 1 or > 65535 || rate is < 1 or > 1048575 ||
                    count is < 1 or > 8 || bits is < 4 or > 32)
                    throw new InvalidDataException("FLAC 帧头无效");

                if (_format == null)
                {
                    _sourceBits = bits;
                    int container = bits <= 16 ? 16 : bits <= 24 ? 24 : 32;
                    _format = bits == container
                        ? new WaveFormat(rate, bits, count)
                        : PcmFormat.Extended(rate, count, container, bits, 0).Format;
                }
                if (rate != _format.SampleRate || count != _format.Channels || bits != _sourceBits)
                    throw new InvalidDataException("FLAC 帧格式发生变化");

                int stride = _format.BlockAlign;
                int width = _format.BitsPerSample / 8;
                int shift = _format.BitsPerSample - bits;
                if (_block.Length < samples * stride) _block = new byte[samples * stride];
                if (_channel.Length < samples) _channel = new int[samples];
                for (int ch = 0; ch < count; ch++)
                {
                    Marshal.Copy(Marshal.ReadIntPtr(channels, ch * IntPtr.Size), _channel, 0, samples);
                    for (int i = 0, p = ch * width; i < samples; i++, p += stride)
                    {
                        int s = _channel[i] << shift;
                        _block[p] = (byte)s;
                        _block[p + 1] = (byte)(s >> 8);
                        if (width >= 3) _block[p + 2] = (byte)(s >> 16);
                        if (width == 4) _block[p + 3] = (byte)(s >> 24);
                    }
                }
                _offset = 0;
                _available = samples * stride;
                return 0; // FLAC__STREAM_DECODER_WRITE_STATUS_CONTINUE
            }
            catch (Exception ex) { _failure = ex; return 1; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) lock (_gate) _decoder.Dispose();
            base.Dispose(disposing);
        }

        // Root the delegates for the lifetime of the native decoder. Deleting
        // the decoder also finishes it and closes the file opened by init_file.
        private sealed class DecoderHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            internal readonly Api.WriteCallback Write;
            internal readonly Api.ErrorCallback Error;
            internal DecoderHandle(Api.WriteCallback write, Api.ErrorCallback error) : base(true)
            {
                Write = write;
                Error = error;
                SetHandle(Api.Create());
                if (IsInvalid) throw new OutOfMemoryException("无法创建 FLAC 解码器");
            }
            protected override bool ReleaseHandle() { Api.Delete(handle); return true; }
        }

        private static class Api
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            internal delegate int WriteCallback(IntPtr decoder, IntPtr frame, IntPtr channels, IntPtr context);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            internal delegate void ErrorCallback(IntPtr decoder, int status, IntPtr context);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            internal delegate IntPtr NewDecoder();
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            internal delegate void DeleteDecoder(IntPtr decoder);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            internal delegate int InitFile(DecoderHandle decoder, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
                WriteCallback write, IntPtr metadata, ErrorCallback error, IntPtr context);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            internal delegate int Process(DecoderHandle decoder);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            internal delegate ulong GetTotalSamples(DecoderHandle decoder);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            internal delegate int SeekAbsolute(DecoderHandle decoder, ulong sample);

            // Only bind the bundled DLL, never a similarly named one from PATH.
            private static readonly IntPtr Library = NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory,
                "libFLAC", Environment.Is64BitProcess ? "libFLAC64.dll" : "libFLAC32.dll"));
            private static T Bind<T>(string name) where T : Delegate =>
                Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(Library, "FLAC__stream_decoder_" + name));

            internal static readonly NewDecoder Create = Bind<NewDecoder>("new");
            internal static readonly DeleteDecoder Delete = Bind<DeleteDecoder>("delete");
            internal static readonly InitFile Init = Bind<InitFile>("init_file");
            internal static readonly Process ReadMetadata = Bind<Process>("process_until_end_of_metadata");
            internal static readonly Process ProcessSingle = Bind<Process>("process_single");
            internal static readonly GetTotalSamples TotalSamples = Bind<GetTotalSamples>("get_total_samples");
            internal static readonly SeekAbsolute Seek = Bind<SeekAbsolute>("seek_absolute");
        }
    }
}
