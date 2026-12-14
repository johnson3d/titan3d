using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace EngineNS.Graphics.Pipeline.Shader
{
    /// <summary>
    /// PropertyGrid 编辑 List&lt;uint&gt; (材质扩展数据) 的专用编辑器。
    /// 不用框架自带的 ListEditor: 它追加元素要靠顶部的类型下拉, 空列表时不一定冒出可选项;
    /// 这里直接给 [+ Add] / [Clear] 和每行 [-], 空列表也能加。
    /// 任何会改变内容/长度的操作都推进 MaterialExtraDataVersion, 否则 TtMaterialExtraDataTable
    /// 认为槽位没变, 不重排布局, shader 里读到的还是旧值。
    /// 数据按 uint 原样存, 需要在 shader 里当 float 用时走 GetMaterialExtraFloatX 自行还原。
    /// </summary>
    public class TtMaterialExtraDataEditorAttribute : EGui.Controls.PropertyGrid.TtPGCustomValueEditorAttribute
    {
        public TtMaterialExtraDataEditorAttribute()
        {
            FullRedraw = true;
        }

        static void NotifyChanged(object objInstance)
        {
            if (objInstance is TtMaterial mtl)
                mtl.NotifyMaterialExtraDataChanged();
        }

        public override unsafe bool OnDraw(in EditorInfo info, out object newValue)
        {
            newValue = info.Value;
            var list = info.Value as List<uint>;
            if (list == null)
                return false;

            bool changed = false;
            var sz = new Vector2(0, 0);
            // MaterialExtraData 是 get-only 集合, PropertyDescriptor.IsReadOnly 会给 true,
            // 于是 info.Readonly 一直是 true —— 之前按钮被这个门禁挡掉了。
            // 集合内容本来就能原地改, 所以只拦宿主 PG 的整体只读开关 (Details 顶部的 IsReadOnly)。
            bool editable = info.HostPropertyGrid == null || !info.HostPropertyGrid.IsReadOnly;

            ImGuiAPI.TableSetColumnIndex(0);
            var nodeFlags = ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_OpenOnArrow |
                            ImGuiTreeNodeFlags_.ImGuiTreeNodeFlags_DefaultOpen;
            bool open = ImGuiAPI.TreeNodeEx(info.Name, nodeFlags, TtLocalization.Format("{0}", info.Name));

            ImGuiAPI.TableSetColumnIndex(1);
            ImGuiAPI.AlignTextToFramePadding();
            ImGuiAPI.Text(TtLocalization.Format("{0} elements", list.Count));
            if (editable)
            {
                ImGuiAPI.SameLine(0, 8);
                if (ImGuiAPI.Button(TtLocalization.Label("+ Add", $"##{info.Name}_Add"), in sz))
                {
                    list.Add(0u);
                    changed = true;
                }
                ImGuiAPI.SameLine(0, 8);
                if (ImGuiAPI.Button(TtLocalization.Label("Clear", $"##{info.Name}_Clear"), in sz))
                {
                    if (list.Count > 0)
                    {
                        list.Clear();
                        changed = true;
                    }
                }
            }

            if (open)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    // 每行独立 ID 作用域, 避免按钮/输入框重名
                    ImGuiAPI.PushID(i);

                    ImGuiAPI.TableNextRow(ImGuiTableRowFlags_.ImGuiTableRowFlags_None, 0);
                    ImGuiAPI.TableSetColumnIndex(0);
                    ImGuiAPI.AlignTextToFramePadding();
                    ImGuiAPI.Text(TtLocalization.Format("  [{0}]", i));

                    ImGuiAPI.TableSetColumnIndex(1);
                    if (editable)
                    {
                        if (ImGuiAPI.Button(TtLocalization.Label("-", $"##{info.Name}_Del"), in sz))
                        {
                            list.RemoveAt(i);
                            changed = true;
                            // 长度变了, 本帧不再继续画后面的行, 下一帧下标自然对齐
                            ImGuiAPI.PopID();
                            break;
                        }
                        ImGuiAPI.SameLine(0, 8);
                    }

                    var v = list[i];
                    var minValue = UInt32.MinValue;
                    var maxValue = UInt32.MaxValue;
                    ImGuiAPI.SetNextItemWidth(-1);
                    if (ImGuiAPI.DragScalar2($"##{info.Name}_Value", ImGuiDataType_.ImGuiDataType_U32, &v,
                        1.0f, &minValue, &maxValue, null, ImGuiSliderFlags_.ImGuiSliderFlags_None))
                    {
                        if (editable)
                        {
                            list[i] = v;
                            changed = true;
                        }
                    }

                    ImGuiAPI.PopID();
                }
                ImGuiAPI.TreePop();
            }

            if (changed)
            {
                NotifyChanged(info.ObjectInstance);
                newValue = list;
                return true;
            }
            return false;
        }
    }

    public partial class TtMaterial
    {
        protected List<uint> mMaterialExtraData = new List<uint>();

        /// <summary>
        /// per-material 扩展数据。编辑入口: 属性面板 Details 的 ExtraData 组 (支持增删改);
        /// 代码里请走 SetMaterialExtraData / ClearMaterialExtraData。
        /// 直接改集合不会推进版本号, 材质表感知不到 —— 面板编辑器内部已经帮忙推进。
        /// 不参与 GetHash(), 不影响合批。
        /// </summary>
        [Rtti.Meta("")]
        [System.ComponentModel.Category("ExtraData")]
        [TtMaterialExtraDataEditor]
        public List<uint> MaterialExtraData { get => mMaterialExtraData; }

        /// <summary>数据版本, 材质表据此判断是否需要重排布局。</summary>
        [Browsable(false)]
        public uint MaterialExtraDataVersion { get; protected set; }

        /// <summary>
        /// 材质在 TtMaterialExtraDataTable 固定槽位区里的 handle, 可烘进 instance data,
        /// shader 侧用 GetMaterialExtraUintByMat(handle, index) 读本材质的数据。
        /// InvalidHandle = 还没分配 (shader 侧会回落 cbPerMaterial 窗口)。
        /// </summary>
        [Browsable(false)]
        public uint MaterialExtraDataHandle { get; private set; } = TtMaterialExtraDataTable.InvalidHandle;

        /// <summary>
        /// handle 变化次数。槽位被 LRU 回收后本材质会拿到新 handle (旧 handle 在 shader 里读 0),
        /// 已经烘好的 GPU 侧记录需要靠这个版本号发现"该重建了";
        /// 扩展数据内容/长度变化不推进它 (槽位定长, 原地更新)。
        /// </summary>
        [Browsable(false)]
        public uint MaterialExtraDataHandleVersion { get; private set; }

        /// <summary>由 TtMaterialExtraDataTable 在分配/回收槽位时调用。</summary>
        internal void SetMaterialExtraDataHandle(uint handle)
        {
            if (MaterialExtraDataHandle == handle)
                return;
            MaterialExtraDataHandle = handle;
            MaterialExtraDataHandleVersion++;
        }

        /// <summary>
        /// 内容变化后必须调用 (或 SetMaterialExtraData / ClearMaterialExtraData), 否则材质表不会重排。
        /// 属性面板的列表编辑器在增删改时会自动调到这里。
        /// </summary>
        public void NotifyMaterialExtraDataChanged()
        {
            MaterialExtraDataVersion++;
        }

        /// <summary>
        /// 资产重载会原地重填 mExtraData 集合, 不推进版本号材质表就会继续用旧槽位,
        /// 所以读取前先 +1, 逼下一帧重建。
        /// </summary>
        public override void OnPreRead(object tagObject, object hostObject, bool fromXml)
        {
            base.OnPreRead(tagObject, hostObject, fromXml);
            MaterialExtraDataVersion++;
        }

        /// <summary>按 uint 设置扩展数据。长度不设上限, 由材质表按需扩容。</summary>
        public void SetMaterialExtraData(ReadOnlySpan<uint> data)
        {
            mMaterialExtraData.Clear();
            for (int i = 0; i < data.Length; i++)
                mMaterialExtraData.Add(data[i]);
            MaterialExtraDataVersion++;
        }
        /// <summary>按 float 设置扩展数据, 内部按位存成 uint (shader 侧 GetMaterialExtraFloatX 直接还原)。</summary>
        public void SetMaterialExtraData(params float[] values)
        {
            mMaterialExtraData.Clear();
            for (int i = 0; i < values.Length; i++)
                mMaterialExtraData.Add(System.BitConverter.SingleToUInt32Bits(values[i]));
            MaterialExtraDataVersion++;
        }
        public void ClearMaterialExtraData()
        {
            if (mMaterialExtraData.Count == 0)
                return;
            mMaterialExtraData.Clear();
            MaterialExtraDataVersion++;
        }
    }
}
