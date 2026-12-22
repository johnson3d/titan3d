using System;

namespace EngineNS.Editor.Forms
{
    /// <summary>
    /// 音频混音台窗口: 输出设备状态 / 开关、5 条总线 (Master/Music/SFX/Voice/UI) 的
    /// 音量-静音-独奏与实时峰值条、活动 voice 数、听觉者与音量区状态。
    /// 数据直接读写 TtAudioManager/TtAudioMixer, 不持有任何额外副本。
    /// </summary>
    public class TtAudioMixerWindow : IRootForm
    {
        public TtAudioMixerWindow()
        {
            TtEngine.RootFormManager.RegRootForm(this);
        }

        public async Thread.Async.TtTask<bool> Initialize()
        {
            await EngineNS.Thread.TtAsyncDummyClass.DummyFunc();
            return true;
        }

        public void Dispose() { }

        bool mVisible = false;
        public bool Visible { get => mVisible; set => mVisible = value; }
        public uint DockId { get; set; }
        public ImGuiWindowClass DockKeyClass { get; }
        public ImGuiCond_ DockCond { get; set; } = ImGuiCond_.ImGuiCond_FirstUseEver;

        readonly float[] mPeaks = new float[Audio.TtAudioMixer.BusCount];
        readonly float[] mPeakSmooth = new float[Audio.TtAudioMixer.BusCount];

        public unsafe void OnDraw()
        {
            if (!Visible)
                return;

            var size = new Vector2(560, 480);
            ImGuiAPI.SetNextWindowSize(in size, ImGuiCond_.ImGuiCond_FirstUseEver);
            var result = EGui.UIProxy.DockProxy.BeginMainForm(TtLocalization.Label("AudioMixer", "###AudioMixer"), this, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (result)
            {
                DockId = ImGuiAPI.GetWindowDockID();
                var audioMgr = TtEngine.Instance?.AudioModule?.AudioManager;
                if (audioMgr == null)
                {
                    ImGuiAPI.TextUnformatted(TtLocalization.Tr("Audio module is not available."));
                }
                else
                {
                    DrawOutputSection(audioMgr);
                    ImGuiAPI.Separator();
                    DrawBusTable(audioMgr);
                    ImGuiAPI.Separator();
                    DrawListenerSection(audioMgr);
                }
            }
            EGui.UIProxy.DockProxy.EndMainForm(result);
        }

        void DrawOutputSection(Audio.TtAudioManager audioMgr)
        {
            ImGuiAPI.TextUnformatted(TtLocalization.Format("Output: {0} / {1}   Status: {2}",
                string.IsNullOrEmpty(audioMgr.OutputDriverName) ? "-" : audioMgr.OutputDriverName,
                string.IsNullOrEmpty(audioMgr.Output.DeviceName) ? "-" : audioMgr.Output.DeviceName,
                audioMgr.IsOutputOpen ? TtLocalization.Tr("Open") : TtLocalization.Tr("Closed")));
            if (!string.IsNullOrEmpty(audioMgr.OutputLastError))
            {
                ImGuiAPI.TextUnformatted(TtLocalization.Format("Output error: {0}", audioMgr.OutputLastError));
            }

            var btSize = Vector2.Zero;
            if (audioMgr.IsOutputOpen)
            {
                if (EGui.UIProxy.CustomButton.ToolButton("Stop Output", in btSize))
                    audioMgr.StopOutput();
            }
            else
            {
                if (EGui.UIProxy.CustomButton.ToolButton("Start Output", in btSize))
                    audioMgr.StartOutput();
            }
            ImGuiAPI.SameLine(0, -1);
            if (EGui.UIProxy.CustomButton.ToolButton("Stop All Voices", in btSize))
                audioMgr.StopAll(0.0f);
            ImGuiAPI.SameLine(0, -1);
            if (EGui.UIProxy.CustomButton.ToolButton("Reset Mixer", in btSize))
            {
                for (int b = 0; b < Audio.TtAudioMixer.BusCount; ++b)
                {
                    var bus = (Audio.EAudioBus)b;
                    audioMgr.Mixer.SetBaseVolume(bus, 1.0f);
                    audioMgr.Mixer.SetBaseMute(bus, false);
                    audioMgr.Mixer.SetBaseSolo(bus, false);
                }
                audioMgr.Mixer.ClearBusOverrides();
            }
            ImGuiAPI.TextUnformatted(TtLocalization.Format("Active voices: {0} / {1}   Mixer rate: {2} Hz",
                audioMgr.Mixer.ActiveVoiceCount, Audio.TtAudioMixer.MaxVoices, audioMgr.Mixer.OutputSampleRate));
        }

        unsafe void DrawBusTable(Audio.TtAudioManager audioMgr)
        {
            var mixer = audioMgr.Mixer;
            mixer.GetBusPeaks(mPeaks);
            for (int b = 0; b < Audio.TtAudioMixer.BusCount; ++b)
            {
                var peak = Math.Clamp(mPeaks[b], 0.0f, 1.0f);
                mPeakSmooth[b] = Math.Max(peak, mPeakSmooth[b] * 0.92f);
                if (mPeakSmooth[b] < 0.001f)
                    mPeakSmooth[b] = 0.0f;
            }

            var tableFlags = ImGuiTableFlags_.ImGuiTableFlags_BordersInnerV |
                ImGuiTableFlags_.ImGuiTableFlags_BordersOuterH |
                ImGuiTableFlags_.ImGuiTableFlags_RowBg;
            if (ImGuiAPI.BeginTable("AudioMixerBuses", 5, tableFlags, in Vector2.Zero, 0.0f))
            {
                ImGuiAPI.TableSetupColumn("Bus", ImGuiTableColumnFlags_.ImGuiTableColumnFlags_WidthFixed, 80, 0);
                ImGuiAPI.TableSetupColumn("Volume", ImGuiTableColumnFlags_.ImGuiTableColumnFlags_WidthFixed, 180, 0);
                ImGuiAPI.TableSetupColumn("Mute", ImGuiTableColumnFlags_.ImGuiTableColumnFlags_WidthFixed, 56, 0);
                ImGuiAPI.TableSetupColumn("Solo", ImGuiTableColumnFlags_.ImGuiTableColumnFlags_WidthFixed, 56, 0);
                ImGuiAPI.TableSetupColumn("Peak", ImGuiTableColumnFlags_.ImGuiTableColumnFlags_WidthFixed, 130, 0);

                ImGuiAPI.TableNextRow(ImGuiTableRowFlags_.ImGuiTableRowFlags_Headers, 0);
                ImGuiAPI.TableSetColumnIndex(0);
                ImGuiAPI.TextUnformatted(TtLocalization.Tr("Bus"));
                ImGuiAPI.TableSetColumnIndex(1);
                ImGuiAPI.TextUnformatted(TtLocalization.Tr("Volume"));
                ImGuiAPI.TableSetColumnIndex(2);
                ImGuiAPI.TextUnformatted(TtLocalization.Tr("Mute"));
                ImGuiAPI.TableSetColumnIndex(3);
                ImGuiAPI.TextUnformatted(TtLocalization.Tr("Solo"));
                ImGuiAPI.TableSetColumnIndex(4);
                ImGuiAPI.TextUnformatted(TtLocalization.Tr("Peak"));

                for (int b = 0; b < Audio.TtAudioMixer.BusCount; ++b)
                {
                    var bus = (Audio.EAudioBus)b;
                    ImGuiAPI.TableNextRow(ImGuiTableRowFlags_.ImGuiTableRowFlags_None, 0);

                    ImGuiAPI.TableSetColumnIndex(0);
                    ImGuiAPI.TextUnformatted(bus.ToString());

                    ImGuiAPI.TableSetColumnIndex(1);
                    float vol = mixer.GetBaseVolume(bus);
                    ImGuiAPI.SetNextItemWidth(160.0f);
                    if (ImGuiAPI.SliderFloat("##busvol" + b, ref vol, 0.0f, 2.0f, "%.2f", ImGuiSliderFlags_.ImGuiSliderFlags_None))
                        mixer.SetBaseVolume(bus, vol);

                    ImGuiAPI.TableSetColumnIndex(2);
                    bool mute = mixer.GetBaseMute(bus);
                    if (EGui.UIProxy.CheckBox.DrawCheckBox("##busmute" + b, ref mute, false))
                        mixer.SetBaseMute(bus, mute);

                    ImGuiAPI.TableSetColumnIndex(3);
                    if (b == (int)Audio.EAudioBus.Master)
                    {
                        ImGuiAPI.TextUnformatted("-");
                    }
                    else
                    {
                        bool solo = mixer.GetBaseSolo(bus);
                        if (EGui.UIProxy.CheckBox.DrawCheckBox("##bussolo" + b, ref solo, false))
                            mixer.SetBaseSolo(bus, solo);
                    }

                    ImGuiAPI.TableSetColumnIndex(4);
                    DrawPeakBar(mPeakSmooth[b]);
                }
                ImGuiAPI.EndTable();
            }
        }

        unsafe void DrawPeakBar(float peak)
        {
            var pos = ImGuiAPI.GetCursorScreenPos();
            var barSize = new Vector2(110.0f, 14.0f);
            ImGuiAPI.Dummy(in barSize);
            var drawList = ImGuiAPI.GetWindowDrawList();
            var barMin = pos;
            var barMax = new Vector2(pos.X + barSize.X, pos.Y + barSize.Y);
            drawList.AddRectFilled(in barMin, in barMax, 0xFF202020, 2.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
            if (peak > 0.0f)
            {
                float w = Math.Clamp(peak, 0.0f, 1.0f) * barSize.X;
                var fillMax = new Vector2(pos.X + w, pos.Y + barSize.Y);
                uint color = peak > 0.95f ? 0xFF4040FF : (peak > 0.75f ? 0xFF40B0FF : 0xFF50D070);
                drawList.AddRectFilled(in barMin, in fillMax, color, 2.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
            }
        }

        void DrawListenerSection(Audio.TtAudioManager audioMgr)
        {
            var listener = audioMgr.Mixer.GetListener();
            ImGuiAPI.TextUnformatted(TtLocalization.Format("Listener: pos=({0:F2}, {1:F2}, {2:F2})   fwd=({3:F2}, {4:F2}, {5:F2})",
                listener.Position.X, listener.Position.Y, listener.Position.Z,
                listener.Forward.X, listener.Forward.Y, listener.Forward.Z));
            ImGuiAPI.TextUnformatted(TtLocalization.Format("Listener override: {0}   Volume zones: {1}",
                audioMgr.IsListenerOverridden ? TtLocalization.Tr("On") : TtLocalization.Tr("Off"),
                audioMgr.RegisteredVolumeZoneCount));
            if (audioMgr.IsListenerOverridden)
            {
                var btSize = Vector2.Zero;
                if (EGui.UIProxy.CustomButton.ToolButton("Clear Listener Override", in btSize))
                    audioMgr.ClearListenerOverride();
            }
        }
    }
}
