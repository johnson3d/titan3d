using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace EngineNS.Audio
{
    public enum EAudioFileFormat
    {
        Unknown = 0,
        Wav,
        Ogg,
        Mp3,
        Flac,
    }

    /// <summary>
    /// 音频文件解码入口。四种格式全部走开源协议友好 (MIT) 的纯托管实现:
    /// - WAV: 自己解析 RIFF (PCM 8/16/24/32 + IEEE float 32/64 + EXTENSIBLE + smpl 循环点)
    /// - OGG Vorbis: NVorbis
    /// - MP3: NLayer
    /// - FLAC: PureFlac
    /// 解码结果统一为交错 float PCM, 多声道 (&gt;2) 会下混成立体声/单声道, 便于混音器统一处理。
    /// </summary>
    public static class TtAudioDecoder
    {
        public static bool IsSupportedSourceExt(string ext)
        {
            if (string.IsNullOrEmpty(ext))
                return false;
            ext = ext.TrimStart('.').ToLowerInvariant();
            switch (ext)
            {
                case "wav":
                case "ogg":
                case "mp3":
                case "flac":
                    return true;
            }
            return false;
        }

        public static EAudioFileFormat DetectFormat(string path)
        {
            if (string.IsNullOrEmpty(path))
                return EAudioFileFormat.Unknown;
            var ext = IO.TtFileManager.GetExtName(path);
            if (!string.IsNullOrEmpty(ext))
            {
                ext = ext.TrimStart('.').ToLowerInvariant();
                switch (ext)
                {
                    case "wav": return EAudioFileFormat.Wav;
                    case "ogg": return EAudioFileFormat.Ogg;
                    case "mp3": return EAudioFileFormat.Mp3;
                    case "flac": return EAudioFileFormat.Flac;
                }
            }
            // 扩展名缺失或不对时按文件头猜
            try
            {
                using (var fs = File.OpenRead(path))
                {
                    var header = new byte[12];
                    var n = fs.Read(header, 0, header.Length);
                    if (n >= 12)
                    {
                        if (header[0] == 'R' && header[1] == 'I' && header[2] == 'F' && header[3] == 'F')
                            return EAudioFileFormat.Wav;
                        if (header[0] == 'f' && header[1] == 'L' && header[2] == 'a' && header[3] == 'C')
                            return EAudioFileFormat.Flac;
                        if (header[0] == 'I' && header[1] == 'D' && header[2] == '3')
                            return EAudioFileFormat.Mp3;
                        if (header[0] == 'O' && header[1] == 'g' && header[2] == 'g' && header[3] == 'S')
                            return EAudioFileFormat.Ogg;
                    }
                }
            }
            catch (Exception ex)
            {
                Profiler.Log.WriteException(ex);
            }
            return EAudioFileFormat.Unknown;
        }

        /// <summary>把任意受支持的源文件完整解码进内存</summary>
        public static TtPcmData DecodeFile(string path)
        {
            return DecodeFile(path, out long loopStart, out long loopEnd);
        }

        /// <summary>解码源文件, 同时带回 WAV smpl 块里的循环点 (帧, 闭区间; 没有则 0/0)</summary>
        public static TtPcmData DecodeFile(string path, out long loopStartFrame, out long loopEndFrame)
        {
            loopStartFrame = 0;
            loopEndFrame = 0;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return null;

            var format = DetectFormat(path);
            TtPcmData pcm = null;
            switch (format)
            {
                case EAudioFileFormat.Wav:
                    pcm = DecodeWav(path, out loopStartFrame, out loopEndFrame);
                    break;
                case EAudioFileFormat.Ogg:
                    pcm = DecodeOgg(path);
                    break;
                case EAudioFileFormat.Mp3:
                    pcm = DecodeMp3(path);
                    break;
                case EAudioFileFormat.Flac:
                    pcm = DecodeFlac(path);
                    break;
                default:
                    return null;
            }
            if (pcm == null)
                return null;
            return pcm.DownmixTo(2);
        }

        #region WAV
        /// <summary>写 16-bit PCM WAV (导出/测试用)</summary>
        public static void WriteWav(string path, TtPcmData pcm, int bitsPerSample = 16)
        {
            if (pcm == null)
                throw new ArgumentNullException(nameof(pcm));
            if (bitsPerSample != 8 && bitsPerSample != 16 && bitsPerSample != 24 && bitsPerSample != 32)
                throw new ArgumentOutOfRangeException(nameof(bitsPerSample));

            var bytesPerSample = bitsPerSample / 8;
            var channels = pcm.Channels;
            var frames = pcm.FrameCount;
            var dataSize = frames * channels * bytesPerSample;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var bw = new BinaryWriter(fs, Encoding.ASCII))
            {
                bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                bw.Write((uint)(36 + dataSize));
                bw.Write(Encoding.ASCII.GetBytes("WAVE"));
                bw.Write(Encoding.ASCII.GetBytes("fmt "));
                bw.Write((uint)16);
                bw.Write((ushort)1); // PCM
                bw.Write((ushort)channels);
                bw.Write((uint)pcm.SampleRate);
                bw.Write((uint)(pcm.SampleRate * channels * bytesPerSample));
                bw.Write((ushort)(channels * bytesPerSample));
                bw.Write((ushort)bitsPerSample);
                bw.Write(Encoding.ASCII.GetBytes("data"));
                bw.Write((uint)dataSize);

                for (int i = 0; i < pcm.Samples.Length; ++i)
                {
                    var v = Math.Clamp(pcm.Samples[i], -1.0f, 1.0f);
                    switch (bitsPerSample)
                    {
                        case 8:
                            bw.Write((byte)Math.Round((v * 0.5f + 0.5f) * 255.0f));
                            break;
                        case 16:
                            bw.Write((short)Math.Round(v * 32767.0f));
                            break;
                        case 24:
                            {
                                int s = (int)Math.Round(v * 8388607.0f);
                                bw.Write((byte)(s & 0xFF));
                                bw.Write((byte)((s >> 8) & 0xFF));
                                bw.Write((byte)((s >> 16) & 0xFF));
                                break;
                            }
                        case 32:
                            bw.Write((int)Math.Round((double)v * 2147483647.0));
                            break;
                    }
                }
            }
        }

        public static TtPcmData DecodeWav(string path)
        {
            return DecodeWav(path, out long _, out long _);
        }

        public static TtPcmData DecodeWav(string path, out long loopStartFrame, out long loopEndFrame)
        {
            loopStartFrame = 0;
            loopEndFrame = 0;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return null;

            using (var fs = File.OpenRead(path))
            using (var br = new BinaryReader(fs, Encoding.ASCII, true))
            {
                if (fs.Length < 12)
                    return null;
                var riff = new string(br.ReadChars(4));
                br.ReadUInt32();
                var wave = new string(br.ReadChars(4));
                if ((riff != "RIFF" && riff != "RF64") || wave != "WAVE")
                    return null;

                int formatTag = 0;
                int channels = 0;
                int sampleRate = 0;
                int bitsPerSample = 0;
                long dataOffset = -1;
                long dataSize = 0;

                while (fs.Position + 8 <= fs.Length)
                {
                    var id = new string(br.ReadChars(4));
                    var size = br.ReadUInt32();
                    long payloadStart = fs.Position;
                    long next = payloadStart + size + (size & 1);

                    if (id == "fmt " && size >= 16)
                    {
                        formatTag = br.ReadUInt16();
                        channels = br.ReadUInt16();
                        sampleRate = (int)br.ReadUInt32();
                        br.ReadUInt32(); // avgBytesPerSec
                        br.ReadUInt16(); // blockAlign
                        bitsPerSample = br.ReadUInt16();
                        if (formatTag == 0xFFFE && size >= 40)
                        {
                            br.ReadUInt16(); // cbSize
                            br.ReadUInt16(); // validBitsPerSample
                            br.ReadUInt32(); // channelMask
                            var subFormat = br.ReadUInt32();
                            formatTag = (int)(subFormat & 0xFFFF);
                        }
                    }
                    else if (id == "data")
                    {
                        dataOffset = payloadStart;
                        dataSize = Math.Min(size, (long)Math.Max(0, fs.Length - payloadStart));
                        if (formatTag != 0)
                            break;
                    }
                    else if (id == "smpl" && size >= 36)
                    {
                        br.ReadUInt32(); // Manufacturer
                        br.ReadUInt32(); // Product
                        br.ReadUInt32(); // SamplePeriod
                        br.ReadUInt32(); // MIDIUnityNote
                        br.ReadUInt32(); // MIDIPitchFraction
                        br.ReadUInt32(); // SMPTEFormat
                        br.ReadUInt32(); // SMPTEOffset
                        var numLoops = br.ReadUInt32();
                        if (numLoops > 0 && size >= 36 + 24)
                        {
                            br.ReadUInt32(); // CuePointID
                            var type = br.ReadUInt32();
                            var start = br.ReadUInt32();
                            var end = br.ReadUInt32();
                            if (type == 0 && end > start)
                            {
                                loopStartFrame = start;
                                loopEndFrame = end;
                            }
                        }
                    }

                    if (next <= payloadStart)
                        break;
                    fs.Position = Math.Min(next, fs.Length);
                }

                if (dataOffset < 0 || channels <= 0 || sampleRate <= 0 || bitsPerSample <= 0)
                    return null;

                int bytesPerSample = bitsPerSample / 8;
                if (bytesPerSample <= 0)
                    return null;
                if (formatTag != 1 && formatTag != 3)
                    return null;
                if (formatTag == 3 && bytesPerSample != 4 && bytesPerSample != 8)
                    return null;

                int frameBytes = channels * bytesPerSample;
                if (frameBytes <= 0)
                    return null;
                int frameCount = (int)(dataSize / frameBytes);
                if (frameCount <= 0)
                    return new TtPcmData(sampleRate, channels, new float[0]);

                fs.Position = dataOffset;
                var raw = new byte[frameCount * frameBytes];
                int read = 0;
                while (read < raw.Length)
                {
                    int n = fs.Read(raw, read, raw.Length - read);
                    if (n <= 0)
                        break;
                    read += n;
                }
                frameCount = read / frameBytes;
                var samples = new float[frameCount * channels];

                int si = 0;
                if (formatTag == 1)
                {
                    switch (bitsPerSample)
                    {
                        case 8:
                            for (int i = 0; i < read; ++i)
                                samples[si++] = (raw[i] - 128) / 128.0f;
                            break;
                        case 16:
                            for (int i = 0; i + 1 < read; i += 2)
                            {
                                short s = (short)(raw[i] | (raw[i + 1] << 8));
                                samples[si++] = s / 32768.0f;
                            }
                            break;
                        case 24:
                            for (int i = 0; i + 2 < read; i += 3)
                            {
                                int s = raw[i] | (raw[i + 1] << 8) | ((sbyte)raw[i + 2] << 16);
                                samples[si++] = s / 8388608.0f;
                            }
                            break;
                        case 32:
                            for (int i = 0; i + 3 < read; i += 4)
                            {
                                int s = BitConverter.ToInt32(raw, i);
                                samples[si++] = s / 2147483648.0f;
                            }
                            break;
                    }
                }
                else
                {
                    if (bitsPerSample == 32)
                    {
                        for (int i = 0; i + 3 < read; i += 4)
                            samples[si++] = BitConverter.ToSingle(raw, i);
                    }
                    else if (bitsPerSample == 64)
                    {
                        for (int i = 0; i + 7 < read; i += 8)
                            samples[si++] = (float)BitConverter.ToDouble(raw, i);
                    }
                }
                if (si != samples.Length)
                    Array.Resize(ref samples, si);
                return new TtPcmData(sampleRate, channels, samples);
            }
        }
        #endregion WAV

        #region OGG / MP3 / FLAC
        static TtPcmData DecodeOgg(string path)
        {
            try
            {
                using (var reader = new NVorbis.VorbisReader(path))
                {
                    var channels = reader.Channels;
                    var sampleRate = reader.SampleRate;
                    if (channels <= 0 || sampleRate <= 0)
                        return null;
                    var all = new List<float>();
                    var buf = new float[4096 * Math.Max(1, channels)];
                    while (true)
                    {
                        int read = reader.ReadSamples(buf, 0, buf.Length);
                        if (read <= 0)
                            break;
                        for (int i = 0; i < read; ++i)
                            all.Add(buf[i]);
                    }
                    return new TtPcmData(sampleRate, channels, all.ToArray());
                }
            }
            catch (Exception ex)
            {
                Profiler.Log.WriteException(ex);
                return null;
            }
        }

        static TtPcmData DecodeMp3(string path)
        {
            try
            {
                using (var reader = new NLayer.MpegFile(path))
                {
                    var channels = reader.Channels;
                    var sampleRate = reader.SampleRate;
                    if (channels <= 0 || sampleRate <= 0)
                        return null;
                    var all = new List<float>();
                    var buf = new float[4096 * Math.Max(1, channels)];
                    while (true)
                    {
                        int read = reader.ReadSamples(buf, 0, buf.Length);
                        if (read <= 0)
                            break;
                        for (int i = 0; i < read; ++i)
                            all.Add(buf[i]);
                    }
                    return new TtPcmData(sampleRate, channels, all.ToArray());
                }
            }
            catch (Exception ex)
            {
                Profiler.Log.WriteException(ex);
                return null;
            }
        }

        static TtPcmData DecodeFlac(string path)
        {
            try
            {
                using (var fs = File.OpenRead(path))
                using (var decoder = new PureFlac.FlacStreamDecoder(fs, true))
                {
                    var channels = decoder.Channels;
                    var sampleRate = decoder.SampleRate;
                    var bps = decoder.BitsPerSample;
                    if (channels <= 0 || sampleRate <= 0)
                        return null;
                    if (bps != 8 && bps != 16 && bps != 24 && bps != 32)
                        bps = 16;
                    var bytesPerSample = bps / 8;
                    var all = new List<float>();
                    var raw = new byte[8192 * bytesPerSample];
                    while (true)
                    {
                        int read = decoder.Read(raw, 0, raw.Length);
                        if (read <= 0)
                            break;
                        int whole = read - (read % bytesPerSample);
                        for (int i = 0; i < whole; i += bytesPerSample)
                        {
                            switch (bps)
                            {
                                case 8:
                                    all.Add((raw[i] - 128) / 128.0f);
                                    break;
                                case 16:
                                    all.Add((short)(raw[i] | (raw[i + 1] << 8)) / 32768.0f);
                                    break;
                                case 24:
                                    {
                                        int s = raw[i] | (raw[i + 1] << 8) | ((sbyte)raw[i + 2] << 16);
                                        all.Add(s / 8388608.0f);
                                        break;
                                    }
                                case 32:
                                    all.Add(BitConverter.ToInt32(raw, i) / 2147483648.0f);
                                    break;
                            }
                        }
                    }
                    return new TtPcmData(sampleRate, channels, all.ToArray());
                }
            }
            catch (Exception ex)
            {
                Profiler.Log.WriteException(ex);
                return null;
            }
        }
        #endregion OGG / MP3 / FLAC
    }
}
