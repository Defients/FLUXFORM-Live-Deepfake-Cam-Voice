#pragma once

#include <windows.h>
#include <cstdint>
#include <cstddef>

#define FLUXVCAM_TRANSPORT_MAGIC 0x43564646u
#define FLUXVCAM_TRANSPORT_VERSION 1u
#define FLUXVCAM_TRANSPORT_HEADER_BYTES 128u
#define FLUXVCAM_STATE_EMPTY 0u
#define FLUXVCAM_STATE_LIVE 1u
#define FLUXVCAM_STATE_BLACK 2u

class FluxTransportWriter
{
public:
	FluxTransportWriter() = default;
	~FluxTransportWriter();
	FluxTransportWriter(const FluxTransportWriter&) = delete;
	FluxTransportWriter& operator=(const FluxTransportWriter&) = delete;

	bool Create(uint32_t width, uint32_t height, uint32_t fpsNumerator, uint32_t fpsDenominator);
	bool WriteFrame(const uint8_t* bgr24, size_t bytes, uint64_t frameSequence, uint32_t flags);
	bool WriteBlack();
	void Heartbeat();
	void Close();

	uint32_t Width() const { return _width; }
	uint32_t Height() const { return _height; }

private:
	HANDLE _file = nullptr;
	HANDLE _mapping = nullptr;
	uint8_t* _view = nullptr;
	uint32_t _width = 0;
	uint32_t _height = 0;
	uint32_t _fpsNumerator = 30;
	uint32_t _fpsDenominator = 1;
	uint64_t _sequence = 0;
	uint64_t _qpcFrequency = 0;
};
