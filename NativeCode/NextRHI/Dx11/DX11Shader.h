#pragma once
#include "../NxShader.h"
#include "DX11PreHead.h"

NS_BEGIN

struct IBlobObject;
namespace NxRHI
{
	class DX11GpuDevice;
	class DX11Shader : public IShader
	{
	public:
		static bool CompileShader(FShaderCompiler* compiler, FShaderDesc* desc, const char* shader, const IShaderDefinitions* defines, const FShaderCompileOptions* options, IBlobObject* output);

		DX11Shader();
		~DX11Shader();
		bool Init(DX11GpuDevice* device, FShaderDesc* desc);
		static bool Reflect(FShaderDesc* desc);
	public:
		union {
			ID3D11ComputeShader* mComputeShader;
			ID3D11VertexShader* mVertexShader;
			ID3D11PixelShader* mPixelShader;
		};
	};
}

NS_END