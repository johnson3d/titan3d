using System;

namespace EngineNS.Audio
{
    /// <summary>
    /// 音频模块: 生命周期内持有 TtAudioManager (混音器 + SDL 输出 + 资产管理器),
    /// 每帧在 TickLogic 里更新听觉者/音量区并派发停止事件。音频线程独立渲染, 不依赖渲染帧率。
    /// </summary>
    public partial class TtAudioModule : TtModule<TtEngine>
    {
        public TtAudioManager AudioManager { get; } = new TtAudioManager();

        /// <summary>排在动画(1)/Sequencer(3)之后, 用本帧最新的相机与场景状态更新听觉者并派发事件</summary>
        public override int GetOrder()
        {
            return 4;
        }

        public override async Thread.Async.TtTask<bool> Initialize(TtEngine host)
        {
            if (host != null && (host.PlayMode == EPlayMode.Game || host.PlayMode == EPlayMode.Editor))
            {
                AudioManager.StartOutput();
            }
            await Thread.TtAsyncDummyClass.DummyFunc();
            return true;
        }

        public override void TickLogic(TtEngine host)
        {
            if (host == null)
                return;
            AudioManager.Tick(host.ElapsedSecond);
        }

        public override void Cleanup(TtEngine host)
        {
            AudioManager.Dispose();
            SoundWaveManager.Clear();
            SoundCueManager.Clear();
            AttenuationManager.Clear();
        }
    }
}

namespace EngineNS
{
    partial class TtEngine
    {
        public EngineNS.Audio.TtAudioModule AudioModule { get; } = new Audio.TtAudioModule();
    }
}
