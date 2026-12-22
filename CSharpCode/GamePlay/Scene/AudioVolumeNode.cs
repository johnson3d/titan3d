using System;
using System.ComponentModel;
using EngineNS.Audio;

namespace EngineNS.GamePlay.Scene
{
    /// <summary>
    /// 音频音量区节点: 根据听觉者是否在 BoundVolume 内 (含 BlendRadius 过渡) 对指定总线做音量缩放。
    /// 注册到 TtAudioManager 后由其每帧计算影响度; 多个区重叠时取 Priority 最高者。
    /// </summary>
    [Bricks.CodeBuilder.ContextMenu("AudioVolume", "Audio\\AudioVolume", TtNode.EditorKeyword)]
    [TtNode(NodeDataType = typeof(TtAudioVolumeNode.TtAudioVolumeData), DefaultNamePrefix = "AudioVolume")]
    [Rtti.Meta("")]
    public partial class TtAudioVolumeNode : TtVolumeBaseNode, ITtAudioVolumeZone
    {
        [Rtti.Meta("")]
        public class TtAudioVolumeData : TtVolumeBaseData
        {
            internal TtAudioVolumeNode HostNode;

            [Rtti.Meta("")]
            [System.ComponentModel.Category("Audio")]
            public bool EnableAudio { get; set; } = true;

            [Rtti.Meta("")]
            [System.ComponentModel.Category("Audio")]
            [EGui.Controls.PropertyGrid.TtValueChangeStep(0.05f)]
            public float MusicVolume { get; set; } = 1.0f;

            [Rtti.Meta("")]
            [System.ComponentModel.Category("Audio")]
            [EGui.Controls.PropertyGrid.TtValueChangeStep(0.05f)]
            public float SfxVolume { get; set; } = 1.0f;

            [Rtti.Meta("")]
            [System.ComponentModel.Category("Audio")]
            [EGui.Controls.PropertyGrid.TtValueChangeStep(0.05f)]
            public float VoiceVolume { get; set; } = 1.0f;

            [Rtti.Meta("")]
            [System.ComponentModel.Category("Audio")]
            [EGui.Controls.PropertyGrid.TtValueChangeStep(0.05f)]
            public float UIVolume { get; set; } = 1.0f;
        }

        protected override async Thread.Async.TtTask<bool> InitializeNode(
            TtWorld world, TtNodeData data, EBoundVolumeType bvType, Type placementType)
        {
            if (data == null)
                data = new TtAudioVolumeData();
            var ret = await base.InitializeNode(world, data, bvType, placementType);
            GetNodeData<TtAudioVolumeData>().HostNode = this;
            RegisterAudioZone();
            return ret;
        }

        [System.ComponentModel.Category("Option")]
        public TtAudioVolumeData AudioData
        {
            get => GetNodeData<TtAudioVolumeData>();
        }

        void RegisterAudioZone()
        {
            TtEngine.Instance?.AudioModule?.AudioManager?.RegisterVolumeZone(this);
        }
        void UnregisterAudioZone()
        {
            TtEngine.Instance?.AudioModule?.AudioManager?.UnregisterVolumeZone(this);
        }

        protected override void OnRemoveFromWorld()
        {
            UnregisterAudioZone();
            base.OnRemoveFromWorld();
        }

        public override void Dispose()
        {
            UnregisterAudioZone();
            base.Dispose();
        }

        #region ITtAudioVolumeZone
        public bool IsAudioVolumeEnabled
        {
            get
            {
                var data = AudioData;
                return data != null && data.EnableAudio;
            }
        }
        public int AudioVolumePriority
        {
            get
            {
                var data = AudioData;
                return data != null ? data.Priority : 0;
            }
        }
        public override float ComputeInfluence(in DVector3 audioListenerPos)
        {
            if (!IsAudioVolumeEnabled)
                return 0.0f;
            return base.ComputeInfluence(in audioListenerPos);
        }
        public float ComputeAudioInfluence(in DVector3 listenerPos)
        {
            if (!IsAudioVolumeEnabled)
                return 0.0f;
            return ComputeInfluence(in listenerPos);
        }
        public float GetAudioBusScale(EAudioBus bus)
        {
            var data = AudioData;
            if (data == null)
                return 1.0f;
            float scale;
            switch (bus)
            {
                case EAudioBus.Music:
                    scale = data.MusicVolume;
                    break;
                case EAudioBus.SFX:
                    scale = data.SfxVolume;
                    break;
                case EAudioBus.Voice:
                    scale = data.VoiceVolume;
                    break;
                case EAudioBus.UI:
                    scale = data.UIVolume;
                    break;
                default:
                    scale = 1.0f;
                    break;
            }
            return Math.Clamp(scale, 0.0f, 1.0f);
        }
        #endregion ITtAudioVolumeZone

        public static async Thread.Async.TtTask<TtAudioVolumeNode> AddAudioVolumeNode(
            TtWorld world, TtNode parent, TtAudioVolumeData data, DVector3 pos, Vector3 extents)
        {
            var node = await TtNode.SpawnNode<TtAudioVolumeNode>(
                parent, null, data, EBoundVolumeType.Box, typeof(TtPlacement)) as TtAudioVolumeNode;
            if (node != null)
            {
                node.Placement.SetTransform(in pos, in Vector3.One, in Quaternion.Identity);
                node.BoundVolume.LocalAABB = new BoundingBox(-extents, extents);
            }
            return node;
        }
    }
}
