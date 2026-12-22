using System;
using System.ComponentModel;
using EngineNS.Audio;

namespace EngineNS.GamePlay.Scene
{
    /// <summary>
    /// 场景音频源节点: 在节点世界位置播放一个 SoundWave (2D/3D 均可), 3D 模式下跟随节点移动。
    /// 可用于环境音、机关音效等; 序列播放与动画 Notify 走各自的音频通路。
    /// </summary>
    [Bricks.CodeBuilder.ContextMenu("Audio", "Audio\\Audio", TtNode.EditorKeyword)]
    [TtNode(NodeDataType = typeof(TtAudioNode.TtAudioNodeData), DefaultNamePrefix = "Audio")]
    [Rtti.Meta("")]
    public partial class TtAudioNode : TtLightWeightNodeBase
    {
        [Rtti.Meta("")]
        public class TtAudioNodeData : TtNodeData
        {
            internal TtAudioNode HostNode;

            [Rtti.Meta("")]
            [System.ComponentModel.Category("Audio")]
            [RName.PGRName(FilterExts = TtSoundWave.AssetExt)]
            public RName Sound { get; set; }

            [Rtti.Meta("")]
            [System.ComponentModel.Category("Audio")]
            [RName.PGRName(FilterExts = TtSoundAttenuation.AssetExt)]
            public RName AttenuationName { get; set; }

            [Rtti.Meta("")]
            [System.ComponentModel.Category("Audio")]
            public EAudioBus Bus { get; set; } = EAudioBus.SFX;

            [Rtti.Meta("")]
            [System.ComponentModel.Category("Audio")]
            [EGui.Controls.PropertyGrid.TtValueChangeStep(0.05f)]
            public float Volume { get; set; } = 1.0f;

            [Rtti.Meta("")]
            [System.ComponentModel.Category("Audio")]
            [EGui.Controls.PropertyGrid.TtValueChangeStep(0.05f)]
            public float Pitch { get; set; } = 1.0f;

            [Rtti.Meta("")]
            [System.ComponentModel.Category("Audio")]
            public bool bLoop { get; set; } = false;

            [Rtti.Meta("")]
            [System.ComponentModel.Category("Audio")]
            public bool bAutoPlay { get; set; } = true;

            [Rtti.Meta("")]
            [System.ComponentModel.Category("Audio")]
            public bool bSpatialized { get; set; } = true;

            [Rtti.Meta("")]
            [System.ComponentModel.Category("Audio")]
            [EGui.Controls.PropertyGrid.TtValueChangeStep(0.05f)]
            public float FadeInSeconds { get; set; } = 0.0f;

            [Rtti.Meta("")]
            [System.ComponentModel.Category("Audio")]
            public int Priority { get; set; } = 0;
        }

        TtAudioVoiceHandle mHandle;

        protected override async Thread.Async.TtTask<bool> InitializeNode(
            TtWorld world, TtNodeData data, EBoundVolumeType bvType, Type placementType)
        {
            if (data == null)
                data = new TtAudioNodeData();
            var ret = await base.InitializeNode(world, data, bvType, placementType);
            GetNodeData<TtAudioNodeData>().HostNode = this;
            return ret;
        }

        protected override async Thread.Async.TtTask OnPostInitNode(TtNode parent, object extArg)
        {
            await base.OnPostInitNode(parent, extArg);
            if (TtEngine.Instance != null && TtEngine.Instance.PlayMode == EPlayMode.Game)
            {
                if (AudioData.bAutoPlay)
                    Play();
            }
        }

        [System.ComponentModel.Category("Option")]
        public TtAudioNodeData AudioData
        {
            get => GetNodeData<TtAudioNodeData>();
        }

        public bool IsPlaying => mHandle != null && mHandle.IsActive;
        public TtAudioVoiceHandle Handle => mHandle;

        Vector3 GetWorldPosVector3()
        {
            var pos = Location;
            return new Vector3((float)pos.X, (float)pos.Y, (float)pos.Z);
        }

        Vector3 GetWorldForward()
        {
            if (Placement == null)
                return new Vector3(0, 0, 1);
            return Placement.AbsTransform.mQuat * new Vector3(0, 0, 1);
        }

        Vector3 GetWorldUp()
        {
            if (Placement == null)
                return new Vector3(0, 1, 0);
            return Placement.AbsTransform.mQuat * new Vector3(0, 1, 0);
        }

        /// <summary>开始播放; 已在播放则先停掉旧 voice。返回新 voice 句柄 (无声音/无音频模块时为 null)</summary>
        public TtAudioVoiceHandle Play()
        {
            var data = AudioData;
            if (data == null || data.Sound == null)
                return null;
            var module = TtEngine.Instance?.AudioModule;
            var audioManager = module?.AudioManager;
            if (audioManager == null)
                return null;

            Stop(0.0f);
            var desc = new TtAudioPlayDesc()
            {
                Bus = data.Bus,
                Volume = Math.Max(0.0f, data.Volume),
                Pitch = Math.Max(0.05f, data.Pitch),
                Loop = data.bLoop,
                Spatialized = data.bSpatialized,
                Position = GetWorldPosVector3(),
                Priority = data.Priority,
                FadeInSeconds = Math.Max(0.0f, data.FadeInSeconds),
            };
            if (data.AttenuationName != null)
            {
                desc.Attenuation = module.AttenuationManager?.GetSoundAttenuationSync(data.AttenuationName);
            }
            var handle = audioManager.PlayWave(data.Sound, desc);
            mHandle = handle;
            if (handle != null)
            {
                handle.OnStopped = OnVoiceStopped;
            }
            return handle;
        }
        public void Stop(float fadeOutSeconds = 0.0f)
        {
            var handle = mHandle;
            mHandle = null;
            if (handle != null)
            {
                handle.OnStopped = null;
                handle.Stop(fadeOutSeconds);
            }
        }
        public void Pause()
        {
            mHandle?.Pause();
        }
        public void Resume()
        {
            mHandle?.Resume();
        }
        public void Restart()
        {
            Stop(0.0f);
            Play();
        }

        void OnVoiceStopped(TtAudioVoiceHandle handle, EAudioStopReason reason)
        {
            if (ReferenceEquals(mHandle, handle))
                mHandle = null;
        }

        public override bool OnTickLogic(TtNodeTickParameters args)
        {
            var handle = mHandle;
            if (handle != null)
            {
                if (!handle.IsActive)
                {
                    handle.OnStopped = null;
                    mHandle = null;
                }
                else if (handle.Spatialized)
                {
                    handle.Position = GetWorldPosVector3();
                }
            }
            return true;
        }

        public override void Dispose()
        {
            Stop(0.0f);
            base.Dispose();
        }

        public static async Thread.Async.TtTask<TtAudioNode> AddAudioNode(
            TtWorld world, TtNode parent, TtAudioNodeData data, DVector3 pos)
        {
            var node = await TtNode.SpawnNode<TtAudioNode>(
                parent, null, data, EBoundVolumeType.Box, typeof(TtPlacement)) as TtAudioNode;
            if (node != null && node.Placement != null)
            {
                node.Placement.SetTransform(in pos, in Vector3.One, in Quaternion.Identity);
            }
            return node;
        }
    }
}
