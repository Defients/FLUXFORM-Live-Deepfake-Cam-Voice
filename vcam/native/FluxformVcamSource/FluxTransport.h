#pragma once

// FLUXFORM virtual-camera transport v1.
// The transport is a real file-backed mapping so no named kernel object has to
// cross the Frame Server object-namespace boundary. Byte layout is fixed and
// shared with the managed writer:
//   0   u64 write sequence (odd while a frame write is in progress)
//   8   u32 magic 'FFVC'
//   12  u32 version (1)
//   16  u32 state (0 empty, 1 live, 2 explicit black)
//   20  u32 width
//   24  u32 height
//   28  u32 stride
//   32  u32 fps numerator
//   36  u32 fps denominator
//   40  u64 frame sequence
//   48  u64 capture QPC
//   56  u64 heartbeat QPC (atomically updated independently of frame writes)
//   64  u64 heartbeat frequency
//   72  u32 producer PID
//   76  u32 flags (1 held, 2 passthrough, 4 manual camera)
//   80  u64 payload bytes
//   88  u64 reserved
//   96  u64 end write sequence
//   128 BGR24 payload
#define FLUXVCAM_TRANSPORT_MAGIC 0x43564646u // 'FFVC' little endian
#define FLUXVCAM_TRANSPORT_VERSION 1u
#define FLUXVCAM_TRANSPORT_HEADER_BYTES 128u
#define FLUXVCAM_STATE_EMPTY 0u
#define FLUXVCAM_STATE_LIVE 1u
#define FLUXVCAM_STATE_BLACK 2u
#define FLUXVCAM_WATCHDOG_MILLISECONDS 300u

struct FluxTransportFormat
{
	UINT Width = 1280;
	UINT Height = 720;
	UINT FpsNumerator = 30;
	UINT FpsDenominator = 1;
	bool Present = false;
};

class FluxTransportReader
{
public:
	FluxTransportReader() = default;
	~FluxTransportReader();
	FluxTransportReader(const FluxTransportReader&) = delete;
	FluxTransportReader& operator=(const FluxTransportReader&) = delete;

	static bool ProbeFormat(FluxTransportFormat& format);
	bool ReadBgr24(UINT width, UINT height, BYTE* destination, size_t destinationBytes, bool* live);
	void Close();

private:
	bool EnsureOpen(UINT width, UINT height);
	static bool GetTransportPath(wchar_t* path, size_t pathChars);

	HANDLE _file = nullptr;
	HANDLE _mapping = nullptr;
	const BYTE* _view = nullptr;
	ULONGLONG _size = 0;
	DWORD _nextOpenAttempt = 0;
};
