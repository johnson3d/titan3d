using System;
using System.ComponentModel;

namespace EngineNS.Audio
{
    /// <summary>
    /// 混音总线。所有声音最终都汇入 Master, 中间四条是常见的分组总线,
    /// 音量区 (TtAudioVolumeNode) 与混音台都按总线做增益/静音控制。
    /// </summary>
    public enum EAudioBus
    {
        Master = 0,
        Music = 1,
        SFX = 2,
        Voice = 3,
        UI = 4,
        Count = 5,
    }

    /// <summary>距离衰减曲线的形态</summary>
    public enum EAudioAttenuationMode
    {
        /// <summary>内半径内 1, 半径外 0, 中间线性</summary>
        Linear = 0,
        /// <summary>对数衰减, 内半径内 1, 之后按 1 - log 变化</summary>
        Logarithmic = 1,
        /// <summary>反比衰减 1/(1+rolloff*(d/r-1)), 内半径外平滑趋近 0</summary>
        Inverse = 2,
    }

    public enum EAudioPlayState
    {
        Stopped = 0,
        Playing = 1,
        Paused = 2,
    }

    /// <summary>Voice 被停下的原因, 用于回调里区分"播完了"和"被顶掉了"</summary>
    public enum EAudioStopReason
    {
        None = 0,
        Finished = 1,
        Stopped = 2,
        Stolen = 3,
        Disposed = 4,
    }

    /// <summary>
    /// 3D 听觉者状态。由音频模块每帧从当前相机更新, 也可以手动 SetListener 覆盖。
    /// 坐标使用世界空间 (右手系与引擎一致), Right 方向由 Up/Forward 叉乘得到。
    /// </summary>
    public struct TtAudioListener
    {
        public Vector3 Position;
        public Vector3 Forward;
        public Vector3 Up;

        public static TtAudioListener Default
        {
            get
            {
                return new TtAudioListener()
                {
                    Position = new Vector3(0, 0, 0),
                    Forward = new Vector3(0, 0, 1),
                    Up = new Vector3(0, 1, 0),
                };
            }
        }

        /// <summary>耳间轴 (左到右)。Forward/Up 退化时回退到 +X。</summary>
        public Vector3 GetRight()
        {
            var r = Vector3.Cross(in Up, in Forward);
            var len = r.Length();
            if (len < 1e-5f)
                return new Vector3(1, 0, 0);
            return new Vector3(r.X / len, r.Y / len, r.Z / len);
        }
    }
}
