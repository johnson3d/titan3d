using System;
using System.Collections.Generic;
using EngineNS.Audio;
using EngineNS.Thread.Async;

namespace EngineNS.Editor.Forms
{
    /// <summary>
    /// TtSoundCue 编辑器: 左侧属性面板编辑 Cue 级参数 (音量/音高倍率与抖动),
    /// 右侧管理变体列表 (SoundWave 引用/权重/缩放) 并支持按 Cue 或单个变体试听。
    /// Variants 带 Browsable(false) 不出现在左侧属性面板, 增删与选中变体详情由本编辑器构建。
    /// </summary>
    public class TtSoundCueEditor : Editor.IAssetEditor, IRootForm
    {
        public TtSoundCue Cue;
        public EGui.Controls.PropertyGrid.TtPropertyGrid PropGrid = new EGui.Controls.PropertyGrid.TtPropertyGrid();
        public EGui.Controls.PropertyGrid.TtPropertyGrid VariantPropGrid = new EGui.Controls.PropertyGrid.TtPropertyGrid();

        #region 统一Undo/Redo(开门)
        public bool EnableUndoRedo => EditorHistory != null;
        public Infrastructure.TtEditorHistory EditorHistory => mEditorHistory;
        Infrastructure.TtEditorHistory mEditorHistory = new Infrastructure.TtEditorHistory();
        Infrastructure.TtEditorHistoryPanel mHistoryPanel = new Infrastructure.TtEditorHistoryPanel();
        #endregion

        ~TtSoundCueEditor()
        {
            Dispose();
        }
        public void Dispose()
        {
            StopPreview();
            Cue = null;
            PropGrid.Target = null;
            PropGrid.HistoryHost = null;
            VariantPropGrid.Target = null;
            VariantPropGrid.HistoryHost = null;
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
            PropGrid.PGName = "Cue Property Grid";
            VariantPropGrid.PGName = "Variant Property Grid";
            await PropGrid.Initialize();
            await VariantPropGrid.Initialize();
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
            ImGuiAPI.DockBuilderSplitNode(rightId, ImGuiDir.ImGuiDir_Left, 0.28f, ref leftId, ref rightId);

            // History 单独占右下方一个 dock 节点, 不和 Left 共用标签页:
            // 多标签 dock 节点的选中页会被 imgui.ini 里的旧记录带偏, 默认就看不到属性面板了
            uint historyId = 0;
            uint mainRightId = rightId;
            ImGuiAPI.DockBuilderSplitNode(rightId, ImGuiDir.ImGuiDir_Down, 0.22f, ref historyId, ref mainRightId);

            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("Left", mDockKeyClass), leftId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("Variants", mDockKeyClass), mainRightId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("History", mDockKeyClass), historyId);
            ImGuiAPI.DockBuilderFinish(id);
        }

        public Vector2 WindowPos;
        public Vector2 WindowSize = new Vector2(1000, 620);
        public void OnDraw()
        {
            if (Visible == false || Cue == null)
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
            DrawVariantPanel();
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
            if (EGui.UIProxy.CustomButton.ToolButton(playing ? "Stop" : "Play Cue", in btSize))
            {
                if (playing)
                    StopPreview();
                else
                    StartPreviewCue();
            }
            ImGuiAPI.SameLine(0, -1);
            if (EGui.UIProxy.CustomButton.ToolButton("Play Selected", in btSize))
            {
                PlaySelectedVariant();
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
            return AssetName != null ? AssetName.Name : "SoundCue";
        }

        public async Thread.Async.TtTask<bool> OpenEditor(TtMainEditorApplication mainEditor, RName name, object arg, bool saveLayout)
        {
            AssetName = name;
            // CreateAsset 每次返回全新实例 (不经过 Manager 缓存), 编辑器在独立副本上修改
            var source = await name.CreateAsset<TtSoundCue>();
            if (source == null)
            {
                var mgr = TtEngine.Instance?.AudioModule?.SoundCueManager;
                if (mgr != null)
                    source = await mgr.CreateSoundCue(name);
            }
            if (source == null)
                return false;
            Cue = source;
            Cue.AssetName = name;
            if (Cue.Variants == null)
                Cue.Variants = new List<TtSoundCueVariant>();
            PropGrid.Target = Cue;
            PropGrid.HistoryHost = mEditorHistory;
            VariantPropGrid.HistoryHost = mEditorHistory;
            mEditorHistory?.Clear();
            mSelectedVariant = Cue.Variants.Count > 0 ? 0 : -1;
            UpdateVariantTarget();
            StopPreview();
            mPreviewMessage = "";
            return true;
        }
        #endregion IAssetEditor

        #region Asset operations
        void SaveAsset()
        {
            if (Cue == null || AssetName == null)
                return;
            Cue.AssetName = AssetName;
            Cue.SaveAssetTo(AssetName);
            // 刷新运行时缓存, 下次播放取到磁盘上的新内容
            TtEngine.Instance?.AudioModule?.SoundCueManager?.ReloadSoundCue(AssetName);
            mEditorHistory?.SetSavePoint();
        }

        void ReloadAsset()
        {
            if (AssetName == null)
                return;
            StopPreview();
            TtSoundCue loaded = null;
            using (var xnd = IO.TtXndHolder.LoadXnd(AssetName.Address))
            {
                if (xnd != null)
                    loaded = TtSoundCue.LoadXnd(xnd);
            }
            if (loaded == null)
            {
                Profiler.Log.WriteLine<Profiler.TtEditorGategory>(Profiler.ELogTag.Warning, "SoundCue",
                    $"Reload failed: {AssetName.Address}");
                return;
            }
            loaded.AssetName = AssetName;
            if (loaded.Variants == null)
                loaded.Variants = new List<TtSoundCueVariant>();
            Cue = loaded;
            mSelectedVariant = Cue.Variants.Count > 0 ? 0 : -1;
            PropGrid.Target = Cue;
            PropGrid.HistoryHost = mEditorHistory;
            VariantPropGrid.HistoryHost = mEditorHistory;
            UpdateVariantTarget();
            mEditorHistory?.Clear();
            mPreviewMessage = "";
        }
        #endregion Asset operations

        #region Preview playback
        TtAudioVoiceHandle mPreviewHandle;
        string mPreviewMessage = "";

        TtAudioManager GetAudioManager()
        {
            var mgr = TtEngine.Instance?.AudioModule?.AudioManager;
            if (mgr == null)
                return null;
            if (!mgr.IsOutputOpen)
                mgr.StartOutput();
            return mgr;
        }

        void StartPreviewCue()
        {
            if (Cue == null || AssetName == null)
                return;
            var mgr = GetAudioManager();
            if (mgr == null)
                return;
            StopPreview();
            // 直接播放编辑中的副本, 不把未保存的修改注册进 SoundCueManager
            mPreviewHandle = mgr.PlayCue(Cue);
            mPreviewMessage = mPreviewHandle != null
                ? TtLocalization.Format("Playing cue: {0}", AssetName.Name)
                : TtLocalization.Tr("Play Cue failed: no valid variant with an existing SoundWave.");
        }

        void PlaySelectedVariant()
        {
            PlayVariant(mSelectedVariant);
        }

        void PlayVariant(int index)
        {
            if (Cue == null || Cue.Variants == null || index < 0 || index >= Cue.Variants.Count)
                return;
            var variant = Cue.Variants[index];
            if (variant == null || variant.Sound == null)
            {
                mPreviewMessage = TtLocalization.Tr("Selected variant has no SoundWave.");
                return;
            }
            var mgr = GetAudioManager();
            if (mgr == null)
                return;
            var wave = TtEngine.Instance?.AudioModule?.SoundWaveManager?.GetSoundWaveSync(variant.Sound);
            if (wave == null)
            {
                mPreviewMessage = TtLocalization.Format("SoundWave not found: {0}", variant.Sound.Name);
                return;
            }
            StopPreview();
            var desc = new TtAudioPlayDesc()
            {
                Bus = wave.DefaultBus,
                Volume = Math.Max(0.0f, Cue.VolumeMultiplier * variant.VolumeScale),
                Pitch = Math.Max(0.05f, Cue.PitchMultiplier * variant.PitchScale),
            };
            mPreviewHandle = mgr.PlayWave(wave, desc);
            mPreviewMessage = mPreviewHandle != null
                ? TtLocalization.Format("Playing variant {0}: {1}", index, variant.Sound.Name)
                : TtLocalization.Tr("Play failed: audio output unavailable.");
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

        #region Variants panel
        bool mVariantsShow = true;
        int mSelectedVariant = -1;

        TtSoundCueVariant GetSelectedVariant()
        {
            if (Cue == null || Cue.Variants == null)
                return null;
            if (mSelectedVariant < 0 || mSelectedVariant >= Cue.Variants.Count)
                return null;
            return Cue.Variants[mSelectedVariant];
        }

        void UpdateVariantTarget()
        {
            var variant = GetSelectedVariant();
            VariantPropGrid.Target = variant;
            VariantPropGrid.HistoryHost = variant != null ? mEditorHistory : null;
        }

        protected unsafe void DrawVariantPanel()
        {
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "Variants", ref mVariantsShow, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                if (Cue == null)
                {
                    ImGuiAPI.TextUnformatted(TtLocalization.Tr("No SoundCue loaded."));
                }
                else
                {
                    if (Cue.Variants == null)
                        Cue.Variants = new List<TtSoundCueVariant>();
                    if (mSelectedVariant >= Cue.Variants.Count)
                        mSelectedVariant = Cue.Variants.Count - 1;
                    UpdateVariantTarget();

                    DrawVariantHeader();
                    ImGuiAPI.Separator();
                    DrawVariantList();
                    ImGuiAPI.Separator();
                    DrawSelectedVariantDetails();
                }
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }

        unsafe void DrawVariantHeader()
        {
            int total = Cue.Variants != null ? Cue.Variants.Count : 0;
            int pickable = 0;
            float totalWeight = 0.0f;
            if (Cue.Variants != null)
            {
                for (int i = 0; i < Cue.Variants.Count; ++i)
                {
                    var v = Cue.Variants[i];
                    if (v != null && v.Sound != null && v.Weight > 0f)
                    {
                        pickable++;
                        totalWeight += v.Weight;
                    }
                }
            }
            ImGuiAPI.TextUnformatted(TtLocalization.Format("Variants: {0}   Pickable: {1}   Total weight: {2:F2}",
                total, pickable, totalWeight));
            if (pickable == 0)
            {
                ImGuiAPI.TextColored(new Vector4(1f, 0.75f, 0.25f, 1f), TtLocalization.Tr(
                    "No pickable variants: each variant needs a SoundWave and Weight > 0, otherwise PlayCue does nothing."));
            }
            if (mPreviewHandle != null && mPreviewHandle.IsActive)
            {
                ImGuiAPI.TextUnformatted(TtLocalization.Format("Previewing: {0:F2}s   {1}",
                    mPreviewHandle.PositionSeconds, mPreviewMessage));
            }
            else if (!string.IsNullOrEmpty(mPreviewMessage))
            {
                ImGuiAPI.TextUnformatted(mPreviewMessage);
            }
        }

        unsafe void DrawVariantList()
        {
            var btSize = Vector2.Zero;
            if (EGui.UIProxy.CustomButton.ToolButton("Add Variant", in btSize))
            {
                Cue.Variants.Add(new TtSoundCueVariant());
                mSelectedVariant = Cue.Variants.Count - 1;
                UpdateVariantTarget();
            }
            ImGuiAPI.SameLine(0, -1);
            if (EGui.UIProxy.CustomButton.ToolButton("Duplicate", in btSize))
            {
                var src = GetSelectedVariant();
                if (src != null)
                {
                    Cue.Variants.Add(new TtSoundCueVariant()
                    {
                        Sound = src.Sound,
                        Weight = src.Weight,
                        VolumeScale = src.VolumeScale,
                        PitchScale = src.PitchScale,
                    });
                    mSelectedVariant = Cue.Variants.Count - 1;
                    UpdateVariantTarget();
                }
            }
            ImGuiAPI.SameLine(0, -1);
            if (EGui.UIProxy.CustomButton.ToolButton("Remove Selected", in btSize))
            {
                if (mSelectedVariant >= 0 && mSelectedVariant < Cue.Variants.Count)
                {
                    Cue.Variants.RemoveAt(mSelectedVariant);
                    if (mSelectedVariant >= Cue.Variants.Count)
                        mSelectedVariant = Cue.Variants.Count - 1;
                    UpdateVariantTarget();
                }
            }
            ImGuiAPI.SameLine(0, -1);
            if (EGui.UIProxy.CustomButton.ToolButton("Play Selected", in btSize))
            {
                PlaySelectedVariant();
            }

            if (Cue.Variants.Count == 0)
            {
                ImGuiAPI.TextUnformatted(TtLocalization.Tr("No variants yet. Click 'Add Variant' and pick a SoundWave."));
                return;
            }

            float rowHeight = Math.Max(24.0f, ImGuiAPI.GetFrameHeightWithSpacing());
            float listHeight = Math.Clamp(Cue.Variants.Count * rowHeight + 8.0f, rowHeight * 2.0f + 8.0f, rowHeight * 8.0f + 8.0f);
            var childSize = new Vector2(0.0f, listHeight);
            int removeIndex = -1;
            if (ImGuiAPI.BeginChild("SoundCueVariantList", in childSize, ImGuiChildFlags_.ImGuiChildFlags_Borders, ImGuiWindowFlags_.ImGuiWindowFlags_None))
            {
                for (int i = 0; i < Cue.Variants.Count; ++i)
                {
                    var v = Cue.Variants[i];
                    string soundName = (v != null && v.Sound != null) ? v.Sound.Name : TtLocalization.Tr("(no SoundWave)");
                    string label;
                    if (v == null)
                    {
                        label = TtLocalization.Format("#{0}  (null)", i);
                    }
                    else
                    {
                        label = TtLocalization.Format("#{0}  {1}  w={2:F2}  vol={3:F2}  pitch={4:F2}",
                            i, soundName, v.Weight, v.VolumeScale, v.PitchScale);
                        if (v.Sound == null || v.Weight <= 0f)
                            label += "  " + TtLocalization.Tr("[not pickable]");
                    }

                    ImGuiAPI.PushID(i);
                    float rowWidth = Math.Max(120.0f, ImGuiAPI.GetContentRegionAvail().X - ImGuiAPI.GetFrameHeight() * 5.0f);
                    var selSize = new Vector2(rowWidth, 0.0f);
                    if (ImGuiAPI.Selectable(label + $"##variantRow{i}", i == mSelectedVariant,
                        ImGuiSelectableFlags_.ImGuiSelectableFlags_None, selSize))
                    {
                        mSelectedVariant = i;
                        UpdateVariantTarget();
                    }
                    ImGuiAPI.SameLine(0, 4.0f);
                    if (ImGuiAPI.SmallButton(TtLocalization.Label("Play", $"##variantPlay{i}")))
                    {
                        PlayVariant(i);
                    }
                    ImGuiAPI.SameLine(0, 4.0f);
                    if (ImGuiAPI.SmallButton(TtLocalization.Label("X", $"##variantDel{i}")))
                    {
                        removeIndex = i;
                    }
                    ImGuiAPI.PopID();
                }
                ImGuiAPI.EndChild();
            }
            if (removeIndex >= 0 && removeIndex < Cue.Variants.Count)
            {
                Cue.Variants.RemoveAt(removeIndex);
                if (mSelectedVariant >= Cue.Variants.Count)
                    mSelectedVariant = Cue.Variants.Count - 1;
                else if (mSelectedVariant > removeIndex)
                    mSelectedVariant--;
                UpdateVariantTarget();
            }
        }

        unsafe void DrawSelectedVariantDetails()
        {
            var variant = GetSelectedVariant();
            if (variant == null)
            {
                ImGuiAPI.TextUnformatted(TtLocalization.Tr("Select a variant to edit its SoundWave, weight, volume scale and pitch scale."));
                return;
            }
            ImGuiAPI.TextUnformatted(TtLocalization.Format("Selected variant: #{0}", mSelectedVariant));
            VariantPropGrid.Target = variant;
            VariantPropGrid.HistoryHost = mEditorHistory;
            VariantPropGrid.OnDraw(true, false, false);
        }
        #endregion Variants panel
    }
}

namespace EngineNS.Audio
{
    [Editor.TtAssetEditor(EditorType = typeof(Editor.Forms.TtSoundCueEditor))]
    public partial class TtSoundCue
    {
    }
}
