using System;
using System.Collections.Generic;
using System.Text;
using EngineNS.Audio;

namespace EngineNS.Animation.Notify
{
    [Rtti.Meta("")]
    public class SoundAnimNotify : TtTransientAnimNotify
    {
        [Rtti.Meta("")]
        [RName.PGRName(FilterExts = TtSoundWave.AssetExt)]
        public RName Sound { get; set; }
        [System.ComponentModel.Category("Audio")]
        [Rtti.Meta("")]
        public float Volume { get; set; } = 1.0f;
        [System.ComponentModel.Category("Audio")]
        [Rtti.Meta("")]
        public float Pitch { get; set; } = 1.0f;
        [System.ComponentModel.Category("Audio")]
        [Rtti.Meta("")]
        public EAudioBus Bus { get; set; } = EAudioBus.SFX;
        [System.ComponentModel.Category("Audio")]
        [Rtti.Meta("")]
        public bool Spatialize { get; set; } = true;
        public override void Trigger(long beforeTime, long afterTime)
        {
            base.Trigger(beforeTime, afterTime);
            if (Sound == null)
                return;
            var audio = TtEngine.Instance?.AudioModule?.AudioManager;
            if (audio == null)
                return;
            audio.PlayNotifySound(Sound, Volume, Pitch, Bus, Spatialize);
        }
    }
}
