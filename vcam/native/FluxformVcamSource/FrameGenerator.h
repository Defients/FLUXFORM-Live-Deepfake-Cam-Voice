// Copyright (c) 2024-2026 Simon Mourier. MIT licensed; modified for FLUXFORM.
#pragma once

#include "FluxTransport.h"

class FrameGenerator
{
public:
	FrameGenerator() = default;

	HRESULT SetD3DManager(IUnknown*, UINT, UINT) { return S_OK; }
	const bool HasD3DManager() const { return false; }
	HRESULT EnsureRenderTarget(UINT width, UINT height);
	HRESULT Generate(IMFSample* sample, REFGUID format, IMFSample** outSample);

private:
	UINT _width = 0;
	UINT _height = 0;
	FluxTransportReader _transport;
	std::vector<BYTE> _bgr;
	std::vector<BYTE> _rgb32;
};
