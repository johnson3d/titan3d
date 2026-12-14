using System;
using System.Collections.Generic;
using System.Text;

namespace EngineNS.Bricks.CodeBuilder
{
    public struct TtCodeGeneratorData
    {
        public TtNamespaceDeclaration Namespace;
        public TtClassDeclaration Class;
        public TtMethodDeclaration Method;
        public TtCodeGeneratorBase CodeGen;
        public RName AssetName;
        public object UserData;

        public TtCodeGeneratorData(TtNamespaceDeclaration ns, TtClassDeclaration cls, TtCodeGeneratorBase codeGen, in RName assetName)
        {
            Namespace = ns;
            Class = cls;
            Method = null;
            CodeGen = codeGen;
            AssetName = assetName;
            UserData = null;
        }
    }

    public interface ICodeObjectGen
    {
        void GenCodes(TtCodeObject obj, TtCodeText sourceCode, ref TtCodeGeneratorData data);
    }

    /// <summary>
    /// 基于 StringBuilder 的代码文本缓冲，替代反复的 string += 拼接 (O(n^2) -> O(n))。
    /// operator + 仅用于兼容既有 line/expression 片段的 `sourceCode += "..."` 写法：
    /// 它就地修改左操作数并返回自身，新代码优先显式调用 Append。
    /// </summary>
    public sealed class TtCodeText
    {
        private readonly StringBuilder mSB;
        public TtCodeText()
        {
            mSB = new StringBuilder();
        }
        public TtCodeText(int capacity)
        {
            mSB = new StringBuilder(capacity);
        }
        public TtCodeText(string initial)
        {
            mSB = new StringBuilder(initial ?? string.Empty);
        }
        public int Length => mSB.Length;
        public TtCodeText Append(string value)
        {
            if (!string.IsNullOrEmpty(value))
                mSB.Append(value);
            return this;
        }
        public TtCodeText Append(char value)
        {
            mSB.Append(value);
            return this;
        }
        public TtCodeText Append(TtCodeText other)
        {
            if (other != null && other.mSB.Length > 0)
                mSB.Append(other.mSB);
            return this;
        }
        public TtCodeText Clear()
        {
            mSB.Clear();
            return this;
        }
        public TtCodeText TrimEnd(char trimChar)
        {
            while (mSB.Length > 0 && mSB[mSB.Length - 1] == trimChar)
                mSB.Length--;
            return this;
        }
        public int IndexOf(string value, int startIndex = 0)
        {
            if (string.IsNullOrEmpty(value))
                return startIndex <= mSB.Length ? startIndex : -1;
            int valueLen = value.Length;
            for (int i = startIndex; i <= mSB.Length - valueLen; i++)
            {
                bool match = true;
                for (int j = 0; j < valueLen; j++)
                {
                    if (mSB[i + j] != value[j])
                    {
                        match = false;
                        break;
                    }
                }
                if (match)
                    return i;
            }
            return -1;
        }
        public int LastIndexOf(string value)
        {
            if (string.IsNullOrEmpty(value))
                return mSB.Length;
            int valueLen = value.Length;
            for (int i = mSB.Length - valueLen; i >= 0; i--)
            {
                bool match = true;
                for (int j = 0; j < valueLen; j++)
                {
                    if (mSB[i + j] != value[j])
                    {
                        match = false;
                        break;
                    }
                }
                if (match)
                    return i;
            }
            return -1;
        }
        public bool Contains(string value)
        {
            return IndexOf(value) >= 0;
        }
        public TtCodeText Remove(int startIndex, int length)
        {
            mSB.Remove(startIndex, length);
            return this;
        }
        public TtCodeText Remove(int startIndex)
        {
            mSB.Remove(startIndex, mSB.Length - startIndex);
            return this;
        }
        public TtCodeText Insert(int index, string value)
        {
            if (!string.IsNullOrEmpty(value))
                mSB.Insert(index, value);
            return this;
        }
        public static TtCodeText operator +(TtCodeText left, string right)
        {
            if (left == null)
                return new TtCodeText(right);
            left.Append(right);
            return left;
        }
        public static TtCodeText operator +(TtCodeText left, TtCodeText right)
        {
            if (left == null)
                return right;
            left.Append(right);
            return left;
        }
        public override string ToString()
        {
            return mSB.ToString();
        }
    }

    [Rtti.Meta("",NameAlias = new string[] { "EngineNS.Bricks.CodeBuilder.UCodeCreator@EngineCore", "EngineNS.Bricks.CodeBuilder.UCodeCreator" })]
    public class TtCodeCreator
    {
        protected byte mIndentCount = 0;
        protected string mSegmentStartStr = "";
        protected string mSegmentEndStr = "";
        protected string mIndentStr = "";
        private string[] mIndentCache = new string[] { "" };
        public byte IntentCount
        {
            get => mIndentCount;
            set => mIndentCount = value;
        }
        public string CurIndentStr
        {
            get => GetIndentStr();
        }
        private string GetIndentStr()
        {
            int count = mIndentCount;
            if (count < mIndentCache.Length && mIndentCache[count] != null)
                return mIndentCache[count];
            if (string.IsNullOrEmpty(mIndentStr))
                return "";
            var sb = new TtCodeText(count * mIndentStr.Length);
            for (int i = 0; i < count; i++)
                sb.Append(mIndentStr);
            var result = sb.ToString();
            if (count >= mIndentCache.Length)
                Array.Resize(ref mIndentCache, Math.Max(count + 1, mIndentCache.Length * 2));
            mIndentCache[count] = result;
            return result;
        }
        public void PushIndent()
        {
            mIndentCount++;
        }
        public void PopIndent()
        {
            mIndentCount--;
        }
        public void AddLine(string addCode, TtCodeText sourceCode, bool toNextLine = true)
        {
            if (mIndentCount > 0)
                sourceCode.Append(GetIndentStr());
            sourceCode.Append(addCode);
            if (toNextLine)
                sourceCode.Append('\n');
        }
        public void AddLine(TtCodeText addCode, TtCodeText sourceCode, bool toNextLine = true)
        {
            if (mIndentCount > 0)
                sourceCode.Append(GetIndentStr());
            sourceCode.Append(addCode);
            if (toNextLine)
                sourceCode.Append('\n');
        }
        public void PushSegment(TtCodeText sourceCode)
        {
            if (!string.IsNullOrEmpty(mSegmentStartStr))
                AddLine(mSegmentStartStr, sourceCode);
            PushIndent();
        }
        public void PushSegment(TtCodeText sourceCode, in TtCodeGeneratorData data)
        {
            PushSegment(sourceCode);
            if (data.Method != null)
                data.Method.MethodSegmentDeep++;
        }
        public void PopSegment(TtCodeText sourceCode, bool bSemicolon = false)
        {
            PopIndent();
            if (!string.IsNullOrEmpty(mSegmentEndStr))
                AddLine(mSegmentEndStr + (bSemicolon ? ";" : ""), sourceCode);
        }
        public void PopSegment(TtCodeText sourceCode, in TtCodeGeneratorData data, bool bSemicolon = false)
        {
            if (data.Method != null)
                data.Method.MethodSegmentDeep--;
            PopSegment(sourceCode, bSemicolon);
        }
    }

    [Rtti.Meta("",NameAlias = new string[] { "EngineNS.Bricks.CodeBuilder.UCodeGeneratorBase@EngineCore", "EngineNS.Bricks.CodeBuilder.UCodeGeneratorBase" })]
    public abstract class TtCodeGeneratorBase : TtCodeCreator
    {
        public bool IsEditorDebug = true;
        public abstract ICodeObjectGen GetCodeObjectGen(Rtti.TtTypeDesc type);
        public ICodeObjectGen GetCodeObjectGen(Type type)
        {
            return GetCodeObjectGen(Rtti.TtTypeDesc.TypeOf(type));
        }
        public void GenerateClassCode(TtNamespaceDeclaration ns, TtClassDeclaration cls, in RName assetName, TtCodeText code)
        {
            var gen = GetCodeObjectGen(Rtti.TtTypeDescGetter<TtClassDeclaration>.TypeDesc);
            var data = new TtCodeGeneratorData(ns, cls, this, assetName);
            gen.GenCodes(cls, code, ref data);
        }
        public void GenerateClassCode(TtClassDeclaration cls, in RName assetName, TtCodeText code)
        {
            GenerateClassCode(cls.Namespace, cls, assetName, code);
        }
        public void GenerateClassCode(TtNamespaceDeclaration ns, TtClassDeclaration cls, in RName assetName, ref string code)
        {
            var builder = new TtCodeText(code);
            GenerateClassCode(ns, cls, assetName, builder);
            code = builder.ToString();
        }
        public void GenerateClassCode(TtClassDeclaration cls, in RName assetName, ref string code)
        {
            GenerateClassCode(cls.Namespace, cls, assetName, ref code);
        }

        public static bool CanConvert(Rtti.TtTypeDesc left, Rtti.TtTypeDesc right)
        {
            if (left == null || right == null)
                return false;
            else if (left == right)
            {
                return true;
            }
            else if (IsNumeric(left) && IsNumeric(right))
            {
                return true;
            }
            else if (left.IsSubclassOf(right) || right.IsSubclassOf(left))
            {
                return true;
            }
            return false;
        }
        public static bool IsNumeric(Rtti.TtTypeDesc t)
        {
            if (t.IsEqual(typeof(sbyte)) ||
                t.IsEqual(typeof(Int16)) ||
                t.IsEqual(typeof(Int32)) ||
                t.IsEqual(typeof(Int64)) ||
                t.IsEqual(typeof(byte)) ||
                t.IsEqual(typeof(UInt16)) ||
                t.IsEqual(typeof(UInt32)) ||
                t.IsEqual(typeof(UInt64)) ||
                t.IsEqual(typeof(float)) ||
                t.IsEqual(typeof(double)))
            {
                return true;
            }
            return false;
        }
        public virtual string GetTypeString(TtTypeReference t)
        {
            return t.TypeFullName;
        }
        public virtual string GetTypeString(Rtti.TtTypeDesc t)
        {
            var name = Rtti.TtTypeDesc.GetCSharpTypeNameString(t.SystemType);
            if (t.IsRefType==false)
                return name;
            
            return "ref " + name.Substring(0, name.Length - 1);
        }
    }
}
