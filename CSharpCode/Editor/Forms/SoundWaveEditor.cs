using System;
using System.Collections.Generic;
using EngineNS.Audio;
using EngineNS.Thread.Async;

namespace EngineNS.Editor.Forms
{
    /// <summary>
    /// TtSoundWave 编辑器: 左侧属性面板, 右侧波形显示 / 循环区编辑 / 预览播放。
    /// 波形用 TtPcmData.ComputePeakEnvelope 按像素列压缩后经 ImDrawList 绘制,
    /// 不依赖图形管线资源, 预览播放走 TtAudioManager.PlayWave -> TtAudioMixer。
    /// </summary>
    public class TtSoundWaveEditor : Editor.IAssetEditor, IRootForm
    {
        public TtSoundWave SoundWave;
        public EGui.Controls.PropertyGrid.TtPropertyGrid PropGrid = new EGui.Controls.PropertyGrid.TtPropertyGrid();

        #region 统一Undo/Redo(开门)
        public bool EnableUndoRedo => EditorHistory != null;
        public Infrastructure.TtEditorHistory EditorHistory => mEditorHistory;
        Infrastructure.TtEditorHistory mEditorHistory = new Infrastructure.TtEditorHistory();
        Infrastructure.TtEditorHistoryPanel mHistoryPanel = new Infrastructure.TtEditorHistoryPanel();
        #endregion

        ~TtSoundWaveEditor()
        {
            Dispose();
        }
        public void Dispose()
        {
            StopPreview();
            SoundWave = null;
            PropGrid.Target = null;
            PropGrid.HistoryHost = null;
            mEditorHistory?.Clear();
        }

        #region IAssetEditor
        public RName AssetName { get; set; }
        protected bool mVisible = true;
        public bool Visible { get => mVisible; set => mVisible = value; }
        public uint DockId { get; set; }
        ImGuiWindowClass mDockKeyClass;
        public ImGuiWindowClass DockKeyClass => mDockKeyClass;
        public ImGuiCond_ DockCond { get; set; } = ImGuiCond_.ImGuiCond_FirstUseEver;
        public float LoadingPercent { get; set; } = 1.0f;
        public string ProgressText { get; set; } = "Loading";

        public IRootForm GetRootForm()
        {
            return this;
        }

        public async Thread.Async.TtTask<bool> Initialize()
        {
            await PropGrid.Initialize();
            return true;
        }

        public void OnCloseEditor()
        {
            StopPreview();
            Dispose();
        }

        bool mDockInitialized = false;
        protected void ResetDockspace(bool force = false)
        {
            var pos = ImGuiAPI.GetCursorPos();
            var id = ImGuiAPI.GetID(AssetName.Name + "_Dockspace");
            mDockKeyClass.ClassId = id;
            ImGuiAPI.DockSpace(id, Vector2.Zero, ImGuiDockNodeFlags_.ImGuiDockNodeFlags_None, mDockKeyClass);
            if (mDockInitialized && !force)
                return;
            ImGuiAPI.DockBuilderRemoveNode(id);
            ImGuiAPI.DockBuilderAddNode(id, ImGuiDockNodeFlags_.ImGuiDockNodeFlags_None);
            ImGuiAPI.DockBuilderSetNodePos(id, pos);
            ImGuiAPI.DockBuilderSetNodeSize(id, Vector2.One);
            mDockInitialized = true;

            var rightId = id;
            uint leftId = 0;
            ImGuiAPI.DockBuilderSplitNode(rightId, ImGuiDir.ImGuiDir_Left, 0.26f, ref leftId, ref rightId);

            // History 单独占右下方一个 dock 节点, 不和 Left 共用标签页:
            // 多标签 dock 节点的选中页会被 imgui.ini 里的旧记录带偏, 默认就看不到属性面板了
            uint historyId = 0;
            uint mainRightId = rightId;
            ImGuiAPI.DockBuilderSplitNode(rightId, ImGuiDir.ImGuiDir_Down, 0.20f, ref historyId, ref mainRightId);

            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("Left", mDockKeyClass), leftId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("Waveform", mDockKeyClass), mainRightId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("History", mDockKeyClass), historyId);
            ImGuiAPI.DockBuilderFinish(id);
        }

        public Vector2 WindowPos;
        public Vector2 WindowSize = new Vector2(1000, 620);
        public void OnDraw()
        {
            if (Visible == false || SoundWave == null)
                return;
            if (mPreviewHandle != null && !mPreviewHandle.IsActive)
                mPreviewHandle = null;

            ImGuiAPI.SetNextWindowSize(in WindowSize, ImGuiCond_.ImGuiCond_FirstUseEver);
            var result = EGui.UIProxy.DockProxy.BeginMainForm(GetWindowsName(), this, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (result)
            {
                if (ImGuiAPI.IsWindowFocused(ImGuiFocusedFlags_.ImGuiFocusedFlags_RootAndChildWindows))
                {
                    var mainEditor = TtEngine.Instance.GfxDevice.SlateApplication as Editor.TtMainEditorApplication;
                    if (mainEditor != null)
                        mainEditor.AssetEditorManager.CurrentActiveEditor = this;
                }
                WindowPos = ImGuiAPI.GetWindowPos();
                WindowSize = ImGuiAPI.GetWindowSize();
                DrawToolBar();
                ImGuiAPI.Separator();
            }
            ResetDockspace();
            EGui.UIProxy.DockProxy.EndMainForm(result);

            DrawLeft();
            DrawWaveformPanel();
            if (mEditorHistory != null)
                mHistoryPanel.OnDraw(in mDockKeyClass, "History", mEditorHistory);
        }

        protected unsafe void DrawToolBar()
        {
            var btSize = Vector2.Zero;
            if (EGui.UIProxy.CustomButton.ToolButton("Save", in btSize))
            {
                SaveAsset();
            }
            ImGuiAPI.SameLine(0, -1);
            if (EGui.UIProxy.CustomButton.ToolButton("Reload", in btSize))
            {
                ReloadAsset();
            }
            ImGuiAPI.SameLine(0, -1);
            bool playing = mPreviewHandle != null && mPreviewHandle.IsActive;
            if (EGui.UIProxy.CustomButton.ToolButton(playing ? "Stop" : "Play", in btSize))
            {
                if (playing)
                    StopPreview();
                else
                    StartPreview();
            }
            ImGuiAPI.SameLine(0, -1);
            bool loop = mPreviewLoop;
            if (EGui.UIProxy.CheckBox.DrawCheckBox("Loop", ref loop, false))
            {
                mPreviewLoop = loop;
                if (mPreviewHandle != null && mPreviewHandle.IsActive)
                    StartPreview();
            }
            ImGuiAPI.SameLine(0, -1);
            Infrastructure.EditorUndoUtils.DrawUndoRedoButtons(mEditorHistory);
            Infrastructure.EditorUndoUtils.HandleUndoShortcut(mEditorHistory);
        }

        bool mLeftShow = true;
        protected unsafe void DrawLeft()
        {
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "Left", ref mLeftShow, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                PropGrid.OnDraw(true, false, false);
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }

        public void OnEvent(in Bricks.Input.Event e)
        {
        }

        public string GetWindowsName()
        {
            return AssetName != null ? AssetName.Name : "SoundWave";
        }

        public async Thread.Async.TtTask<bool> OpenEditor(TtMainEditorApplication mainEditor, RName name, object arg, bool saveLayout)
        {
            AssetName = name;
            // CreateAsset 每次返回全新实例 (不经过 Manager 缓存), 编辑器在独立副本上修改
            var source = await name.CreateAsset<TtSoundWave>();
            if (source == null)
            {
                var mgr = TtEngine.Instance?.AudioModule?.SoundWaveManager;
                if (mgr != null)
                    source = await mgr.CreateSoundWave(name);
            }
            if (source == null)
                return false;
            SoundWave = source;
            SoundWave.AssetName = name;
            PropGrid.Target = SoundWave;
            mEditorHistory?.Clear();
            PropGrid.HistoryHost = mEditorHistory;
            InvalidateEnvelope();
            mPreviewStartSeconds = 0.0;
            ClearTrimSelection();
            return true;
        }
        #endregion IAssetEditor

        #region Asset operations
        void SaveAsset()
        {
            if (SoundWave == null || AssetName == null)
                return;
            SoundWave.AssetName = AssetName;
            SoundWave.SaveAssetTo(AssetName);
            // 刷新运行时缓存, 下次播放取到磁盘上的新内容
            TtEngine.Instance?.AudioModule?.SoundWaveManager?.ReloadSoundWave(AssetName);
            mEditorHistory?.SetSavePoint();
        }

        void ReloadAsset()
        {
            if (AssetName == null)
                return;
            StopPreview();
            var wave = TtSoundWave.LoadFromFile(AssetName.Address);
            if (wave == null)
            {
                Profiler.Log.WriteLine<Profiler.TtEditorGategory>(Profiler.ELogTag.Warning, "SoundWave",
                    $"Reload failed: {AssetName.Address}");
                return;
            }
            wave.AssetName = AssetName;
            SoundWave = wave;
            PropGrid.Target = SoundWave;
            PropGrid.HistoryHost = mEditorHistory;
            mEditorHistory?.Clear();
            InvalidateEnvelope();
            mPreviewStartSeconds = 0.0;
            ClearTrimSelection();
        }
        #endregion Asset operations

        #region Preview playback
        TtAudioVoiceHandle mPreviewHandle;
        bool mPreviewLoop = false;
        double mPreviewStartSeconds = 0.0;

        void StartPreview()
        {
            var mgr = TtEngine.Instance?.AudioModule?.AudioManager;
            if (mgr == null || SoundWave == null || SoundWave.PcmData == null)
                return;
            if (!mgr.IsOutputOpen)
                mgr.StartOutput();
            StopPreview();
            var desc = new TtAudioPlayDesc()
            {
                Bus = SoundWave.DefaultBus,
                Loop = mPreviewLoop,
                IgnoreWaveLoop = true,
                LoopStartFrame = SoundWave.EffectiveLoopStartFrame,
                LoopEndFrame = SoundWave.EffectiveLoopEndFrame,
                StartFrame = mPreviewStartSeconds * Math.Max(1, SoundWave.SampleRate),
            };
            mPreviewHandle = mgr.PlayWave(SoundWave, desc);
        }

        void StopPreview()
        {
            if (mPreviewHandle != null)
            {
                mPreviewHandle.Stop(0.0f);
                mPreviewHandle = null;
            }
        }
        #endregion Preview playback

        #region Waveform panel
        bool mWaveformShow = true;
        int mDragLoop = 0; // 0=none, 1=loop start, 2=loop end
        bool mDragLoopEdited = false;
        // 裁剪选区 [mSelStartFrame, mSelEndFrame), -1 表示无选区; Shift+左键拖拽波形生成
        long mSelStartFrame = -1;
        long mSelEndFrame = -1;
        bool mDragSelecting = false;
        long mDragSelectAnchor = 0;

        void ClearTrimSelection()
        {
            mSelStartFrame = -1;
            mSelEndFrame = -1;
            mDragSelecting = false;
        }

        float[] mEnvMin;
        float[] mEnvMax;
        object mEnvPcm;
        int mEnvBuckets;

        void InvalidateEnvelope()
        {
            mEnvPcm = null;
            mEnvBuckets = 0;
        }

        void EnsureEnvelope(TtPcmData pcm, int buckets)
        {
            if (ReferenceEquals(mEnvPcm, pcm) && mEnvBuckets == buckets && mEnvMin != null)
                return;
            mEnvMin = new float[buckets];
            mEnvMax = new float[buckets];
            pcm.ComputePeakEnvelope(buckets, mEnvMin, mEnvMax);
            mEnvPcm = pcm;
            mEnvBuckets = buckets;
        }

        protected unsafe void DrawWaveformPanel()
        {
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "Waveform", ref mWaveformShow, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                if (SoundWave == null)
                {
                    ImGuiAPI.TextUnformatted(TtLocalization.Tr("No SoundWave loaded."));
                }
                else
                {
                    DrawWaveformHeader();
                    ImGuiAPI.Separator();
                    DrawWaveformCanvas();
                }
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }

        unsafe void DrawWaveformHeader()
        {
            var pcm = SoundWave.PcmData;
            if (pcm == null)
            {
                ImGuiAPI.TextUnformatted(TtLocalization.Tr("No PCM data loaded. Drag a wav/ogg/mp3/flac into ContentBrowser to import."));
                return;
            }
            ImGuiAPI.TextUnformatted(TtLocalization.Format("SampleRate: {0} Hz   Channels: {1}   Frames: {2}   Duration: {3}   Peak: {4:F3}",
                pcm.SampleRate, pcm.Channels, pcm.FrameCount, FormatSeconds(pcm.DurationSeconds), pcm.GetPeak()));
            long loopFrames = SoundWave.EffectiveLoopEndFrame - SoundWave.EffectiveLoopStartFrame;
            double loopSeconds = loopFrames / (double)Math.Max(1, pcm.SampleRate);
            ImGuiAPI.TextUnformatted(TtLocalization.Format("Loop region: [{0}, {1}] frames ({2})   Asset bLoop: {3}   Preview Loop: {4}",
                SoundWave.EffectiveLoopStartFrame, SoundWave.EffectiveLoopEndFrame, FormatSeconds(loopSeconds),
                SoundWave.bLoop ? TtLocalization.Tr("on") : TtLocalization.Tr("off"),
                mPreviewLoop ? TtLocalization.Tr("on") : TtLocalization.Tr("off")));
            ImGuiAPI.TextUnformatted(TtLocalization.Tr("Left click waveform: set preview start; with Preview Loop on, drag the orange handles to set the loop region; Shift+drag to select a region, then click 'Trim to Selection' to crop. bLoop in the left panel makes looping the asset default."));
            var btSize = Vector2.Zero;
            if (EGui.UIProxy.CustomButton.ToolButton("Reset Loop", in btSize))
            {
                SoundWave.LoopStartFrame = 0;
                SoundWave.LoopEndFrame = 0;
                if (mPreviewHandle != null && mPreviewHandle.IsActive)
                    StartPreview();
            }
            ImGuiAPI.SameLine(0, -1);
            if (EGui.UIProxy.CustomButton.ToolButton("Normalize", in btSize))
            {
                pcm.Normalize(0.99f);
                InvalidateEnvelope();
            }
            if (mSelStartFrame >= 0 && mSelEndFrame > mSelStartFrame)
            {
                ImGuiAPI.SameLine(0, -1);
                if (EGui.UIProxy.CustomButton.ToolButton("Trim to Selection", in btSize))
                    TrimToSelection();
                ImGuiAPI.SameLine(0, -1);
                if (EGui.UIProxy.CustomButton.ToolButton("Clear Selection", in btSize))
                    ClearTrimSelection();
            }
            if (mPreviewLoop && loopSeconds > 0.0 && loopSeconds < 0.1)
            {
                ImGuiAPI.TextColored(new Vector4(1f, 0.75f, 0.25f, 1f), TtLocalization.Format(
                    "Looping a {0} clip repeats it {1:F0} times/s and sounds like a buzz. Loop is for seamless clips (ambience/music); use a SoundCue for one-shot variants.",
                    FormatSeconds(loopSeconds), 1.0 / loopSeconds));
            }
        }

        unsafe void DrawWaveformCanvas()
        {
            var pcm = SoundWave.PcmData;
            if (pcm == null || pcm.FrameCount <= 0)
            {
                ImGuiAPI.TextUnformatted(TtLocalization.Tr("Empty PCM data."));
                return;
            }

            var avail = ImGuiAPI.GetContentRegionAvail();
            float width = avail.X > 32.0f ? avail.X : 512.0f;
            float height = avail.Y > 180.0f ? avail.Y - 4.0f : 220.0f;
            // 为画布下方的 Preview / Selection 状态行留出高度, 否则被面板底边裁掉
            float footerLineH = ImGuiAPI.GetFontSize() + 6.0f;
            if (avail.Y > 180.0f)
                height = Math.Max(120.0f, avail.Y - footerLineH * 2.0f - 8.0f);
            var canvasSize = new Vector2(width, height);
            var origin = ImGuiAPI.GetCursorScreenPos();
            var canvasEnd = origin + canvasSize;
            var drawList = ImGuiAPI.GetWindowDrawList();
            uint colorBg = EGui.UIProxy.StyleConfig.Instance.PanelBackground;
            uint colorGrid = EGui.UIProxy.StyleConfig.Instance.GridColor;
            uint colorText = EGui.UIProxy.StyleConfig.Instance.TextColor;

            drawList.AddRectFilled(in origin, in canvasEnd, colorBg, 3.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
            drawList.AddRect(in origin, in canvasEnd, colorGrid, 3.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll, 1.0f);

            ImGuiAPI.InvisibleButton("##SoundWaveCanvas", in canvasSize, ImGuiButtonFlags_.ImGuiButtonFlags_MouseButtonLeft);
            bool hovered = ImGuiAPI.IsItemHovered(ImGuiHoveredFlags_.ImGuiHoveredFlags_None);
            var mouse = ImGuiAPI.GetMousePos();
            bool leftDown = ImGuiAPI.IsMouseDown(ImGuiMouseButton_.ImGuiMouseButton_Left);
            bool leftClicked = ImGuiAPI.IsMouseClicked(ImGuiMouseButton_.ImGuiMouseButton_Left, false);

            float duration = (float)SoundWave.DurationSeconds;
            if (duration <= 1e-4f)
                duration = 1.0f;
            float midY = (origin.Y + canvasEnd.Y) * 0.5f;
            float halfH = canvasSize.Y * 0.5f - 10.0f;
            if (halfH < 4.0f)
                halfH = 4.0f;

            int buckets = Math.Clamp((int)canvasSize.X, 16, 2048);
            EnsureEnvelope(pcm, buckets);

            long totalFrames = pcm.FrameCount;
            float XOfFrame(long frame)
            {
                return origin.X + Math.Clamp((float)frame / totalFrames, 0.0f, 1.0f) * canvasSize.X;
            }
            long FrameOfX(float x)
            {
                float t = Math.Clamp((x - origin.X) / canvasSize.X, 0.0f, 1.0f);
                return (long)Math.Round(t * totalFrames);
            }
            float XOfSeconds(double seconds)
            {
                return origin.X + Math.Clamp((float)(seconds / duration), 0.0f, 1.0f) * canvasSize.X;
            }

            long loopStart = SoundWave.EffectiveLoopStartFrame;
            long loopEnd = SoundWave.EffectiveLoopEndFrame;
            bool showLoop = (SoundWave.bLoop || mPreviewLoop) && loopEnd > loopStart;
            float loopStartX = XOfFrame(loopStart);
            float loopEndX = XOfFrame(loopEnd);
            if (showLoop)
            {
                var loopMin = new Vector2(loopStartX, origin.Y + 1.0f);
                var loopMax = new Vector2(loopEndX, canvasEnd.Y - 1.0f);
                drawList.AddRectFilled(in loopMin, in loopMax, 0x3320C070, 0.0f, ImDrawFlags_.ImDrawFlags_None);
            }

            drawList.PushClipRect(in origin, in canvasEnd, true);

            // 时间刻度与网格: 短音频刻度步进小于 0.1s 时用 ms 标注, 避免都格式化成 "0s"
            // 刻度最小间距按当前字体实际文本宽度计算, 高 DPI 下文字更宽也不会重叠
            float labelWidth = ImGuiAPI.CalcTextSize("0.00ms", false, 0.0f).X + 14.0f;
            float tickStep = PickTickStep(duration, canvasSize.X, labelWidth);
            // 步进确定后再用真实标签宽度(如 "145ms")校一次, 不够宽就按 1/2/5 序列放大
            float tickMargin = Math.Max(12.0f, ImGuiAPI.GetFontSize() * 0.6f);
            for (int pass = 0; pass < 4; ++pass)
            {
                float needW = ImGuiAPI.CalcTextSize(FormatTimeLabel(duration, tickStep), false, 0.0f).X + tickMargin;
                if (tickStep / duration * canvasSize.X >= needW)
                    break;
                float stepExp = MathF.Pow(10.0f, MathF.Floor(MathF.Log10(MathF.Max(tickStep, 1e-6f))));
                float stepNorm = tickStep / stepExp;
                if (stepNorm < 1.5f) tickStep = 2.0f * stepExp;
                else if (stepNorm < 3.5f) tickStep = 5.0f * stepExp;
                else tickStep = 10.0f * stepExp;
            }
            int tickCount = (int)Math.Floor(duration / tickStep + 1e-3f);
            for (int ti = 0; ti <= tickCount; ++ti)
            {
                float t = ti * tickStep;
                float x = origin.X + Math.Min(t / duration, 1.0f) * canvasSize.X;
                var p0 = new Vector2(x, origin.Y);
                var p1 = new Vector2(x, canvasEnd.Y);
                drawList.AddLine(in p0, in p1, colorGrid, 1.0f);
                string tickLabel = FormatTimeLabel(t, tickStep);
                float tickLabelW = ImGuiAPI.CalcTextSize(tickLabel, false, 0.0f).X;
                // 末尾标签向左移, 避免被画布右边界裁掉
                float textX = Math.Min(x + 2.0f, Math.Max(origin.X + 2.0f, canvasEnd.X - tickLabelW - 2.0f));
                var textPos = new Vector2(textX, origin.Y + 2.0f);
                drawList.AddText(in textPos, colorText, tickLabel, null);
            }

            // 中线
            var c0 = new Vector2(origin.X, midY);
            var c1 = new Vector2(canvasEnd.X, midY);
            drawList.AddLine(in c0, in c1, colorGrid, 1.0f);

            // 波形包络
            const uint waveColor = 0xFF66D08A;
            for (int b = 0; b < buckets; ++b)
            {
                float x = origin.X + (b + 0.5f) * canvasSize.X / buckets;
                float y0 = midY - mEnvMax[b] * halfH;
                float y1 = midY - mEnvMin[b] * halfH;
                if (y1 - y0 < 1.0f)
                    continue;
                var p0 = new Vector2(x, y0);
                var p1 = new Vector2(x, y1);
                drawList.AddLine(in p0, in p1, waveColor, 1.0f);
            }

            // 裁剪选区高亮 (Shift+拖拽): 半透明蓝色背景 + 两侧边界线
            if ((mSelStartFrame >= 0 || mDragSelecting) && mSelEndFrame > mSelStartFrame)
            {
                long selS = Math.Clamp(mSelStartFrame, 0, totalFrames);
                long selE = Math.Clamp(mSelEndFrame, 0, totalFrames);
                float selX0 = XOfFrame(selS);
                float selX1 = XOfFrame(selE);
                if (selX1 > selX0)
                {
                    var selMin = new Vector2(selX0, origin.Y + 1.0f);
                    var selMax = new Vector2(selX1, canvasEnd.Y - 1.0f);
                    drawList.AddRectFilled(in selMin, in selMax, 0x40FF8040, 0.0f, ImDrawFlags_.ImDrawFlags_None);
                    var se0 = new Vector2(selX0, origin.Y);
                    var se1 = new Vector2(selX0, canvasEnd.Y);
                    drawList.AddLine(in se0, in se1, 0xFFFF8040, 2.0f);
                    var se2 = new Vector2(selX1, origin.Y);
                    var se3 = new Vector2(selX1, canvasEnd.Y);
                    drawList.AddLine(in se2, in se3, 0xFFFF8040, 2.0f);
                }
            }

            // 播放进度
            double playSeconds = -1.0;
            if (mPreviewHandle != null && mPreviewHandle.IsActive)
                playSeconds = mPreviewHandle.PositionSeconds;
            if (playSeconds < 0.0 && mPreviewStartSeconds > 0.0)
                playSeconds = mPreviewStartSeconds;
            if (playSeconds >= 0.0)
            {
                float px = XOfSeconds(playSeconds);
                var p0 = new Vector2(px, origin.Y);
                var p1 = new Vector2(px, canvasEnd.Y);
                drawList.AddLine(in p0, in p1, 0xFF3030FF, 2.0f);
            }

            // 循环把手
            bool hotStartHandle = false, hotEndHandle = false;
            if (showLoop)
            {
                hotStartHandle = (hovered && Math.Abs(mouse.X - loopStartX) <= 6.0f && mouse.Y >= origin.Y && mouse.Y <= canvasEnd.Y) || mDragLoop == 1;
                hotEndHandle = (hovered && Math.Abs(mouse.X - loopEndX) <= 6.0f && mouse.Y >= origin.Y && mouse.Y <= canvasEnd.Y) || mDragLoop == 2;
                var hs0 = new Vector2(loopStartX, origin.Y);
                var hs1 = new Vector2(loopStartX, canvasEnd.Y);
                drawList.AddLine(in hs0, in hs1, hotStartHandle ? 0xFF80E0FF : 0xFF40B0FF, hotStartHandle ? 3.0f : 2.0f);
                var he0 = new Vector2(loopEndX, origin.Y);
                var he1 = new Vector2(loopEndX, canvasEnd.Y);
                drawList.AddLine(in he0, in he1, hotEndHandle ? 0xFF80E0FF : 0xFF40B0FF, hotEndHandle ? 3.0f : 2.0f);
            }

            drawList.PopClipRect();

            if (hotStartHandle || hotEndHandle)
                ImGuiAPI.SetMouseCursor(ImGuiMouseCursor_.ImGuiMouseCursor_ResizeEW);

            // 交互: Shift+左键拖拽裁剪选区 / 开始拖循环把手 / 点击波形设置预览起点
            bool shiftDown = ImGuiAPI.GetIO().KeyShift;
            if (hovered && leftClicked && mDragLoop == 0)
            {
                if (shiftDown && mouse.X >= origin.X && mouse.X <= canvasEnd.X)
                {
                    mDragSelectAnchor = FrameOfX(mouse.X);
                    mSelStartFrame = mDragSelectAnchor;
                    mSelEndFrame = mDragSelectAnchor;
                    mDragSelecting = true;
                }
                else if (showLoop && Math.Abs(mouse.X - loopStartX) <= 6.0f)
                {
                    mDragLoop = 1;
                }
                else if (showLoop && Math.Abs(mouse.X - loopEndX) <= 6.0f)
                {
                    mDragLoop = 2;
                }
                else if (mouse.X >= origin.X && mouse.X <= canvasEnd.X)
                {
                    double t = Math.Clamp((mouse.X - origin.X) / canvasSize.X, 0.0f, 1.0f) * duration;
                    mPreviewStartSeconds = t;
                    if (mPreviewHandle != null && mPreviewHandle.IsActive)
                        mPreviewHandle.PositionSeconds = mPreviewStartSeconds;
                }
            }

            if (mDragLoop != 0)
            {
                if (!leftDown)
                {
                    bool loopEdited = mDragLoopEdited;
                    mDragLoop = 0;
                    mDragLoopEdited = false;
                    if (loopEdited && mPreviewHandle != null && mPreviewHandle.IsActive)
                        StartPreview();
                }
                else
                {
                    long frame = FrameOfX(mouse.X);
                    long effStart = SoundWave.EffectiveLoopStartFrame;
                    long effEnd = SoundWave.EffectiveLoopEndFrame;
                    if (mDragLoop == 1)
                    {
                        long maxStart = Math.Max(0, effEnd - 1);
                        SoundWave.LoopStartFrame = Math.Clamp(frame, 0, maxStart);
                        mDragLoopEdited = true;
                    }
                    else if (mDragLoop == 2)
                    {
                        long minEnd = Math.Min(totalFrames, effStart + 1);
                        SoundWave.LoopEndFrame = Math.Clamp(frame, minEnd, totalFrames);
                        mDragLoopEdited = true;
                    }
                }
            }

            if (mDragSelecting)
            {
                if (!leftDown)
                {
                    mDragSelecting = false;
                    // 选区太窄(≤ 1 帧)视为误点, 清掉选区
                    if (mSelEndFrame - mSelStartFrame < 1)
                        ClearTrimSelection();
                }
                else
                {
                    long curFrame = FrameOfX(mouse.X);
                    mSelStartFrame = Math.Min(mDragSelectAnchor, curFrame);
                    mSelEndFrame = Math.Max(mDragSelectAnchor, curFrame);
                }
            }

            if (mPreviewHandle != null && mPreviewHandle.IsActive)
            {
                ImGuiAPI.TextUnformatted(TtLocalization.Format("Preview: {0} / {1}", FormatSeconds(mPreviewHandle.PositionSeconds), FormatSeconds(SoundWave.DurationSeconds)));
            }
            else
            {
                ImGuiAPI.TextUnformatted(TtLocalization.Format("Preview start: {0}", FormatSeconds(mPreviewStartSeconds)));
            }
            if (mSelEndFrame > mSelStartFrame && mSelStartFrame >= 0)
            {
                long selS = Math.Clamp(mSelStartFrame, 0, totalFrames);
                long selE = Math.Clamp(mSelEndFrame, 0, totalFrames);
                double selSec = (selE - selS) / (double)Math.Max(1, pcm.SampleRate);
                ImGuiAPI.TextUnformatted(TtLocalization.Format("Selection: [{0}, {1}] frames ({2}) - click 'Trim to Selection' to crop, 'Clear Selection' to cancel",
                    selS, selE, FormatSeconds(selSec)));
            }
        }

        unsafe void TrimToSelection()
        {
            var pcm = SoundWave?.PcmData;
            if (pcm == null)
                return;
            long total = pcm.FrameCount;
            long start = Math.Clamp(mSelStartFrame, 0, total);
            long end = Math.Clamp(mSelEndFrame, 0, total);
            if (end - start < 1 || (start == 0 && end == total))
                return;

            var oldPcm = pcm;
            long oldLoopStart = SoundWave.LoopStartFrame;
            long oldLoopEnd = SoundWave.LoopEndFrame;
            double oldPreviewSeconds = mPreviewStartSeconds;
            long newLen = end - start;
            var newPcm = pcm.Slice((int)start, (int)end);
            long newLoopStart = 0;
            long newLoopEnd = 0;
            if (SoundWave.bLoop && oldLoopEnd > oldLoopStart)
            {
                // 循环区映射到裁剪后的坐标, 完全落在选区外则重置为整段
                long ls = Math.Clamp(oldLoopStart - start, 0, newLen);
                long le = Math.Clamp(oldLoopEnd - start, 0, newLen);
                if (le > ls)
                {
                    newLoopStart = ls;
                    newLoopEnd = le;
                }
            }
            double newPreviewSeconds = Math.Clamp(oldPreviewSeconds - start / (double)Math.Max(1, pcm.SampleRate), 0.0, newPcm.DurationSeconds);
            System.Action<TtPcmData, long, long, double> apply = (data, loopStartF, loopEndF, previewSec) =>
            {
                StopPreview();
                SoundWave.PcmData = data;
                SoundWave.LoopStartFrame = loopStartF;
                SoundWave.LoopEndFrame = loopEndF;
                InvalidateEnvelope();
                mPreviewStartSeconds = Math.Clamp(previewSec, 0.0, Math.Max(0.0, data.DurationSeconds));
            };
            ClearTrimSelection();
            var cmd = new Infrastructure.TtDelegateCommand("Trim SoundWave",
                () => apply(newPcm, newLoopStart, newLoopEnd, newPreviewSeconds),
                () => apply(oldPcm, oldLoopStart, oldLoopEnd, oldPreviewSeconds));
            cmd.Seal();
            if (mEditorHistory != null)
                mEditorHistory.ExecuteCommand(cmd);
            else
                cmd.Do();
        }

        string FormatSeconds(double seconds)
        {
            if (seconds < 1.0)
                return (seconds * 1000.0).ToString("F1") + " ms";
            return seconds.ToString("F2") + " s";
        }

        static string FormatTimeLabel(float seconds, float step)
        {
            if (step < 0.1f)
            {
                float msStep = step * 1000.0f;
                int decimals = msStep >= 1.0f ? 0 : (msStep >= 0.1f ? 1 : (msStep >= 0.01f ? 2 : 3));
                return (seconds * 1000.0f).ToString("F" + decimals) + "ms";
            }
            int secDecimals = step >= 1.0f ? 0 : 1;
            return seconds.ToString("F" + secDecimals) + "s";
        }

        static float PickTickStep(float duration, float width, float minLabelWidth)
        {
            if (duration <= 0.0f || width <= 1.0f)
                return 1.0f;
            if (minLabelWidth < 40.0f)
                minLabelWidth = 40.0f;
            float rough = duration * minLabelWidth / width;
            float exp = MathF.Pow(10.0f, MathF.Floor(MathF.Log10(MathF.Max(rough, 1e-5f))));
            float norm = rough / exp;
            float step;
            if (norm < 1.5f) step = 1.0f;
            else if (norm < 3.5f) step = 2.0f;
            else if (norm < 7.5f) step = 5.0f;
            else step = 10.0f;
            return step * exp;
        }
        #endregion Waveform panel
    }
}

namespace EngineNS.Audio
{
    [Editor.TtAssetEditor(EditorType = typeof(Editor.Forms.TtSoundWaveEditor))]
    public partial class TtSoundWave
    {
    }
}
