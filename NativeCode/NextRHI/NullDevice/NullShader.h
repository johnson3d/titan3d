#pragma once
#include "../NxShader.h"
#include "NullPreHead.h"

NS_BEGIN

namespace NxRHI
{
	class NullGpuDevice;
	class NullShader : public IShader
	{
	public:
		static bool CompileShader(FShaderCompiler* compiler, FShaderDesc* desc, const char* shader, const IShaderDefinitions* defines, const FShaderCompileOptions* options);

		NullShader();
		~NullShader();
		bool Init(NullGpuDevice* device, FShaderDesc* desc);
		bool Reflect(FShaderDesc* desc);
	public:
	};
}

NS_END