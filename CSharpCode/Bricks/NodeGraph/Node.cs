using EngineNS.EGui.Controls;
using EngineNS.EGui.Controls.PropertyGrid;
using Mono.CompilerServices.SymbolWriter;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;

namespace EngineNS.Bricks.NodeGraph
{
    public class GraphException : Exception, EGui.Controls.PropertyGrid.IPropertyCustomization
    {
        public TtNodeBase ErrorNode;
        public NodePin ErrorPin;
        public string ErrorPinName
        {
            get
            {
                if (ErrorPin != null)
                    return ErrorPin.Name;
                return "";
            }
        }
        public string ErrorInfo { get; set; }
        public GraphException(TtNodeBase node, NodePin pin, string info,
            [System.Runtime.CompilerServices.CallerMemberName] string memberName = "",
            [System.Runtime.CompilerServices.CallerFilePath] string sourceFilePath = "",
            [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = 0)
        {
            ErrorNode = node;
            ErrorPin = pin;
            ErrorInfo = $"{sourceFilePath}:{sourceLineNumber}->{memberName}->{info}";
        }

        [Browsable(false)]
        public bool IsPropertyVisibleDirty { get; set; } = false;
        public void GetProperties(ref CustomPropertyDescriptorCollection collection, bool parentIsValueType)
        {
            if(ErrorPin != null)
            {
                var pinNameProDesc = EGui.Controls.PropertyGrid.PropertyCollection.PropertyDescPool.QueryObjectSync();
                pinNameProDesc.Name = "ErrorPinName";
                pinNameProDesc.PropertyType = Rtti.TtTypeDesc.TypeOf(typeof(string));
                pinNameProDesc.IsReadonly = true;
                collection.Add(pinNameProDesc);
            }

            var infoProDesc = EGui.Controls.PropertyGrid.PropertyCollection.PropertyDescPool.QueryObjectSync();
            infoProDesc.Name = "ErrorInfo";
            infoProDesc.PropertyType = Rtti.TtTypeDesc.TypeOf(typeof(string));
            infoProDesc.IsReadonly = true;
            collection.Add(infoProDesc);
        }

        public object GetPropertyValue(string propertyName)
        {
            switch(propertyName)
            {
                case "ErrorPinName":
                    return ErrorPinName;
                case "ErrorInfo":
                    return ErrorInfo;
            }
            return null;
        }

        public void SetPropertyValue(string propertyName, object value)
        {
        }
    }

    public class LinkDesc
    {
        public EGui.TtUVAnim Icon { get; set; } = new EGui.TtUVAnim();
        public EGui.TtUVAnim DisconnectIcon { get; set; } = new EGui.TtUVAnim();
        public uint LineColor { get; set; } = EGui.UIProxy.StyleConfig.Rgb(0x4EA1F3);
        public float LineThinkness { get; set; } = 2.5f;
        public float ExtPadding { get; set; } = 10;
        
        public List<string> CanLinks { get; } = new List<string>();

        public void SetColor(uint color, bool withIcon = true)
        {
            LineColor = color;
            Icon.Color = color;
            DisconnectIcon.Color = color;
        }
        static public uint GetHighlight(uint color)
        {
            //var a = (color & 0xFF000000) >> 24;
            var g = (color & 0x00FF0000) >> 16;
            var b = (color & 0x0000FF00) >> 8;
            var r = (color & 0x000000FF);
            var delta = 1 + (255 - Math.Max(Math.Max(g, b), r)) / 255.0f;
            return ((uint)(0xFF) << 24) |
                   ((uint)(g * delta) << 16) |
                   ((uint)(b * delta) << 8) |
                   ((uint)(r * delta));
        }
        static public uint GetLowLight(uint color)
        {
            uint delta = 3;
            return ((((color & 0xFF000000) >> 24) / delta) << 24) |
                   ((((color & 0x00FF0000) >> 16) / delta) << 16) |
                   ((((color & 0x0000FF00) >> 8) / delta) << 8) |
                     ((color & 0x000000FF) / delta);
        }
    }
    public class NodePin
    {
        public string Name { get; set; }
        public Guid NodeId 
        { 
            get
            {
                return HostNode.NodeId;
            }
        }
        public TtNodeBase HostNode { get; set; }
        public LinkDesc LinkDesc { get; set; }
        
        public Vector2 Position { get; set; }
        public Vector2 Size { get; set; }
        public bool MultiLinks { get; set; } = false;
        public object Tag { get; set; }

        public Vector2 HotPosition;
        public Vector2 HotSize;
        public Vector2 NamePosition;
        public Vector2 EditValuePosition;

        public string GroupName;
        public bool ShowIcon = true;
        public bool ShowName = true;
        public bool Visible = true;

        public bool IsHit(float x, float y)
        {
            if (x<Position.X || y<Position.Y || x >= Position.X + Size.X || y >= Position.Y + Size.Y)
            {
                return false;
            }
            return true;
        }
        public bool HasLinker()
        {
            if (HostNode == null || HostNode.ParentGraph == null)
                return false;
            //return true;
            return HostNode.ParentGraph.PinHasLinker(this);
        }
        public virtual void CopyTo(NodePin pin)
        {
            CopyTo(this, pin);
        }
        public static void CopyTo(NodePin src, NodePin tag)
        {
            tag.Name = src.Name;
            tag.LinkDesc = src.LinkDesc;
            tag.Position = src.Position;
            tag.Size = src.Size;
            tag.MultiLinks = src.MultiLinks;
            tag.Tag = src.Tag;
            tag.GroupName = src.GroupName;
            tag.ShowIcon = src.ShowIcon;
            tag.ShowName = src.ShowName;
        }
    }
    public class PinIn : NodePin
    {
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public UEditableValue EditValue { get; set; } = null;

        public override void CopyTo(NodePin pin)
        {
            var pinIn = pin as PinIn;
            if (pinIn == null)
                return;

            base.CopyTo(pinIn);
            pinIn.EditValue = EditValue;
        }
    }
    public class PinOut : NodePin
    {
        public PinIn RefInput = null;
    }

    public interface IBeforeExecNode
    {
        public PinIn BeforeExec { get; set; }
        public void LightDebuggerLine();
        public void UnLightDebuggerLine();
    }
    public interface IAfterExecNode
    {
        public PinOut AfterExec { get; set; }
    }

    public enum EBreakerState
    {
        Hidden,
        Enable,
        Disable,
    }
    public interface IBreakableNode
    {
        [Browsable(false)]
        public string BreakerName { get; }
        [Browsable(false)]
        public EBreakerState BreakerState { get; set; }
        public void AddMenuItems(TtMenuItem parentItem);
    }

    public interface INodeWithContextMenu
    {
        public TtMenuItem ContextMenu { get; set; }
    }
    [Rtti.Meta("",NameAlias = new string[] { "EngineNS.Bricks.NodeGraph.UNodeBase@EngineCore", "EngineNS.Bricks.NodeGraph.UNodeBase" })]
    [EGui.Controls.PropertyGrid.TtCategoryFilters(ExcludeFilters = new string[] { "Misc" })]
    public class TtNodeBase : IO.BaseSerializer
    {
        public bool LayoutDirty = true;

        public bool HasError = false;
        public GraphException CodeExcept;
        public void ResetErrors()
        {
            HasError = false;
            CodeExcept = null;
        }

        public Action<TtNodeBase, object, object, bool> OnPreReadAction;
        public override void OnPreRead(object tagObject, object hostObject, bool fromXml)
        {
            var graph = hostObject as TtNodeGraph;
            if (graph != null)
                ParentGraph = graph;
            OnPreReadAction?.Invoke(this, tagObject, hostObject, fromXml);
        }
        string mName = "NoName";
        [Rtti.Meta("")]
        [System.ComponentModel.Category("Option")]
        public virtual string Name 
        {
            get => mName;
            set
            {
                if (mName == "NoName")
                    Label = value;
                mName = value;
                LayoutDirty = true;
            }
        }
        [Rtti.Meta("")]
        public virtual string Label { get; set; } = "NoName";
        [Rtti.Meta("")]
        public Guid NodeId { get; set; }
        [System.ComponentModel.Category("Option")]
        public string NodeType
        {
            get
            {
                return this.GetType().Name;
            }
        }
        public bool Selected { get; set; }
        internal Vector2 mPosition;
        [Rtti.Meta("")]
        [System.ComponentModel.Browsable(false)]
        public Vector2 Position 
        { 
            get => mPosition;
            set
            {
                mPosition = value;
                OnPositionChanged();
            }
        }
        [System.ComponentModel.Browsable(false)]
        public Vector2 Size { get; set; }
        public Vector2 PrevPos;
        [System.ComponentModel.Browsable(false)]
        public Vector2 PrevSize { get; set; }
        [System.ComponentModel.Browsable(false)]
        public EGui.TtUVAnim Icon { get; set; } = new EGui.TtUVAnim();
        [System.ComponentModel.Browsable(false)]
        public float TitleHeight { get; set; }
        [System.ComponentModel.Browsable(false)]
        public TtNodeGraph ParentGraph { get; set; }
        [System.ComponentModel.Browsable(false)]
        public uint BackColor { get; set; }
        [System.ComponentModel.Browsable(false)]
        public uint TitleColor { get; set; }
        [System.ComponentModel.Browsable(false)]
        public List<PinIn> Inputs { get; } = new List<PinIn>();
        [System.ComponentModel.Browsable(false)]
        public List<PinOut> Outputs { get; } = new List<PinOut>();

        public object UserData;
        public class UInputEditableValueInfo : IO.BaseSerializer
        {
            [Rtti.Meta("")]
            public string PinName { get; set; }
            [Rtti.Meta("")]
            public object Value 
            { 
                get; 
                set; 
            }
        }

        [Rtti.Meta("",Order = 1), Browsable(false)]
        public List<UInputEditableValueInfo> InputEditableValues
        {
            get
            {
                var result = new List<UInputEditableValueInfo>();
                foreach(var i in Inputs)
                {
                    if (i.EditValue != null)
                    {
                        var t = new UInputEditableValueInfo();
                        t.PinName = i.Name;
                        t.Value = i.EditValue.Value;
                        result.Add(t);
                    }
                }
                return result;
            }
            set
            {
                foreach (var i in value)
                {
                    var pin = this.FindPinIn(i.PinName);
                    if (pin != null)
                    {
                        if (pin.EditValue != null)
                        {
                            pin.EditValue.Value = i.Value;
                        }
                    }
                }
            }
        }

        public TtNodeBase()
        {
            Icon.Size = new Vector2(25, 25);
            Selected = false;
            ParentGraph = null;
            TitleHeight = 0;
            BackColor = 0xFF808080;
            TitleColor = UNodeGraphStyles.DefaultStyles?.DefaultTitleColor ?? EGui.UIProxy.StyleConfig.Rgb(0x2B5B84);
            Position.SetValue(0, 0);
            Size.SetValue(0, 0);
            PrevSize.SetValue(0, 0);
            NodeId = Guid.NewGuid();
        }
        #region Pos&Hit
        protected void SetIfBigger(ref float OldValue, float NewValue)
        {
            if (NewValue > OldValue)
            {
                OldValue = NewValue;
            }
        }
        public static EngineNS.Vector2 CalcTextSize(string text, bool withDPIScale = false)
        {
            unsafe
            {
                if(ImGuiAPI.GetCurrentContext()==IntPtr.Zero.ToPointer())
                {
                    return Vector2.One;
                }
                if (ImGuiAPI.GetFont().IsValidPointer == false)
                {
                    EngineNS.Vector2 tmp;
                    tmp.X = text.Length * 18;
                    tmp.Y = 18;
                    return tmp;
                }

                var textSize = ImGuiAPI.CalcTextSize(text, false, -1.0f);
                if(!withDPIScale)
                {
                    var dpiScale = ImGuiAPI.GetWindowDpiScale();
                    textSize /= dpiScale;
                }
                return textSize;
            }            
        }
        public virtual void OnPositionChanged()
        {
            LayoutDirty = true;
        }
        public virtual void UpdateLayout()
        {
            var styles = UNodeGraphStyles.DefaultStyles;
            float fNodeW = 0;
            float fNodeH = 0;
            float lineWidth = 0;
            float lineHeight = 0;
            lineWidth += styles.IconOffset.X;
            lineWidth += Icon.Size.X;
            var nameSize = CalcTextSize(Name);
            if(Name != Label && !string.IsNullOrEmpty(Label))
            {
                var tempSize = CalcTextSize(Label);
                nameSize.Y += tempSize.Y + styles.TitleTextOffset;
                nameSize.X = System.Math.Max(tempSize.X, nameSize.X);
            }
            lineWidth += nameSize.X;
            lineHeight = nameSize.Y + styles.TitlePadding.Y * 2;
            SetIfBigger(ref fNodeW, lineWidth);
            SetIfBigger(ref lineHeight, styles.IconOffset.Y * 2 + Icon.Size.Y);
            TitleHeight = lineHeight;
            fNodeH += TitleHeight;
            fNodeH += styles.TitlePadding.Y;
            PrevPos.Y = Position.Y + fNodeH;
            // Collect visible pins for layout (hidden pins skip layout entirely)
            var visibleInputs = new List<PinIn>();
            foreach (var pin in Inputs)
            {
                if (pin.Visible)
                    visibleInputs.Add(pin);
            }
            var visibleOutputs = new List<PinOut>();
            foreach (var pin in Outputs)
            {
                if (pin.Visible)
                    visibleOutputs.Add(pin);
            }

            float maxInputSizeX = 0;
            var lines = Math.Max(visibleInputs.Count, visibleOutputs.Count);
            for (int i = 0; i < lines; i++)
            {
                lineWidth = 0;
                lineHeight = 0;
                float extPadding = 0;
                if (i < visibleInputs.Count)
                {
                    var curInput = visibleInputs[i];
                    var inIcon = styles.PinInStyle.Image;
                    if (curInput.LinkDesc != null)
                    {
                        if (curInput.LinkDesc.Icon != null)
                        {
                            inIcon = curInput.LinkDesc.Icon;
                        }
                    }

                    var offset = styles.PinInStyle.Offset + styles.PinPadding;
                    lineWidth += offset;
                    curInput.Position = Position + new Vector2(offset, fNodeH);
                    curInput.Size = inIcon.Size;

                    nameSize = CalcTextSize(curInput.Name);
                    var inputSize = curInput.Size;
                    SetIfBigger(ref inputSize.Y, nameSize.Y);
                    inputSize.X += styles.PinSpacing;
                    inputSize.X += nameSize.X;
                    curInput.Size = inputSize;
                    lineWidth += inputSize.X;

                    SetIfBigger(ref lineHeight, curInput.Size.Y);

                    if (curInput.LinkDesc != null)
                    {
                        SetIfBigger(ref extPadding, curInput.LinkDesc.ExtPadding);
                    }
                    if(curInput.EditValue != null)
                    {
                        var editWidth = curInput.EditValue.ControlWidth + styles.PinSpacing;
                        lineWidth += editWidth;
                        inputSize.X += editWidth;
                        var editHeight = curInput.EditValue.ControlHeight;
                        SetIfBigger(ref inputSize.Y, editHeight);
                        SetIfBigger(ref lineHeight, inputSize.Y);
                        curInput.Size = inputSize;
                    }

                    curInput.HotPosition = new Vector2(
                        curInput.Position.X,
                        curInput.Position.Y + (curInput.Size.Y - inIcon.Size.Y) * 0.5f + 2.0f);
                    curInput.HotSize = inIcon.Size;
                    curInput.NamePosition = new Vector2(
                        curInput.HotPosition.X + curInput.HotSize.X + styles.PinSpacing,
                        curInput.Position.Y + (curInput.Size.Y - nameSize.Y) * 0.5f);

                    curInput.EditValuePosition = curInput.NamePosition + new Vector2(styles.PinSpacing + nameSize.X, 0);
                }
                SetIfBigger(ref maxInputSizeX, lineWidth);
                if (i < visibleOutputs.Count)
                {
                    var curOutput = visibleOutputs[i];
                    var inIcon = styles.PinOutStyle.Image;
                    if (curOutput.LinkDesc != null)
                    {
                        if (curOutput.LinkDesc.Icon != null)
                        {
                            inIcon = curOutput.LinkDesc.Icon;
                        }
                    }
                    lineWidth += styles.PinOutStyle.Offset + styles.PinPadding;
                    curOutput.Position = new Vector2(styles.PinOutStyle.Offset + styles.PinPadding, Position.Y + fNodeH);
                    curOutput.Size = inIcon.Size;
                    curOutput.HotSize = inIcon.Size;

                    nameSize = CalcTextSize(curOutput.Name);
                    var outputSize = curOutput.Size;
                    SetIfBigger(ref outputSize.Y, nameSize.Y);
                    outputSize.X += styles.PinSpacing;
                    outputSize.X += nameSize.X;
                    curOutput.Size = outputSize;
                    lineWidth += outputSize.X;

                    SetIfBigger(ref lineHeight, curOutput.Size.Y);

                    if (curOutput.LinkDesc != null)
                    {
                        SetIfBigger(ref extPadding, curOutput.LinkDesc.ExtPadding);
                    }
                }

                SetIfBigger(ref fNodeW, lineWidth);
                fNodeH += (lineHeight + styles.PinPadding + extPadding);
            }
            PrevPos.X = Position.X + maxInputSizeX + styles.PinSpacing;
            var doubleSpacing = styles.PinSpacing * 2;
            Size = new Vector2(fNodeW + PrevSize.X + styles.MinSpaceInOut + doubleSpacing, fNodeH);
            if ((fNodeH - TitleHeight) < (PrevSize.Y + doubleSpacing))
            {
                Size = new Vector2(Size.X, TitleHeight + PrevSize.Y + doubleSpacing);
            }
            for (int i = 0; i < visibleOutputs.Count; i++)
            {
                var curOutput = visibleOutputs[i];
                float oldValue = curOutput.Position.X;
                curOutput.Position = new Vector2(Position.X + Size.X - oldValue - curOutput.Size.X, curOutput.Position.Y);

                curOutput.HotPosition = new Vector2(
                    curOutput.Position.X + curOutput.Size.X - curOutput.HotSize.X,
                    curOutput.Position.Y + (curOutput.Size.Y - curOutput.HotSize.Y) * 0.5f + 2.0f);

                nameSize = CalcTextSize(curOutput.Name);
                curOutput.NamePosition = new Vector2(
                    curOutput.Position.X,
                    curOutput.Position.Y + (curOutput.Size.Y - nameSize.Y) * 0.5f);
            }
        }
        public bool IsHit(float x, float y)
        {
            if (x<Position.X ||
                y<Position.Y ||
                x >= Position.X + Size.X ||
                y >= Position.Y + Size.Y )
            {
                return false;
            }
            return true;
        }
        public bool IsHitRect(in Vector2 start, in Vector2 end)
        {
            if (end.X < Position.X || end.Y < Position.Y ||
                start.X >= Position.X + Size.X || start.Y >= Position.Y + Size.Y)
            {
                return false;
            }
            return true;
        }
        public NodePin IsHitPin(float x, float y)
        {
            foreach (var i in Inputs)
            {
                if (i.Visible && i.IsHit(x, y))
                    return i;
            }
            foreach (var i in Outputs)
            {
                if (i.Visible && i.IsHit(x, y))
                    return i;
            }
            return null;
        }
        public bool IsHitTitle(float x, float y)
        {
            if (x<Position.X || y<Position.Y || x >= Position.X + Size.X || y >= Position.Y + TitleHeight)
            {
                return false;
            }
            return true;
        }
        #endregion
        public PinIn FindPinIn(string name)
        {
            foreach(var i in Inputs)
            {
                if (i.Name == name)
                    return i;
            }
            return null;
        }
        public virtual PinOut FindPinOut(string name)
        {
            foreach (var i in Outputs)
            {
                if (i.Name == name)
                    return i;
            }
            return null;
        }
        public virtual bool CanLinkTo(PinOut oPin, TtNodeBase InNode, PinIn iPin)
        {
            if (InNode == this)
                return false;
            if (!oPin.Visible || !iPin.Visible)
                return false;
            if (oPin.LinkDesc != null && iPin.LinkDesc != null)
            {
                foreach (var i in oPin.LinkDesc.CanLinks)
                {
                    foreach (var j in iPin.LinkDesc.CanLinks)
                    {
                        if (i == j)
                            return true;
                    }
                }
                return false;
            }
            else
            {
                return true;
            }
        }
        public virtual bool CanLinkFrom(PinIn iPin, TtNodeBase OutNode, PinOut oPin)
        {
            if (OutNode == this)
                return false;
            if (!iPin.Visible || !oPin.Visible)
                return false;
            if (oPin.LinkDesc != null && iPin.LinkDesc != null)
            {
                foreach (var i in oPin.LinkDesc.CanLinks)
                {
                    foreach (var j in iPin.LinkDesc.CanLinks)
                    {
                        if (i == j)
                            return true;
                    }
                }
                return false;
            }
            else
            {
                return true;
            }
        }
        public virtual PinIn AddPinIn(PinIn pin)
        {
            pin.HostNode = this;
            foreach (var i in Inputs)
            {
                if (i == pin)
                    return pin;
            }
            Inputs.Add(pin);
            return pin;
        }
        public virtual PinIn InsertPinIn(int idx, PinIn pin)
        {
            if(idx < 0 || idx >= Inputs.Count)
                return AddPinIn(pin);

            pin.HostNode = this;
            foreach (var i in Inputs)
            {
                if (i == pin)
                    return pin;
            }
            Inputs.Insert(idx, pin);
            return pin;
        }
        public virtual void RemovePinIn(PinIn pin)
        {
            pin.HostNode = null;
            for (int i = 0; i < Inputs.Count; i++)
            {
                if (Inputs[i] == pin)
                {
                    Inputs.RemoveAt(i);
                    return;
                }
            }
        }
        public virtual PinOut AddPinOut(PinOut pin)
        {
            pin.HostNode = this;
            foreach (var i in Outputs)
            {
                if (i == pin)
                    return pin;
            }
            Outputs.Add(pin);
            return pin;
        }
        public virtual void RemovePinOut(PinOut pin)
        {
            pin.HostNode = null;
            for (int i = 0; i < Outputs.Count; i++)
            {
                if (Outputs[i] == pin)
                {
                    Outputs.RemoveAt(i);
                    return;
                }
            }
        }
        #region override
        public delegate void Deleage_OnPreviewDraw(TtNodeBase node, in Vector2 prevStart, in Vector2 prevEnd, ImDrawList cmdlist);
        public Deleage_OnPreviewDraw OnPreviewDrawAction;
        public virtual void OnPreviewDraw(in Vector2 prevStart, in Vector2 prevEnd, ImDrawList cmdlist)
        {
            OnPreviewDrawAction?.Invoke(this, in prevStart, in prevEnd, cmdlist);
        }
        public Action<TtNodeBase, UNodeGraphStyles, ImDrawList> OnAfterDrawAction;
        public virtual void OnAfterDraw(UNodeGraphStyles styles, ImDrawList cmdlist)
        {
            OnAfterDrawAction?.Invoke(this, styles, cmdlist);
        }
        public virtual void RegPinContextMenus(NodePin pin, List<TtMenuItem> menus)
        {

        }
        public virtual void UnregPinContextMenus(NodePin pin, List<TtMenuItem> menus)
        {

        }
        public Action<TtNodeBase, NodePin> OnShowPinMenuAction;
        public virtual void OnShowPinMenu(NodePin pin)
        {
            OnShowPinMenuAction?.Invoke(this, pin);
        }
        public Action<TtNodeBase, TtPinLinker> OnRemoveLinkerAction;
        public virtual void OnRemoveLinker(TtPinLinker linker)
        {
            OnRemoveLinkerAction?.Invoke(this, linker);
        }
        public Action<TtNodeBase, TtPinLinker> OnLoadLinkerAction;
        public virtual void OnLoadLinker(TtPinLinker linker)
        {
            OnLoadLinkerAction?.Invoke(this, linker);
        }
        public Action<TtNodeBase, PinOut, TtNodeBase, PinIn, TtPinLinker> OnLinkedToAction;
        public virtual void OnLinkedTo(PinOut oPin, TtNodeBase InNode, PinIn iPin, TtPinLinker linker)
        {
            OnLinkedToAction?.Invoke(this, oPin, InNode, iPin, linker);
        }
        public Action<TtNodeBase, PinIn, TtNodeBase, PinOut, TtPinLinker> OnLinkedFromAction;
        public virtual void OnLinkedFrom(PinIn iPin, TtNodeBase OutNode, PinOut oPin, TtPinLinker linker)
        {
            OnLinkedFromAction?.Invoke(this, iPin, OutNode, oPin, linker);
        }
        public virtual void OnDoubleClick()
        {
        }
        public Action<TtNodeBase, NodePin> OnOnDoubleClickedPinAction;
        public virtual void OnDoubleClickedPin(NodePin hitPin)
        {
            OnOnDoubleClickedPinAction?.Invoke(this, hitPin);
        }
        public Action<TtNodeBase, NodePin> OnLButtonClickedAction;
        public virtual void OnLButtonClicked(NodePin hitPin)
        {
            OnLButtonClickedAction?.Invoke(this, hitPin);
        }
        public Func<TtNodeBase, object> GetPropertyEditObjectAction;
        public virtual object GetPropertyEditObject()
        {
            if (GetPropertyEditObjectAction != null)
                return GetPropertyEditObjectAction(this);
            return this;
        }
        public Action<TtNodeBase, NodePin> OnMouseStayPinAction;
        public virtual void OnMouseStayPin(NodePin stayPin, TtNodeGraph graph)
        {
            OnMouseStayPinAction?.Invoke(this, stayPin);
        }
        public Func<PinOut, Rtti.TtTypeDesc> GetOutPinTypeAction;
        public virtual Rtti.TtTypeDesc GetOutPinType(PinOut pin)
        {
            if (GetOutPinTypeAction != null)
                return GetOutPinTypeAction(pin);
            return null;
        }
        public Func<PinIn, Rtti.TtTypeDesc> GetInPinTypeAction;
        public virtual Rtti.TtTypeDesc GetInPinType(PinIn pin)
        {
            if (GetInPinTypeAction != null)
                return GetInPinTypeAction(pin);
            return null;
        }
        public Rtti.TtTypeDesc GetPinType<T>(T pin)
        {
            var pinIn = pin as PinIn;
            if(pinIn != null)
                return GetInPinType(pinIn);
            else
            {
                var pinOut = pin as PinOut;
                if(pinOut != null)
                    return GetOutPinType(pinOut);
            }
            return null;
        }
        public virtual void BuildStatements(NodePin pin, ref BuildCodeStatementsData data) 
        {
            throw new InvalidOperationException("Invalid build statements");
        }
        public virtual CodeBuilder.TtExpressionBase GetExpression(NodePin pin, ref BuildCodeStatementsData data) 
        {
            throw new NotImplementedException("Invalid get expression");
        }
        public Action<TtNodeBase> OnRemoveNodeAction;
        public virtual void OnRemoveNode()
        {
            OnRemoveNodeAction?.Invoke(this);
        }

        #endregion
        public delegate bool FOnNodeVisit(NodePin iPin, TtPinLinker linker);
        public bool TourNodeTree(FOnNodeVisit visit)
        {
            foreach (var i in Outputs)
            {
                var linker = ParentGraph.FindOutLinkerSingle(i);
                if (visit(i, linker) == false)
                    return false;
                if (linker != null)
                {
                    if (linker.InNode.TourNodeTree(visit) == false)
                        return false;
                }
            }
            return true;
        }
        public bool InvTourNodeTree(FOnNodeVisit visit)
        {
            foreach(var i in Inputs)
            {
                var linker = ParentGraph.FindInLinkerSingle(i);
                if (visit(i, linker) == false)
                    return false;
                if (linker != null)
                {
                    if (linker.OutNode.InvTourNodeTree(visit) == false)
                        return false;
                }
            }
            return true;
        }

        public static void AddDebugBreakerStatement(string breakName, ref BuildCodeStatementsData data)
        {
            var breakType = Rtti.TtTypeDesc.TypeOf(typeof(EngineNS.Macross.TtMacrossBreak));
            var breakDef = new CodeBuilder.TtVariableDeclaration()
            {
                IsStatic = true,
                VariableType = new CodeBuilder.TtTypeReference(breakType),
                VariableName = breakName,
                InitValue = new CodeBuilder.TtCreateObjectExpression(data.CodeGen.GetTypeString(breakType), new CodeBuilder.TtPrimitiveExpression(breakName))
            };
            if (!data.ClassDec.PreDefineVariables.Contains(breakDef))
                data.ClassDec.PreDefineVariables.Add(breakDef);
            //var graph = data.NodeGraph as Bricks.CodeBuilder.MacrossNode.UMacrossMethodGraph;
            string stackName = $"mStack_{data.MethodDec.UniqueMethodName}";
            data.CurrentStatements.Add(new CodeBuilder.TtDebuggerTryBreak(breakName) { StackName = stackName });
        }
        public static string GetRuntimeValueString(string name)
        {
            if (Macross.TtMacrossDebugger.Instance.CurrrentBreak != null && Macross.TtMacrossDebugger.Instance.CurrrentBreak.BreakFrame != null)
            {
                if (Macross.TtMacrossDebugger.Instance.CurrrentBreak.BreakFrame.HasWatchVariable(name))
                {
                    var obj = Macross.TtMacrossDebugger.Instance.CurrrentBreak.BreakFrame.GetWatchVariable(name);
                    return (obj == null) ? "null" : obj.ToString() + " ";
                }
            }
            return "";
        }
        public virtual bool CopyTo(TtNodeBase target, bool withId = false)
        {
            if (target.GetType() != this.GetType())
                return false;

            var id = target.NodeId;
            var type = Rtti.TtTypeDesc.TypeOf(this.GetType());
            var meta = Rtti.TtClassMetaManager.Instance.GetMeta(type);
            meta.CopyObjectMetaField(target, this);
            if(!withId)
                target.NodeId = id;

            return true;
        }

        protected void LightDebuggerLine(PinIn execPin)
        {
            var linker = ParentGraph.GetFirstLinker(execPin);
            if (linker != null)
            {
                linker.InDebuggerLine = true;
                var node = ParentGraph.GetOppositePinNode(execPin) as IBeforeExecNode;
                if (node != null)
                    node.LightDebuggerLine();
            }
        }

        protected void UnLightDebuggerLine(PinIn execPin)
        {
            var linker = ParentGraph.GetFirstLinker(execPin);
            if (linker != null)
            {
                linker.InDebuggerLine = false;
                var node = ParentGraph.GetOppositePinNode(execPin) as IBeforeExecNode;
                if (node != null)
                    node.UnLightDebuggerLine();
            }
        }
    }
}
