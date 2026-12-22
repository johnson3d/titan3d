using System;
using System.Collections.Generic;
using EngineNS.Graphics.Pipeline;
using EngineNS.Thread.Async;

namespace EngineNS.Audio
{
    /// <summary>
    /// 音量区接口: 由场景里的 TtAudioVolumeNode 实现并注册到 TtAudioManager。
    /// 每帧根据听觉者位置计算影响度 (0~1), 对非 Master 总线做增益缩放;
    /// 多个重叠区同时生效时取优先级最高的一个。
    /// </summary>
    public interface ITtAudioVolumeZone
    {
        bool IsAudioVolumeEnabled { get; }
        int AudioVolumePriority { get; }
        /// <summary>听觉者在这个音量区里的影响度, 0=不在区内, 1=完全生效</summary>
        float ComputeAudioInfluence(in DVector3 listenerPos);
        /// <summary>该区对指定总线 (Music/SFX/Voice/UI) 的目标倍率, 0~1</summary>
        float GetAudioBusScale(EAudioBus bus);
    }

    /// <summary>动画 Notify 等"无场景节点引用"的播放源上下文, 由驱动动画的节点压栈提供 3D 位置</summary>
    public struct TtAudioNotifySource
    {
        public Vector3 Position;
        public Vector3 Forward;
        public Vector3 Up;
    }

    /// <summary>
    /// 音频系统运行时: 持有混音器与 SDL 输出, 每帧从当前相机更新听觉者、汇总音量区、
    /// 派发停止事件, 并提供按 SoundWave/SoundCue 资产播放的高层 API。
    /// 所有全局状态都挂在这里 (经 TtEngine.Instance.AudioModule 访问), 不使用静态单件。
    /// </summary>
    public class TtAudioManager : IDisposable
    {
        readonly List<ITtAudioVolumeZone> mVolumeZones = new List<ITtAudioVolumeZone>();
        readonly List<TtAudioNotifySource> mNotifySources = new List<TtAudioNotifySource>();
        readonly float[] mZoneScales = new float[TtAudioMixer.BusCount];
        readonly Random mRandom = new Random();
        bool mListenerManual;
        bool mDisposed;

        public TtAudioMixer Mixer { get; }
        public TtAudioOutput Output { get; }
        public bool OutputEnabled { get; set; } = true;
        public bool IsOutputOpen => Output.IsOpen;
        public string OutputLastError => Output.LastError;
        public string OutputDriverName => Output.DriverName;

        public TtAudioManager()
        {
            Mixer = new TtAudioMixer(TtAudioMixer.DefaultOutputSampleRate);
            Output = new TtAudioOutput(Mixer);
        }

        #region Lifecycle
        public bool StartOutput()
        {
            if (!OutputEnabled)
                return false;
            return Output.Open();
        }
        public void StopOutput()
        {
            Output.Close();
        }
        public void Dispose()
        {
            if (mDisposed)
                return;
            mDisposed = true;
            Output.Dispose();
            Mixer.Dispose();
            mVolumeZones.Clear();
            mNotifySources.Clear();
        }
        #endregion Lifecycle

        #region Tick
        /// <summary>由 TtAudioModule.TickLogic 每帧调用</summary>
        public void Tick(float deltaSeconds)
        {
            if (mDisposed)
                return;
            UpdateListenerFromViewport();
            UpdateVolumeZones();
            Mixer.DrainEvents();
        }

        /// <summary>手动指定听觉者, 之后 Tick 不再从相机覆盖, 直到 ClearListenerOverride</summary>
        public void SetListener(in TtAudioListener listener)
        {
            mListenerManual = true;
            Mixer.SetListener(listener);
        }
        public void ClearListenerOverride()
        {
            mListenerManual = false;
        }
        public bool IsListenerOverridden => mListenerManual;

        void UpdateListenerFromViewport()
        {
            if (mListenerManual)
                return;
            TtAudioListener listener = TtAudioListener.Default;
            try
            {
                var engine = TtEngine.Instance;
                var vpMgr = engine?.ViewportSlateManager;
                if (vpMgr != null)
                {
                    var viewports = vpMgr.Viewports;
                    for (int i = 0; i < viewports.Count; ++i)
                    {
                        TtViewportSlate vp;
                        if (!viewports[i].TryGetTarget(out vp) || vp == null || !vp.Visible)
                            continue;
                        var policy = vp.RenderPolicy;
                        var camera = policy?.DefaultCamera;
                        if (camera == null)
                            continue;
                        var pos = camera.GetPosition();
                        var fwd = camera.GetDirection();
                        var up = camera.GetUp();
                        listener.Position = new Vector3((float)pos.X, (float)pos.Y, (float)pos.Z);
                        listener.Forward = fwd;
                        listener.Up = up;
                        break;
                    }
                }
            }
            catch (Exception e)
            {
                Profiler.Log.WriteException(e);
            }
            Mixer.SetListener(listener);
        }
        #endregion Tick

        #region Volume zones
        public void RegisterVolumeZone(ITtAudioVolumeZone zone)
        {
            if (zone == null)
                return;
            if (!mVolumeZones.Contains(zone))
                mVolumeZones.Add(zone);
        }
        public void UnregisterVolumeZone(ITtAudioVolumeZone zone)
        {
            if (zone == null)
                return;
            mVolumeZones.Remove(zone);
        }
        public int RegisteredVolumeZoneCount => mVolumeZones.Count;

        void UpdateVolumeZones()
        {
            for (int i = mVolumeZones.Count - 1; i >= 0; --i)
            {
                if (mVolumeZones[i] == null)
                    mVolumeZones.RemoveAt(i);
            }
            if (mVolumeZones.Count == 0)
            {
                // 没有音量区: 清掉之前 VolumeZone 留下的倍率 (仅非 Master)
                for (int b = 1; b < TtAudioMixer.BusCount; ++b)
                    Mixer.SetBusOverride((EAudioBus)b, 1.0f);
                return;
            }

            var listener = Mixer.GetListener();
            var listenerPos = new DVector3(listener.Position.X, listener.Position.Y, listener.Position.Z);

            ITtAudioVolumeZone best = null;
            float bestInfluence = 0.0f;
            int bestPriority = int.MinValue;
            for (int i = 0; i < mVolumeZones.Count; ++i)
            {
                var zone = mVolumeZones[i];
                if (zone == null || !zone.IsAudioVolumeEnabled)
                    continue;
                float influence = zone.ComputeAudioInfluence(in listenerPos);
                if (influence <= 0.0f)
                    continue;
                if (influence > 1.0f)
                    influence = 1.0f;
                int priority = zone.AudioVolumePriority;
                if (best == null || priority > bestPriority || (priority == bestPriority && influence > bestInfluence))
                {
                    best = zone;
                    bestInfluence = influence;
                    bestPriority = priority;
                }
            }

            if (best == null)
            {
                for (int b = 1; b < TtAudioMixer.BusCount; ++b)
                    Mixer.SetBusOverride((EAudioBus)b, 1.0f);
                return;
            }

            for (int b = 0; b < TtAudioMixer.BusCount; ++b)
            {
                if (b == (int)EAudioBus.Master)
                {
                    mZoneScales[b] = 1.0f;
                    continue;
                }
                float target = best.GetAudioBusScale((EAudioBus)b);
                float scale = 1.0f + (target - 1.0f) * bestInfluence;
                mZoneScales[b] = Math.Clamp(scale, 0.0f, 1.0f);
            }
            Mixer.SetBusOverride(EAudioBus.Master, 1.0f);
            for (int b = 1; b < TtAudioMixer.BusCount; ++b)
                Mixer.SetBusOverride((EAudioBus)b, mZoneScales[b]);
        }
        #endregion Volume zones

        #region Notify context
        public void PushNotifySource(in TtAudioNotifySource source)
        {
            mNotifySources.Add(source);
        }
        public void PushNotifySource(Vector3 position, Vector3 forward, Vector3 up)
        {
            mNotifySources.Add(new TtAudioNotifySource()
            {
                Position = position,
                Forward = forward,
                Up = up,
            });
        }
        public void PopNotifySource()
        {
            if (mNotifySources.Count > 0)
                mNotifySources.RemoveAt(mNotifySources.Count - 1);
        }
        public bool TryGetNotifySource(out TtAudioNotifySource source)
        {
            if (mNotifySources.Count > 0)
            {
                source = mNotifySources[mNotifySources.Count - 1];
                return true;
            }
            source = default(TtAudioNotifySource);
            return false;
        }
        #endregion Notify context

        #region Play API
        static TtAudioPlayDesc ClonePlayDesc(TtAudioPlayDesc desc)
        {
            if (desc == null)
                return null;
            return new TtAudioPlayDesc()
            {
                Bus = desc.Bus,
                Volume = desc.Volume,
                Pitch = desc.Pitch,
                Loop = desc.Loop,
                IgnoreWaveLoop = desc.IgnoreWaveLoop,
                LoopStartFrame = desc.LoopStartFrame,
                LoopEndFrame = desc.LoopEndFrame,
                StartFrame = desc.StartFrame,
                Spatialized = desc.Spatialized,
                Position = desc.Position,
                Attenuation = desc.Attenuation,
                Priority = desc.Priority,
                FadeInSeconds = desc.FadeInSeconds,
            };
        }

        /// <summary>
        /// 播放一个已加载的 SoundWave。desc 为空时使用 wave 的默认总线;
        /// wave 配置了 AttenuationName 且 desc 未显式指定衰减时自动解析衰减资产。
        /// </summary>
        public TtAudioVoiceHandle PlayWave(TtSoundWave wave, TtAudioPlayDesc desc = null)
        {
            if (mDisposed || wave == null || wave.PcmData == null)
                return null;
            TtAudioPlayDesc playDesc;
            if (desc == null)
            {
                playDesc = new TtAudioPlayDesc() { Bus = wave.DefaultBus };
            }
            else
            {
                playDesc = desc;
            }
            if (playDesc.Attenuation == null && wave.AttenuationName != null)
            {
                var attMgr = TtEngine.Instance?.AudioModule?.AttenuationManager;
                var att = attMgr?.GetSoundAttenuationSync(wave.AttenuationName);
                if (att != null)
                {
                    if (ReferenceEquals(playDesc, desc))
                        playDesc = ClonePlayDesc(desc);
                    playDesc.Attenuation = att;
                }
            }
            return Mixer.Play(wave, playDesc);
        }

        /// <summary>按 RName 同步播放 (已缓存直接播, 否则同步读盘)。</summary>
        public TtAudioVoiceHandle PlayWave(RName name, TtAudioPlayDesc desc = null)
        {
            if (mDisposed || name == null)
                return null;
            var waveMgr = TtEngine.Instance?.AudioModule?.SoundWaveManager;
            var wave = waveMgr?.GetSoundWaveSync(name);
            if (wave == null)
                return null;
            return PlayWave(wave, desc);
        }

        /// <summary>按 RName 异步加载后播放, 适合首次触发的音效/音乐避免主线程读盘卡顿。</summary>
        public async TtTask<TtAudioVoiceHandle> PlayWaveAsync(RName name, TtAudioPlayDesc desc = null)
        {
            if (mDisposed || name == null)
                return null;
            var module = TtEngine.Instance?.AudioModule;
            if (module == null)
                return null;
            var wave = await module.SoundWaveManager.GetSoundWave(name);
            if (wave == null)
                return null;
            return PlayWave(wave, desc);
        }

        /// <summary>
        /// 按 SoundCue 播放: 加权随机挑一个变体, 叠加 Cue 的音量/音高倍率与随机抖动。
        /// </summary>
        public TtAudioVoiceHandle PlayCue(RName cueName, TtAudioPlayDesc desc = null)
        {
            if (mDisposed || cueName == null)
                return null;
            var cue = TtEngine.Instance?.AudioModule?.SoundCueManager?.GetSoundCueSync(cueName);
            return PlayCue(cue, desc);
        }

        /// <summary>直接播放指定 SoundCue 实例 (不经过 SoundCueManager 缓存, 供编辑器预览未保存的副本)</summary>
        public TtAudioVoiceHandle PlayCue(TtSoundCue cue, TtAudioPlayDesc desc = null)
        {
            if (mDisposed || cue == null)
                return null;
            var module = TtEngine.Instance?.AudioModule;
            var variant = cue.PickVariant(mRandom);
            if (variant == null || variant.Sound == null)
                return null;
            var wave = module?.SoundWaveManager?.GetSoundWaveSync(variant.Sound);
            if (wave == null)
                return null;

            var playDesc = desc != null ? ClonePlayDesc(desc) : new TtAudioPlayDesc() { Bus = wave.DefaultBus };
            float volJitter = 1.0f + (float)(mRandom.NextDouble() * 2.0 - 1.0) * Math.Max(0.0f, cue.VolumeJitter);
            float pitchJitter = 1.0f + (float)(mRandom.NextDouble() * 2.0 - 1.0) * Math.Max(0.0f, cue.PitchJitter);
            playDesc.Volume = Math.Max(0.0f, playDesc.Volume * cue.VolumeMultiplier * variant.VolumeScale * volJitter);
            playDesc.Pitch = Math.Max(0.05f, playDesc.Pitch * cue.PitchMultiplier * variant.PitchScale * pitchJitter);
            return PlayWave(wave, playDesc);
        }

        /// <summary>
        /// 动画 Notify 播放入口: 有上下文压栈且 spatialize=true 时以当前上下文位置做 3D 播放, 否则 2D 播放。
        /// </summary>
        public TtAudioVoiceHandle PlayNotifySound(RName sound, float volume = 1.0f, float pitch = 1.0f,
            EAudioBus bus = EAudioBus.SFX, bool spatialize = true)
        {
            var desc = BuildNotifyDesc(sound, volume, pitch, bus, spatialize, null);
            return PlayWave(sound, desc);
        }

        /// <summary>动画 Notify 异步播放入口, 3D 位置在触发瞬间获取并固定。</summary>
        public async TtTask<TtAudioVoiceHandle> PlayNotifySoundAsync(RName sound, float volume = 1.0f, float pitch = 1.0f,
            EAudioBus bus = EAudioBus.SFX, bool spatialize = true)
        {
            var desc = BuildNotifyDesc(sound, volume, pitch, bus, spatialize, null);
            return await PlayWaveAsync(sound, desc);
        }

        TtAudioPlayDesc BuildNotifyDesc(RName sound, float volume, float pitch, EAudioBus bus, bool spatialize,
            TtSoundAttenuation attenuation)
        {
            var desc = new TtAudioPlayDesc()
            {
                Bus = bus,
                Volume = Math.Max(0.0f, volume),
                Pitch = Math.Max(0.05f, pitch),
                Spatialized = false,
                Attenuation = attenuation,
            };
            TtAudioNotifySource src;
            if (spatialize && TryGetNotifySource(out src))
            {
                desc.Spatialized = true;
                desc.Position = src.Position;
            }
            return desc;
        }

        public void StopAll(float fadeOutSeconds = 0.0f)
        {
            if (mDisposed)
                return;
            Mixer.StopAll(fadeOutSeconds);
        }
        #endregion Play API
    }
}
