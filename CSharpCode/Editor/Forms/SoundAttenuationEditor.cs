using System;
using System.Collections.Generic;
using EngineNS.Audio;
using EngineNS.Thread.Async;

namespace EngineNS.Editor.Forms
{
    /// <summary>
    /// TtSoundAttenuation 编辑器: 左侧属性面板 (参数曲线字段), 右侧距离-增益曲线画布
    /// 与点曲线列表编辑。Points 带 Browsable(false) 不出现在属性面板里, 因此点列表
    /// (Add/Clear/滑块/删除/画布拖拽) 全部在本编辑器中构建。
    /// 曲线范围与 TtAudioMixer.ApplyAttenuationLocked 的采样范围保持一致。
    /// </summary>
    public class TtSoundAttenuationEditor : Editor.IAssetEditor, IRootForm
    {
        public TtSoundAttenuation Attenuation;
        public EGui.Controls.PropertyGrid.TtPropertyGrid PropGrid = new EGui.Controls.PropertyGrid.TtPropertyGrid();

        #region 统一Undo/Redo(开门)
        public bool EnableUndoRedo => EditorHistory != null;
        public Infrastructure.TtEditorHistory EditorHistory => mEditorHistory;
        Infrastructure.TtEditorHistory mEditorHistory = new Infrastructure.TtEditorHistory();
        Infrastructure.TtEditorHistoryPanel mHistoryPanel = new Infrastructure.TtEditorHistoryPanel();
        #endregion

        ~TtSoundAttenuationEditor()
        {
            Dispose();
        }
        public void Dispose()
        {
            Attenuation = null;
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
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("Curve", mDockKeyClass), mainRightId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("History", mDockKeyClass), historyId);
            ImGuiAPI.DockBuilderFinish(id);
        }

        public Vector2 WindowPos;
        public Vector2 WindowSize = new Vector2(900, 620);
        public void OnDraw()
        {
            if (Visible == false || Attenuation == null)
                return;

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
            DrawCurvePanel();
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
            return AssetName != null ? AssetName.Name : "SoundAttenuation";
        }

        public async Thread.Async.TtTask<bool> OpenEditor(TtMainEditorApplication mainEditor, RName name, object arg, bool saveLayout)
        {
            AssetName = name;
            // CreateAsset 每次返回全新实例 (不经过 Manager 缓存), 编辑器在独立副本上修改
            var source = await name.CreateAsset<TtSoundAttenuation>();
            if (source == null)
            {
                var mgr = TtEngine.Instance?.AudioModule?.AttenuationManager;
                if (mgr != null)
                    source = await mgr.CreateSoundAttenuation(name);
            }
            if (source == null)
                return false;
            Attenuation = source;
            Attenuation.AssetName = name;
            NormalizePoints();
            mDragPoint = null;
            mDragParamHandle = 0;
            PropGrid.Target = Attenuation;
            mEditorHistory?.Clear();
            PropGrid.HistoryHost = mEditorHistory;
            return true;
        }
        #endregion IAssetEditor

        #region Asset operations
        void NormalizePoints()
        {
            if (Attenuation == null || Attenuation.Points == null)
                return;
            Attenuation.Points.RemoveAll(p => p == null);
            Attenuation.Points.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        }

        void SaveAsset()
        {
            if (Attenuation == null || AssetName == null)
                return;
            Attenuation.AssetName = AssetName;
            Attenuation.SaveAssetTo(AssetName);
            // 刷新运行时缓存, 下次播放取到磁盘上的新内容
            TtEngine.Instance?.AudioModule?.AttenuationManager?.ReloadSoundAttenuation(AssetName);
            mEditorHistory?.SetSavePoint();
        }

        void ReloadAsset()
        {
            if (AssetName == null)
                return;
            TtSoundAttenuation loaded = null;
            using (var xnd = IO.TtXndHolder.LoadXnd(AssetName.Address))
            {
                if (xnd != null)
                    loaded = TtSoundAttenuation.LoadXnd(xnd);
            }
            if (loaded == null)
            {
                Profiler.Log.WriteLine<Profiler.TtEditorGategory>(Profiler.ELogTag.Warning, "SoundAttenuation",
                    $"Reload failed: {AssetName.Address}");
                return;
            }
            loaded.AssetName = AssetName;
            Attenuation = loaded;
            NormalizePoints();
            mDragPoint = null;
            mDragParamHandle = 0;
            PropGrid.Target = Attenuation;
            PropGrid.HistoryHost = mEditorHistory;
            mEditorHistory?.Clear();
        }
        #endregion Asset operations

        #region Curve panel
        bool mCurveShow = true;
        readonly float[] mCurveSamples = new float[160];
        TtAudioAttenuationPoint mDragPoint = null;
        int mDragParamHandle = 0; // 0=none, 1=InnerRadius, 2=FalloffDistance/MinGain, 3=Rolloff
        float mDragViewMax = 0.0f;
        float mDragOuterAtStart = 0.0f;

        // 与 TtAudioMixer.ApplyAttenuationLocked 的采样距离范围保持一致
        float GetCurveMaxDistance()
        {
            float maxDist = 0.0f;
            if (Attenuation.Points != null && Attenuation.Points.Count > 0)
            {
                for (int i = 0; i < Attenuation.Points.Count; ++i)
                {
                    var p = Attenuation.Points[i];
                    if (p != null && p.Distance > maxDist)
                        maxDist = p.Distance;
                }
                if (Attenuation.FalloffDistance > 0.0f)
                {
                    float outer = Attenuation.InnerRadius + Attenuation.FalloffDistance;
                    if (outer > maxDist)
                        maxDist = outer;
                }
            }
            else
            {
                maxDist = Attenuation.InnerRadius + Attenuation.FalloffDistance;
            }
            if (maxDist <= 1e-4f)
                maxDist = 1.0f;
            return maxDist;
        }

        protected unsafe void DrawCurvePanel()
        {
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "Curve", ref mCurveShow, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                if (Attenuation == null)
                {
                    ImGuiAPI.TextUnformatted(TtLocalization.Tr("No SoundAttenuation loaded."));
                }
                else
                {
                    bool hasPoints = Attenuation.Points != null && Attenuation.Points.Count > 0;
                    if (hasPoints)
                    {
                        ImGuiAPI.TextUnformatted(TtLocalization.Format("Curve mode: Point list ({0} points) - parametric fields are ignored",
                            Attenuation.Points.Count));
                        ImGuiAPI.TextUnformatted(TtLocalization.Tr("Drag the square points to edit the curve. Double-click the canvas to add a point at that distance/gain, right-click a point to delete it."));
                    }
                    else
                    {
                        ImGuiAPI.TextUnformatted(TtLocalization.Format("Curve mode: {0}   InnerRadius={1:F2}   FalloffDistance={2:F2}   Rolloff={3:F2}   MinGain={4:F2}",
                            Attenuation.Mode.ToString(), Attenuation.InnerRadius, Attenuation.FalloffDistance,
                            Attenuation.Rolloff, Attenuation.MinGain));
                        ImGuiAPI.TextUnformatted(TtLocalization.Tr("Drag the handles on the curve: inner radius (cyan, x), outer radius / min gain (orange corner, x/y), curve shape (green midpoint, y). Double-click to add a point."));
                    }
                    float maxDist = GetCurveMaxDistance();
                    float viewMax = maxDist * 1.1f;
                    // 拖拽期间冻结视图范围: 曲线范围随参数变化, 不冻结会形成缩放反馈导致把手跟不上鼠标
                    if ((mDragParamHandle != 0 || mDragPoint != null) && mDragViewMax > 1e-4f)
                        viewMax = mDragViewMax;
                    DrawCurveCanvas(viewMax);
                    ImGuiAPI.Separator();
                    DrawPointControls(viewMax);
                }
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }

        unsafe void DrawCurveCanvas(float viewMax)
        {
            if (viewMax <= 1e-4f)
                viewMax = 1.0f;

            var avail = ImGuiAPI.GetContentRegionAvail();
            float width = avail.X > 64.0f ? avail.X : 512.0f;
            float fontSize = Math.Max(12.0f, ImGuiAPI.GetFontSize());
            // 4K/200% 缩放下硬编码像素会小到抓不住, 所有绘制/命中尺寸按字体大小缩放
            float uiScale = Math.Max(1.0f, fontSize / 18.0f);
            float height = Math.Max(260.0f, fontSize * 8.0f);
            var canvasSize = new Vector2(width, height);
            var origin = ImGuiAPI.GetCursorScreenPos();
            var canvasEnd = origin + canvasSize;
            var drawList = ImGuiAPI.GetWindowDrawList();
            uint colorBg = EGui.UIProxy.StyleConfig.Instance.PanelBackground;
            uint colorGrid = EGui.UIProxy.StyleConfig.Instance.GridColor;
            uint colorText = EGui.UIProxy.StyleConfig.Instance.TextColor;

            drawList.AddRectFilled(in origin, in canvasEnd, colorBg, 3.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
            drawList.AddRect(in origin, in canvasEnd, colorGrid, 3.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll, 1.0f);

            ImGuiAPI.InvisibleButton("##SoundAttenuationCurve", in canvasSize, ImGuiButtonFlags_.ImGuiButtonFlags_MouseButtonLeft);
            bool hovered = ImGuiAPI.IsItemHovered(ImGuiHoveredFlags_.ImGuiHoveredFlags_None);
            var mouse = ImGuiAPI.GetMousePos();
            bool leftDown = ImGuiAPI.IsMouseDown(ImGuiMouseButton_.ImGuiMouseButton_Left);
            bool leftClicked = ImGuiAPI.IsMouseClicked(ImGuiMouseButton_.ImGuiMouseButton_Left, false);

            float padX = 8.0f * uiScale;
            float padY = 10.0f * uiScale;
            float plotX0 = origin.X + padX;
            float plotX1 = canvasEnd.X - padX;
            float plotY0 = origin.Y + padY;
            float plotY1 = canvasEnd.Y - padY;
            float plotW = Math.Max(1.0f, plotX1 - plotX0);
            float plotH = Math.Max(1.0f, plotY1 - plotY0);

            float XOfDist(float d)
            {
                return plotX0 + Math.Clamp(d / viewMax, 0.0f, 1.0f) * plotW;
            }
            float DistOfX(float x)
            {
                return Math.Clamp((x - plotX0) / plotW, 0.0f, 1.0f) * viewMax;
            }
            float YOfGain(float g)
            {
                return plotY1 - Math.Clamp(g, 0.0f, 1.0f) * plotH;
            }
            float GainOfY(float y)
            {
                return Math.Clamp((plotY1 - y) / plotH, 0.0f, 1.0f);
            }

            drawList.PushClipRect(in origin, in canvasEnd, true);

            // 增益网格 (0/0.25/0.5/0.75/1.0) 与距离网格
            for (int i = 0; i <= 4; ++i)
            {
                float g = i * 0.25f;
                float y = YOfGain(g);
                var p0 = new Vector2(plotX0, y);
                var p1 = new Vector2(plotX1, y);
                drawList.AddLine(in p0, in p1, colorGrid, 1.0f);
                var labelPos = new Vector2(plotX0 + 4.0f * uiScale, Math.Clamp(y - fontSize * 0.5f, plotY0, plotY1 - fontSize));
                drawList.AddText(in labelPos, colorText, g.ToString("0.0"), null);
            }
            for (int i = 0; i <= 4; ++i)
            {
                float d = viewMax * i / 4.0f;
                float x = XOfDist(d);
                var p0 = new Vector2(x, plotY0);
                var p1 = new Vector2(x, plotY1);
                drawList.AddLine(in p0, in p1, colorGrid, 1.0f);
                string distLabel = d.ToString("0.##") + "m";
                float distLabelW = ImGuiAPI.CalcTextSize(distLabel, false, 0.0f).X;
                // 0m 标签右移避开左下角的 0.0 增益标签
                float labelX = i == 0 ? plotX0 + ImGuiAPI.CalcTextSize("0.0", false, 0.0f).X + 12.0f * uiScale : x + 2.0f * uiScale;
                var labelPos = new Vector2(Math.Clamp(labelX, plotX0, Math.Max(plotX0, plotX1 - distLabelW)), plotY1 - fontSize);
                drawList.AddText(in labelPos, colorText, distLabel, null);
            }

            bool hasPoints = Attenuation.Points != null && Attenuation.Points.Count > 0;
            float paramInner = Math.Max(0.0f, Attenuation.InnerRadius);
            float paramFalloff = Math.Max(0.0f, Attenuation.FalloffDistance);
            float paramOuter = paramInner + paramFalloff;
            float paramMinGain = Math.Clamp(Attenuation.MinGain, 0.0f, 1.0f);
            float paramMidDist = paramInner + paramFalloff * 0.5f;
            float paramMidGain = Math.Clamp(Attenuation.Evaluate(paramMidDist), 0.0f, 1.0f);
            var hInner = new Vector2(XOfDist(paramInner), YOfGain(1.0f));
            var hOuter = new Vector2(XOfDist(paramOuter), YOfGain(paramMinGain));
            var hShape = new Vector2(XOfDist(paramMidDist), YOfGain(paramMidGain));
            bool showShapeHandle = !hasPoints && Attenuation.Mode != EAudioAttenuationMode.Linear && paramFalloff > 1e-4f;
            if (!hasPoints)
            {
                // 参数模式: 内半径与外半径标记线
                float innerX = hInner.X;
                var i0 = new Vector2(innerX, plotY0);
                var i1 = new Vector2(innerX, plotY1);
                drawList.AddLine(in i0, in i1, 0x8030C0FF, 1.0f);
                if (paramOuter > paramInner + 1e-4f)
                {
                    float outerX = hOuter.X;
                    var o0 = new Vector2(outerX, plotY0);
                    var o1 = new Vector2(outerX, plotY1);
                    drawList.AddLine(in o0, in o1, 0x804040FF, 1.0f);
                }
            }

            // 曲线采样折线
            int sampleCount = mCurveSamples.Length;
            Attenuation.SampleCurve(viewMax, sampleCount, mCurveSamples);
            for (int i = 1; i < sampleCount; ++i)
            {
                float d0 = viewMax * (i - 1) / (sampleCount - 1);
                float d1 = viewMax * i / (sampleCount - 1);
                var p0 = new Vector2(XOfDist(d0), YOfGain(mCurveSamples[i - 1]));
                var p1 = new Vector2(XOfDist(d1), YOfGain(mCurveSamples[i]));
                drawList.AddLine(in p0, in p1, 0xFF66D08A, 2.0f * uiScale);
            }

            // 参数模式: 把手命中测试
            int hoverParamHandle = 0;
            if (!hasPoints && hovered)
            {
                float hitRadius = 10.0f * uiScale;
                float bestSq = hitRadius * hitRadius; // 命中半径随 DPI 缩放, 高 DPI 下也容易抓住把手
                float dInnerSq = (mouse.X - hInner.X) * (mouse.X - hInner.X) + (mouse.Y - hInner.Y) * (mouse.Y - hInner.Y);
                if (dInnerSq <= bestSq)
                {
                    bestSq = dInnerSq;
                    hoverParamHandle = 1;
                }
                float dOuterSq = (mouse.X - hOuter.X) * (mouse.X - hOuter.X) + (mouse.Y - hOuter.Y) * (mouse.Y - hOuter.Y);
                if (dOuterSq <= bestSq)
                {
                    bestSq = dOuterSq;
                    hoverParamHandle = 2;
                }
                if (showShapeHandle)
                {
                    float dShapeSq = (mouse.X - hShape.X) * (mouse.X - hShape.X) + (mouse.Y - hShape.Y) * (mouse.Y - hShape.Y);
                    if (dShapeSq <= bestSq)
                    {
                        bestSq = dShapeSq;
                        hoverParamHandle = 3;
                    }
                }
            }

            // 点模式: 命中测试
            int hoverPoint = -1;
            if (hasPoints)
            {
                float bestDist = 7.0f * uiScale;
                for (int i = 0; i < Attenuation.Points.Count; ++i)
                {
                    var p = Attenuation.Points[i];
                    if (p == null)
                        continue;
                    float dx = mouse.X - XOfDist(Math.Max(0.0f, p.Distance));
                    float dy = mouse.Y - YOfGain(p.Gain);
                    float dd = MathF.Sqrt(dx * dx + dy * dy);
                    if (dd <= bestDist)
                    {
                        bestDist = dd;
                        hoverPoint = i;
                    }
                }
            }

            // 探针: 鼠标所在距离的曲线增益
            if (hovered || mDragPoint != null)
            {
                float probeX = Math.Clamp(mouse.X, plotX0, plotX1);
                var pr0 = new Vector2(probeX, plotY0);
                var pr1 = new Vector2(probeX, plotY1);
                drawList.AddLine(in pr0, in pr1, 0x80FFFFFF, 1.0f);
                float probeDist = DistOfX(probeX);
                float probeGain = Math.Clamp(Attenuation.Evaluate(probeDist), 0.0f, 1.0f);
                var probePos = new Vector2(probeX, YOfGain(probeGain));
                drawList.AddCircleFilled(in probePos, 3.0f * uiScale, 0xFFFFFFFF, 12);
                string tip = string.Format("d={0:F2}m  gain={1:F3}", probeDist, probeGain);
                var tipPos = new Vector2(Math.Min(probeX + 8.0f * uiScale, Math.Max(plotX0, canvasEnd.X - 120.0f * uiScale)), origin.Y + 4.0f * uiScale);
                drawList.AddText(in tipPos, 0xFFFFFFFF, tip, null);
            }

            // 点模式: 绘制点把手
            if (hasPoints)
            {
                for (int i = 0; i < Attenuation.Points.Count; ++i)
                {
                    var p = Attenuation.Points[i];
                    if (p == null)
                        continue;
                    float px = XOfDist(Math.Max(0.0f, p.Distance));
                    float py = YOfGain(p.Gain);
                    bool dragging = ReferenceEquals(p, mDragPoint);
                    bool hot = dragging || i == hoverPoint;
                    uint col = dragging ? 0xFF80E0FF : (hot ? 0xFFFFFFFF : 0xFF40B0FF);
                    float r = (hot ? 5.0f : 4.0f) * uiScale;
                    var pMin = new Vector2(px - r, py - r);
                    var pMax = new Vector2(px + r, py + r);
                    drawList.AddRectFilled(in pMin, in pMax, col, 1.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
                    drawList.AddRect(in pMin, in pMax, 0xFF101010, 1.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll, 1.0f);
                }
            }

            // 参数模式: 绘制控制把手
            if (!hasPoints)
            {
                int hotParamHandle = mDragParamHandle != 0 ? mDragParamHandle : hoverParamHandle;
                bool hotInner = hotParamHandle == 1;
                bool hotOuter = hotParamHandle == 2;
                bool hotShape = hotParamHandle == 3;

                float rInner = (hotInner ? 6.0f : 5.0f) * uiScale;
                var innerMin = new Vector2(hInner.X - rInner, hInner.Y - rInner);
                var innerMax = new Vector2(hInner.X + rInner, hInner.Y + rInner);
                drawList.AddRectFilled(in innerMin, in innerMax, hotInner ? 0xFFFFFFFF : 0xFF30C0FF, 1.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
                drawList.AddRect(in innerMin, in innerMax, 0xFF101010, 1.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll, 1.0f);

                float rOuter = (hotOuter ? 6.0f : 5.0f) * uiScale;
                var outerMin = new Vector2(hOuter.X - rOuter, hOuter.Y - rOuter);
                var outerMax = new Vector2(hOuter.X + rOuter, hOuter.Y + rOuter);
                drawList.AddRectFilled(in outerMin, in outerMax, hotOuter ? 0xFFFFFFFF : 0xFF4040FF, 1.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
                drawList.AddRect(in outerMin, in outerMax, 0xFF101010, 1.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll, 1.0f);

                if (showShapeHandle)
                {
                    float rShape = (hotShape ? 6.0f : 5.0f) * uiScale;
                    drawList.AddCircleFilled(in hShape, rShape, hotShape ? 0xFFFFFFFF : 0xFF66D08A, 16);
                    drawList.AddCircle(in hShape, rShape, 0xFF101010, 16, 1.0f);
                }

                if (hotParamHandle != 0)
                {
                    string tip;
                    if (hotParamHandle == 1)
                        tip = string.Format("InnerRadius {0:F2}m", Math.Max(0.0f, Attenuation.InnerRadius));
                    else if (hotParamHandle == 2)
                        tip = string.Format("Outer {0:F2}m  MinGain {1:F2}",
                            Math.Max(0.0f, Attenuation.InnerRadius) + Math.Max(0.0f, Attenuation.FalloffDistance),
                            Math.Clamp(Attenuation.MinGain, 0.0f, 1.0f));
                    else
                        tip = string.Format("Rolloff {0:F2}", Attenuation.Rolloff);
                    float tipW = ImGuiAPI.CalcTextSize(tip, false, 0.0f).X;
                    var tipPos = new Vector2(Math.Clamp((plotX0 + plotX1 - tipW) * 0.5f, plotX0, Math.Max(plotX0, plotX1 - tipW)), origin.Y + 4.0f * uiScale);
                    drawList.AddText(in tipPos, 0xFFFFFFFF, tip, null);
                }
            }

            drawList.PopClipRect();

            bool leftDoubleClicked = ImGuiAPI.IsMouseDoubleClicked(ImGuiMouseButton_.ImGuiMouseButton_Left);

            // 交互: 参数曲线把手拖拽
            if (mDragParamHandle != 0)
            {
                if (!leftDown)
                {
                    mDragParamHandle = 0;
                }
                else
                {
                    if (mDragParamHandle == 1)
                    {
                        // 内半径: 保持外半径不动, 调整 InnerRadius 与 FalloffDistance
                        float maxInner = Math.Max(0.0f, mDragOuterAtStart - 0.05f);
                        float newInner = Math.Clamp(DistOfX(mouse.X), 0.0f, maxInner);
                        Attenuation.InnerRadius = newInner;
                        Attenuation.FalloffDistance = Math.Max(0.05f, mDragOuterAtStart - newInner);
                    }
                    else if (mDragParamHandle == 2)
                    {
                        // 外半径 corner: x 改 FalloffDistance, y 改 MinGain
                        float inner = Math.Max(0.0f, Attenuation.InnerRadius);
                        float newOuter = Math.Clamp(DistOfX(mouse.X), inner + 0.05f, Math.Max(viewMax, inner + 0.05f));
                        Attenuation.FalloffDistance = Math.Max(0.05f, newOuter - inner);
                        Attenuation.MinGain = Math.Clamp(GainOfY(mouse.Y), 0.0f, 1.0f);
                    }
                    else if (mDragParamHandle == 3)
                    {
                        // 曲线形状: 按中点目标增益反解 Rolloff
                        float minGain = Math.Clamp(Attenuation.MinGain, 0.0f, 1.0f);
                        float target = Math.Clamp(GainOfY(mouse.Y), minGain, 1.0f);
                        Attenuation.Rolloff = SolveRolloffForMidGain(target);
                    }
                }
            }
            else if (mDragPoint != null)
            {
                // 拖拽点 (按引用跟踪, 排序不丢目标)
                if (!leftDown)
                {
                    mDragPoint = null;
                }
                else
                {
                    mDragPoint.Distance = DistOfX(mouse.X);
                    mDragPoint.Gain = GainOfY(mouse.Y);
                    NormalizePoints();
                }
            }
            else if (hovered && leftClicked)
            {
                if (!hasPoints && hoverParamHandle != 0)
                {
                    mDragParamHandle = hoverParamHandle;
                    mDragViewMax = viewMax;
                    mDragOuterAtStart = paramInner + paramFalloff;
                }
                else if (hasPoints && hoverPoint >= 0)
                {
                    mDragPoint = Attenuation.Points[hoverPoint];
                    mDragViewMax = viewMax;
                }
            }

            // 右键点删除: 与双击加点对称的删除入口
            bool rightClicked = ImGuiAPI.IsMouseClicked(ImGuiMouseButton_.ImGuiMouseButton_Right, false);
            if (hasPoints && hovered && rightClicked && hoverPoint >= 0 && mDragPoint == null && mDragParamHandle == 0)
            {
                Attenuation.Points.RemoveAt(hoverPoint);
                NormalizePoints();
            }

            // 双击空白处添加点: 直接落在鼠标对应的距离/增益上
            if (hovered && leftDoubleClicked && mDragParamHandle == 0 && mDragPoint == null)
            {
                bool onHandleOrPoint = (!hasPoints && hoverParamHandle != 0) || (hasPoints && hoverPoint >= 0);
                if (!onHandleOrPoint && mouse.X >= plotX0 && mouse.X <= plotX1 && mouse.Y >= plotY0 && mouse.Y <= plotY1)
                {
                    if (Attenuation.Points == null)
                        Attenuation.Points = new List<TtAudioAttenuationPoint>();
                    var newPoint = new TtAudioAttenuationPoint()
                    {
                        Distance = DistOfX(mouse.X),
                        Gain = Math.Clamp(GainOfY(mouse.Y), 0.0f, 1.0f),
                    };
                    Attenuation.Points.Add(newPoint);
                    NormalizePoints();
                }
            }

            // 光标反馈
            int cursorHandle = mDragParamHandle != 0 ? mDragParamHandle : hoverParamHandle;
            if (cursorHandle == 1 || cursorHandle == 2)
                ImGuiAPI.SetMouseCursor(ImGuiMouseCursor_.ImGuiMouseCursor_ResizeEW);
            else if (cursorHandle == 3)
                ImGuiAPI.SetMouseCursor(ImGuiMouseCursor_.ImGuiMouseCursor_ResizeNS);
            else if (mDragPoint != null || hoverPoint >= 0)
                ImGuiAPI.SetMouseCursor(ImGuiMouseCursor_.ImGuiMouseCursor_Hand);
        }

        static float EvaluateMidGain(EAudioAttenuationMode mode, float inner, float falloff, float rolloff, float minGain)
        {
            float midDist = inner + falloff * 0.5f;
            return TtSoundAttenuation.EvaluateParametric(mode, inner, falloff, rolloff, minGain, midDist);
        }

        // 按住曲线中点竖向拖动时反解 Rolloff: 对数/反比模式下中点增益随 Rolloff 单调递减
        float SolveRolloffForMidGain(float targetGain)
        {
            float inner = Math.Max(0.0f, Attenuation.InnerRadius);
            float falloff = Math.Max(0.0f, Attenuation.FalloffDistance);
            if (falloff <= 1e-4f)
                return Attenuation.Rolloff;
            float minGain = Math.Clamp(Attenuation.MinGain, 0.0f, 1.0f);
            float g0 = EvaluateMidGain(Attenuation.Mode, inner, falloff, 0.0f, minGain);
            if (targetGain >= g0)
                return 0.0f;
            float lo = 0.0f;
            float hi = 100.0f;
            float gHi = EvaluateMidGain(Attenuation.Mode, inner, falloff, hi, minGain);
            if (targetGain <= gHi)
                return hi;
            for (int i = 0; i < 24; ++i)
            {
                float mid = (lo + hi) * 0.5f;
                float g = EvaluateMidGain(Attenuation.Mode, inner, falloff, mid, minGain);
                if (g > targetGain)
                    lo = mid;
                else
                    hi = mid;
            }
            return (lo + hi) * 0.5f;
        }

        unsafe void DrawPointControls(float viewMax)
        {
            ImGuiAPI.TextUnformatted(TtLocalization.Tr("Point Curve (Points override the parametric curve when non-empty)"));
            var btSize = Vector2.Zero;
            if (EGui.UIProxy.CustomButton.ToolButton("Add Point", in btSize))
            {
                if (Attenuation.Points == null)
                    Attenuation.Points = new List<TtAudioAttenuationPoint>();
                float newDist = 0.0f;
                if (Attenuation.Points.Count > 0)
                {
                    var last = Attenuation.Points[Attenuation.Points.Count - 1];
                    if (last != null)
                        newDist = Math.Max(0.0f, last.Distance) + 1.0f;
                }
                // 先按当前曲线采样增益, 让新点落在曲线上, 避免阶跃
                float newGain = Math.Clamp(Attenuation.Evaluate(newDist), 0.0f, 1.0f);
                Attenuation.Points.Add(new TtAudioAttenuationPoint() { Distance = newDist, Gain = newGain });
                NormalizePoints();
                mDragParamHandle = 0;
            }
            ImGuiAPI.SameLine(0, -1);
            if (EGui.UIProxy.CustomButton.ToolButton("Clear Points", in btSize))
            {
                if (Attenuation.Points != null)
                    Attenuation.Points.Clear();
                mDragPoint = null;
                mDragParamHandle = 0;
            }

            if (Attenuation.Points == null || Attenuation.Points.Count == 0)
            {
                ImGuiAPI.TextUnformatted(TtLocalization.Tr("No points. Drag the parametric handles on the curve above, or click 'Add Point' / double-click the curve to switch to point curve mode."));
                return;
            }

            int removeIndex = -1;
            bool changed = false;
            float uiScale = Math.Max(1.0f, ImGuiAPI.GetFontSize() / 18.0f);
            float itemSpacing = 8.0f * uiScale;
            float pointRowHeight = Math.Max(24.0f, ImGuiAPI.GetFrameHeightWithSpacing());
            // 滑块宽度按字体缩放 (高 DPI 下硬编码像素会让 "Distance 3.00" 与下一列重叠), 并给删除按钮预留固定宽度
            float deleteBtnW = Math.Max(ImGuiAPI.CalcTextSize("Delete", false, 0.0f).X + 24.0f * uiScale, 60.0f * uiScale);
            float availW = ImGuiAPI.GetContentRegionAvail().X;
            float sliderW = Math.Clamp((availW - deleteBtnW - itemSpacing * 2.0f) * 0.5f, 120.0f * uiScale, 220.0f * uiScale);
            var childSize = new Vector2(0.0f, Math.Clamp(Attenuation.Points.Count * pointRowHeight + 4.0f * uiScale, pointRowHeight * 2.0f + 4.0f * uiScale, pointRowHeight * 6.0f + 4.0f * uiScale));
            if (ImGuiAPI.BeginChild("AttenuationPoints", in childSize, ImGuiChildFlags_.ImGuiChildFlags_Borders, ImGuiWindowFlags_.ImGuiWindowFlags_None))
            {
                for (int i = 0; i < Attenuation.Points.Count; ++i)
                {
                    var p = Attenuation.Points[i];
                    if (p == null)
                        continue;
                    ImGuiAPI.PushID(i);
                    float dist = Math.Max(0.0f, p.Distance);
                    ImGuiAPI.SetNextItemWidth(sliderW);
                    if (ImGuiAPI.SliderFloat("##ptdist", ref dist, 0.0f, viewMax, "Distance %.2f", ImGuiSliderFlags_.ImGuiSliderFlags_None))
                    {
                        p.Distance = dist;
                        changed = true;
                    }
                    ImGuiAPI.SameLine(0, itemSpacing);
                    float gain = Math.Clamp(p.Gain, 0.0f, 1.0f);
                    ImGuiAPI.SetNextItemWidth(sliderW);
                    if (ImGuiAPI.SliderFloat("##ptgain", ref gain, 0.0f, 1.0f, "Gain %.3f", ImGuiSliderFlags_.ImGuiSliderFlags_None))
                    {
                        p.Gain = gain;
                        changed = true;
                    }
                    ImGuiAPI.SameLine(0, itemSpacing);
                    if (EGui.UIProxy.CustomButton.ToolButton("Delete", in btSize))
                        removeIndex = i;
                    ImGuiAPI.PopID();
                }
                ImGuiAPI.EndChild();
            }
            if (removeIndex >= 0)
            {
                Attenuation.Points.RemoveAt(removeIndex);
                mDragPoint = null;
                changed = true;
            }
            if (changed)
                NormalizePoints();
        }
        #endregion Curve panel
    }
}

namespace EngineNS.Audio
{
    [Editor.TtAssetEditor(EditorType = typeof(Editor.Forms.TtSoundAttenuationEditor))]
    public partial class TtSoundAttenuation
    {
    }
}
