//This is a flag, Please keep it!
using System;
using System.ComponentModel;
using EngineNS;
using EngineNS.GamePlay.Scene;
using EngineNS.Thread.Async;

namespace TtBehavior_a4f8d2c1_7b39_4e6a_9c52_1d8e0b3a4f70
{
    public class pendant_swing : EngineNS.GamePlay.Scene.TtBehavior
    {
        [Category("Option")]
        [EngineNS.Rtti.Meta("")]
        public bool EnableSwing { get; set; } = true;

        [Category("Option")]
        [EngineNS.Rtti.Meta("")]
        public float SwingAmplitudeDeg { get; set; } = 16.0f;

        [Category("Option")]
        [EngineNS.Rtti.Meta("")]
        public float SwingFrequencyHz { get; set; } = 0.42f;

        [Category("Option")]
        [EngineNS.Rtti.Meta("")]
        public float RollAmplitudeDeg { get; set; } = 3.5f;

        private double mElapsedSeconds = 0.0;

        public override async TtTask BeginPlay(TtNode node)
        {
            mElapsedSeconds = 0.0;
        }

        public override void Tick(TtNode node)
        {
            if (!EnableSwing)
                return;

            var engine = TtEngine.Instance;
            if (engine == null || node?.Placement == null)
                return;

            double dt = engine.ElapseTickCountMS * 0.001;
            if (dt <= 0.0 || dt > 0.25)
                dt = 1.0 / 60.0;
            mElapsedSeconds += dt;

            double phase = mElapsedSeconds * SwingFrequencyHz * Math.PI * 2.0;
            float swingZ = (float)(Math.Sin(phase) * (SwingAmplitudeDeg * Math.PI / 180.0));
            float swingX = (float)(Math.Cos(phase * 0.5) * (RollAmplitudeDeg * Math.PI / 180.0));
            node.Placement.Quat = Quaternion.RotationYawPitchRoll(0.0f, swingX, swingZ);
        }

        public override void DestroyNode(TtNode node)
        {
        }
    }
}
