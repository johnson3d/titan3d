using System;
using System.Collections.Generic;
using EngineNS.Audio;

namespace EngineNS.Sequencer
{
    public enum ESequencePlaybackState
    {
        Stopped,
        Playing,
        Paused,
    }
    public enum ESequenceLoopMode
    {
        /// <summary>播到末尾停住</summary>
        Once,
        /// <summary>回到起点继续</summary>
        Loop,
        /// <summary>到末尾反向播</summary>
        PingPong,
    }
    public enum ESequenceEvaluationType
    {
        /// <summary>按实际累计时间求值, 位置可以落在两个显示帧之间, 画面最平滑</summary>
        WithSubFrames,
        /// <summary>每次求值前把位置吸附到 DisplayRate 的整帧上, 结果可复现</summary>
        FrameLocked,
    }

    /// <summary>
    /// 序列播放器。一个播放器绑一条序列 + 一个场景, 编辑器 scrub 和游戏内播放走同一套代码。
    ///
    /// 核心设计是求值无状态: SetPosition(tick) 的结果只由 tick 决定, 不依赖上一帧的位置。
    /// 这样"拖动播放头到任意位置"和"顺序播放"走的是完全相同的路径, 不会出现编辑器里预览
    /// 正常、运行时却因为累积状态而不同的情况。Update 只负责推进 tick, 不参与求值。
    ///
    /// 时间累加用 double 秒而不是每帧把秒转成 tick 再累加 tick: 后者每帧都要取整, 误差会
    /// 逐帧累积, 长序列播到后面会明显偏慢。
    /// </summary>
    public class TtSequencePlayer
    {
        Asset.TtSequence mSequence = null;
        TtSequenceBindingResolver mResolver = new TtSequenceBindingResolver();
        TtSequenceEvalTable mEvalTable = new TtSequenceEvalTable();
        TtPreAnimatedStore mPreAnimated = new TtPreAnimatedStore();

        double mPositionSeconds = 0.0;
        long mPositionTick = 0;
        int mPlayDirection = 1;

        public Asset.TtSequence Sequence { get => mSequence; }
        public TtSequenceBindingResolver Resolver { get => mResolver; }
        public TtPreAnimatedStore PreAnimatedStore { get => mPreAnimated; }
        public ESequencePlaybackState State { get; private set; } = ESequencePlaybackState.Stopped;

        /// <summary>属性访问器来源, 默认用模块上的全局注册表</summary>
        public TtSequencePropertyRegistry Registry { get; set; } = null;
        public float PlayRate { get; set; } = 1.0f;
        public ESequenceLoopMode LoopMode { get; set; } = ESequenceLoopMode.Once;
        public ESequenceEvaluationType EvaluationType { get; set; } = ESequenceEvaluationType.WithSubFrames;
        /// <summary>
        /// Stop 时把所有被写过的属性恢复成播放前的值。编辑器预览必须开 —— 关掉序列编辑器后
        /// 场景不该留在播放头那一帧的姿态上。
        /// </summary>
        public bool RestoreStateOnStop { get; set; } = true;

        [System.ComponentModel.Browsable(false)]
        public long PositionTick { get => mPositionTick; }
        [System.ComponentModel.Browsable(false)]
        public double PositionSeconds { get => mPositionSeconds; }

        public void Initialize(Asset.TtSequence sequence, GamePlay.Scene.TtScene scene)
        {
            // 换序列前先停掉旧序列的音频并恢复原值, 否则上一条序列改过的属性/声音状态就永久留在场景里了
            StopAllAudioVoices();
            if (mPreAnimated.Count > 0)
                mPreAnimated.RestoreAll();

            mSequence = sequence;
            mResolver.SetScene(scene);
            mEvalTable.Clear();
            State = ESequencePlaybackState.Stopped;
            mPlayDirection = 1;
            mPositionSeconds = 0.0;
            mPositionTick = sequence != null ? sequence.PlaybackStartTick : 0;
        }
        TtSequencePropertyRegistry GetRegistry()
        {
            if (Registry != null)
                return Registry;
            return TtEngine.Instance.SequencerModule.PropertyRegistry;
        }

        public void Play()
        {
            if (mSequence == null)
                return;
            if (State == ESequencePlaybackState.Paused)
                ResumeAudioVoices();
            State = ESequencePlaybackState.Playing;
        }
        public void Pause()
        {
            if (State == ESequencePlaybackState.Playing)
            {
                State = ESequencePlaybackState.Paused;
                PauseAudioVoices();
            }
        }
        public void Stop()
        {
            State = ESequencePlaybackState.Stopped;
            mPlayDirection = 1;
            StopAllAudioVoices();
            if (RestoreStateOnStop)
                mPreAnimated.RestoreAll();
            if (mSequence != null)
            {
                mPositionTick = mSequence.PlaybackStartTick;
                mPositionSeconds = mSequence.TickResolution.AsSeconds(mPositionTick);
            }
        }
        /// <summary>推进播放位置。State 不是 Playing 时什么都不做。</summary>
        public void Update(float elapseSeconds)
        {
            if (mSequence == null || State != ESequencePlaybackState.Playing)
                return;

            var startSeconds = mSequence.TickResolution.AsSeconds(mSequence.PlaybackStartTick);
            var endSeconds = mSequence.TickResolution.AsSeconds(mSequence.PlaybackEndTick);
            var duration = endSeconds - startSeconds;

            mPositionSeconds += elapseSeconds * PlayRate * mPlayDirection;
            bool loopWrapped = false;

            if (duration <= 0.0)
            {
                // 空序列或者播放范围没设: 停在起点求一次值就够, 不然 Loop 会除零
                mPositionSeconds = startSeconds;
                State = ESequencePlaybackState.Stopped;
            }
            else if (mPositionSeconds > endSeconds || mPositionSeconds < startSeconds)
            {
                switch (LoopMode)
                {
                    case ESequenceLoopMode.Once:
                        mPositionSeconds = mPlayDirection > 0 ? endSeconds : startSeconds;
                        State = ESequencePlaybackState.Stopped;
                        break;
                    case ESequenceLoopMode.Loop:
                        {
                            // 用取模而不是直接设回起点: 一帧跨过末尾时超出的那部分应该接着播,
                            // 否则高 PlayRate 下每圈都会丢掉一小段。
                            var offset = (mPositionSeconds - startSeconds) % duration;
                            if (offset < 0.0)
                                offset += duration;
                            mPositionSeconds = startSeconds + offset;
                        }
                        // 整条序列从头再来: 音频会话也重开一轮, 否则跨整条序列的 Section
                        // 会一直命中而不会重新触发
                        loopWrapped = true;
                        break;
                    case ESequenceLoopMode.PingPong:
                        {
                            var over = mPlayDirection > 0 ? mPositionSeconds - endSeconds : startSeconds - mPositionSeconds;
                            if (over > duration)
                                over = duration;
                            mPlayDirection = -mPlayDirection;
                            mPositionSeconds = mPlayDirection > 0 ? startSeconds + over : endSeconds - over;
                        }
                        break;
                }
            }

            var tick = mSequence.TickResolution.FromSeconds(mPositionSeconds);
            if (EvaluationType == ESequenceEvaluationType.FrameLocked)
                tick = mSequence.TickResolution.SnapTo(tick, mSequence.DisplayRate);
            if (loopWrapped)
                StopAllAudioVoices();
            SetPosition(tick);
        }
        /// <summary>
        /// 把播放头放到 tick 并立即求值。无状态: 同一个 tick 反复调结果一样。
        /// 编辑器拖动播放头直接调这个, 不要走 Update。
        /// </summary>
        public void SetPosition(long tick)
        {
            if (mSequence == null)
                return;

            var clamped = mSequence.ClampTick(tick);
            mPositionTick = clamped;
            mPositionSeconds = mSequence.TickResolution.AsSeconds(clamped);
            Evaluate(clamped);
        }
        void Evaluate(long tick)
        {
            var registry = GetRegistry();
            if (registry != null)
            {
                mEvalTable.Clear();

                var ctx = new Asset.FSectionEvalContext()
                {
                    Time = tick,
                    Weight = 1.0f,
                    TickResolution = mSequence.TickResolution,
                    Table = mEvalTable,
                    Registry = registry,
                };

                var bindings = mSequence.Bindings;
                for (int i = 0; i < bindings.Count; ++i)
                {
                    var binding = bindings[i];
                    if (binding == null)
                        continue;
                    var target = mResolver.Resolve(binding);
                    if (target == null)
                        continue;
                    var tracks = binding.Tracks;
                    for (int j = 0; j < tracks.Count; ++j)
                    {
                        if (tracks[j] == null)
                            continue;
                        tracks[j].Evaluate(in ctx, target);
                    }
                }

                mEvalTable.Flush(mPreAnimated);
            }

            // 音频轨不写属性表, 与属性求值解耦: 绑定解析不到节点也照常按区间播
            if (State == ESequencePlaybackState.Playing)
                SyncAudio(tick);
            else
                StopAllAudioVoices();
        }
        /// <summary>
        /// 恢复原值但不改播放状态。编辑器关闭序列面板时用 —— 此时不该顺带把播放头也重置,
        /// 否则下次打开面板位置就丢了。
        /// </summary>
        public void RestorePreAnimatedState()
        {
            StopAllAudioVoices();
            mPreAnimated.RestoreAll();
        }

        #region 音频会话
        /// <summary>
        /// 一条被音频会话跟踪的 Section: 进入区间时启动 voice, 离开区间时停掉。
        /// Finished 标记 voice 自然播完 (非循环音效比 Section 短): 在离开区间前不再重播,
        /// 否则播放头停在区间内每帧都会重新触发。
        /// </summary>
        class FAudioEntry
        {
            public Asset.TtSequenceBinding Binding;
            public Asset.TtAudioTrack Track;
            public Asset.TtAudioSection Section;
            public TtAudioVoiceHandle Handle;
            /// <summary>启动时的实际音量 (含 wave 默认音量 / cue 倍率), 淡入淡出在它上面乘权重</summary>
            public float BaseVolume = 1.0f;
            public bool Finished;
            public bool Hit;
        }
        readonly List<FAudioEntry> mAudioEntries = new List<FAudioEntry>();

        /// <summary>当前音频会话跟踪的条目数 (诊断/测试用)</summary>
        public int ActiveAudioEntryCount => mAudioEntries.Count;

        static TtAudioManager GetAudioManager()
        {
            return TtEngine.Instance?.AudioModule?.AudioManager;
        }
        Vector3 GetBindingAudioPosition(Asset.TtSequenceBinding binding)
        {
            var node = mResolver.Resolve(binding);
            if (node == null)
                return new Vector3(0, 0, 0);
            var pos = node.Location;
            return new Vector3((float)pos.X, (float)pos.Y, (float)pos.Z);
        }
        static bool IsCueAsset(RName name)
        {
            if (name == null || string.IsNullOrEmpty(name.Address))
                return false;
            return name.Address.EndsWith(TtSoundCue.AssetExt, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 把音频会话同步到当前播放头: 命中的 Section 没启动就启动, 已启动的更新位置与
        /// 进出淡化音量; 不再命中的停掉并移除。只在 State == Playing 时调用。
        /// </summary>
        void SyncAudio(long tick)
        {
            var manager = GetAudioManager();
            if (manager == null || mSequence == null)
            {
                StopAllAudioVoices();
                return;
            }

            for (int i = 0; i < mAudioEntries.Count; ++i)
                mAudioEntries[i].Hit = false;

            var bindings = mSequence.Bindings;
            for (int bi = 0; bi < bindings.Count; ++bi)
            {
                var binding = bindings[bi];
                if (binding == null)
                    continue;
                var tracks = binding.Tracks;
                for (int ti = 0; ti < tracks.Count; ++ti)
                {
                    var track = tracks[ti] as Asset.TtAudioTrack;
                    if (track == null || track.Muted)
                        continue;
                    for (int si = 0; si < track.Sections.Count; ++si)
                    {
                        var section = track.Sections[si] as Asset.TtAudioSection;
                        if (section == null || section.Contains(tick) == false)
                            continue;

                        var entry = FindAudioEntry(track, section);
                        if (entry == null)
                        {
                            entry = StartAudioEntry(manager, binding, track, section);
                            if (entry == null)
                                continue;
                            mAudioEntries.Add(entry);
                        }
                        entry.Hit = true;

                        if (entry.Handle != null)
                        {
                            if (entry.Handle.IsActive == false)
                            {
                                entry.Handle = null;
                                entry.Finished = true;
                            }
                            else if (track.bSpatialized)
                            {
                                entry.Handle.Position = GetBindingAudioPosition(binding);
                            }
                        }
                        if (entry.Handle != null && entry.Handle.IsActive)
                        {
                            // 用 Section 的进出淡化时长做音量淡入淡出, 没设时权重恒为 1
                            float weight = Math.Clamp(section.GetEaseWeight(tick), 0.0f, 1.0f);
                            entry.Handle.Volume = entry.BaseVolume * weight;
                        }
                    }
                }
            }

            for (int i = mAudioEntries.Count - 1; i >= 0; --i)
            {
                var entry = mAudioEntries[i];
                if (entry.Hit)
                    continue;
                entry.Handle?.Stop(0.0f);
                mAudioEntries.RemoveAt(i);
            }
        }
        FAudioEntry FindAudioEntry(Asset.TtAudioTrack track, Asset.TtAudioSection section)
        {
            for (int i = 0; i < mAudioEntries.Count; ++i)
            {
                var e = mAudioEntries[i];
                if (ReferenceEquals(e.Track, track) && ReferenceEquals(e.Section, section))
                    return e;
            }
            return null;
        }
        FAudioEntry StartAudioEntry(TtAudioManager manager, Asset.TtSequenceBinding binding,
            Asset.TtAudioTrack track, Asset.TtAudioSection section)
        {
            var sound = track.ResolveSound(section);
            if (sound == null)
                return null;

            var desc = new TtAudioPlayDesc()
            {
                Bus = track.Bus,
                Volume = Math.Max(0.0f, track.Volume * section.VolumeScale),
                Pitch = Math.Max(0.05f, track.Pitch * section.PitchScale),
                Loop = track.bLoop || section.bLoop,
                Spatialized = track.bSpatialized,
                Priority = track.Priority,
            };
            if (track.bSpatialized)
                desc.Position = GetBindingAudioPosition(binding);
            if (track.AttenuationName != null)
            {
                var attMgr = TtEngine.Instance?.AudioModule?.AttenuationManager;
                desc.Attenuation = attMgr?.GetSoundAttenuationSync(track.AttenuationName);
            }

            var handle = IsCueAsset(sound) ? manager.PlayCue(sound, desc) : manager.PlayWave(sound, desc);
            if (handle == null)
                return null;

            return new FAudioEntry()
            {
                Binding = binding,
                Track = track,
                Section = section,
                Handle = handle,
                BaseVolume = handle.Volume,
            };
        }

        /// <summary>停掉本播放器启动的全部音频 voice 并清空会话 (不碰其他系统播放的声音)</summary>
        public void StopAllAudioVoices()
        {
            for (int i = 0; i < mAudioEntries.Count; ++i)
                mAudioEntries[i].Handle?.Stop(0.0f);
            mAudioEntries.Clear();
        }
        void PauseAudioVoices()
        {
            for (int i = 0; i < mAudioEntries.Count; ++i)
            {
                var h = mAudioEntries[i].Handle;
                if (h != null && h.IsActive)
                    h.Pause();
            }
        }
        void ResumeAudioVoices()
        {
            for (int i = 0; i < mAudioEntries.Count; ++i)
            {
                var h = mAudioEntries[i].Handle;
                if (h != null && h.IsActive)
                    h.Resume();
            }
        }
        #endregion 音频会话
    }
}
