using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;
using EngineNS;

namespace EngineNS.EGui.Controls.PropertyGrid
{
    partial class TtPropertyGrid : IPanel
    {
        public bool IsReadOnly = false;
        private bool mVisible = true;
        public bool Visible
        {
            get
            {
                return mVisible;
            }
            set
            {
                mVisible = value;
            }
        }
        public uint DockId { get; set; } = uint.MaxValue;
        public ImGuiCond_ DockCond { get; set; } = ImGuiCond_.ImGuiCond_FirstUseEver;
        public string PGName
        {
            get;
            set;
        } = "Property Grid";
        //byte[] TextBuffer = new byte[1024 * 4];
        //List<KeyValuePair<object, System.Reflection.PropertyInfo>> mCallstack = new List<KeyValuePair<object, System.Reflection.PropertyInfo>>();

        public string SearchInfo
        {
            get
            {
                if (mSearchBar != null)
                    return mSearchBar.InfoText.ToLower();
                return "";
            }
            set
            {
                if (mSearchBar != null)
                    mSearchBar.InfoText = value;
            }
        }
        public string FilterString
        {
            get
            {
                // SearchText 由搜索栏自己的 OnDraw 回填, 而 bKeepColums 分支不画搜索栏:
                // 那条路径下它是 null, 直接 ToLower 会 NRE.
                if (mSearchBar != null && mSearchBar.SearchText != null)
                    return mSearchBar.SearchText.ToLower();
                return "";
            }
            set
            {
                if (mSearchBar != null)
                    mSearchBar.SearchText = value;
            }
        }

        EGui.UIProxy.SearchBarProxy mSearchBar;
        EGui.UIProxy.ImageButtonProxy mOpenInPropertyMatrix;
        EGui.UIProxy.ImageButtonProxy mConfig;
        EGui.UIProxy.ImageButtonProxy mDelete;
        public EGui.UIProxy.ImageProxy IndentDec;
        EGui.UIProxy.ImageProxy mDropShadowDec;

        public object HostEditor;

        public void Dispose()
        {
            mSearchBar?.Cleanup();
            mSearchBar = null;
            mOpenInPropertyMatrix?.Cleanup();
            mOpenInPropertyMatrix = null;
            mConfig?.Cleanup();
            mConfig = null;
            mDelete?.Cleanup();
            mDelete = null;
            IndentDec?.Dispose();
            IndentDec = null;
            mDropShadowDec?.Dispose();
            ClearTargetCache();
        }

        internal void ClearTargetCache()
        {
            foreach(var tag in mDrawTargetDic.Values)
            {
                foreach(var proDesc in tag.Values)
                    proDesc.Cleanup();
            }
            mDrawTargetDic.Clear();
        }

        public async Thread.Async.TtTask<bool> Initialize()
        {
            await EngineNS.Thread.TtAsyncDummyClass.DummyFunc();

            if(mSearchBar == null)
            {
                mSearchBar = new UIProxy.SearchBarProxy();
                await mSearchBar.Initialize();
                mSearchBar.InfoText = "Search Details";
            }
            if(mOpenInPropertyMatrix == null)
            {
                mOpenInPropertyMatrix = new UIProxy.ImageButtonProxy()
                {
                    ImageFile = RName.GetRName("icons/icons.srv", RName.ERNameType.Engine),
                    Size = new Vector2(20, 20),
                    UVMin = new Vector2(521.0f / 1024, 4.0f / 1024),
                    UVMax = new Vector2(537.0f / 1024, 20.0f / 1024),
                    ImageSize = new Vector2(16, 16),
                };
            }
            if(mConfig == null)
            {
                mConfig = new UIProxy.ImageButtonProxy()
                {
                    ImageFile = RName.GetRName("icons/icons.srv", RName.ERNameType.Engine),
                    Size = new Vector2(20, 20),
                    UVMin = new Vector2(3.0f / 1024, 691.0f / 1024),
                    UVMax = new Vector2(19.0f / 1024, 707.0f / 1024),
                    ImageSize = new Vector2(16, 16),
                };
            }
            if(mDelete == null)
            {
                mDelete = new UIProxy.ImageButtonProxy()
                {
                    ImageFile = RName.GetRName("icons/icons.srv", RName.ERNameType.Engine),
                    Size = new Vector2(33, 0),
                    UVMin = new Vector2(539.0f / 1024, 21.0f / 1024),
                    UVMax = new Vector2(555.0f / 1024, 37.0f / 1024),
                    ImageSize = new Vector2(16, 16),
                    ShowBG = true,
                    ImageColor = 0xFFFFFFFF,
                };
            }
            if(IndentDec == null)
            {
                IndentDec = new UIProxy.ImageProxy()
                {
                    ImageFile = RName.GetRName("icons/indentdec.srv", RName.ERNameType.Engine),
                    ImageSize = new Vector2(32, 2),
                    UVMin = Vector2.Zero,
                    UVMax = Vector2.One,
                };
            }
            if(mDropShadowDec == null)
            {
                mDropShadowDec = new UIProxy.ImageProxy()
                {
                    ImageFile = RName.GetRName("icons/shadowtop.srv", RName.ERNameType.Engine),
                    ImageSize = new Vector2(32, 2),
                    UVMin = Vector2.Zero,
                    UVMax = Vector2.One,
                };
            }

            return true;
        }
        
        public void OnDraw()
        {
            OnDraw(false, true, false);
        }
        public Func<object, object, CustomPropertyDescriptor, bool> CanSetPropertyValueAction = null;
        /// <summary>
        /// 统一Undo/Redo架构接入点: 开门的编辑器把自己的历史栈挂到这里,
        /// 属性修改会自动记录为TtPropertyChangeCommand; 为null时代码路径与旧行为完全一致
        /// </summary>
        public Editor.Infrastructure.TtEditorHistory HistoryHost { get; set; } = null;
        void SetValueWithHistory(CustomPropertyDescriptor propDesc, ref object target, object newValue)
        {
            var history = HistoryHost;
            if (history == null || history.IsApplying)
            {
                propDesc.SetValue(ref target, newValue);
                return;
            }
            // 写入前捕获旧值; 值类型宿主的修改由外层引用类型宿主的级联写回时记录(TryCreate内部过滤)
            var cmd = Editor.Infrastructure.TtPropertyChangeCommand.TryCreate(propDesc, target, newValue);
            propDesc.SetValue(ref target, newValue);
            if (cmd != null)
            {
                history.PushCommand(cmd);
            }
        }
        public void OnDraw(bool bShowReadOnly, bool bNewForm/*=true*/, bool bKeepColums/*=false*/, ImGuiWindowFlags_ flags = ImGuiWindowFlags_.ImGuiWindowFlags_None, ImGuiChildFlags_ child_flags = ImGuiChildFlags_.ImGuiChildFlags_None)
        {
            if (Visible == false)
                return;
            // 拖拽/连续输入结束(无激活控件)时封口栈顶命令, 后续同属性修改不再合并
            if (HistoryHost != null && ImGuiAPI.IsAnyItemActive() == false)
                HistoryHost.SealTopCommand();
            //mCallstack.Clear();
            //mCallstack.Add(new KeyValuePair<object, System.Reflection.PropertyInfo>(null, null));
            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_WindowPadding, EGui.UIProxy.StyleConfig.Instance.PGWindowPadding);
            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_WindowBg, EGui.UIProxy.StyleConfig.Instance.PanelBackground);
            if (bNewForm)
            {
                if (ImGuiAPI.Begin($"{PGName}", ref mVisible, flags))
                //var sz = new Vector2(-1);
                //if (ImGuiAPI.BeginChild($"{PGName}", ref sz, true, ImGuiWindowFlags_.ImGuiWindowFlags_None))
                {
                    var winPos = ImGuiAPI.GetWindowPos();
                    var winSize = ImGuiAPI.GetWindowSize();
                    OnDrawContent(bShowReadOnly, in winPos, in winSize, bKeepColums, child_flags);
                }
                //ImGuiAPI.EndChild();
                ImGuiAPI.End();
            }
            else
            {
                var winPos = ImGuiAPI.GetWindowPos();
                var winSize = ImGuiAPI.GetWindowSize();
                // -1 的意思是"填满父窗口剩余高度". 调用方传 AutoResizeY 就是希望这块只占内容高度,
                // 外层容器必须一起改成 Zero, 否则它仍会把后面的控件挤出可视区.
                Vector2 sz = ((child_flags & ImGuiChildFlags_.ImGuiChildFlags_AutoResizeY) != 0) ?
                    Vector2.Zero : Vector2.MinusOne;
                if(ImGuiAPI.BeginChild($"{PGName}", in sz, child_flags, flags))
                {
                    OnDrawContent(bShowReadOnly, in winPos, in winSize, bKeepColums, child_flags);
                }
                ImGuiAPI.EndChild();
            }
            ImGuiAPI.PopStyleVar(1);
            ImGuiAPI.PopStyleColor(1);
        }

        private unsafe void OnDrawHeadBar(ref ImDrawList drawList, bool bShowReadOnly)
        {
            var winWidth = ImGuiAPI.GetContentRegionAvail().X;
            var cfg = EGui.UIProxy.StyleConfig.Instance;
            const float padX = 6.0f;
            const float iconBtnW = 26.0f;
            const float gap = 4.0f;
            float rightButtonsWidth = 0.0f;
            if (bShowReadOnly)
                rightButtonsWidth += iconBtnW + gap;
            if (mOpenInPropertyMatrix != null)
                rightButtonsWidth += iconBtnW + gap;
            if (mConfig != null)
                rightButtonsWidth += iconBtnW + gap;

            ImGuiAPI.SetCursorPosY(ImGuiAPI.GetCursorPosY() + 3.0f);
            ImGuiAPI.BeginGroup();
            if (mSearchBar != null)
            {
                mSearchBar.Width = MathF.Max(70.0f, winWidth - padX * 2.0f - rightButtonsWidth - 2.0f);
                ImGuiAPI.Indent(padX);
                mSearchBar.OnDraw(in drawList, in Support.TtAnyPointer.Default);
                ImGuiAPI.Unindent(padX);
            }
            var searchRectMin = ImGuiAPI.GetItemRectMin();
            var searchRectMax = ImGuiAPI.GetItemRectMax();
            var btnH = MathF.Max(22.0f, searchRectMax.Y - searchRectMin.Y);
            float nextX = searchRectMax.X + gap;

            if (bShowReadOnly)
            {
                if (DrawHeadIconButton(in drawList, "##PGReadOnlyToggle", nextX, searchRectMin.Y, iconBtnW, btnH,
                    IsReadOnly ? EGui.UIProxy.EditorIcons.Lock : EGui.UIProxy.EditorIcons.Unlock,
                    IsReadOnly,
                    IsReadOnly ? TtLocalization.Tr("Read-Only (click to unlock)") : TtLocalization.Tr("Editable (click to lock read-only)")))
                {
                    IsReadOnly = !IsReadOnly;
                }
                nextX += iconBtnW + gap;
            }
            if (mOpenInPropertyMatrix != null)
            {
                if (DrawHeadIconButton(in drawList, "##PGPropMatrix", nextX, searchRectMin.Y, iconBtnW, btnH,
                    EGui.UIProxy.EditorIcons.Grid, false, TtLocalization.Tr("Property Matrix")))
                {
                    mOpenInPropertyMatrix.Action?.Invoke();
                }
                nextX += iconBtnW + gap;
            }
            if (mConfig != null)
            {
                if (DrawHeadIconButton(in drawList, "##PGConfig", nextX, searchRectMin.Y, iconBtnW, btnH,
                    EGui.UIProxy.EditorIcons.Gear, false, TtLocalization.Tr("Property Settings")))
                {
                    mConfig.Action?.Invoke();
                }
            }
            var endRowPos = new Vector2(searchRectMin.X, searchRectMax.Y + 3.0f);
            ImGuiAPI.SetCursorScreenPos(in endRowPos);
            ImGuiAPI.Dummy(in Vector2.Zero);
            ImGuiAPI.EndGroup();
        }
        static unsafe bool DrawHeadIconButton(in ImDrawList drawList, string id, float x, float y, float w, float h, string glyph, bool active, string tooltip)
        {
            var cfg = EGui.UIProxy.StyleConfig.Instance;
            var pos = new Vector2(x, y);
            var size = new Vector2(w, h);
            ImGuiAPI.SetCursorScreenPos(in pos);
            bool clicked = ImGuiAPI.InvisibleButton(id, in size, ImGuiButtonFlags_.ImGuiButtonFlags_MouseButtonLeft);
            var min = ImGuiAPI.GetItemRectMin();
            var max = ImGuiAPI.GetItemRectMax();
            var hover = ImGuiAPI.IsItemHovered(ImGuiHoveredFlags_.ImGuiHoveredFlags_None);
            var bg = active
                ? (hover ? cfg.ToggleActiveHoveredBg : cfg.ToggleActiveBg)
                : (hover ? cfg.ToolbarButtonHoveredBg : cfg.ToolbarButtonBg);
            var border = active ? cfg.ToggleActiveBorder : (hover ? cfg.BorderActiveColor : cfg.BorderColor);
            drawList.AddRectFilled(in min, in max, bg, 4.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
            drawList.AddRect(in min, in max, border, 4.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll, 1.0f);
            var gSize = ImGuiAPI.CalcTextSize(glyph, false, -1);
            var gPos = min + (size - gSize) * 0.5f;
            drawList.AddText(in gPos, active ? 0xFFFFFFFFu : (hover ? cfg.TextHoveredColor : cfg.TextSecondaryColor), glyph, null);
            if (hover && !string.IsNullOrEmpty(tooltip))
                ImGuiAPI.SetTooltip(tooltip);
            return clicked;
        }
        private void OnDrawContent(bool bShowReadOnly, in Vector2 drawPos, in Vector2 drawSize, bool bKeepColums = false, ImGuiChildFlags_ child_flags = ImGuiChildFlags_.ImGuiChildFlags_None)
        {
            var drawList = ImGuiAPI.GetWindowDrawList();
            var posMin = drawPos;//ImGuiAPI.GetCursorPos(); //ImGuiAPI.GetWindowPos();
            var posMax = posMin + drawSize;// ImGuiAPI.GetWindowSize();
            drawList.AddRectFilled(in posMin, in posMax, EGui.UIProxy.StyleConfig.Instance.PanelBackground, 0.0f, ImDrawFlags_.ImDrawFlags_None);
            if (ImGuiAPI.IsWindowDocked())
            {
                DockId = ImGuiAPI.GetWindowDockID();
            }
            if (bKeepColums == false)
            {
                //ImGuiAPI.Text($"{Target?.ToString()}");
                OnDrawHeadBar(ref drawList, bShowReadOnly);
                ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FramePadding, in EGui.UIProxy.StyleConfig.Instance.PGNormalFramePadding);
                ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FrameBorderSize, EGui.UIProxy.StyleConfig.Instance.PGNormalFrameBorderSize);
                ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FrameRounding, EGui.UIProxy.StyleConfig.Instance.PGNormalFrameRounding);
                ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_ItemSpacing, in EGui.UIProxy.StyleConfig.Instance.PGNormalItemSpacing);
                ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_HeaderHovered, EGui.UIProxy.StyleConfig.Instance.PGItemHoveredColor);
                ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_HeaderActive, EGui.UIProxy.StyleConfig.Instance.PGItemHoveredColor);
                ImGuiAPI.Separator();

                TtEngine.Instance.GfxDevice.SlateRenderer.PushFont((int)Slate.TtBaseRenderer.enFont.Font_15px);

                Vector2 size = Vector2.MinusOne;
                //Vector2 size = Vector2.Zero;
                if (ImGuiAPI.BeginChild($"{PGName}_Properties", in size, ImGuiChildFlags_.ImGuiChildFlags_None, ImGuiWindowFlags_.ImGuiWindowFlags_None))
                {
                    size = ImGuiAPI.GetWindowSize();
                    //Vector2 outerSize = Vector2.Zero;
                    //if (ImGuiAPI.BeginTable("PGTable", 2, mTabFlags, ref outerSize, 0.0f))
                    //{
                    //    ImGuiAPI.TableSetupColumn(TName.FromString("Name").ToString(), ImGuiTableColumnFlags_.ImGuiTableColumnFlags_None, 0, 0);
                    //    ImGuiAPI.TableSetupColumn(TName.FromString("Value").ToString(), ImGuiTableColumnFlags_.ImGuiTableColumnFlags_None, 0, 0);

                    //ImGuiAPI.Columns(2, "PGTable", true);
                    object newValue = null;
                        OnDraw(this.Target, out newValue);//, mCallstack);
                        //ImGuiAPI.Columns(1, "", true);
                    //    ImGuiAPI.EndTable();
                    //}
                }
                ImGuiAPI.EndChild();

                ImGuiAPI.PopFont();

                //ImGuiAPI.Separator();
                ImGuiAPI.PopStyleVar(4);
                ImGuiAPI.PopStyleColor(2);
            }
            else
            {
                Vector2 size = Vector2.Zero;
                // child_flags 透传: 调用方靠 AutoResizeY 让这组属性只占内容高度, 不填满父窗口
                if (ImGuiAPI.BeginChild($"{PGName}_Properties", in size, child_flags, ImGuiWindowFlags_.ImGuiWindowFlags_None))
                {
                    object newValue = null;
                    OnDraw(this.Target, out newValue);//, mCallstack);
                }
                ImGuiAPI.EndChild();
            }
        }

        static bool CanNewObject(Rtti.TtTypeDesc type)
        {
            if (type.SystemType == typeof(string))
                return false;
            if (type.SystemType == typeof(RName))
                return false;
            if (type.SystemType.IsSubclassOf(typeof(Array)))
                return false;
            return true;
        }

        private unsafe bool DrawNameLabel(string displayName, ImGuiTreeNodeFlags_ flags, ref TtPGCustomValueEditorAttribute.EditorInfo itemEditorInfo)
        {
            ImGuiAPI.TableSetColumnIndex(0);
            var frameHeight = ImGuiAPI.GetFrameHeight();
            var textSize = ImGuiAPI.CalcTextSize(displayName, false, -1);
            var itemNamePaddingY = Math.Max(0.0f, (frameHeight - textSize.Y - UIProxy.StyleConfig.Instance.PGCellPadding.Y * 2) * 0.5f);
            var itemNamePadding = new Vector2(0, itemNamePaddingY);
            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FramePadding, in itemNamePadding);
            ImGuiAPI.AlignTextToFramePadding();
            var treeNodeRet = ImGuiAPI.TreeNodeEx(displayName, flags, displayName);
            if(ImGuiAPI.BeginDragDropSource(ImGuiDragDropFlags_.ImGuiDragDropFlags_None))
            {
                var handle = GCHandle.Alloc(itemEditorInfo);
                ImGuiAPI.SetDragDropPayload("PropertyDragDrop", GCHandle.ToIntPtr(handle).ToPointer(), (uint)Marshal.SizeOf<TtPGCustomValueEditorAttribute.EditorInfo>(), ImGuiCond_.ImGuiCond_None);
                ImGuiAPI.Text(itemEditorInfo.Name);
                ImGuiAPI.EndDragDropSource();
            }
            itemEditorInfo.Expand = treeNodeRet && ((flags & ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_Leaf) == 0);
            ImGuiAPI.PopStyleVar(1);
            return treeNodeRet;
        }

        public float Indent = 21.0f;
        public float EndRowPadding = 0.0f;
        public float BeginRowPadding = 0.0f;
        public UInt32 IndentColor = 0x60000000;
        //CustomPropertyDescriptor mLastPropDesc = null;
        //Vector2 mHightlightRowMin = Vector2.Zero;
        //Vector2 mHightlightRowMax = Vector2.Zero;
        public bool UseProvider = true;
        static readonly ImGuiTableFlags_ mTabFlags = ImGuiTableFlags_.ImGuiTableFlags_BordersInner | ImGuiTableFlags_.ImGuiTableFlags_Resizable | ImGuiTableFlags_.ImGuiTableFlags_SizingStretchSame;// | ImGuiTableFlags_.ImGuiTableFlags_SizingFixedFit;
        public Rtti.TtTypeDesc HideInheritDeclareType = null;
        struct TargetKey
        {
            object mTarget;
            public object Target
            {
                get => mTarget;
            }
            int mHashCode;
            public TargetKey(object target)
            {
                mTarget = target;
                mHashCode = 0;
                if (mTarget != null)
                {
                    var enumerableInterface = mTarget.GetType().GetInterface(typeof(IEnumerable).FullName, false);
                    if(enumerableInterface != null)
                    {
                        var typeStr = CollectionTypeString(mTarget);
                        mHashCode = typeStr.GetHashCode();
                    }
                    else
                        mHashCode = mTarget.GetHashCode();
                }
            }
            public override int GetHashCode()
            {
                return mHashCode;
            }
            public override bool Equals([NotNullWhen(true)] object obj)
            {
                return mHashCode == ((TargetKey)obj).mHashCode;
            }
            static string CollectionTypeString(object target)
            {
                if (target == null)
                    return "";
                string retString = "";
                var targetType = target.GetType();
                var enumerableInterface = targetType.GetInterface(typeof(IEnumerable).FullName, false);
                if (enumerableInterface != null)
                {
                    retString += targetType.FullName;
                    foreach (var obj in (IEnumerable)target)
                    {
                        retString += CollectionTypeString(obj);
                    }
                }
                else
                    retString = targetType.FullName + target?.GetHashCode();

                return retString;
            }
        }
        Dictionary<TargetKey, SortedDictionary<string, CustomPropertyDescriptorCollection>> mDrawTargetDic = new Dictionary<TargetKey, SortedDictionary<string, CustomPropertyDescriptorCollection>>();
        
        private unsafe bool OnDraw(object target, out object targetNewValue, bool isSubPropertyGrid = false)
        {
            string[] CategoryExcludeFilters = null;
            if (target != null)
            {
                var categoryAtts = target.GetType().GetCustomAttributes(typeof(TtCategoryFilters), true);
                if (categoryAtts.Length > 0)
                {
                    var ctAttr = categoryAtts[0] as TtCategoryFilters;
                    CategoryExcludeFilters = ctAttr.ExcludeFilters;
                }
                else if (target.GetType().GetInterface("IList") != null)
                {
                    var lst = target as IList;
                    if (lst.Count == 1 && lst[0] != null)
                    {
                        categoryAtts = lst[0].GetType().GetCustomAttributes(typeof(TtCategoryFilters), true);
                        if (categoryAtts.Length > 0)
                        {
                            var ctAttr = categoryAtts[0] as TtCategoryFilters;
                            CategoryExcludeFilters = ctAttr.ExcludeFilters;
                        }
                    }
                }
            }
            targetNewValue = target;
            if (target == null)
                return false;
            if (this.GetType() == typeof(System.Type))
                return false;
            bool retValue = false;
            //var flags = ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_Leaf | ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_NoTreePushOnOpen;
            bool useCategory = true;
            SortedDictionary<string, CustomPropertyDescriptorCollection> propertiesDic;
            var key = new TargetKey(target);
            if(!mDrawTargetDic.TryGetValue(key, out propertiesDic) || PropertyCollection.PropertyCollectionIsDirty(target))
            {
                propertiesDic = PropertyCollection.CollectionProperties(target, useCategory, target.GetType().IsValueType);
                mDrawTargetDic[key] = propertiesDic;
            }
            ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_TableBorderLight, EGui.UIProxy.StyleConfig.Instance.PGCellBorderInnerColor);
            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_CellPadding, in EGui.UIProxy.StyleConfig.Instance.PGCellPadding);
            var workRectMin = ImGuiAPI.GetWindowContentRegionMin();
            var workRectMax = ImGuiAPI.GetWindowContentRegionMax();
            var drawList = ImGuiAPI.GetWindowDrawList();
            foreach (var proDicValue in propertiesDic)
            {
                if (CategoryExcludeFilters != null)
                {
                    bool find = false;
                    foreach (var c in CategoryExcludeFilters)
                    {
                        if (c == proDicValue.Key)
                        {
                            find = true;
                            break;
                        }
                    }
                    if (find)
                        continue;
                }
                if (proDicValue.Key == string.Empty)
                    useCategory = false;
                bool showCollection = true;
                if (useCategory)
                {
                    var cfg = EGui.UIProxy.StyleConfig.Instance;
                    string categoryName = proDicValue.Key ?? "Other";
                    ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Header, cfg.PGCategoryBG);
                    ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_HeaderActive, cfg.FrameBackgroundHovered);
                    ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_HeaderHovered, cfg.FrameBackgroundHovered);
                    ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Border, cfg.PGItemBorderNormalColor);
                    //ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Header, EGui.UIProxy.StyleConfig.Instance.PGHeadColor);
                    ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FrameRounding, 0);
                    ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FramePadding, in cfg.PGCategoryPadding);
                    TtEngine.Instance.GfxDevice.SlateRenderer.PushFont((int)Slate.TtBaseRenderer.enFont.Font_15px);

                    if(isSubPropertyGrid)
                    {
                        ImGuiTableRowData rowData = new ImGuiTableRowData()
                        {
                            IndentTextureId = (ulong)IndentDec.GetImagePtrPointer(),
                            MinHeight = 0,
                            CellPaddingYEnd = EndRowPadding,
                            CellPaddingYBegin = 0,
                            IndentImageWidth = Indent,
                            IndentTextureUVMin = Vector2.Zero,
                            IndentTextureUVMax = Vector2.One,
                            IndentColor = IndentColor,
                            HoverColor = EGui.UIProxy.StyleConfig.Instance.PGItemHoveredColor,
                            Flags = ImGuiTableRowFlags_.ImGuiTableRowFlags_None,
                        };
                        ImGuiAPI.TableNextRow_FirstColumn(in rowData);
                        //ImGuiAPI.TableSetCellPaddingY(0);
                        ////ImGuiAPI.TableNextRow_NoCellPaddingY(ImGuiTableRowFlags_.ImGuiTableRowFlags_None, 0);
                        //ImGuiAPI.TableNextRow(ImGuiTableRowFlags_.ImGuiTableRowFlags_None, 0);
                        //ImGuiAPI.TableSetColumnIndex(0);
                        //ImGuiAPI.TableSetCellPaddingY(EGui.UIProxy.StyleConfig.Instance.PGCellPadding.Y);
                        BeginRowPadding = EGui.UIProxy.StyleConfig.Instance.PGCellPadding.Y;
                        EndRowPadding = 0.0f;
                    }
                    else
                    {
                        BeginRowPadding = EGui.UIProxy.StyleConfig.Instance.PGCellPadding.Y;
                        EndRowPadding = EGui.UIProxy.StyleConfig.Instance.PGCellPadding.Y;
                    }
                    showCollection = ImGuiAPI.CollapsingHeader_SpanAllColumns(categoryName, ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_DefaultOpen);
                    var hdrMin = ImGuiAPI.GetItemRectMin();
                    var hdrMax = ImGuiAPI.GetItemRectMax();
                    var hdrLineA = new Vector2(hdrMin.X, hdrMax.Y - 1.0f);
                    var hdrLineB = new Vector2(hdrMax.X, hdrMax.Y - 1.0f);
                    drawList.AddLine(in hdrLineA, in hdrLineB, cfg.BorderColor, 1.0f);
                    if (showCollection)
                    {
                        var barMin = new Vector2(hdrMin.X, hdrMin.Y + 3.0f);
                        var barMax = new Vector2(hdrMin.X + 2.0f, hdrMax.Y - 3.0f);
                        drawList.AddRectFilled(in barMin, in barMax, cfg.AccentColor, 1.0f, ImDrawFlags_.ImDrawFlags_RoundCornersAll);
                    }

                    ImGuiAPI.PopStyleColor(4);
                    ImGuiAPI.PopStyleVar(2);
                    ImGuiAPI.PopFont();
                }

                bool tableBegin = false;
                if(!isSubPropertyGrid)
                {
                    Vector2 outerSize = Vector2.Zero;
                    tableBegin = ImGuiAPI.BeginTable("PGTable", 3, mTabFlags, in outerSize, 0.0f);
                    if(tableBegin)
                    {
                        ImGuiAPI.TableSetupColumn("Name", ImGuiTableColumnFlags_.ImGuiTableColumnFlags_WidthStretch, 0.50f, 0);
                        ImGuiAPI.TableSetupColumn("Value", ImGuiTableColumnFlags_.ImGuiTableColumnFlags_WidthStretch, 1.25f, 0);
                        ImGuiAPI.TableSetupColumn("Ext", ImGuiTableColumnFlags_.ImGuiTableColumnFlags_WidthFixed | ImGuiTableColumnFlags_.ImGuiTableColumnFlags_NoResize | ImGuiTableColumnFlags_.ImGuiTableColumnFlags_NoHeaderWidth, 32, 0);
                    }
                }
                if (tableBegin || isSubPropertyGrid)
                {
                    //Vector2 tableWorkRectMin, tableWorkRectMax;
                    //ImGuiAPI.GetTableWorkRect(&tableWorkRectMin, &tableWorkRectMax);

                    /////////////////////////////////////////////
                    //Vector2 size = Vector2.Zero;
                    //ImGuiAPI.Selectable("Select_AAA", true, ImGuiSelectableFlags_.ImGuiSelectableFlags_SpanAllColumns, ref size);
                    /////////////////////////////////////////////

                    //ImGuiAPI.table
                    if (showCollection)
                    {
                        var collection = proDicValue.Value;
                        // 多加0高度的一行，解决第一行鼠标指向行高亮会遮挡控件的问题
                        ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_CellPadding, new Vector2(0, 0));
                        ImGuiAPI.TableNextRow(ImGuiTableRowFlags_.ImGuiTableRowFlags_None, 0.0f);
                        ImGuiAPI.PopStyleVar(1);
                        for (int i = 0; i < collection.Count; i++)
                        {
                            var propDesc = collection[i];
                            if (HideInheritDeclareType != null && target == this.Target)
                            {
                                if (propDesc.DeclaringType.SystemType.IsSubclassOf(HideInheritDeclareType.SystemType) == false)
                                    continue;
                            }

                            object propertyValue; //Support.AnyPointer
                            try
                            {
                                propertyValue = propDesc.GetValue(target);
                            }
                            catch
                            {
                                continue;
                            }

                            var displayName = propDesc.GetDisplayName(target);
                            if (string.IsNullOrEmpty(displayName))
                                continue;
                            if (!string.IsNullOrEmpty(FilterString) && !displayName.ToLower().Contains(FilterString))
                                continue;

                            var showType = propDesc.GetPropertyType(target);
                            var showTypeDesc = Rtti.TtTypeDesc.TypeOf(showType) ?? propDesc.PropertyType;
                            var isReadonly = propDesc.GetIsReadonly(target);
                            var flags = ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_OpenOnArrow;
                            if (IsLeafTreeNode(propDesc, propertyValue, showTypeDesc))
                                flags |= ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_Leaf;

                            var itemEditorInfo = new TtPGCustomValueEditorAttribute.EditorInfo()
                            {
                                Name = displayName,
                                Type = showTypeDesc,
                                Value = propertyValue,
                                ObjectInstance = target,
                                Readonly = IsReadOnly? true : isReadonly,
                                Expand = false,
                                HostPropertyGrid = this,
                                Flags = flags,
                                RowHeight = propDesc.RowHeight,
                                HostProperty = propDesc,
                            };
                            ImGuiTableRowData rowData = new ImGuiTableRowData()
                            {
                                IndentTextureId = (ulong)IndentDec.GetImagePtrPointer(),
                                MinHeight = 0,
                                CellPaddingYEnd = EndRowPadding,
                                CellPaddingYBegin = BeginRowPadding,
                                IndentImageWidth = Indent,
                                IndentTextureUVMin = Vector2.Zero,
                                IndentTextureUVMax = Vector2.One,
                                IndentColor = IndentColor,
                                HoverColor = EGui.UIProxy.StyleConfig.Instance.PGItemHoveredColor,
                                Flags = ImGuiTableRowFlags_.ImGuiTableRowFlags_None,
                            };
                            ImGuiAPI.TableNextRow(in rowData);
                            EndRowPadding = EGui.UIProxy.StyleConfig.Instance.PGCellPadding.Y;

                            float y = 0;
                            ImGuiAPI.GetTableRowStartY(&y);
                            //ImGuiAPI.GotoColumns(0);
                            //var cursorStartPos = ImGuiAPI.GetCursorScreenPos();
                            //propDesc.RowRectMin.X = tableWorkRectMin.X;// workRectMin.X;
                            //propDesc.RowRectMin.Y = y;
                            //propDesc.RowRectMax.X = tableWorkRectMax.X;// workRectMax.X;
                            //if (mLastPropDesc != null)
                            //{
                            //    mLastPropDesc.RowRectMax.Y = y;
                            //}
                            //mHightlightRowMin.X = tableWorkRectMin.X;
                            //mHightlightRowMin.Y = y;
                            //mHightlightRowMax.X = tableWorkRectMax.X;
                            //propDesc.RowHeight = propDesc.RowRectMax.Y - propDesc.RowRectMin.Y;
                            //if (propDesc.IsMouseHovered)
                            //    drawList.AddRectFilled(ref mHightlightRowMin, ref mHightlightRowMax, EGui.UIProxy.StyleConfig.Instance.PGItemHoveredColor, 0, ImDrawFlags_.ImDrawFlags_None);

                            if (propertyValue == null && propDesc.CanCreateNew && CanNewObject(showTypeDesc)
                                && (propDesc.CustomValueEditor == null || !propDesc.CustomValueEditor.UserDraw))
                            {
                                object newValue;
                                var retVal = DrawNameLabel(displayName, flags, ref itemEditorInfo);
                                ImGuiAPI.TableSetColumnIndex(1);
                                //ImGuiAPI.GotoColumns(1);
                                PushPGEditorStyleValues();
                                var changed = EngineNS.TtEngine.Instance.PGTypeEditorManagerInstance.ObjectWithCreateEditor.OnDraw(in itemEditorInfo, out newValue);
                                PopPGEditorStyleValues();
                                bool canSet = true;
                                if (CanSetPropertyValueAction != null)
                                    canSet = CanSetPropertyValueAction.Invoke(target, newValue, propDesc);
                                if (changed && canSet)
                                {
                                    SetValueWithHistory(propDesc, ref target, newValue);
                                    if(propDesc.ParentIsValueType)
                                    {
                                        retVal = true;
                                        targetNewValue = target;
                                    }
                                }
                                if (retVal)
                                    ImGuiAPI.TreePop();
                            }
                            else
                            {
                                var editorOnDraw = propDesc.CustomValueEditor;
                                if (editorOnDraw != null && editorOnDraw.UserDraw)
                                {
                                    if (editorOnDraw.IsFullRedraw)
                                    {
                                        try
                                        {
                                            object newValue;
                                            PushPGEditorStyleValues();
                                            var changed = editorOnDraw.OnDraw(in itemEditorInfo, out newValue);
                                            PopPGEditorStyleValues();
                                            bool canSet = true;
                                            if (CanSetPropertyValueAction != null)
                                                canSet = CanSetPropertyValueAction.Invoke(target, newValue, propDesc);
                                            if (changed && canSet)
                                            {
                                                SetValueWithHistory(propDesc, ref target, newValue);
                                                retValue = true;
                                                if(propDesc.ParentIsValueType)
                                                {
                                                    targetNewValue = target;
                                                }
                                            }
                                        }
                                        catch (Exception ex)
                                        {
                                            Console.WriteLine(ex.ToString());
                                        }
                                    }
                                    else
                                    {
                                        var treeNodeRet = DrawNameLabel(displayName, flags, ref itemEditorInfo);
                                        //ImGuiAPI.TableSetColumnIndex(0);
                                        //var frameHeight = ImGuiAPI.GetFrameHeight();
                                        //var textSize = ImGuiAPI.CalcTextSize(displayName, false, -1);
                                        //var itemNamePadding = new Vector2(0, (frameHeight - textSize.Y - UIProxy.StyleConfig.Instance.PGCellPadding.Y * 2) * 0.5f);
                                        //ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FramePadding, ref itemNamePadding);
                                        //ImGuiAPI.AlignTextToFramePadding();
                                        //var treeNodeRet = ImGuiAPI.TreeNodeEx(displayName, flags, displayName);
                                        //itemEditorInfo.Expand = treeNodeRet && ((flags & ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_Leaf) == 0);
                                        //ImGuiAPI.PopStyleVar(1);
                                        ImGuiAPI.TableSetColumnIndex(1);
                                        //ImGuiAPI.GotoColumns(1);
                                        PushPGEditorStyleValues();
                                        try
                                        {
                                            object newValue;
                                            var changed = editorOnDraw.OnDraw(in itemEditorInfo, out newValue);
                                            bool canSet = true;
                                            if (CanSetPropertyValueAction != null)
                                                canSet = CanSetPropertyValueAction.Invoke(target, newValue, propDesc);
                                            if (changed && canSet)
                                            {
                                                SetValueWithHistory(propDesc, ref target, newValue);
                                                retValue = true;
                                                if(propDesc.ParentIsValueType)
                                                {
                                                    targetNewValue = target;
                                                }
                                            }
                                        }
                                        catch (Exception ex)
                                        {
                                            Console.WriteLine(ex.ToString());
                                        }
                                        PopPGEditorStyleValues();

                                        if (treeNodeRet)
                                            ImGuiAPI.TreePop();
                                    }
                                }
                                else
                                {
                                    var treeNodeRet = DrawNameLabel(displayName, flags, ref itemEditorInfo);
                                    //ImGuiAPI.TableSetColumnIndex(0);
                                    //var frameHeight = ImGuiAPI.GetFrameHeight();
                                    //var textSize = ImGuiAPI.CalcTextSize(displayName, false, -1);
                                    //var itemNamePadding = new Vector2(0, (frameHeight - textSize.Y - UIProxy.StyleConfig.Instance.PGCellPadding.Y * 2) * 0.5f);
                                    //ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FramePadding, ref itemNamePadding);
                                    //ImGuiAPI.AlignTextToFramePadding();
                                    //var treeNodeRet = ImGuiAPI.TreeNodeEx(displayName, flags, displayName);
                                    //itemEditorInfo.Expand = treeNodeRet && ((flags & ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_Leaf) == 0);
                                    //ImGuiAPI.PopStyleVar(1);
                                    ImGuiAPI.TableSetColumnIndex(1);
                                    //ImGuiAPI.GotoColumns(1);

                                    object newValue;
                                    var valueChanged = DrawPropertyGridItem(ref itemEditorInfo, out newValue);
                                    bool canSet = true;
                                    if (CanSetPropertyValueAction != null)
                                        canSet = CanSetPropertyValueAction.Invoke(target, newValue, propDesc);
                                    if (valueChanged && canSet)
                                    {
                                        SetValueWithHistory(propDesc, ref target, newValue);
                                        retValue = true;
                                        if(propDesc.ParentIsValueType)
                                        {
                                            targetNewValue = target;
                                        }
                                    }

                                    if (treeNodeRet)
                                        ImGuiAPI.TreePop();
                                }
                            }

                            if(propDesc.ExternalData != null)
                            {
                                ImGuiAPI.TableSetColumnIndex(2);
                                var info = new ExternalInfo()
                                {
                                    PropertyDescriptor = propDesc,
                                    Target = target,
                                    HostEditor = HostEditor,
                                };
                                propDesc.ExternalData.OnDraw(in info);
                            }    

                            //ImGuiAPI.GetTableRowEndY(&y);
                            //mHightlightRowMax.Y = y;
                            //propDesc.IsMouseHovered = ImGuiAPI.IsMouseHoveringRectInCurrentWindow(ref mHightlightRowMin, ref mHightlightRowMax, false);
                            //propDesc.RowRectMax.Y = y;

                            //mLastPropDesc = propDesc;
                        }
                    }
                    if(tableBegin)
                    {
                        ImGuiTableRowData rowData = new ImGuiTableRowData()
                        {
                            IndentTextureId = (ulong)IndentDec.GetImagePtrPointer(),
                            MinHeight = 0,
                            CellPaddingYEnd = EndRowPadding,
                            CellPaddingYBegin = BeginRowPadding,
                            IndentImageWidth = Indent,
                            IndentTextureUVMin = Vector2.Zero,
                            IndentTextureUVMax = Vector2.One,
                            IndentColor = IndentColor,
                            HoverColor = EGui.UIProxy.StyleConfig.Instance.PGItemHoveredColor,
                            Flags = ImGuiTableRowFlags_.ImGuiTableRowFlags_None,
                        };
                        ImGuiAPI.TableNextRow(in rowData);
                        ImGuiAPI.EndTable();
                    }
                }
            }
            ImGuiAPI.PopStyleColor(1);
            ImGuiAPI.PopStyleVar(1);

            if(retValue)
            {
                mDrawTargetDic.Remove(key);
            }
            return retValue;
        }
        static void PushPGEditorStyleValues()
        {
            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FramePadding, in EGui.UIProxy.StyleConfig.Instance.PGInputFramePadding);
        }
        static void PopPGEditorStyleValues()
        {
            ImGuiAPI.PopStyleVar(1);
        }
        public static bool IsLeafTreeNode(CustomPropertyDescriptor propDesc, object value, Rtti.TtTypeDesc propertyTypeDesc)
        {
            if (propDesc.CustomValueEditor != null)
                return !propDesc.CustomValueEditor.Expandable;

            return IsLeafTreeNode(value, propertyTypeDesc);
        }
        public static bool IsLeafTreeNode(object value, Rtti.TtTypeDesc typeDesc)
        {
            if(typeDesc == null)
                typeDesc = Rtti.TtTypeDesc.TypeOf(value.GetType());
            var editor = EngineNS.TtEngine.Instance.PGTypeEditorManagerInstance.GetEditorType(typeDesc);
            if (editor != null)
                return !editor.Expandable;
            if (typeDesc.SystemType.IsEnum)
                return true;

            var attrs = typeDesc.SystemType.GetCustomAttributes(typeof(TtPGCustomValueEditorAttribute), false);
            if (attrs != null && attrs.Length > 0)
            {
                var editorOnDraw = attrs[0] as TtPGCustomValueEditorAttribute;
                return !editorOnDraw.Expandable;
            }
            if (value != null)
                return false;

            return true;
        }
        public static unsafe bool DrawPropertyGridObjectItem(ref TtPGCustomValueEditorAttribute.EditorInfo info, out object newValue)
        {
            bool valueChanged = false;
            newValue = info.Value;

            TtPGCustomValueEditorAttribute editorOnDraw = null;
            var attrs = info.Type.SystemType.GetCustomAttributes(typeof(TtPGCustomValueEditorAttribute), false);
            if (attrs != null && attrs.Length > 0)
            {
                editorOnDraw = attrs[0] as TtPGCustomValueEditorAttribute;
            }
            if (editorOnDraw != null)
            {
                if (editorOnDraw.IsFullRedraw)
                {
                    ImGuiAPI.NextColumn();
                    //ImGuiAPI.TableNextColumn();
                    valueChanged = editorOnDraw.OnDraw(in info, out newValue);
                }
                else
                    valueChanged = editorOnDraw.OnDraw(in info, out newValue);
            }
            else
            {
                //var multiValue = info.Value as PropertyMultiValue;
                //if (multiValue != null)
                //{
                //    ImGuiAPI.Text(multiValue.MultiValueString);
                //}
                //else
                {
                    ImGuiAPI.Text(info.Type.ToString());
                    ImGuiAPI.SameLine(0, 10);
                    if (info.Type.IsValueType == false)
                    {
                        var drawList = ImGuiAPI.GetWindowDrawList();
                        ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_Button, EGui.UIProxy.StyleConfig.Instance.PGDeleteButtonBGColor);
                        ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_ButtonActive, EGui.UIProxy.StyleConfig.Instance.PGDeleteButtonBGActiveColor);
                        ImGuiAPI.PushStyleColor(ImGuiCol_.ImGuiCol_ButtonHovered, EGui.UIProxy.StyleConfig.Instance.PGDeleteButtonBGHoverColor);
                        if (info.Readonly == false && info.HostPropertyGrid.mDelete.OnDraw(in drawList, in Support.TtAnyPointer.Default))
                        {
                            newValue = null;
                            valueChanged = true;
                        }
                        ImGuiAPI.PopStyleColor(3);
                    }
                    if (info.Expand)
                    {
                        var multiValue = info.Value as PropertyMultiValue;
                        if (multiValue != null)
                        {
                            valueChanged = info.HostPropertyGrid.OnDraw(multiValue.Values, out newValue, true);
                            newValue = multiValue;
                        }
                        else
                            valueChanged = info.HostPropertyGrid.OnDraw(info.Value, out newValue, true);
                    }
                }
            }

            return valueChanged;
        }
        public static unsafe bool DrawPropertyGridItem(ref TtPGCustomValueEditorAttribute.EditorInfo info, out object newValue)
        {
            PushPGEditorStyleValues();
            newValue = info.Value;
            bool valueChanged = false;
            try
            {
                if (info.Value == null && CanNewObject(info.Type))
                {
                    valueChanged = EngineNS.TtEngine.Instance.PGTypeEditorManagerInstance.ObjectWithCreateEditor.OnDraw(in info, out newValue);
                }
                else if (EngineNS.TtEngine.Instance.PGTypeEditorManagerInstance.DrawTypeEditor(in info, out newValue, out valueChanged))
                {
                    //return valueChanged;
                }
                else if (info.Type.IsEnum)
                {
                    if (EngineNS.TtEngine.Instance.PGTypeEditorManagerInstance.EnumEditor != null)
                        valueChanged = EngineNS.TtEngine.Instance.PGTypeEditorManagerInstance.EnumEditor.OnDraw(in info, out newValue);
                }
                else if (info.Type.IsArray)
                {
                    if (EngineNS.TtEngine.Instance.PGTypeEditorManagerInstance.ArrayEditor != null)
                        valueChanged = EngineNS.TtEngine.Instance.PGTypeEditorManagerInstance.ArrayEditor.OnDraw(in info, out newValue);
                }
                else if (info.Type.SystemType.GetInterface(typeof(System.Collections.IList).FullName) != null)
                {
                    if (EngineNS.TtEngine.Instance.PGTypeEditorManagerInstance.ListEditor != null)
                        valueChanged = EngineNS.TtEngine.Instance.PGTypeEditorManagerInstance.ListEditor.OnDraw(in info, out newValue);
                }
                else if (info.Type.SystemType.GetInterface(typeof(System.Collections.IDictionary).FullName) != null)
                {
                    if (EngineNS.TtEngine.Instance.PGTypeEditorManagerInstance.DictionaryEditor != null)
                        valueChanged = EngineNS.TtEngine.Instance.PGTypeEditorManagerInstance.DictionaryEditor.OnDraw(in info, out newValue);
                }
                else
                {
                    valueChanged = DrawPropertyGridObjectItem(ref info, out newValue);
                }
            }
            catch(Exception ex)
            {
                Profiler.Log.WriteException(ex);
            }
            PopPGEditorStyleValues();
            return valueChanged;
        }

        //private unsafe void OnDraw2(object target, List<KeyValuePair<object, System.Reflection.PropertyInfo>> callstack)
        //{
        //    if (target == null)
        //        return;

        //    if (this.GetType() == typeof(System.Type))
        //    {
        //        return;
        //    }

        //    ImGuiTreeNodeFlags_ flags = ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_Leaf | ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_NoTreePushOnOpen;
        //    var props = target.GetType().GetProperties();
        //    foreach (var i in props)
        //    {
        //        if (HideInheritDeclareType != null)
        //        {
        //            if (i.DeclaringType.IsSubclassOf(HideInheritDeclareType.SystemType) == false)
        //                continue;
        //        }
        //        PGCustomValueEditorAttribute editorOnDraw = null;
        //        var attrs = i.GetCustomAttributes(typeof(PGCustomValueEditorAttribute), true);
        //        if (attrs != null && attrs.Length > 0)
        //        {
        //            editorOnDraw = attrs[0] as PGCustomValueEditorAttribute;
        //            if (editorOnDraw.HideInPG)
        //                continue;
        //        }
        //        bool isReadOnly = (editorOnDraw != null && editorOnDraw.ReadOnly);

        //        object obj;
        //        try
        //        {
        //            if (i.PropertyType == typeof(System.Type))
        //            {
        //                continue;
        //            }
        //            if (i.DeclaringType.FullName == "System.RuntimeType")
        //            {
        //                continue;
        //            }
        //            if (i.Name == "Item")
        //            {
        //                continue;
        //            }
        //            obj = i.GetValue(target);
        //        }
        //        catch
        //        {
        //            continue;
        //        }

        //        System.Type showType = i.PropertyType;
        //        if (obj == null && showType != typeof(string) && showType != typeof(RName))
        //        {   
        //            ImGuiAPI.AlignTextToFramePadding();
        //            ImGuiAPI.TreeNodeEx(i.Name, flags, i.Name);
        //            //ImGuiAPI.Text(i.Name);
        //            ImGuiAPI.NextColumn();
        //            ImGuiAPI.SetNextItemWidth(-1);
        //            var sz = new Vector2(0, 0);
        //            if (!showType.IsSubclassOf(typeof(System.Array)) && isReadOnly == false)
        //            {
        //                if (ImGuiAPI.Button("New", ref sz))
        //                {
        //                    var v = System.Activator.CreateInstance(showType);
        //                    foreach (var j in this.TargetObjects)
        //                    {
        //                        SetValue(this, j, callstack, i, target, v);
        //                    }
        //                }
        //            }
        //            ImGuiAPI.NextColumn();
        //            continue;
        //        }
        //        else
        //        {
        //            if (obj != null)
        //                showType = obj.GetType();
        //        }

        //        if (editorOnDraw != null && editorOnDraw.UserDraw)
        //        {
        //            if (editorOnDraw.IsFullRedraw)
        //            {
        //                try
        //                {
        //                    editorOnDraw.OnDraw(i, target, obj, this, callstack);
        //                }
        //                catch (Exception ex)
        //                {
        //                    Console.WriteLine(ex.ToString());
        //                }
        //            }
        //            else
        //            {
        //                ImGuiAPI.AlignTextToFramePadding();
        //                ImGuiAPI.TreeNodeEx(i.Name, flags, i.Name);
        //                ImGuiAPI.NextColumn();
        //                try
        //                {
        //                    editorOnDraw.OnDraw(i, target, obj, this, callstack);
        //                }
        //                catch (Exception ex)
        //                {
        //                    Console.WriteLine(ex.ToString());
        //                }
        //                ImGuiAPI.NextColumn();
        //            }
        //        }
        //        else if (showType == typeof(bool))
        //        {
        //            ImGuiAPI.AlignTextToFramePadding();
        //            ImGuiAPI.TreeNodeEx(i.Name, flags, i.Name);
        //            ImGuiAPI.NextColumn();
        //            ImGuiAPI.SetNextItemWidth(-1);
        //            var v = (System.Convert.ToBoolean(obj));
        //            var saved = v;
        //            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FramePadding, ref EGui.UIProxy.StyleConfig.Instance.PGCheckboxFramePadding);
        //            ImGuiAPI.Checkbox(TName.FromString2("##", i.Name).ToString(), ref v);
        //            ImGuiAPI.PopStyleVar(1);
        //            if (v != saved)
        //            {
        //                foreach (var j in this.TargetObjects)
        //                {
        //                    SetValue(this, j, callstack, i, target, (bool)v);
        //                }
        //            }
        //            ImGuiAPI.NextColumn();
        //        }
        //        else if (showType == typeof(int) || 
        //                showType == typeof(sbyte) || 
        //                showType == typeof(short) || 
        //                showType == typeof(long))
        //        {
        //            ImGuiAPI.AlignTextToFramePadding();                    
        //            ImGuiAPI.TreeNodeEx(i.Name, flags, i.Name);
        //            ImGuiAPI.NextColumn();
        //            ImGuiAPI.SetNextItemWidth(-1);
        //            var v = System.Convert.ToInt32(obj);
        //            var saved = v;
        //            ImGuiAPI.InputInt(TName.FromString2("##", i.Name).ToString(), ref v, 1, 100, ImGuiInputTextFlags_.ImGuiInputTextFlags_CharsDecimal);
        //            if (v != saved)
        //            {
        //                foreach (var j in this.TargetObjects)
        //                {
        //                    SetValue(this, j, callstack, i, target, EngineNS.Support.TConvert.ToObject(showType, v.ToString()));
        //                }
        //            }
        //            ImGuiAPI.NextColumn();
        //        }
        //        else if (showType == typeof(uint) || 
        //            showType == typeof(byte) ||
        //            showType == typeof(ushort) ||
        //            showType == typeof(ulong))
        //        {
        //            ImGuiAPI.AlignTextToFramePadding();
        //            ImGuiAPI.TreeNodeEx(i.Name, flags, i.Name);
        //            ImGuiAPI.NextColumn();
        //            ImGuiAPI.SetNextItemWidth(-1);
        //            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FramePadding, ref EGui.UIProxy.StyleConfig.Instance.PGInputFramePadding);
        //            var buffer = BigStackBuffer.CreateInstance(256);
        //            var oldValue = obj.ToString();
        //            buffer.SetText(oldValue);
        //            ImGuiAPI.InputText(TName.FromString2("##", i.Name).ToString(), buffer.GetBuffer(), (uint)buffer.GetSize(),
        //                ImGuiInputTextFlags_.ImGuiInputTextFlags_CharsHexadecimal, null, (void*)0);
        //            var newValue = buffer.AsText();
        //            if (newValue != oldValue)
        //            {
        //                var v = Support.TConvert.ToObject(showType, newValue);
        //                foreach (var j in this.TargetObjects)
        //                {
        //                    SetValue(this, j, callstack, i, target, v);
        //                }
        //            }
        //            buffer.DestroyMe();
        //            ImGuiAPI.PopStyleVar(1);
        //            ImGuiAPI.NextColumn();
        //        }
        //        else if (showType == typeof(float))
        //        {
        //            ImGuiAPI.AlignTextToFramePadding();
        //            ImGuiAPI.TreeNodeEx(i.Name, flags, i.Name);
        //            ImGuiAPI.NextColumn();
        //            ImGuiAPI.SetNextItemWidth(-1);
        //            var v = System.Convert.ToSingle(obj);
        //            var saved = v;
        //            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FramePadding, ref EGui.UIProxy.StyleConfig.Instance.PGInputFramePadding);
        //            ImGuiAPI.InputFloat(TName.FromString2("##", i.Name).ToString(), ref v, 0.1f, 100.0f, "%.6f", ImGuiInputTextFlags_.ImGuiInputTextFlags_None);
        //            ImGuiAPI.PopStyleVar(1);
        //            if (v != saved)
        //            {
        //                foreach (var j in this.TargetObjects)
        //                {
        //                    SetValue(this, j, callstack, i, target, v);
        //                }
        //            }
        //            ImGuiAPI.NextColumn();
        //        }
        //        else if (showType == typeof(double))
        //        {
        //            ImGuiAPI.AlignTextToFramePadding();
        //            ImGuiAPI.TreeNodeEx(i.Name, flags, i.Name);
        //            ImGuiAPI.NextColumn();
        //            ImGuiAPI.SetNextItemWidth(-1);
        //            var v = System.Convert.ToDouble(obj);
        //            var saved = v;
        //            ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FramePadding, ref EGui.UIProxy.StyleConfig.Instance.PGInputFramePadding);
        //            ImGuiAPI.InputFloat(TName.FromString2("##", i.Name).ToString(), ref (*(float*)&v), 0.1f, 100.0f, "%.6f", ImGuiInputTextFlags_.ImGuiInputTextFlags_None);
        //            ImGuiAPI.PopStyleVar(1);
        //            if (v != saved)
        //            {
        //                foreach (var j in this.TargetObjects)
        //                {
        //                    SetValue(this, j, callstack, i, target, v);
        //                }
        //            }
        //            ImGuiAPI.NextColumn();
        //        }
        //        else if (showType == typeof(string))
        //        {
        //            ImGuiAPI.AlignTextToFramePadding();
        //            ImGuiAPI.TreeNodeEx(i.Name, flags, i.Name);
        //            ImGuiAPI.NextColumn();
        //            ImGuiAPI.SetNextItemWidth(-1);
        //            var v = obj as string;
        //            var strPtr = System.Runtime.InteropServices.Marshal.StringToHGlobalAnsi(v);
        //            fixed (byte* pBuffer = &TextBuffer[0])
        //            {
        //                CoreSDK.SDK_StrCpy(pBuffer, strPtr.ToPointer(), (uint)TextBuffer.Length);
        //                ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FramePadding, ref EGui.UIProxy.StyleConfig.Instance.PGInputFramePadding);
        //                ImGuiAPI.InputText(TName.FromString2("##", i.Name).ToString(), pBuffer, (uint)TextBuffer.Length, ImGuiInputTextFlags_.ImGuiInputTextFlags_None, null, (void*)0);
        //                ImGuiAPI.PopStyleVar(1);
        //                if (CoreSDK.SDK_StrCmp(pBuffer, strPtr.ToPointer()) != 0)
        //                {
        //                    v = System.Runtime.InteropServices.Marshal.PtrToStringAnsi((IntPtr)pBuffer);
        //                    foreach (var j in this.TargetObjects)
        //                    {
        //                        SetValue(this, j, callstack, i, target, v);
        //                    }
        //                }
        //                System.Runtime.InteropServices.Marshal.FreeHGlobal(strPtr);
        //            }
        //            ImGuiAPI.NextColumn();
        //        }
        //        else if (showType.IsEnum)
        //        {
        //            ImGuiAPI.AlignTextToFramePadding();
        //            ImGuiAPI.TreeNodeEx(i.Name, flags, i.Name);
        //            ImGuiAPI.NextColumn();
        //            ImGuiAPI.SetNextItemWidth(-1);
        //            var attrs1 = i.PropertyType.GetCustomAttributes(typeof(System.FlagsAttribute), false);
        //            if (attrs1 != null && attrs1.Length > 0)
        //            {
        //                if (ImGuiAPI.TreeNode("Flags"))
        //                {
        //                    var members = showType.GetEnumNames();
        //                    var values = showType.GetEnumValues();
        //                    var sz = new Vector2(0, 0);
        //                    uint newFlags = 0;
        //                    var EnumFlags = System.Convert.ToUInt32(obj);
        //                    for (int j = 0; j < members.Length; j++)
        //                    {
        //                        var m = values.GetValue(j).ToString();
        //                        var e_v = System.Enum.Parse(i.PropertyType, m);
        //                        var v = System.Convert.ToUInt32(e_v);
        //                        var bSelected = (((EnumFlags & v) == 0) ? false : true);
        //                        ImGuiAPI.Checkbox(members[j], ref bSelected);
        //                        if (bSelected)
        //                        {
        //                            newFlags |= v;
        //                        }
        //                        else
        //                        {
        //                            newFlags &= ~v;
        //                        }
        //                    }
        //                    if (newFlags != EnumFlags)
        //                    {
        //                        foreach (var j in this.TargetObjects)
        //                        {
        //                            SetValue(this, j, callstack, i, target, System.Enum.ToObject(i.PropertyType, newFlags));
        //                        }
        //                    }
        //                    ImGuiAPI.TreePop();
        //                }
        //            }
        //            else
        //            {
        //                if (ImGuiAPI.BeginCombo(TName.FromString2("##", i.Name).ToString(), obj.ToString(), ImGuiComboFlags_.ImGuiComboFlags_None))
        //                {
        //                    int item_current_idx = -1;
        //                    var members = showType.GetEnumNames();
        //                    var values = showType.GetEnumValues();
        //                    var sz = new Vector2(0, 0);
        //                    for (int j = 0; j < members.Length; j++)
        //                    {
        //                        var bSelected = true;
        //                        if (ImGuiAPI.Selectable(members[j], ref bSelected, ImGuiSelectableFlags_.ImGuiSelectableFlags_None, ref sz))
        //                        {
        //                            item_current_idx = j;
        //                        }
        //                    }
        //                    if (item_current_idx >= 0)
        //                    {
        //                        var v = (int)values.GetValue(item_current_idx);
        //                        foreach (var j in this.TargetObjects)
        //                        {
        //                            SetValue(this, j, callstack, i, target, v);
        //                        }
        //                    }

        //                    ImGuiAPI.EndCombo();
        //                }
        //            }
        //            ImGuiAPI.NextColumn();
        //        }
        //        else if (obj is Array)
        //        {
        //            ImGuiAPI.AlignTextToFramePadding();
        //            ImGuiAPI.TreeNodeEx(i.Name, flags, i.Name);
        //            ImGuiAPI.SameLine(0, -1);
        //            var showChild = ImGuiAPI.TreeNode(i.Name, "");
        //            ImGuiAPI.NextColumn();
        //            ImGuiAPI.Text(i.ToString());
        //            ImGuiAPI.NextColumn();
        //            if (showChild)
        //            {
        //                var lst = obj as System.Array;
        //                OnArray(target, callstack, i, lst);
        //                ImGuiAPI.TreePop();
        //            }
        //        }
        //        else if (obj is System.Collections.IList)
        //        {
        //            ImGuiAPI.AlignTextToFramePadding();
        //            ImGuiAPI.TreeNodeEx(i.Name, flags, i.Name);
        //            if (this.IsReadOnly == false)
        //            {
        //                ImGuiAPI.SameLine(0, -1);
        //                var sz = new Vector2(0, 0);
        //                ImGuiAPI.PushID(i.Name);
        //                ImGuiAPI.SameLine(0, -1);
        //                ImGuiAPI.OpenPopupOnItemClick("AddItem", ImGuiPopupFlags_.ImGuiPopupFlags_None);
        //                //var pos = ImGuiAPI.GetItemRectMin();
        //                //var size = ImGuiAPI.GetItemRectSize();
        //                if (ImGuiAPI.ArrowButton("##OpenAddItemList", ImGuiDir.ImGuiDir_Down))
        //                {
        //                    ImGuiAPI.OpenPopup("AddItem", ImGuiPopupFlags_.ImGuiPopupFlags_None);
        //                }
        //                if (ImGuiAPI.BeginPopup("AddItem", ImGuiWindowFlags_.ImGuiWindowFlags_NoMove))
        //                {
        //                    var dict = obj as System.Collections.IList;
        //                    if (dict.GetType().GenericTypeArguments.Length == 1)
        //                    {
        //                        var listElementType = dict.GetType().GenericTypeArguments[0];
        //                        var typeSlt = new EGui.Controls.TypeSelector();
        //                        typeSlt.BaseType = Rtti.UTypeDescManager.Instance.GetTypeDescFromFullName(listElementType.FullName);
        //                        typeSlt.OnDraw(150, 6);
        //                        if (typeSlt.SelectedType != null)
        //                        {
        //                            foreach (var j in this.TargetObjects)
        //                            {
        //                                AddList(j, callstack, i, target, dict.Count, System.Activator.CreateInstance(listElementType));
        //                            }
        //                        }
        //                    }
        //                    ImGuiAPI.EndPopup();
        //                }
        //                ImGuiAPI.PopID();
        //            }
        //            ImGuiAPI.SameLine(0, -1);
        //            var showChild = ImGuiAPI.TreeNode(i.Name, "");
        //            ImGuiAPI.NextColumn();
        //            ImGuiAPI.Text(i.ToString());
        //            ImGuiAPI.NextColumn();
        //            if (showChild)
        //            {
        //                var dict = obj as System.Collections.IList;
        //                OnList(target, callstack, i, dict);
        //                ImGuiAPI.TreePop();
        //            }
        //        }
        //        else if (obj is System.Collections.IDictionary)
        //        {
        //            ImGuiAPI.AlignTextToFramePadding();
        //            ImGuiAPI.TreeNodeEx(i.Name, flags, i.Name);
        //            if (this.IsReadOnly == false)
        //            {
        //                ImGuiAPI.SameLine(0, -1);
        //                var sz = new Vector2(0, 0);
        //                ImGuiAPI.PushID(i.Name);
        //                if (ImGuiAPI.ArrowButton("##OpenAddItemDict", ImGuiDir.ImGuiDir_Down))
        //                {
        //                    ImGuiAPI.PopID();
        //                    ImGuiAPI.OpenPopup("AddDictElement", ImGuiPopupFlags_.ImGuiPopupFlags_None);
        //                }
        //                else
        //                {
        //                    ImGuiAPI.PopID();
        //                }
        //            }

        //            {
        //                Rtti.TtTypeDesc keyType = null, valueType = null;
        //                var dict = obj as System.Collections.IDictionary;
        //                if (dict.GetType().GenericTypeArguments.Length == 2)
        //                {
        //                    keyType = Rtti.TtTypeDescManager.Instance.GetTypeDescFromFullName(dict.GetType().GenericTypeArguments[0].FullName);
        //                    valueType = Rtti.TtTypeDescManager.Instance.GetTypeDescFromFullName(dict.GetType().GenericTypeArguments[1].FullName);
        //                }
        //                if (mKVCreator == null)
        //                {
        //                    mKVCreator = new KeyValueCreator();
        //                }
        //                if (mKVCreator.CtrlName != i.Name)
        //                {
        //                    mKVCreator.CtrlName = i.Name;
        //                    mKVCreator.KeyTypeSlt.BaseType = keyType;
        //                    mKVCreator.ValueTypeSlt.BaseType = valueType;
        //                }

        //                var size = new Vector2(300, 500);
        //                ImGuiAPI.SetNextWindowSize(ref size, ImGuiCond_.ImGuiCond_None);
        //                mKVCreator.CreateFinished = false;
        //                mKVCreator.OnDraw("AddDictElement");
        //                if (mKVCreator.CreateFinished)
        //                {
        //                    foreach (var j in this.TargetObjects)
        //                    {
        //                        SetDictionaryValue(j, callstack, i, target, mKVCreator.KeyData, mKVCreator.ValueData);
        //                    }
        //                }
        //            }

        //            ImGuiAPI.SameLine(0, -1);                    
        //            var showChild = ImGuiAPI.TreeNode(i.Name, "");
        //            ImGuiAPI.NextColumn();
        //            ImGuiAPI.Text(i.ToString());
        //            ImGuiAPI.NextColumn();
        //            if (showChild)
        //            {
        //                var dict = obj as System.Collections.IDictionary;
        //                OnDictionary(target, callstack, i, dict);
        //                ImGuiAPI.TreePop();
        //            }
        //        }
        //        else if ((editorOnDraw = PGTypeEditorManager.Instance.GetEditorType(showType)) != null)
        //        {
        //            ImGuiAPI.AlignTextToFramePadding();
        //            ImGuiAPI.TreeNodeEx(i.Name, flags, i.Name);
        //            ImGuiAPI.NextColumn();
        //            try
        //            {
        //                editorOnDraw.OnDraw(i, target, obj, this, callstack);
        //            }
        //            catch (Exception ex)
        //            {
        //                Console.WriteLine(ex.ToString());
        //            }
        //            ImGuiAPI.NextColumn();
        //        }
        //        else// if (showType.IsValueType == false)
        //        {
        //            attrs = i.PropertyType.GetCustomAttributes(typeof(PGCustomValueEditorAttribute), false);
        //            if (attrs != null && attrs.Length > 0)
        //            {
        //                editorOnDraw = attrs[0] as PGCustomValueEditorAttribute;
        //            }
        //            if (editorOnDraw != null)
        //            {
        //                if (editorOnDraw.IsFullRedraw)
        //                {
        //                    try
        //                    {
        //                        editorOnDraw.OnDraw(i, target, obj, this, callstack);
        //                    }
        //                    catch (Exception ex)
        //                    {
        //                        Console.WriteLine(ex.ToString());
        //                    }
        //                }
        //                else
        //                {
        //                    ImGuiAPI.AlignTextToFramePadding();
        //                    ImGuiAPI.TreeNodeEx(i.Name, flags, i.Name);
        //                    ImGuiAPI.NextColumn();
        //                    try
        //                    {
        //                        editorOnDraw.OnDraw(i, target, obj, this, callstack);
        //                    }
        //                    catch (Exception ex)
        //                    {
        //                        Console.WriteLine(ex.ToString());
        //                    }
        //                    ImGuiAPI.NextColumn();
        //                }
        //            }
        //            else
        //            {
        //                ImGuiAPI.AlignTextToFramePadding();
        //                ImGuiAPI.TreeNodeEx(i.Name, flags, i.Name);
        //                ImGuiAPI.SameLine(0, -1);
        //                var showChild = ImGuiAPI.TreeNode(i.Name, "");
        //                ImGuiAPI.NextColumn();
        //                if (showType.IsValueType == false)
        //                {
        //                    var sz = new Vector2(0, 0);
        //                    if (isReadOnly == false && ImGuiAPI.Button("Remove:", ref sz))
        //                    {
        //                        foreach (var j in this.TargetObjects)
        //                        {
        //                            SetValue(this, j, callstack, i, target, null);
        //                        }
        //                    }
        //                    ImGuiAPI.SameLine(0, -1);
        //                }
        //                ImGuiAPI.Text(i.ToString());
        //                ImGuiAPI.NextColumn();
        //                if (showChild)
        //                {
        //                    callstack.Add(new KeyValuePair<object, System.Reflection.PropertyInfo>(target, i));
        //                    OnDraw2(obj, callstack);

        //                    ImGuiAPI.TreePop();
        //                }
        //            }
        //        }


        //        var drawList = ImGuiAPI.GetWindowDrawList();
        //        var cursorPos = ImGuiAPI.GetCursorScreenPos();
        //        var columnWidth = ImGuiAPI.GetColumnWidth(ImGuiAPI.GetColumnIndex());
        //        var endPos = cursorPos + new Vector2(columnWidth, 0);
        //        drawList.AddLine(ref cursorPos, ref endPos, EGui.UIProxy.StyleConfig.Instance.SeparatorColor, 1);
        //        ImGuiAPI.NextColumn();
        //        cursorPos = ImGuiAPI.GetCursorScreenPos();
        //        columnWidth = ImGuiAPI.GetColumnWidth(ImGuiAPI.GetColumnIndex());
        //        endPos = cursorPos + new Vector2(columnWidth, 0);
        //        drawList.AddLine(ref cursorPos, ref endPos, EGui.UIProxy.StyleConfig.Instance.SeparatorColor, 1);
        //        ImGuiAPI.NextColumn();
        //    }
        //    callstack.RemoveAt(callstack.Count - 1);
        //}
        //KeyValueCreator mKVCreator = null;

        //private unsafe void OnList(object target, List<KeyValuePair<object, System.Reflection.PropertyInfo>> callstack, System.Reflection.PropertyInfo prop, System.Collections.IList lst)
        //{
        //    ImGuiTreeNodeFlags_ flags = ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_Leaf | ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_NoTreePushOnOpen | ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_Bullet;
        //    List<KeyValuePair<int, object>> changedList = new List<KeyValuePair<int, object>>();
        //    List<int> removeList = new List<int>();
        //    List<KeyValuePair<int, object>> addList = new List<KeyValuePair<int, object>>();
        //    var sz = new Vector2(0, 0);
        //    for (int i = 0; i < lst.Count; i++)
        //    {
        //        var name = i.ToString();
        //        var obj = lst[i];

        //        ImGuiAPI.AlignTextToFramePadding();                
        //        if (IsReadOnly == false)
        //        {
        //            ImGuiAPI.PushID(TName.FromString2("##ListDel_", i.ToString()).ToString());
        //            if (ImGuiAPI.Button("-", ref sz))
        //            {
        //                removeList.Add(i);
        //            }
        //            ImGuiAPI.PopID();

        //            ImGuiAPI.SameLine(0, -1);
        //            ImGuiAPI.PushID(TName.FromString2("##ListAdd_", i.ToString()).ToString());
        //            if (ImGuiAPI.Button("+", ref sz))
        //            {
        //                addList.Add(new KeyValuePair<int, object>(i, obj));
        //            }
        //            ImGuiAPI.PopID();
        //            ImGuiAPI.SameLine(0, -1);
        //        }                
        //        ImGuiAPI.TreeNodeEx(name, flags, name);
        //        ImGuiAPI.NextColumn();
        //        ImGuiAPI.SetNextItemWidth(-1);

        //        if(obj==null)
        //        {
        //            ImGuiAPI.Text("null");
        //            ImGuiAPI.NextColumn();
        //        }
        //        else
        //        {
        //            var vtype = obj.GetType();
        //            if (vtype == typeof(bool))
        //            {
        //                var v = System.Convert.ToBoolean(obj);
        //                var saved = v;
        //                ImGuiAPI.Checkbox(TName.FromString2("##Value", name).ToString(), ref v);
        //                if (v != saved)
        //                {
        //                    changedList.Add(new KeyValuePair<int, object>(i, v));
        //                }
        //                ImGuiAPI.NextColumn();
        //            }
        //            else if (vtype == typeof(int) || vtype == typeof(uint) || 
        //                vtype == typeof(sbyte) || vtype == typeof(byte) || 
        //                vtype == typeof(short) || vtype == typeof(ushort) ||
        //                vtype == typeof(long) || vtype == typeof(ulong))
        //            {
        //                var v = System.Convert.ToInt32(obj);
        //                var saved = v;
        //                ImGuiAPI.InputInt(TName.FromString2("##Value", name).ToString(), ref v, 1, 100, ImGuiInputTextFlags_.ImGuiInputTextFlags_None);
        //                if (v != saved)
        //                {
        //                    changedList.Add(new KeyValuePair<int, object>(i, EngineNS.Support.TConvert.ToObject(vtype, v.ToString())));
        //                }
        //                ImGuiAPI.NextColumn();
        //            }
        //            else if (vtype == typeof(float))
        //            {
        //                var v = System.Convert.ToSingle(obj);
        //                var saved = v;
        //                ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FramePadding, ref EGui.UIProxy.StyleConfig.Instance.PGInputFramePadding);
        //                ImGuiAPI.InputFloat(TName.FromString2("##Value", name).ToString(), ref v, 0.1f, 100.0f, "%.6f", ImGuiInputTextFlags_.ImGuiInputTextFlags_None);
        //                ImGuiAPI.PopStyleVar(1);
        //                if (v != saved)
        //                {
        //                    changedList.Add(new KeyValuePair<int, object>(i, v));
        //                }
        //                ImGuiAPI.NextColumn();
        //            }
        //            else if (vtype == typeof(double))
        //            {
        //                var v = System.Convert.ToDouble(obj);
        //                var saved = v;
        //                ImGuiAPI.InputDouble(TName.FromString2("##Value", name).ToString(), ref v, 0.1f, 100.0f, "%.6f", ImGuiInputTextFlags_.ImGuiInputTextFlags_None);
        //                if (v != saved)
        //                {
        //                    changedList.Add(new KeyValuePair<int, object>(i, v));
        //                }
        //                ImGuiAPI.NextColumn();
        //            }
        //            else if (vtype == typeof(string))
        //            {
        //                var v = obj as string;
        //                var strPtr = System.Runtime.InteropServices.Marshal.StringToHGlobalAnsi(v);
        //                fixed (byte* pBuffer = &TextBuffer[0])
        //                {
        //                    CoreSDK.SDK_StrCpy(pBuffer, strPtr.ToPointer(), (uint)TextBuffer.Length);
        //                    ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FramePadding, ref EGui.UIProxy.StyleConfig.Instance.PGInputFramePadding);
        //                    ImGuiAPI.InputText(TName.FromString2("##Value", name).ToString(), pBuffer, (uint)TextBuffer.Length, ImGuiInputTextFlags_.ImGuiInputTextFlags_None, null, (void*)0);
        //                    ImGuiAPI.PopStyleVar(1);
        //                    if (CoreSDK.SDK_StrCmp(pBuffer, strPtr.ToPointer()) != 0)
        //                    {
        //                        v = System.Runtime.InteropServices.Marshal.PtrToStringAnsi((IntPtr)pBuffer);
        //                        changedList.Add(new KeyValuePair<int, object>(i, v));
        //                    }
        //                    System.Runtime.InteropServices.Marshal.FreeHGlobal(strPtr);
        //                }
        //                ImGuiAPI.NextColumn();
        //            }
        //            else if (vtype.IsEnum)
        //            {
        //                var attrs1 = prop.PropertyType.GetCustomAttributes(typeof(System.FlagsAttribute), false);
        //                if (attrs1 != null && attrs1.Length > 0)
        //                {
        //                    if (ImGuiAPI.TreeNode("Flags"))
        //                    {
        //                        var members = vtype.GetEnumNames();
        //                        var values = vtype.GetEnumValues();
        //                        sz = new Vector2(0, 0);
        //                        uint newFlags = 0;
        //                        var EnumFlags = System.Convert.ToUInt32(obj);
        //                        for (int j = 0; j < members.Length; j++)
        //                        {
        //                            var m = values.GetValue(j).ToString();
        //                            var e_v = System.Enum.Parse(prop.PropertyType, m);
        //                            var v = System.Convert.ToUInt32(e_v);
        //                            var bSelected = ((EnumFlags & v) == 0) ? false : true;
        //                            ImGuiAPI.Checkbox(members[j], ref bSelected);
        //                            if (bSelected)
        //                            {
        //                                newFlags |= v;
        //                            }
        //                            else
        //                            {
        //                                newFlags &= ~v;
        //                            }
        //                        }
        //                        if (newFlags != EnumFlags)
        //                        {
        //                            changedList.Add(new KeyValuePair<int, object>(i, newFlags));
        //                        }
        //                        ImGuiAPI.TreePop();
        //                    }
        //                }
        //                else
        //                {
        //                    if (ImGuiAPI.BeginCombo(TName.FromString2("##Enum", name).ToString(), obj.ToString(), ImGuiComboFlags_.ImGuiComboFlags_None))
        //                    {
        //                        int item_current_idx = -1;
        //                        var members = vtype.GetEnumNames();
        //                        var values = vtype.GetEnumValues();
        //                        sz = new Vector2(0, 0);
        //                        for (int j = 0; j < members.Length; j++)
        //                        {
        //                            var bSelected = true;
        //                            if (ImGuiAPI.Selectable(members[j], ref bSelected, ImGuiSelectableFlags_.ImGuiSelectableFlags_None, ref sz))
        //                            {
        //                                item_current_idx = j;
        //                            }
        //                        }
        //                        if (item_current_idx >= 0)
        //                        {
        //                            var v = (int)values.GetValue(item_current_idx);
        //                            changedList.Add(new KeyValuePair<int, object>(i, v));
        //                        }

        //                        ImGuiAPI.EndCombo();
        //                    }
        //                }
        //                ImGuiAPI.NextColumn();
        //            }
        //            else
        //            {
        //                if (ImGuiAPI.TreeNode($"{prop.Name}_{name}", obj.ToString()))
        //                {
        //                    ImGuiAPI.NextColumn();
        //                    var keyPG = new PropertyGrid();
        //                    keyPG.IsReadOnly = this.IsReadOnly;
        //                    keyPG.SingleTarget = obj;
        //                    keyPG.OnDraw(false, false, true);
        //                    ImGuiAPI.TreePop();
        //                }
        //                else
        //                {
        //                    ImGuiAPI.NextColumn();
        //                }
        //            }
        //        }
        //    }

        //    foreach (var i in changedList)
        //    {
        //        foreach (var j in this.TargetObjects)
        //        {
        //            SetListValue(j, callstack, prop, target, i.Key, i.Value);
        //        }
        //    }
        //    foreach (var i in removeList)
        //    {
        //        foreach (var j in this.TargetObjects)
        //        {
        //            RemoveList(j, callstack, prop, target, i);
        //        }
        //    }
        //    foreach (var i in addList)
        //    {
        //        foreach (var j in this.TargetObjects)
        //        {
        //            AddList(j, callstack, prop, target, i.Key, i.Value);
        //        }
        //    }
        //}
        //private unsafe void OnDictionary(object target, List<KeyValuePair<object, System.Reflection.PropertyInfo>> callstack, System.Reflection.PropertyInfo prop, System.Collections.IDictionary dict)
        //{
        //    ImGuiTreeNodeFlags_ flags = ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_Leaf | ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_NoTreePushOnOpen | ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_Bullet;
        //    List<KeyValuePair<object, object>> changedList = new List<KeyValuePair<object, object>>();
        //    List<object> removeList = new List<object>();
        //    var sz = new Vector2(0, 0);
        //    var iter = dict.GetEnumerator();
        //    while (iter.MoveNext())
        //    {
        //        var name = iter.Key.ToString();
        //        ImGuiAPI.AlignTextToFramePadding();
        //        if (IsReadOnly == false)
        //        {
        //            ImGuiAPI.PushID(TName.FromString2("##ListDel_", name).ToString());
        //            if (ImGuiAPI.Button("-", ref sz))
        //            {
        //                removeList.Add(iter.Key);
        //            }
        //            ImGuiAPI.PopID();
        //            ImGuiAPI.SameLine(0, -1);
        //        }
        //        ImGuiAPI.TreeNodeEx(name, flags, name);
        //        ImGuiAPI.NextColumn();
        //        ImGuiAPI.SetNextItemWidth(-1);
        //        var vtype = iter.Value.GetType();
        //        var obj = iter.Value;
        //        if (vtype == typeof(bool))
        //        {
        //            var v = (System.Convert.ToBoolean(obj));
        //            var saved = v;
        //            ImGuiAPI.Checkbox(TName.FromString2("##Value", name).ToString(), ref v);
        //            if (v != saved)
        //            {
        //                changedList.Add(new KeyValuePair<object, object>(iter.Key, v));
        //            }
        //            ImGuiAPI.NextColumn();
        //        }
        //        else if (vtype == typeof(int) || vtype == typeof(uint) ||
        //                vtype == typeof(sbyte) || vtype == typeof(byte) ||
        //                vtype == typeof(short) || vtype == typeof(ushort) ||
        //                vtype == typeof(long) || vtype == typeof(ulong))
        //        {
        //            var v = System.Convert.ToInt32(obj);
        //            var saved = v;
        //            ImGuiAPI.InputInt(TName.FromString2("##Value", name).ToString(), ref v, 1, 100, ImGuiInputTextFlags_.ImGuiInputTextFlags_None);
        //            if (v != saved)
        //            {
        //                changedList.Add(new KeyValuePair<object, object>(iter.Key, EngineNS.Support.TConvert.ToObject(vtype, v.ToString())));
        //            }
        //            ImGuiAPI.NextColumn();
        //        }
        //        else if (vtype == typeof(float))
        //        {
        //            var v = System.Convert.ToSingle(obj);
        //            var saved = v;
        //            ImGuiAPI.InputFloat(TName.FromString2("##Value", name).ToString(), ref v, 0.1f, 100.0f, "%.6f", ImGuiInputTextFlags_.ImGuiInputTextFlags_None);
        //            if (v != saved)
        //            {
        //                changedList.Add(new KeyValuePair<object, object>(iter.Key, v));
        //            }
        //            ImGuiAPI.NextColumn();
        //        }
        //        else if (vtype == typeof(double))
        //        {
        //            var v = System.Convert.ToDouble(obj);
        //            var saved = v;
        //            ImGuiAPI.InputDouble(TName.FromString2("##Value", name).ToString(), ref v, 0.1f, 100.0f, "%.6f", ImGuiInputTextFlags_.ImGuiInputTextFlags_None);
        //            if (v != saved)
        //            {
        //                changedList.Add(new KeyValuePair<object, object>(iter.Key, v));
        //            }
        //            ImGuiAPI.NextColumn();
        //        }
        //        else if (vtype == typeof(string))
        //        {
        //            var v = obj as string;
        //            var strPtr = System.Runtime.InteropServices.Marshal.StringToHGlobalAnsi(v);
        //            if (CoreSDK.SDK_StrLen(strPtr.ToPointer()) >= (uint)TextBuffer.Length)
        //            {
        //                TextBuffer = new byte[(int)CoreSDK.SDK_StrLen(strPtr.ToPointer()) + 512];
        //            }
        //            fixed (byte* pBuffer = &TextBuffer[0])
        //            {
        //                CoreSDK.SDK_StrCpy(pBuffer, strPtr.ToPointer(), (uint)TextBuffer.Length);
        //                ImGuiAPI.PushStyleVar(ImGuiStyleVar_.ImGuiStyleVar_FramePadding, ref EGui.UIProxy.StyleConfig.Instance.PGInputFramePadding);
        //                ImGuiAPI.InputText(TName.FromString2("##Value", name).ToString(), pBuffer, (uint)TextBuffer.Length, ImGuiInputTextFlags_.ImGuiInputTextFlags_None, null, (void*)0);
        //                ImGuiAPI.PopStyleVar(1);
        //                if (CoreSDK.SDK_StrCmp(pBuffer, strPtr.ToPointer()) != 0)
        //                {
        //                    v = System.Runtime.InteropServices.Marshal.PtrToStringAnsi((IntPtr)pBuffer);
        //                    changedList.Add(new KeyValuePair<object, object>(iter.Key, v));
        //                }
        //                System.Runtime.InteropServices.Marshal.FreeHGlobal(strPtr);
        //            }
        //            ImGuiAPI.NextColumn();
        //        }
        //        else if (vtype.IsEnum)
        //        {
        //            var attrs1 = prop.PropertyType.GetCustomAttributes(typeof(System.FlagsAttribute), false);
        //            if (attrs1 != null && attrs1.Length > 0)
        //            {
        //                if (ImGuiAPI.TreeNode("Flags"))
        //                {
        //                    var members = vtype.GetEnumNames();
        //                    var values = vtype.GetEnumValues();
        //                    sz = new Vector2(0, 0);
        //                    uint newFlags = 0;
        //                    var EnumFlags = System.Convert.ToUInt32(obj);
        //                    for (int j = 0; j < members.Length; j++)
        //                    {
        //                        var m = values.GetValue(j).ToString();
        //                        var e_v = System.Enum.Parse(prop.PropertyType, m);
        //                        var v = System.Convert.ToUInt32(e_v);
        //                        var bSelected = (((EnumFlags & v) == 0) ? false : true);
        //                        ImGuiAPI.Checkbox(members[j], ref bSelected);
        //                        if (bSelected)
        //                        {
        //                            newFlags |= v;
        //                        }
        //                        else
        //                        {
        //                            newFlags &= ~v;
        //                        }
        //                    }
        //                    if (newFlags != EnumFlags)
        //                    {
        //                        changedList.Add(new KeyValuePair<object, object>(iter.Key, newFlags));
        //                    }
        //                    ImGuiAPI.TreePop();
        //                }
        //            }
        //            else
        //            {
        //                if (ImGuiAPI.BeginCombo(TName.FromString2("##Enum_", name).ToString(), obj.ToString(), ImGuiComboFlags_.ImGuiComboFlags_None))
        //                {
        //                    int item_current_idx = -1;
        //                    var members = vtype.GetEnumNames();
        //                    var values = vtype.GetEnumValues();
        //                    sz = new Vector2(0, 0);
        //                    for (int j = 0; j < members.Length; j++)
        //                    {
        //                        var bSelected = true;
        //                        if (ImGuiAPI.Selectable(members[j], ref bSelected, ImGuiSelectableFlags_.ImGuiSelectableFlags_None, ref sz))
        //                        {
        //                            item_current_idx = j;
        //                        }
        //                    }
        //                    if (item_current_idx >= 0)
        //                    {
        //                        var v = (int)values.GetValue(item_current_idx);
        //                        changedList.Add(new KeyValuePair<object, object>(iter.Key, v));
        //                    }

        //                    ImGuiAPI.EndCombo();
        //                }
        //            }
        //            ImGuiAPI.NextColumn();
        //        }
        //        else
        //        {
        //            if (ImGuiAPI.TreeNode($"{prop.Name}_{name}", obj.ToString()))
        //            {
        //                ImGuiAPI.NextColumn();
        //                var keyPG = new PropertyGrid();
        //                keyPG.SingleTarget = obj;
        //                keyPG.OnDraw(false, false, true);
        //                ImGuiAPI.TreePop();
        //            }
        //            else
        //            {
        //                ImGuiAPI.NextColumn();
        //            }
        //        }
        //    }

        //    foreach(var i in changedList)
        //    {
        //        foreach (var j in this.TargetObjects)
        //        {
        //            SetDictionaryValue(j, callstack, prop, target, i.Key, i.Value);
        //        }
        //    }
        //    foreach (var i in removeList)
        //    {
        //        foreach (var j in this.TargetObjects)
        //        {
        //            RemoveDictionary(j, callstack, prop, target, i);
        //        }
        //    }
        //}
        //private static void RemoveList(object root, List<KeyValuePair<object, System.Reflection.PropertyInfo>> callstack, System.Reflection.PropertyInfo prop, object owner, int index)
        //{
        //    List<object> ownerChain = new List<object>();
        //    ownerChain.Add(null);
        //    ownerChain.Add(root);
        //    for (int i = 1; i < callstack.Count; i++)
        //    {
        //        root = callstack[i].Value.GetValue(root);
        //        if (root == null)
        //            return;
        //        ownerChain.Add(root);
        //    }
        //    var dict = prop.GetValue(owner, null) as System.Collections.IList;
        //    dict.RemoveAt(index);
        //}
        //private static void AddList(object root, List<KeyValuePair<object, System.Reflection.PropertyInfo>> callstack, System.Reflection.PropertyInfo prop, object owner, int index, object value)
        //{
        //    List<object> ownerChain = new List<object>();
        //    ownerChain.Add(null);
        //    ownerChain.Add(root);
        //    for (int i = 1; i < callstack.Count; i++)
        //    {
        //        root = callstack[i].Value.GetValue(root);
        //        if (root == null)
        //            return;
        //        ownerChain.Add(root);
        //    }
        //    var dict = prop.GetValue(owner, null) as System.Collections.IList;
        //    dict.Insert(index, value);
        //}
        //private static void SetListValue(object root, List<KeyValuePair<object, System.Reflection.PropertyInfo>> callstack, System.Reflection.PropertyInfo prop, object owner, int index, object value)
        //{
        //    List<object> ownerChain = new List<object>();
        //    ownerChain.Add(null);
        //    ownerChain.Add(root);
        //    for (int i = 1; i < callstack.Count; i++)
        //    {
        //        root = callstack[i].Value.GetValue(root);
        //        if (root == null)
        //            return;
        //        ownerChain.Add(root);
        //    }
        //    var dict = prop.GetValue(owner, null) as System.Collections.IList;
        //    dict[index] = value;
        //}
        //public static void RemoveDictionary(object root, List<KeyValuePair<object, System.Reflection.PropertyInfo>> callstack, System.Reflection.PropertyInfo prop, object owner, object key)
        //{
        //    List<object> ownerChain = new List<object>();
        //    ownerChain.Add(null);
        //    ownerChain.Add(root);
        //    for (int i = 1; i < callstack.Count; i++)
        //    {
        //        root = callstack[i].Value.GetValue(root);
        //        if (root == null)
        //            return;
        //        ownerChain.Add(root);
        //    }
        //    var dict = prop.GetValue(owner, null) as System.Collections.IDictionary;
        //    dict.Remove(key);
        //}
        //public static void SetDictionaryValue(object root, List<KeyValuePair<object, System.Reflection.PropertyInfo>> callstack, System.Reflection.PropertyInfo prop, object owner, object key, object value)
        //{
        //    List<object> ownerChain = new List<object>();
        //    ownerChain.Add(null);
        //    ownerChain.Add(root);
        //    for (int i = 1; i < callstack.Count; i++)
        //    {
        //        root = callstack[i].Value.GetValue(root);
        //        if (root == null)
        //            return;
        //        ownerChain.Add(root);
        //    }
        //    var dict = prop.GetValue(owner, null) as System.Collections.IDictionary;
        //    try
        //    {
        //        dict[key] = value;
        //    }
        //    catch
        //    {

        //    }
        //}
        public static void SetValue(TtPropertyGrid pg, object root, List<KeyValuePair<object, System.Reflection.PropertyInfo>> callstack, System.Reflection.PropertyInfo prop, object owner, object value)
        {
            if (pg.IsReadOnly)
                return;

            TtPGCustomValueEditorAttribute editorOnDraw = null;
            var attrs = prop.GetCustomAttributes(typeof(TtPGCustomValueEditorAttribute), true);
            if (attrs != null && attrs.Length > 0)
            {
                editorOnDraw = attrs[0] as TtPGCustomValueEditorAttribute;
                if (editorOnDraw.HideInPG)
                    return;
            }
            bool isReadOnly = (editorOnDraw != null && editorOnDraw.ReadOnly);
            if (isReadOnly)
                return;

            List<object> ownerChain = new List<object>();
            ownerChain.Add(null);
            ownerChain.Add(root);
            for (int i=1; i<callstack.Count; i++)
            {
                root = callstack[i].Value.GetValue(root);
                if (root == null)
                    return;
                ownerChain.Add(root);
            }
            if (prop.CanWrite && prop.SetMethod.IsPublic)
            {   
                prop.SetValue(owner, value);
            }
            int curStack = callstack.Count - 1;
            while (owner.GetType().IsValueType && curStack>=0)
            {
                value = owner;
                prop = callstack[curStack].Value;
                if (prop == null)
                    break;
                owner = ownerChain[curStack];
                if (prop.CanWrite)
                {
                    prop.SetValue(owner, value);
                }
                curStack--;
            }
        }
    }
}
