using System;
using System.Collections.Generic;
using System.Threading;

namespace EngineNS.Audio
{
    /// <summary>一次 Play 的参数。字段是初始值, 播放中通过 TtAudioVoiceHandle 修改。</summary>
    public class TtAudioPlayDesc
    {
        public EAudioBus Bus = EAudioBus.SFX;
        public float Volume = 1.0f;
        public float Pitch = 1.0f;
        public bool Loop = false;
        /// <summary>true 时只按 desc 的 Loop/LoopStartFrame/LoopEndFrame 播放, 忽略 wave 自带的 bLoop 与循环区 (编辑器试听切换预览循环用)</summary>
        public bool IgnoreWaveLoop = false;
        /// <summary>循环起点 (帧); 0 表示开头。wave 自带循环区时以 wave 为准</summary>
        public long LoopStartFrame = 0;
        /// <summary>循环终点 (帧, 不含); 0 表示到末尾</summary>
        public long LoopEndFrame = 0;
        public double StartFrame = 0;
        public bool Spatialized = false;
        public Vector3 Position = new Vector3(0, 0, 0);
        public TtSoundAttenuation Attenuation = null;
        public int Priority = 0;
        public float FadeInSeconds = 0f;
    }

    /// <summary>
    /// 播放句柄。只记录 (混音器, 槽位, 代际), 槽位被回收复用后老句柄的所有操作都变成安全 no-op,
    /// 状态查询直接问混音器, 所以音频线程自然结束时这里立刻能看到 Stopped。
    /// </summary>
    public class TtAudioVoiceHandle
    {
        public TtAudioMixer Mixer { get; }
        public int Slot { get; }
        public int Generation { get; }
        /// <summary>在主线程 DrainEvents 时回调; 不用回调也可以每帧轮询 IsActive/State</summary>
        public Action<TtAudioVoiceHandle, EAudioStopReason> OnStopped;

        internal TtAudioVoiceHandle(TtAudioMixer mixer, int slot, int generation)
        {
            Mixer = mixer;
            Slot = slot;
            Generation = generation;
        }

        public bool IsActive => Mixer != null && Mixer.IsHandleValid(this);
        public EAudioPlayState State => Mixer != null ? Mixer.GetHandleState(this) : EAudioPlayState.Stopped;
        public bool IsPlaying => State == EAudioPlayState.Playing;
        public bool IsPaused => State == EAudioPlayState.Paused;

        public float Volume
        {
            get => Mixer != null ? Mixer.GetHandleVolume(this) : 0.0f;
            set => Mixer?.SetHandleVolume(this, value);
        }
        public float Pitch
        {
            get => Mixer != null ? Mixer.GetHandlePitch(this) : 1.0f;
            set => Mixer?.SetHandlePitch(this, value);
        }
        public EAudioBus Bus
        {
            get => Mixer != null ? Mixer.GetHandleBus(this) : EAudioBus.SFX;
            set => Mixer?.SetHandleBus(this, value);
        }
        public bool Spatialized
        {
            get => Mixer != null && Mixer.GetHandleSpatialized(this);
            set => Mixer?.SetHandleSpatialized(this, value);
        }
        public Vector3 Position
        {
            get => Mixer != null ? Mixer.GetHandlePosition(this) : new Vector3(0, 0, 0);
            set => Mixer?.SetHandlePosition(this, value);
        }
        public double PositionSeconds
        {
            get => Mixer != null ? Mixer.GetHandlePositionSeconds(this) : 0.0;
            set => Mixer?.SeekHandleSeconds(this, value);
        }
        public int Priority
        {
            get => Mixer != null ? Mixer.GetHandlePriority(this) : 0;
            set => Mixer?.SetHandlePriority(this, value);
        }

        public void SetAttenuation(TtSoundAttenuation attenuation)
        {
            Mixer?.SetHandleAttenuation(this, attenuation);
        }
        public void Pause()
        {
            Mixer?.PauseHandle(this);
        }
        public void Resume()
        {
            Mixer?.ResumeHandle(this);
        }
        public void Stop(float fadeOutSeconds = 0.0f)
        {
            Mixer?.StopHandle(this, fadeOutSeconds);
        }
    }

    /// <summary>
    /// 软件混音器: 固定 64 个 voice 槽, 5 条总线 (Master/Music/SFX/Voice/UI), 线性重采样 + 音高,
    /// 循环区间, 3D 距离衰减 + 等功率声像, 进出淡变与音量平滑。
    ///
    /// 线程模型: 主线程调控制接口, 音频线程调 Render, 两者都用同一把 mLock 保护状态;
    /// Render 内不做任何托管堆分配 (缓冲/曲线表/停止事件环形队列全部预分配),
    /// 自然播完/抢占/淡出结束通过环形队列交给主线程 DrainEvents 回调。
    /// </summary>
    public class TtAudioMixer : IDisposable
    {
        public const int MaxVoices = 64;
        public const int BusCount = (int)EAudioBus.Count;
        public const int OutputChannels = 2;
        public const int DefaultOutputSampleRate = 48000;
        public const int CurveResolution = 64;

        const int MaxBlockFrames = 1024;
        const int StopEventCapacity = 1024;
        const float DefaultAttackSeconds = 0.003f;
        const float VolumeSmoothFactor = 0.01f;
        const float Sqrt2 = 1.41421356f;

        class Voice
        {
            public bool Active;
            public int Generation;
            public TtAudioVoiceHandle Handle;
            public float[] Samples;
            public int SourceChannels;
            public int SourceFrames;
            public int SourceSampleRate;
            public double Step;
            public double Position;
            public bool Loop;
            public double LoopStart;
            public double LoopEnd;
            public int Bus;
            public float Volume;
            public float SmoothedVolume;
            public float Pitch;
            public int Priority;
            public long StartOrder;
            public bool Paused;
            public bool Spatialized;
            public float PosX, PosY, PosZ;
            public float InnerRadius, FalloffDistance, Rolloff, MinGain;
            public EAudioAttenuationMode AttenMode;
            public bool UseCurveTable;
            public float CurveMaxDistance;
            public readonly float[] CurveTable = new float[CurveResolution];
            public bool Stopping;
            public int StopFadeRemaining;
            public int StopFadeTotal;
            public int AttackRemaining;
            public int AttackTotal;
            public float LastPeak;
        }

        struct StopEvent
        {
            public TtAudioVoiceHandle Handle;
            public int Generation;
            public EAudioStopReason Reason;
        }

        readonly object mLock = new object();
        readonly Voice[] mVoices = new Voice[MaxVoices];
        readonly float[] mBlock = new float[MaxBlockFrames * OutputChannels];
        readonly float[] mBaseVolume = new float[BusCount];
        readonly bool[] mBaseMute = new bool[BusCount];
        readonly bool[] mBaseSolo = new bool[BusCount];
        readonly float[] mOverrideScale = new float[BusCount];
        readonly float[] mEffectiveBusGain = new float[BusCount];
        readonly float[] mBusPeak = new float[BusCount];
        readonly StopEvent[] mStopEvents = new StopEvent[StopEventCapacity];
        readonly List<StopEvent> mDrainBuffer = new List<StopEvent>(StopEventCapacity);
        int mEventHead;
        int mEventCount;
        int mNextGeneration = 1;
        long mNextStartOrder = 1;
        float mMasterPeak;
        TtAudioListener mListener = TtAudioListener.Default;
        bool mDisposed;

        public int OutputSampleRate { get; }

        public TtAudioMixer(int outputSampleRate = DefaultOutputSampleRate)
        {
            if (outputSampleRate <= 0)
                throw new ArgumentOutOfRangeException(nameof(outputSampleRate));
            OutputSampleRate = outputSampleRate;
            for (int i = 0; i < MaxVoices; ++i)
                mVoices[i] = new Voice();
            for (int i = 0; i < BusCount; ++i)
            {
                mBaseVolume[i] = 1.0f;
                mOverrideScale[i] = 1.0f;
                mEffectiveBusGain[i] = 1.0f;
            }
        }

        #region Play
        /// <summary>
        /// 直接播一个 SoundWave。desc 的 Volume/Pitch 会乘上 wave 的默认值;
        /// wave 自带的循环区间生效时优先于 desc 的循环区间。
        /// </summary>
        public TtAudioVoiceHandle Play(TtSoundWave wave, TtAudioPlayDesc desc = null)
        {
            if (wave == null || wave.PcmData == null)
                return null;
            var pcm = wave.PcmData;
            var bus = desc != null ? desc.Bus : wave.DefaultBus;
            desc = desc ?? new TtAudioPlayDesc();

            var volume = Math.Clamp(desc.Volume, 0.0f, 4.0f) * Math.Max(0.0f, wave.DefaultVolume);
            var pitch = Math.Clamp((desc.Pitch <= 0f ? 1.0f : desc.Pitch) * (wave.DefaultPitch <= 0f ? 1.0f : wave.DefaultPitch), 0.05f, 8.0f);
            var loop = desc.IgnoreWaveLoop ? desc.Loop : (desc.Loop || wave.bLoop);
            double loopStart = 0;
            double loopEnd = pcm.FrameCount;
            if (!desc.IgnoreWaveLoop && wave.HasValidLoop)
            {
                loopStart = wave.EffectiveLoopStartFrame;
                loopEnd = wave.EffectiveLoopEndFrame;
            }
            else if (desc.LoopEndFrame > desc.LoopStartFrame)
            {
                loopStart = desc.LoopStartFrame;
                loopEnd = desc.LoopEndFrame;
            }
            return PlayInternal(pcm.Samples, pcm.Channels, pcm.FrameCount, pcm.SampleRate,
                volume, pitch, bus, loop, loopStart, loopEnd, desc.StartFrame,
                desc.Spatialized, in desc.Position, desc.Attenuation, desc.Priority, desc.FadeInSeconds);
        }

        /// <summary>低层入口: 直接播一段 PCM (测试与合成音用), 不叠加 SoundWave 默认参数</summary>
        public TtAudioVoiceHandle Play(TtPcmData pcm, TtAudioPlayDesc desc = null)
        {
            if (pcm == null || pcm.FrameCount <= 0)
                return null;
            desc = desc ?? new TtAudioPlayDesc();
            var volume = Math.Clamp(desc.Volume, 0.0f, 4.0f);
            var pitch = Math.Clamp(desc.Pitch <= 0f ? 1.0f : desc.Pitch, 0.05f, 8.0f);
            double loopStart = 0;
            double loopEnd = pcm.FrameCount;
            if (desc.LoopEndFrame > desc.LoopStartFrame)
            {
                loopStart = desc.LoopStartFrame;
                loopEnd = desc.LoopEndFrame;
            }
            return PlayInternal(pcm.Samples, pcm.Channels, pcm.FrameCount, pcm.SampleRate,
                volume, pitch, desc.Bus, desc.Loop, loopStart, loopEnd, desc.StartFrame,
                desc.Spatialized, in desc.Position, desc.Attenuation, desc.Priority, desc.FadeInSeconds);
        }

        TtAudioVoiceHandle PlayInternal(float[] samples, int channels, int frames, int sampleRate,
            float volume, float pitch, EAudioBus bus, bool loop, double loopStart, double loopEnd, double startFrame,
            bool spatialized, in Vector3 position, TtSoundAttenuation attenuation, int priority, float fadeInSeconds)
        {
            if (samples == null || channels <= 0 || frames <= 0 || sampleRate <= 0)
                return null;

            if (loop)
            {
                loopStart = Math.Clamp(loopStart, 0.0, frames - 1.0);
                loopEnd = Math.Clamp(loopEnd, loopStart + 1.0, frames);
            }
            else
            {
                loopStart = 0.0;
                loopEnd = frames;
            }

            lock (mLock)
            {
                if (mDisposed)
                    return null;

                int slot = FindVoiceSlotLocked(out bool steal);
                if (slot < 0)
                    return null;
                var v = mVoices[slot];
                if (steal && v.Active)
                {
                    DeactivateVoiceLocked(v, EAudioStopReason.Stolen);
                }

                int generation = mNextGeneration++;
                if (mNextGeneration <= 0)
                    mNextGeneration = 1;

                v.Active = true;
                v.Generation = generation;
                v.Samples = samples;
                v.SourceChannels = channels > 2 ? 2 : channels;
                v.SourceFrames = frames;
                v.SourceSampleRate = sampleRate;
                v.Pitch = pitch;
                v.Step = (double)sampleRate / OutputSampleRate * pitch;
                v.Loop = loop;
                v.LoopStart = loopStart;
                v.LoopEnd = loopEnd;
                var start = Math.Clamp(startFrame, 0.0, (double)frames);
                if (loop && start >= loopEnd)
                {
                    var len = loopEnd - loopStart;
                    start = loopStart + (start - loopStart) % len;
                }
                v.Position = start;
                v.Bus = Math.Clamp((int)bus, 0, BusCount - 1);
                v.Volume = volume;
                v.SmoothedVolume = volume;
                v.Priority = priority;
                v.StartOrder = mNextStartOrder++;
                v.Paused = false;
                v.Stopping = false;
                v.StopFadeRemaining = 0;
                v.StopFadeTotal = 0;
                var attackSec = fadeInSeconds > 0f ? fadeInSeconds : DefaultAttackSeconds;
                v.AttackTotal = Math.Max(1, (int)Math.Round(attackSec * OutputSampleRate));
                v.AttackRemaining = v.AttackTotal;
                v.LastPeak = 0.0f;
                v.Spatialized = spatialized;
                v.PosX = position.X;
                v.PosY = position.Y;
                v.PosZ = position.Z;
                ApplyAttenuationLocked(v, attenuation);

                var handle = new TtAudioVoiceHandle(this, slot, generation);
                v.Handle = handle;
                return handle;
            }
        }

        int FindVoiceSlotLocked(out bool steal)
        {
            steal = false;
            for (int i = 0; i < MaxVoices; ++i)
            {
                if (!mVoices[i].Active)
                    return i;
            }
            // 满了: 抢优先级最低的, 同优先级抢最早开始的那个
            int victim = -1;
            int victimPriority = int.MaxValue;
            long victimOrder = long.MaxValue;
            for (int i = 0; i < MaxVoices; ++i)
            {
                var v = mVoices[i];
                if (v.Priority < victimPriority || (v.Priority == victimPriority && v.StartOrder < victimOrder))
                {
                    victim = i;
                    victimPriority = v.Priority;
                    victimOrder = v.StartOrder;
                }
            }
            steal = true;
            return victim;
        }

        void ApplyAttenuationLocked(Voice v, TtSoundAttenuation attenuation)
        {
            v.UseCurveTable = false;
            v.CurveMaxDistance = 0.0f;
            v.InnerRadius = 1.0f;
            v.FalloffDistance = 20.0f;
            v.Rolloff = 1.0f;
            v.MinGain = 0.0f;
            v.AttenMode = EAudioAttenuationMode.Logarithmic;
            if (attenuation == null)
                return;

            if (attenuation.Points != null && attenuation.Points.Count > 0)
            {
                float maxDist = 0.0f;
                for (int i = 0; i < attenuation.Points.Count; ++i)
                {
                    var p = attenuation.Points[i];
                    if (p != null && p.Distance > maxDist)
                        maxDist = p.Distance;
                }
                var outer = attenuation.InnerRadius + attenuation.FalloffDistance;
                if (attenuation.FalloffDistance > 0.0f && outer > maxDist)
                    maxDist = outer;
                if (maxDist <= 1e-4f)
                    maxDist = 1.0f;
                v.UseCurveTable = true;
                v.CurveMaxDistance = maxDist;
                v.MinGain = attenuation.MinGain;
                attenuation.SampleCurve(maxDist, CurveResolution, v.CurveTable);
                return;
            }

            v.AttenMode = attenuation.Mode;
            v.InnerRadius = attenuation.InnerRadius;
            v.FalloffDistance = attenuation.FalloffDistance;
            v.Rolloff = attenuation.Rolloff;
            v.MinGain = attenuation.MinGain;
        }
        #endregion Play

        #region Mixer control
        public void SetBaseVolume(EAudioBus bus, float volume)
        {
            var idx = (int)bus;
            if (idx < 0 || idx >= BusCount)
                return;
            lock (mLock)
            {
                mBaseVolume[idx] = Math.Clamp(volume, 0.0f, 2.0f);
            }
        }
        public float GetBaseVolume(EAudioBus bus)
        {
            var idx = (int)bus;
            if (idx < 0 || idx >= BusCount)
                return 1.0f;
            lock (mLock)
            {
                return mBaseVolume[idx];
            }
        }
        public void SetBaseMute(EAudioBus bus, bool mute)
        {
            var idx = (int)bus;
            if (idx < 0 || idx >= BusCount)
                return;
            lock (mLock)
            {
                mBaseMute[idx] = mute;
            }
        }
        public bool GetBaseMute(EAudioBus bus)
        {
            var idx = (int)bus;
            if (idx < 0 || idx >= BusCount)
                return false;
            lock (mLock)
            {
                return mBaseMute[idx];
            }
        }
        public void SetBaseSolo(EAudioBus bus, bool solo)
        {
            var idx = (int)bus;
            if (idx < 0 || idx >= BusCount)
                return;
            lock (mLock)
            {
                mBaseSolo[idx] = solo;
            }
        }
        public bool GetBaseSolo(EAudioBus bus)
        {
            var idx = (int)bus;
            if (idx < 0 || idx >= BusCount)
                return false;
            lock (mLock)
            {
                return mBaseSolo[idx];
            }
        }
        /// <summary>音量区叠加的每总线倍率 (0~1), 与混音台基础音量相乘</summary>
        public void SetBusOverride(EAudioBus bus, float scale)
        {
            var idx = (int)bus;
            if (idx < 0 || idx >= BusCount)
                return;
            lock (mLock)
            {
                mOverrideScale[idx] = Math.Clamp(scale, 0.0f, 1.0f);
            }
        }
        public void ClearBusOverrides()
        {
            lock (mLock)
            {
                for (int i = 0; i < BusCount; ++i)
                    mOverrideScale[i] = 1.0f;
            }
        }
        public void SetListener(in TtAudioListener listener)
        {
            lock (mLock)
            {
                mListener = listener;
            }
        }
        public TtAudioListener GetListener()
        {
            lock (mLock)
            {
                return mListener;
            }
        }
        public int ActiveVoiceCount
        {
            get
            {
                lock (mLock)
                {
                    int count = 0;
                    for (int i = 0; i < MaxVoices; ++i)
                    {
                        if (mVoices[i].Active)
                            ++count;
                    }
                    return count;
                }
            }
        }
        public void GetBusPeaks(float[] peaks)
        {
            if (peaks == null)
                return;
            lock (mLock)
            {
                var n = Math.Min(peaks.Length, BusCount);
                for (int i = 0; i < n; ++i)
                    peaks[i] = mBusPeak[i];
            }
        }
        public float GetMasterPeak()
        {
            lock (mLock)
            {
                return mMasterPeak;
            }
        }
        #endregion Mixer control

        #region Handle operations
        internal bool IsHandleValid(TtAudioVoiceHandle handle)
        {
            if (handle == null || !ReferenceEquals(handle.Mixer, this))
                return false;
            lock (mLock)
            {
                return IsHandleValidLocked(handle);
            }
        }
        bool IsHandleValidLocked(TtAudioVoiceHandle handle)
        {
            if (mDisposed || handle == null)
                return false;
            if (handle.Slot < 0 || handle.Slot >= MaxVoices)
                return false;
            var v = mVoices[handle.Slot];
            return v.Active && v.Generation == handle.Generation;
        }
        internal EAudioPlayState GetHandleState(TtAudioVoiceHandle handle)
        {
            lock (mLock)
            {
                if (!IsHandleValidLocked(handle))
                    return EAudioPlayState.Stopped;
                return mVoices[handle.Slot].Paused ? EAudioPlayState.Paused : EAudioPlayState.Playing;
            }
        }
        internal float GetHandleVolume(TtAudioVoiceHandle handle)
        {
            lock (mLock)
            {
                return IsHandleValidLocked(handle) ? mVoices[handle.Slot].Volume : 0.0f;
            }
        }
        internal void SetHandleVolume(TtAudioVoiceHandle handle, float volume)
        {
            lock (mLock)
            {
                if (!IsHandleValidLocked(handle))
                    return;
                mVoices[handle.Slot].Volume = Math.Clamp(volume, 0.0f, 4.0f);
            }
        }
        internal float GetHandlePitch(TtAudioVoiceHandle handle)
        {
            lock (mLock)
            {
                return IsHandleValidLocked(handle) ? mVoices[handle.Slot].Pitch : 1.0f;
            }
        }
        internal void SetHandlePitch(TtAudioVoiceHandle handle, float pitch)
        {
            lock (mLock)
            {
                if (!IsHandleValidLocked(handle))
                    return;
                var v = mVoices[handle.Slot];
                v.Pitch = Math.Clamp(pitch <= 0f ? 0.05f : pitch, 0.05f, 8.0f);
                v.Step = (double)v.SourceSampleRate / OutputSampleRate * v.Pitch;
            }
        }
        internal EAudioBus GetHandleBus(TtAudioVoiceHandle handle)
        {
            lock (mLock)
            {
                return IsHandleValidLocked(handle) ? (EAudioBus)mVoices[handle.Slot].Bus : EAudioBus.SFX;
            }
        }
        internal void SetHandleBus(TtAudioVoiceHandle handle, EAudioBus bus)
        {
            var idx = (int)bus;
            if (idx < 0 || idx >= BusCount)
                return;
            lock (mLock)
            {
                if (!IsHandleValidLocked(handle))
                    return;
                mVoices[handle.Slot].Bus = idx;
            }
        }
        internal bool GetHandleSpatialized(TtAudioVoiceHandle handle)
        {
            lock (mLock)
            {
                return IsHandleValidLocked(handle) && mVoices[handle.Slot].Spatialized;
            }
        }
        internal void SetHandleSpatialized(TtAudioVoiceHandle handle, bool spatialized)
        {
            lock (mLock)
            {
                if (!IsHandleValidLocked(handle))
                    return;
                mVoices[handle.Slot].Spatialized = spatialized;
            }
        }
        internal Vector3 GetHandlePosition(TtAudioVoiceHandle handle)
        {
            lock (mLock)
            {
                if (!IsHandleValidLocked(handle))
                    return new Vector3(0, 0, 0);
                var v = mVoices[handle.Slot];
                return new Vector3(v.PosX, v.PosY, v.PosZ);
            }
        }
        internal void SetHandlePosition(TtAudioVoiceHandle handle, Vector3 position)
        {
            lock (mLock)
            {
                if (!IsHandleValidLocked(handle))
                    return;
                var v = mVoices[handle.Slot];
                v.PosX = position.X;
                v.PosY = position.Y;
                v.PosZ = position.Z;
            }
        }
        internal double GetHandlePositionSeconds(TtAudioVoiceHandle handle)
        {
            lock (mLock)
            {
                if (!IsHandleValidLocked(handle))
                    return 0.0;
                var v = mVoices[handle.Slot];
                return v.SourceSampleRate > 0 ? v.Position / v.SourceSampleRate : 0.0;
            }
        }
        internal void SeekHandleSeconds(TtAudioVoiceHandle handle, double seconds)
        {
            lock (mLock)
            {
                if (!IsHandleValidLocked(handle))
                    return;
                var v = mVoices[handle.Slot];
                var frame = Math.Clamp(seconds * v.SourceSampleRate, 0.0, (double)v.SourceFrames);
                v.Position = frame;
            }
        }
        internal int GetHandlePriority(TtAudioVoiceHandle handle)
        {
            lock (mLock)
            {
                return IsHandleValidLocked(handle) ? mVoices[handle.Slot].Priority : 0;
            }
        }
        internal void SetHandlePriority(TtAudioVoiceHandle handle, int priority)
        {
            lock (mLock)
            {
                if (!IsHandleValidLocked(handle))
                    return;
                mVoices[handle.Slot].Priority = priority;
            }
        }
        internal void SetHandleAttenuation(TtAudioVoiceHandle handle, TtSoundAttenuation attenuation)
        {
            lock (mLock)
            {
                if (!IsHandleValidLocked(handle))
                    return;
                ApplyAttenuationLocked(mVoices[handle.Slot], attenuation);
            }
        }
        internal void PauseHandle(TtAudioVoiceHandle handle)
        {
            lock (mLock)
            {
                if (!IsHandleValidLocked(handle))
                    return;
                mVoices[handle.Slot].Paused = true;
            }
        }
        internal void ResumeHandle(TtAudioVoiceHandle handle)
        {
            lock (mLock)
            {
                if (!IsHandleValidLocked(handle))
                    return;
                mVoices[handle.Slot].Paused = false;
            }
        }
        internal void StopHandle(TtAudioVoiceHandle handle, float fadeOutSeconds)
        {
            lock (mLock)
            {
                if (!IsHandleValidLocked(handle))
                    return;
                var v = mVoices[handle.Slot];
                if (fadeOutSeconds <= 0.0f || mDisposed)
                {
                    DeactivateVoiceLocked(v, EAudioStopReason.Stopped);
                    return;
                }
                if (!v.Stopping)
                {
                    v.Stopping = true;
                    int total = Math.Max(1, (int)Math.Round(fadeOutSeconds * OutputSampleRate));
                    v.StopFadeTotal = total;
                    v.StopFadeRemaining = total;
                }
            }
        }
        public void StopAll(float fadeOutSeconds = 0.0f)
        {
            lock (mLock)
            {
                for (int i = 0; i < MaxVoices; ++i)
                {
                    var v = mVoices[i];
                    if (!v.Active)
                        continue;
                    if (fadeOutSeconds <= 0.0f)
                    {
                        DeactivateVoiceLocked(v, EAudioStopReason.Stopped);
                    }
                    else if (!v.Stopping)
                    {
                        v.Stopping = true;
                        int total = Math.Max(1, (int)Math.Round(fadeOutSeconds * OutputSampleRate));
                        v.StopFadeTotal = total;
                        v.StopFadeRemaining = total;
                    }
                }
            }
        }
        #endregion Handle operations

        #region Events
        void DeactivateVoiceLocked(Voice v, EAudioStopReason reason)
        {
            if (!v.Active)
                return;
            v.Active = false;
            v.Paused = false;
            v.Stopping = false;
            v.Samples = null;
            EnqueueStopEvent(v.Handle, v.Generation, reason);
            v.Handle = null;
        }
        void EnqueueStopEvent(TtAudioVoiceHandle handle, int generation, EAudioStopReason reason)
        {
            if (handle == null)
                return;
            if (mEventCount >= StopEventCapacity)
            {
                // 队列满时丢弃最老的事件, 保证音频线程永远不阻塞
                mEventHead = (mEventHead + 1) % StopEventCapacity;
                mEventCount--;
            }
            var tail = (mEventHead + mEventCount) % StopEventCapacity;
            mStopEvents[tail].Handle = handle;
            mStopEvents[tail].Generation = generation;
            mStopEvents[tail].Reason = reason;
            mEventCount++;
        }
        /// <summary>主线程调用: 把音频线程/控制接口产生的停止事件派发给各句柄的 OnStopped</summary>
        public void DrainEvents()
        {
            mDrainBuffer.Clear();
            lock (mLock)
            {
                while (mEventCount > 0)
                {
                    var evt = mStopEvents[mEventHead];
                    mStopEvents[mEventHead].Handle = null;
                    mEventHead = (mEventHead + 1) % StopEventCapacity;
                    mEventCount--;
                    mDrainBuffer.Add(evt);
                }
            }
            for (int i = 0; i < mDrainBuffer.Count; ++i)
            {
                var evt = mDrainBuffer[i];
                if (evt.Handle == null || evt.Handle.Generation != evt.Generation)
                    continue;
                var cb = evt.Handle.OnStopped;
                if (cb != null)
                    cb(evt.Handle, evt.Reason);
            }
            mDrainBuffer.Clear();
        }
        #endregion Events

        #region Rendering
        void UpdateEffectiveBusGainsLocked()
        {
            bool anySolo = false;
            for (int b = 1; b < BusCount; ++b)
            {
                if (mBaseSolo[b])
                {
                    anySolo = true;
                    break;
                }
            }
            for (int b = 0; b < BusCount; ++b)
            {
                float g = mBaseVolume[b] * mOverrideScale[b];
                if (mBaseMute[b])
                    g = 0.0f;
                if (anySolo && b != (int)EAudioBus.Master && !mBaseSolo[b])
                    g = 0.0f;
                mEffectiveBusGain[b] = g;
            }
        }

        /// <summary>音频线程入口: 输出 stereo 交错 float32。零托管分配。</summary>
        public unsafe void Render(float* output, int frameCount)
        {
            if (output == null || frameCount <= 0)
                return;
            lock (mLock)
            {
                if (mDisposed)
                {
                    for (int i = 0; i < frameCount * OutputChannels; ++i)
                        output[i] = 0.0f;
                    return;
                }
                UpdateEffectiveBusGainsLocked();
                for (int b = 0; b < BusCount; ++b)
                    mBusPeak[b] = 0.0f;
                mMasterPeak = 0.0f;

                int rendered = 0;
                while (rendered < frameCount)
                {
                    int chunk = Math.Min(MaxBlockFrames, frameCount - rendered);
                    RenderChunkLocked(chunk);
                    int sampleCount = chunk * OutputChannels;
                    float peak = 0.0f;
                    int baseIdx = rendered * OutputChannels;
                    for (int i = 0; i < sampleCount; ++i)
                    {
                        float s = mBlock[i];
                        if (s > 1.0f) s = 1.0f;
                        else if (s < -1.0f) s = -1.0f;
                        float a = s < 0.0f ? -s : s;
                        if (a > peak)
                            peak = a;
                        output[baseIdx + i] = s;
                    }
                    if (peak > mMasterPeak)
                        mMasterPeak = peak;
                    rendered += chunk;
                }
                mBusPeak[(int)EAudioBus.Master] = mMasterPeak;
            }
        }

        public void RenderToBuffer(float[] stereoInterleaved, int frameCount)
        {
            if (stereoInterleaved == null)
                throw new ArgumentNullException(nameof(stereoInterleaved));
            if (frameCount < 0 || stereoInterleaved.Length < frameCount * OutputChannels)
                throw new ArgumentException("output buffer too small", nameof(stereoInterleaved));
            unsafe
            {
                fixed (float* p = stereoInterleaved)
                {
                    Render(p, frameCount);
                }
            }
        }

        void RenderChunkLocked(int frames)
        {
            int total = frames * OutputChannels;
            for (int i = 0; i < total; ++i)
                mBlock[i] = 0.0f;

            var listener = mListener;
            var right = listener.GetRight();
            float rightX = right.X, rightY = right.Y, rightZ = right.Z;
            float listenerX = listener.Position.X, listenerY = listener.Position.Y, listenerZ = listener.Position.Z;
            float masterGain = mEffectiveBusGain[(int)EAudioBus.Master];

            for (int vi = 0; vi < MaxVoices; ++vi)
            {
                var v = mVoices[vi];
                if (!v.Active || v.Paused)
                    continue;
                if (v.Samples == null || v.SourceFrames <= 0)
                {
                    DeactivateVoiceLocked(v, EAudioStopReason.Disposed);
                    continue;
                }

                float busGain = v.Bus == (int)EAudioBus.Master ? 1.0f : mEffectiveBusGain[v.Bus];
                float gainScale = busGain * masterGain;
                float gainL = 1.0f, gainR = 1.0f;
                if (v.Spatialized)
                {
                    float dx = v.PosX - listenerX;
                    float dy = v.PosY - listenerY;
                    float dz = v.PosZ - listenerZ;
                    float dist = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    float atten = EvaluateVoiceAttenuation(v, dist);
                    float pan = 0.0f;
                    if (dist > 1e-4f)
                    {
                        pan = (dx * rightX + dy * rightY + dz * rightZ) / dist;
                        if (pan > 1.0f) pan = 1.0f;
                        else if (pan < -1.0f) pan = -1.0f;
                    }
                    float angle = (pan + 1.0f) * (MathF.PI * 0.25f);
                    gainL = MathF.Cos(angle) * Sqrt2 * atten;
                    gainR = MathF.Sin(angle) * Sqrt2 * atten;
                }
                RenderVoiceLocked(v, frames, gainScale, gainL, gainR);
            }
        }

        static float EvaluateVoiceAttenuation(Voice v, float distance)
        {
            if (v.UseCurveTable)
            {
                if (distance <= 0.0f)
                    return v.CurveTable[0];
                if (distance >= v.CurveMaxDistance)
                    return v.CurveTable[CurveResolution - 1];
                float f = distance / v.CurveMaxDistance * (CurveResolution - 1);
                int i0 = (int)f;
                if (i0 >= CurveResolution - 1)
                    return v.CurveTable[CurveResolution - 1];
                float frac = f - i0;
                return v.CurveTable[i0] + (v.CurveTable[i0 + 1] - v.CurveTable[i0]) * frac;
            }
            return TtSoundAttenuation.EvaluateParametric(v.AttenMode, v.InnerRadius, v.FalloffDistance, v.Rolloff, v.MinGain, distance);
        }

        void RenderVoiceLocked(Voice v, int frames, float gainScale, float gainL, float gainR)
        {
            var data = v.Samples;
            int srcChannels = v.SourceChannels;
            int srcFrames = v.SourceFrames;
            double pos = v.Position;
            double step = v.Step;
            bool loop = v.Loop;
            double loopStart = v.LoopStart;
            double loopEnd = v.LoopEnd;
            double loopLength = loopEnd - loopStart;
            double playEnd = loop ? loopEnd : (double)srcFrames;
            bool stopping = v.Stopping;
            int stopRemaining = v.StopFadeRemaining;
            int stopTotal = v.StopFadeTotal;
            int attackRemaining = v.AttackRemaining;
            int attackTotal = v.AttackTotal;
            float volume = v.Volume;
            float smooth = v.SmoothedVolume;
            float gL = gainScale * gainL;
            float gR = gainScale * gainR;
            float peak = 0.0f;
            bool finished = false;
            EAudioStopReason endReason = EAudioStopReason.None;

            for (int i = 0; i < frames; ++i)
            {
                if (pos >= playEnd)
                {
                    if (loop && loopLength > 0.0)
                    {
                        pos = loopStart + (pos - loopStart) % loopLength;
                        if (pos < loopStart)
                            pos += loopLength;
                        if (pos >= loopEnd)
                            pos = loopStart;
                    }
                    else
                    {
                        finished = true;
                        endReason = EAudioStopReason.Finished;
                        break;
                    }
                }
                if (pos < 0.0)
                    pos = 0.0;

                int i0 = (int)pos;
                if (i0 >= srcFrames)
                    i0 = srcFrames - 1;
                float frac = (float)(pos - i0);
                int i1 = i0 + 1;
                if (loop && i1 >= loopEnd)
                    i1 = (int)loopStart;
                if (i1 < 0)
                    i1 = 0;
                else if (i1 >= srcFrames)
                    i1 = srcFrames - 1;

                float sL, sR;
                if (srcChannels == 1)
                {
                    float a = data[i0];
                    float b = data[i1];
                    float s = a + (b - a) * frac;
                    sL = s;
                    sR = s;
                }
                else
                {
                    int b0 = i0 * 2;
                    int b1 = i1 * 2;
                    sL = data[b0] + (data[b1] - data[b0]) * frac;
                    sR = data[b0 + 1] + (data[b1 + 1] - data[b0 + 1]) * frac;
                }

                smooth += (volume - smooth) * VolumeSmoothFactor;
                float g = smooth;
                if (attackRemaining > 0)
                {
                    g *= 1.0f - (float)attackRemaining / attackTotal;
                    attackRemaining--;
                }
                if (stopping)
                {
                    if (stopRemaining <= 0)
                    {
                        finished = true;
                        endReason = EAudioStopReason.Stopped;
                        break;
                    }
                    g *= (float)stopRemaining / stopTotal;
                    stopRemaining--;
                }

                float oL = sL * g * gL;
                float oR = sR * g * gR;
                int outIdx = i * 2;
                mBlock[outIdx] += oL;
                mBlock[outIdx + 1] += oR;
                float aL = oL < 0.0f ? -oL : oL;
                float aR = oR < 0.0f ? -oR : oR;
                if (aL > peak) peak = aL;
                if (aR > peak) peak = aR;

                if (stopping && stopRemaining <= 0)
                {
                    finished = true;
                    endReason = EAudioStopReason.Stopped;
                    break;
                }
                pos += step;
            }

            v.Position = pos;
            v.SmoothedVolume = smooth;
            v.AttackRemaining = attackRemaining;
            v.StopFadeRemaining = stopRemaining;
            v.LastPeak = peak;
            if (peak > mBusPeak[v.Bus])
                mBusPeak[v.Bus] = peak;
            if (finished)
                DeactivateVoiceLocked(v, endReason);
        }
        #endregion Rendering

        public void Dispose()
        {
            lock (mLock)
            {
                if (mDisposed)
                    return;
                mDisposed = true;
                for (int i = 0; i < MaxVoices; ++i)
                {
                    var v = mVoices[i];
                    v.Active = false;
                    v.Paused = false;
                    v.Stopping = false;
                    v.Handle = null;
                    v.Samples = null;
                }
                for (int i = 0; i < StopEventCapacity; ++i)
                {
                    mStopEvents[i].Handle = null;
                    mStopEvents[i].Generation = 0;
                    mStopEvents[i].Reason = EAudioStopReason.None;
                }
                mEventHead = 0;
                mEventCount = 0;
            }
        }
    }
}
