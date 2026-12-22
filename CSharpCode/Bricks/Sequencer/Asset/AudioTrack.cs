using System;
using System.Collections.Generic;
using EngineNS.Audio;

namespace EngineNS.Sequencer.Asset
{
    /// <summary>
    /// 音频轨道: 在时间轴上按 Section 区间触发 SoundWave / SoundCue 播放。
    ///
    /// 与 Transform / Property 轨不同, 它不写任何节点属性, 所以不走求值中间表:
    /// 播放器在驱动时按 Section 命中关系直接管理混音器里的 voice (见 TtSequencePlayer
    /// 的音频会话)。轨道上的 Sound 等字段是整条轨的默认参数, Section 可以覆盖 Sound
    /// 以及叠加音量/音高倍率与循环开关。
    /// </summary>
    [Rtti.Meta("")]
    [EGui.Controls.PropertyGrid.TtCategoryFilters(ExcludeFilters = new string[] { "Misc" })]
    public class TtAudioTrack : TtSequenceTrack
    {
        public TtAudioTrack()
        {
            DisplayName = "Audio";
        }
        public override string TrackTypeName { get => "Audio"; }

        /// <summary>要播放的资产: .soundwave (单个波形) 或 .soundcue (加权随机变体池)</summary>
        [Rtti.Meta, System.ComponentModel.Category("Audio")]
        [RName.PGRName(FilterExts = TtSoundWave.AssetExt + "," + TtSoundCue.AssetExt)]
        public RName Sound { get; set; }
        [Rtti.Meta, System.ComponentModel.Category("Audio")]
        public EAudioBus Bus { get; set; } = EAudioBus.SFX;
        [Rtti.Meta, System.ComponentModel.Category("Audio")]
        public float Volume { get; set; } = 1.0f;
        [Rtti.Meta, System.ComponentModel.Category("Audio")]
        public float Pitch { get; set; } = 1.0f;
        [Rtti.Meta, System.ComponentModel.Category("Audio")]
        public bool bLoop { get; set; } = false;
        /// <summary>为 true 时以绑定解析到的节点位置做 3D 播放</summary>
        [Rtti.Meta, System.ComponentModel.Category("Audio")]
        public bool bSpatialized { get; set; } = false;
        [Rtti.Meta, System.ComponentModel.Category("Audio")]
        [RName.PGRName(FilterExts = TtSoundAttenuation.AssetExt)]
        public RName AttenuationName { get; set; }
        [Rtti.Meta, System.ComponentModel.Category("Audio")]
        public int Priority { get; set; } = 0;

        /// <summary>Section 覆盖了 Sound 就用 Section 的, 否则用轨道的</summary>
        public RName ResolveSound(TtAudioSection section)
        {
            if (section != null && section.Sound != null)
                return section.Sound;
            return Sound;
        }
    }

    /// <summary>
    /// 音频片段: 在 [StartTick, EndTick] 区间内播放声音。进入区间时启动 voice, 离开区间时
    /// 停掉 (不管 CompletionMode —— 声音不是可保持的属性状态)。bLoop 为 true 时循环到
    /// 离开区间; 否则播完就静音, 区间内不重复触发。
    /// EaseInDuration / EaseOutDuration 用来做音量淡入淡出。
    /// </summary>
    [Rtti.Meta("")]
    [EGui.Controls.PropertyGrid.TtCategoryFilters(ExcludeFilters = new string[] { "Misc" })]
    public class TtAudioSection : TtSequenceSection
    {
        /// <summary>覆盖轨道的 Sound; 为空时用轨道的</summary>
        [Rtti.Meta, System.ComponentModel.Category("Audio")]
        [RName.PGRName(FilterExts = TtSoundWave.AssetExt + "," + TtSoundCue.AssetExt)]
        public RName Sound { get; set; }
        [Rtti.Meta, System.ComponentModel.Category("Audio")]
        public float VolumeScale { get; set; } = 1.0f;
        [Rtti.Meta, System.ComponentModel.Category("Audio")]
        public float PitchScale { get; set; } = 1.0f;
        [Rtti.Meta, System.ComponentModel.Category("Audio")]
        public bool bLoop { get; set; } = false;

        /// <summary>音频不写属性表: 播放由 TtSequencePlayer 的音频会话按命中区间驱动</summary>
        public override void Evaluate(in FSectionEvalContext ctx, object target)
        {
        }
        /// <summary>音频 Section 没有关键帧通道 (编辑器据此不画 Keys 点、也不走通用打点/快照)</summary>
        public override void GatherChannels(List<ISequenceChannel> result)
        {
        }
    }
}
