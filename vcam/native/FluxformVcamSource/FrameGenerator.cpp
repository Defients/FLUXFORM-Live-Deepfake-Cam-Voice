// Copyright (c) 2024-2026 Simon Mourier. MIT licensed; modified for FLUXFORM.
#include "pch.h"
#include "Tools.h"
#include "FrameGenerator.h"

HRESULT FrameGenerator::EnsureRenderTarget(UINT width, UINT height)
{
	RETURN_HR_IF(E_INVALIDARG, width < 2 || height < 2 || width > 8192 || height > 8192);
	if (_width != width || _height != height)
	{
		_width = width;
		_height = height;
		_bgr.resize((size_t)width * 3u * height);
		_rgb32.resize((size_t)width * 4u * height);
	}
	return S_OK;
}

static void Bgr24ToRgb32(const BYTE* input, UINT width, UINT height, BYTE* output)
{
	const size_t pixels = (size_t)width * height;
	for (size_t i = 0; i < pixels; i++)
	{
		output[i * 4 + 0] = input[i * 3 + 0];
		output[i * 4 + 1] = input[i * 3 + 1];
		output[i * 4 + 2] = input[i * 3 + 2];
		output[i * 4 + 3] = 255;
	}
}

HRESULT FrameGenerator::Generate(IMFSample* sample, REFGUID format, IMFSample** outSample)
{
	RETURN_HR_IF_NULL(E_POINTER, sample);
	RETURN_HR_IF_NULL(E_POINTER, outSample);
	*outSample = nullptr;
	RETURN_HR_IF(E_UNEXPECTED, _width == 0 || _height == 0);

	bool live = false;
	_transport.ReadBgr24(_width, _height, _bgr.data(), _bgr.size(), &live);

	wil::com_ptr_nothrow<IMFMediaBuffer> mediaBuffer;
	RETURN_IF_FAILED(sample->GetBufferByIndex(0, &mediaBuffer));
	wil::com_ptr_nothrow<IMF2DBuffer2> buffer2D;
	RETURN_IF_FAILED(mediaBuffer->QueryInterface(IID_PPV_ARGS(&buffer2D)));

	BYTE* scanline = nullptr;
	BYTE* start = nullptr;
	LONG pitch = 0;
	DWORD length = 0;
	HRESULT hr = buffer2D->Lock2DSize(MF2DBuffer_LockFlags_Write, &scanline, &pitch, &start, &length);
	if (SUCCEEDED(hr))
	{
		if (format == MFVideoFormat_RGB32)
		{
			Bgr24ToRgb32(_bgr.data(), _width, _height, _rgb32.data());
			const size_t rowBytes = (size_t)_width * 4u;
			const size_t required = rowBytes * _height;
			if ((size_t)length < required || pitch < (LONG)rowBytes)
			{
				hr = E_UNEXPECTED;
			}
			else
			{
				for (UINT y = 0; y < _height; y++)
					CopyMemory(scanline + (size_t)y * pitch, _rgb32.data() + (size_t)y * rowBytes, rowBytes);
			}
		}
		else if (format == MFVideoFormat_NV12)
		{
			Bgr24ToRgb32(_bgr.data(), _width, _height, _rgb32.data());
			hr = RGB32ToNV12(_rgb32.data(), (ULONG)_rgb32.size(), _width * 4u, _width, _height,
				scanline, length, pitch);
		}
		else
		{
			hr = MF_E_INVALIDMEDIATYPE;
		}
		HRESULT unlockHr = buffer2D->Unlock2D();
		if (SUCCEEDED(hr))
			hr = unlockHr;
	}
	RETURN_IF_FAILED(hr);

	sample->AddRef();
	*outSample = sample;
	return S_OK;
}
