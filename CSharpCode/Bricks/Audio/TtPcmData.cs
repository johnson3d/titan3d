using System;
using System.Collections.Generic;

namespace EngineNS.Audio
{
    /// <summary>
    /// 解码后的浮点 PCM 数据。声道交错存放 (L,R,L,R,... 或单声道), 取值范围 [-1,1]。
    /// 运行时解码 (WAV/OGG/MP3/FLAC)、混音器的采样源、编辑器的波形裁剪/淡变/增益
    /// 都以它为中心; 它本身不依赖任何引擎子系统, 测试可直接构造。
    /// </summary>
    public class TtPcmData
    {
        public int SampleRate { get; private set; }
        public int Channels { get; private set; }
        /// <summary>交错采样, 长度 = FrameCount * Channels</summary>
        public float[] Samples { get; private set; }

        public int FrameCount
        {
            get { return Channels > 0 ? Samples.Length / Channels : 0; }
        }
        public double DurationSeconds
        {
            get { return SampleRate > 0 ? (double)FrameCount / SampleRate : 0.0; }
        }

        public TtPcmData(int sampleRate, int channels, float[] interleaved)
        {
            if (channels <= 0)
                throw new ArgumentOutOfRangeException(nameof(channels));
            if (sampleRate <= 0)
                throw new ArgumentOutOfRangeException(nameof(sampleRate));
            if (interleaved == null)
                throw new ArgumentNullException(nameof(interleaved));
            SampleRate = sampleRate;
            Channels = channels;
            Samples = interleaved;
        }

        public float GetSample(int frame, int channel)
        {
            return Samples[frame * Channels + channel];
        }
        public void SetSample(int frame, int channel, float value)
        {
            Samples[frame * Channels + channel] = value;
        }

        public TtPcmData Clone()
        {
            var copy = new float[Samples.Length];
            Array.Copy(Samples, copy, Samples.Length);
            return new TtPcmData(SampleRate, Channels, copy);
        }

        /// <summary>整段数据的绝对值峰值</summary>
        public float GetPeak()
        {
            float peak = 0.0f;
            for (int i = 0; i < Samples.Length; ++i)
            {
                var a = Math.Abs(Samples[i]);
                if (a > peak)
                    peak = a;
            }
            return peak;
        }

        public void ApplyGain(float gain)
        {
            for (int i = 0; i < Samples.Length; ++i)
            {
                var v = Samples[i] * gain;
                if (v > 1.0f) v = 1.0f;
                else if (v < -1.0f) v = -1.0f;
                Samples[i] = v;
            }
        }
        /// <summary>把峰值缩放到 targetPeak, 静音数据不处理</summary>
        public void Normalize(float targetPeak = 0.99f)
        {
            var peak = GetPeak();
            if (peak < 1e-6f)
                return;
            ApplyGain(targetPeak / peak);
        }
        /// <summary>线性淡入 (前 frames 帧)</summary>
        public void FadeIn(int frames)
        {
            if (frames <= 0)
                return;
            var n = Math.Min(frames, FrameCount);
            for (int f = 0; f < n; ++f)
            {
                var gain = (float)f / (float)frames;
                var baseIdx = f * Channels;
                for (int c = 0; c < Channels; ++c)
                    Samples[baseIdx + c] *= gain;
            }
        }
        /// <summary>线性淡出 (后 frames 帧)</summary>
        public void FadeOut(int frames)
        {
            if (frames <= 0)
                return;
            var n = Math.Min(frames, FrameCount);
            var total = FrameCount;
            for (int i = 0; i < n; ++i)
            {
                var f = total - 1 - i;
                var gain = (float)i / (float)frames;
                var baseIdx = f * Channels;
                for (int c = 0; c < Channels; ++c)
                    Samples[baseIdx + c] *= gain;
            }
        }
        /// <summary>截取 [startFrame, endFrame) 生成新数据</summary>
        public TtPcmData Slice(int startFrame, int endFrame)
        {
            var total = FrameCount;
            startFrame = Math.Clamp(startFrame, 0, total);
            endFrame = Math.Clamp(endFrame, startFrame, total);
            var count = (endFrame - startFrame) * Channels;
            var data = new float[count];
            if (count > 0)
                Array.Copy(Samples, startFrame * Channels, data, 0, count);
            return new TtPcmData(SampleRate, Channels, data);
        }

        /// <summary>混成单声道 (所有声道取平均), 用于波形显示或分析</summary>
        public float[] ToMono()
        {
            var frames = FrameCount;
            var mono = new float[frames];
            var inv = 1.0f / Channels;
            for (int f = 0; f < frames; ++f)
            {
                float sum = 0.0f;
                var baseIdx = f * Channels;
                for (int c = 0; c < Channels; ++c)
                    sum += Samples[baseIdx + c];
                mono[f] = sum * inv;
            }
            return mono;
        }

        /// <summary>
        /// 预计算波形包络供编辑器绘制: 把整段数据分成 bucketCount 个桶,
        /// outMin/outMax[bucket] 是该桶内所有声道采样值的负/正峰值 (outMin&lt;=0, outMax&gt;=0)。
        /// </summary>
        public void ComputePeakEnvelope(int bucketCount, float[] outMin, float[] outMax)
        {
            if (bucketCount <= 0)
                return;
            if (outMin == null || outMax == null || outMin.Length < bucketCount || outMax.Length < bucketCount)
                throw new ArgumentException("envelope buffers too small");

            var frames = FrameCount;
            for (int b = 0; b < bucketCount; ++b)
            {
                outMin[b] = 0.0f;
                outMax[b] = 0.0f;
            }
            if (frames == 0)
                return;

            for (int b = 0; b < bucketCount; ++b)
            {
                var startFrame = (int)((long)b * frames / bucketCount);
                var endFrame = (int)((long)(b + 1) * frames / bucketCount);
                if (endFrame <= startFrame)
                    endFrame = startFrame + 1;
                if (endFrame > frames)
                    endFrame = frames;
                float lo = 0.0f, hi = 0.0f;
                for (int f = startFrame; f < endFrame; ++f)
                {
                    var baseIdx = f * Channels;
                    for (int c = 0; c < Channels; ++c)
                    {
                        var v = Samples[baseIdx + c];
                        if (v < lo) lo = v;
                        if (v > hi) hi = v;
                    }
                }
                outMin[b] = lo;
                outMax[b] = hi;
            }
        }

        /// <summary>
        /// 声道数超过 maxChannels 时混成目标声道数。&gt;2 声道按常见布局混:
        /// L = ch0 + 0.707*中置 + 偶声道, R = ch1 + 0.707*中置 + 奇声道。
        /// </summary>
        public TtPcmData DownmixTo(int maxChannels)
        {
            if (Channels <= maxChannels)
                return this;
            if (maxChannels <= 0)
                maxChannels = 1;
            if (maxChannels > 2)
                maxChannels = 2;

            var frames = FrameCount;
            var result = new float[frames * maxChannels];
            if (maxChannels == 1)
            {
                var inv = 1.0f / Channels;
                for (int f = 0; f < frames; ++f)
                {
                    float sum = 0.0f;
                    var baseIdx = f * Channels;
                    for (int c = 0; c < Channels; ++c)
                        sum += Samples[baseIdx + c];
                    result[f] = sum * inv;
                }
                return new TtPcmData(SampleRate, 1, result);
            }

            const float centerGain = 0.70710678f;
            for (int f = 0; f < frames; ++f)
            {
                var baseIdx = f * Channels;
                float l = Samples[baseIdx];
                float r = Samples[baseIdx + 1];
                if (Channels >= 3)
                {
                    l += Samples[baseIdx + 2] * centerGain;
                    r += Samples[baseIdx + 2] * centerGain;
                }
                for (int c = 3; c < Channels; ++c)
                {
                    if ((c & 1) == 0)
                        l += Samples[baseIdx + c] * 0.5f;
                    else
                        r += Samples[baseIdx + c] * 0.5f;
                }
                result[f * 2] = l;
                result[f * 2 + 1] = r;
            }
            return new TtPcmData(SampleRate, 2, result);
        }
    }
}
