#include "NullShader.h"
#include "NullGpuDevice.h"
#include "../NxRHIDefine.h"

#define new VNEW

NS_BEGIN
namespace NxRHI
{
	bool NullShader::CompileShader(FShaderCompiler* compiler, FShaderDesc* desc, const char* shader, const IShaderDefinitions* defines, const FShaderCompileOptions* options)
	{
		desc->FunctionName = options->Entry;
		AutoRef<FShaderCode> ar = compiler->GetShaderCodeStream(shader, shader);
		if (ar == nullptr)
			return false;

		return true;
	}

	NullShader::NullShader()
	{
	}
	NullShader::~NullShader()
	{
	}
	bool NullShader::Init(NullGpuDevice* device, FShaderDesc* desc)
	{
		Desc = desc;
		Reflect(desc);

		return true;
	}

	bool NullShader::Reflect(FShaderDesc* desc)
	{
		return true;
	}
}
NS_END