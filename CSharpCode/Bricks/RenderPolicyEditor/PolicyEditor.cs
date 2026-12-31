using System;
using System.Collections.Generic;
using EngineNS.Bricks.NodeGraph;

namespace EngineNS.Bricks.RenderPolicyEditor
{
    public class TtPolicyEditor : IO.BaseSerializer, Editor.IAssetEditor, IRootForm
    {
        public RName AssetName { get; set; }
        protected bool mVisible = true;
        public bool Visible { get => mVisible; set => mVisible = value; }
        uint mDockId = uint.MaxValue;
        public uint DockId { get => mDockId; set => mDockId = value; }
        protected ImGuiWindowClass mDockKeyClass;
        public ImGuiWindowClass DockKeyClass => mDockKeyClass;
        public ImGuiCond_ DockCond { get; set; } = ImGuiCond_.ImGuiCond_FirstUseEver;
        public TtRenderPolicyAsset PolicyGraph { get; private set; }
        public TtGraphRenderer GraphRenderer { get; } = new TtGraphRenderer();
        public EGui.Controls.PropertyGrid.TtPropertyGrid NodePropGrid { get; } = new EGui.Controls.PropertyGrid.TtPropertyGrid();
        public EGui.Controls.PropertyGrid.TtPropertyGrid PolicyPropGrid { get; } = new EGui.Controls.PropertyGrid.TtPropertyGrid();

        #region 统一Undo/Redo(开门)
        // 控制门就是是否new出历史栈: 需回退旧流程时把mEditorHistory改为null即可
        public bool EnableUndoRedo => EditorHistory != null;
        public EngineNS.Editor.Infrastructure.TtEditorHistory EditorHistory => mEditorHistory;
        EngineNS.Editor.Infrastructure.TtEditorHistory mEditorHistory = new EngineNS.Editor.Infrastructure.TtEditorHistory();
        EngineNS.Editor.Infrastructure.TtEditorHistoryPanel mHistoryPanel = new EngineNS.Editor.Infrastructure.TtEditorHistoryPanel();
        #endregion

        public float LeftWidth = 0;
        public Vector2 WindowPos;
        public Vector2 WindowSize = new Vector2(800, 600);
        public TtPolicyEditor()
        {

        }
        ~TtPolicyEditor()
        {
            Dispose();
        }
        public void Dispose()
        {
            NodePropGrid.Target = null;
            NodePropGrid.HistoryHost = null;
            PolicyPropGrid.Target = null;
            PolicyPropGrid.HistoryHost = null;
            if (PolicyGraph != null)
                PolicyGraph.PolicyGraph.HistoryHost = null;
            mEditorHistory?.Clear();
        }
        public IRootForm GetRootForm()
        {
            return this;
        }
        public async Thread.Async.TtTask<bool> Initialize()
        {
            await EngineNS.Thread.TtAsyncDummyClass.DummyFunc();
            return true;
        }
        #region ISerializer
        #endregion
        #region IAssetEditor
        bool IsStarting = false;
        public float LoadingPercent { get; set; } = 1.0f;
        public string ProgressText { get; set; } = "Loading";
        public async Thread.Async.TtTask<bool> OpenEditor(Editor.TtMainEditorApplication mainEditor, RName name, object arg, bool saveLayout)
        {
            if (IsStarting)
                return false;

            IsStarting = true;

            PolicyGraph = name.GetAsset<TtRenderPolicyAsset>().GetResultUntilCompleted();
            PolicyGraph.PolicyGraph.PolicyEditor = this;

            AssetName = name;
            IsStarting = false;

            await NodePropGrid.Initialize();
            NodePropGrid.Target = PolicyGraph;

            await PolicyPropGrid.Initialize();
            PolicyPropGrid.Target = PolicyGraph.PolicyGraph.RenderPolicy;

            GraphRenderer.SetGraph(this.PolicyGraph.PolicyGraph);
            mEditorHistory?.Clear();
            PolicyGraph.PolicyGraph.HistoryHost = mEditorHistory;
            NodePropGrid.HistoryHost = mEditorHistory;
            PolicyPropGrid.HistoryHost = mEditorHistory;

            return true;
        }
        public void OnCloseEditor()
        {
            Dispose();
        }
        public void OnEvent(in Bricks.Input.Event e)
        {
        }
        #endregion

        #region DrawUI
        public bool IsDrawing { get; set; }
        public unsafe void OnDraw()
        {
            if (Visible == false)
                return;

            var pivot = new Vector2(0);
            ImGuiAPI.SetNextWindowSize(in WindowSize, ImGuiCond_.ImGuiCond_FirstUseEver);
            IsDrawing = EGui.UIProxy.DockProxy.BeginMainForm(GetWindowsName(), this, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (IsDrawing)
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
                //var sz = new Vector2(-1);
                //ImGuiAPI.BeginChild("Client", ref sz, false, ImGuiWindowFlags_.)
                ImGuiAPI.Separator();
            }
            ResetDockspace();
            EGui.UIProxy.DockProxy.EndMainForm(IsDrawing);

            DrawRenderGraph();
            DrawPolicyDetails();
            DrawNodeDetails();
            if (mEditorHistory != null)
            {
                mHistoryPanel.OnDraw(in mDockKeyClass, "History", mEditorHistory);
            }
        }
        protected void DrawToolBar()
        {
            var drawList = ImGuiAPI.GetWindowDrawList();
            var cfg = EGui.UIProxy.StyleConfig.Instance;
            EGui.UIProxy.Toolbar.BeginToolbar(drawList);
            var btSize = Vector2.Zero;
            if (EGui.UIProxy.CustomButton.ToolButton(EGui.UIProxy.EditorIcons.Save, TtLocalization.Tr("Save"), in btSize, false, "##PolicyEdSave"))
            {
                var noused = Save();
            }
            ImGuiAPI.SameLine(0, -1);
            // mEditorHistory为null时按钮/快捷键均为空操作
            EngineNS.Editor.Infrastructure.EditorUndoUtils.DrawUndoRedoButtons(mEditorHistory);
            EngineNS.Editor.Infrastructure.EditorUndoUtils.HandleUndoShortcut(mEditorHistory);
            EGui.UIProxy.ToolbarSeparator.DrawSeparator(in drawList);
            ImGuiAPI.SameLine(0, -1);
            if (EGui.UIProxy.CustomButton.AccentButton(
                EGui.UIProxy.EditorIcons.WithIcon(EGui.UIProxy.EditorIcons.Bolt, TtLocalization.Tr("Compile")),
                in btSize,
                cfg.AccentColor,
                cfg.AccentHoveredColor,
                cfg.AccentActiveColor,
                cfg.ToggleActiveBorder,
                "##PolicyEdCompile"))
            {
                var noused = Compile();
            }
            ImGuiAPI.SameLine(0, -1);
            if (EGui.UIProxy.CustomButton.ToolButton(EGui.UIProxy.EditorIcons.CheckCircle, TtLocalization.Tr("Set Active"), in btSize, false, "##PolicyEdSet"))
            {
                var noused = SetCurrentPolicy();
            }
            EGui.UIProxy.Toolbar.EndToolbar();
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
            uint middleId = 0;
            uint downId = 0;
            uint leftId = 0;
            uint rightUpId = 0;
            uint rightDownId = 0;
            ImGuiAPI.DockBuilderSplitNode(rightId, ImGuiDir.ImGuiDir_Left, 0.8f, ref middleId, ref rightId);
            ImGuiAPI.DockBuilderSplitNode(rightId, ImGuiDir.ImGuiDir_Down, 0.5f, ref rightDownId, ref rightUpId);
            ImGuiAPI.DockBuilderSplitNode(middleId, ImGuiDir.ImGuiDir_Down, 0.3f, ref downId, ref middleId);
            ImGuiAPI.DockBuilderSplitNode(middleId, ImGuiDir.ImGuiDir_Left, 0.2f, ref leftId, ref middleId);

            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("RenderGraph", mDockKeyClass), middleId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("PolicyDetails", mDockKeyClass), rightDownId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("NodeDetails", mDockKeyClass), rightDownId);
            ImGuiAPI.DockBuilderDockWindow(EGui.UIProxy.DockProxy.GetDockWindowName("History", mDockKeyClass), rightUpId);

            ImGuiAPI.DockBuilderFinish(id);
        }
        bool ShowNodeGraph = true;
        protected void DrawRenderGraph()
        {
            var sz = new Vector2(-1);
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "RenderGraph", ref ShowNodeGraph, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                GraphRenderer.OnDraw();
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }
        bool ShowNodePropGrid = true;
        protected void DrawNodeDetails()
        {
            var sz = new Vector2(-1);
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "NodeDetails", ref ShowNodePropGrid, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                NodePropGrid.OnDraw(true, false, false);
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }
        bool ShowPolicyPropGrid = true;
        protected void DrawPolicyDetails()
        {
            var sz = new Vector2(-1);
            var show = EGui.UIProxy.DockProxy.BeginPanel(mDockKeyClass, "PolicyDetails", ref ShowPolicyPropGrid, ImGuiWindowFlags_.ImGuiWindowFlags_None);
            if (show)
            {
                PolicyPropGrid.OnDraw(true, false, false);
            }
            EGui.UIProxy.DockProxy.EndPanel(show);
        }
        private async System.Threading.Tasks.Task Save()
        {
            PolicyGraph.SaveAssetTo(AssetName);
            mEditorHistory?.SetSavePoint();

            //Editor.USnapshot.Save(AssetName, PolicyGraph.GetAMeta(), PreviewViewport.RenderPolicy.GetFinalShowRSV(), TtEngine.Instance.GfxDevice.RenderContext.mCoreObject.GetImmCommandList());
        }
        private async System.Threading.Tasks.Task SetCurrentPolicy()
        {
            /*
            var mainWindow = TtEngine.Instance.GfxDevice.MainWindow as EngineNS.Editor.UMainEditorApplication;
            var saved = mainWindow.WorldViewportSlate.RenderPolicy;
            //var policy = new Graphics.Pipeline.Mobile.UMobileEditorFSPolicy();                                
            //await policy.Initialize(saved.DefaultCamera);
            //policy.OnResize(this.WorldViewportSlate.ClientSize.X, this.WorldViewportSlate.ClientSize.Y);
            Graphics.Pipeline.URenderPolicy policy = null;
            var rpAsset = Bricks.RenderPolicyEditor.URenderPolicyAsset.LoadAsset(AssetName);
            if (rpAsset != null)
            {
                policy = rpAsset.CreateRenderPolicy();
            }
            await policy.Initialize(saved.DefaultCamera);
            policy.OnResize(mainWindow.WorldViewportSlate.ClientSize.X, mainWindow.WorldViewportSlate.ClientSize.Y);
            policy.AddCamera("MainCamera", saved.DefaultCamera);
            policy.SetDefaultCamera("MainCamera");

            mainWindow.WorldViewportSlate.RenderPolicy = policy;
            saved.Cleanup();
            */

            TtEngine.Instance.Config.MainRPolicyName = AssetName;
        }
        private async System.Threading.Tasks.Task Compile()
        {
            var policy = new Graphics.Pipeline.TtRenderPolicy();
            foreach (TtPolicyNode i in PolicyGraph.PolicyGraph.Nodes)
            {
                if (false == policy.RegRenderNode(i.NodeId, i.GraphNode))
                {
                    Profiler.Log.WriteLine<Profiler.TtGraphicsGategory>(Profiler.ELogTag.Warning, $"Node{i.Name} regist failed");
                }
            }
            foreach (var i in PolicyGraph.PolicyGraph.Linkers)
            {
                var inNode = policy.FindNode(i.InNode.NodeId);
                if (inNode == null)
                    continue;
                var outNode = policy.FindNode(i.OutNode.NodeId);
                if (outNode == null)
                    continue;
                var inPin = inNode.FindInput(i.InPin.Name);
                if (inPin == null)
                    continue;
                var outPin = outNode.FindOutput(i.OutPin.Name);
                if (outPin == null)
                    continue;
                policy.AddLinker(outPin, inPin);
            }
            var root = policy.FindFirstNode<Graphics.Pipeline.Common.TtEndingNode>(true);
            policy.RootNode = root;
            bool hasInputError = false;
            policy.BuildGraph(ref hasInputError);
            if (hasInputError == false)
            {

            }
            root.Dispose();
        }

        public string GetWindowsName()
        {
            return AssetName.Name;
        }
        #endregion
    }
}
