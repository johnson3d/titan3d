using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace CppWeaving
{
	class UProjectSettings
	{
		public List<string> Includes = new List<string>();
		public List<string> MacroDefines = new List<string>();
		public List<HppCollector.HppUnit> ParseSources = new List<HppCollector.HppUnit>();

		public static string Pch;
		public static string CppPODStruct;
		public static string ModuleNC;
        public bool FunctionPointers;
        public string ManagedSources;
        public string CppOutputDir;
        public string CsOutputDir;
        public string ExtInclude;
        public ClangProfile Profile = new ClangProfile();

        public const string VReturnValueMarshal = "EngineNS::VReturnValueMarshal";
		public const string VGetTypeDefault = "EngineNS::VGetTypeDefault";
		public static string GlueExporter = "VFX_API";
		
		public const string SV_LayoutStruct = "SV_LayoutStruct";
		public const string SV_NoBind = "SV_NoBind";
		public const string SV_Dispose = "SV_Dispose";
		public const string SV_Marshal = "SV_Marshal";
        public const string SV_MarshalCS = "SV_MarshalCS";
        public const string SV_EnumNoFlags = "SV_EnumNoFlags";

		// 标在 TR_CLASS(...) / TR_ENUM(...) 里: 值是一组 C# attribute 正文(不要带方括号),
		// 写成数组形式 [A(...), B(...)], 按最外层逗号拆开, 每条输出成一个 [xxx].
		// 只写一条时方括号可省. 与具体 attribute 种类无关, 加新 attribute 不用再改生成器.
		// 例: TR_ENUM(SV_Attribute = [EngineNS.Editor.ShaderCompiler.TtShaderDefine(ShaderName = "EShaderType")])
		public const string SV_Attribute = "SV_Attribute";
		public const string SV_NoStringConverter = "SV_NoStringConverter";
        public const string SV_SuppressGC = "SV_SuppressGC";
		public const string SV_ReadOnly = "SV_ReadOnly";
		public const string SV_BaseFunction = "SV_BaseFunction";
		public const string SV_CSImplement = "SV_CSImplement";
	}
}
