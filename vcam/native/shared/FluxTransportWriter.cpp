#include "FluxTransportWriter.h"
#include <cstring>

#pragma pack(push, 1)
struct FluxTransportHeaderWrite
{
	uint64_t WriteSequence;
	uint32_t Magic;
	uint32_t Version;
	uint32_t State;
	uint32_t Width;
	uint32_t Height;
	uint32_t Stride;
	uint32_t FpsNumerator;
	uint32_t FpsDenominator;
	uint64_t FrameSequence;
	uint64_t CaptureQpc;
	uint64_t HeartbeatQpc;
	uint64_t HeartbeatFrequency;
	uint32_t ProducerPid;
	uint32_t Flags;
	uint64_t PayloadBytes;
	uint64_t Reserved;
	uint64_t EndWriteSequence;
};
#pragma pack(pop)

static bool TransportPath(wchar_t* path, size_t chars)
{
	DWORD overrideLength = GetEnvironmentVariableW(L"FLUXFORM_VCAM_TRANSPORT", path, (DWORD)chars);
	if (overrideLength != 0 && overrideLength < chars)
		return true;
	auto len = ExpandEnvironmentStringsW(L"%ProgramData%/FLUXFORM/vcam/transport.bin", path, (DWORD)chars);
	return len != 0 && len < chars;
}

FluxTransportWriter::~FluxTransportWriter()
{
	Close();
}

void FluxTransportWriter::Close()
{
	if (_view)
	{
		UnmapViewOfFile(_view);
		_view = nullptr;
	}
	if (_mapping)
	{
		CloseHandle(_mapping);
		_mapping = nullptr;
	}
	if (_file)
	{
		CloseHandle(_file);
		_file = nullptr;
	}
}

bool FluxTransportWriter::Create(uint32_t width, uint32_t height, uint32_t fpsNumerator, uint32_t fpsDenominator)
{
	if (!width || !height || !fpsNumerator || !fpsDenominator || width > 8192 || height > 8192)
		return false;
	Close();

	wchar_t dir[MAX_PATH];
	auto len = ExpandEnvironmentStringsW(L"%ProgramData%/FLUXFORM/vcam", dir, MAX_PATH);
	if (!len || len >= MAX_PATH)
		return false;
	wchar_t parent[MAX_PATH];
	len = ExpandEnvironmentStringsW(L"%ProgramData%/FLUXFORM", parent, MAX_PATH);
	if (!len || len >= MAX_PATH)
		return false;
	CreateDirectoryW(parent, nullptr);
	CreateDirectoryW(dir, nullptr);

	wchar_t path[MAX_PATH];
	if (!TransportPath(path, MAX_PATH))
		return false;

	const uint64_t payloadBytes = (uint64_t)width * 3u * height;
	const uint64_t fileBytes = FLUXVCAM_TRANSPORT_HEADER_BYTES + payloadBytes;
	HANDLE file = CreateFileW(path, GENERIC_READ | GENERIC_WRITE,
		FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
	if (file == INVALID_HANDLE_VALUE)
		return false;
	LARGE_INTEGER existing{};
	if (!GetFileSizeEx(file, &existing))
	{
		CloseHandle(file);
		return false;
	}
	if (existing.QuadPart < (LONGLONG)fileBytes)
	{
		LARGE_INTEGER end{};
		end.QuadPart = (LONGLONG)fileBytes;
		if (!SetFilePointerEx(file, end, nullptr, FILE_BEGIN) || !SetEndOfFile(file))
		{
			CloseHandle(file);
			return false;
		}
	}
	HANDLE mapping = CreateFileMappingW(file, nullptr, PAGE_READWRITE, 0, 0, nullptr);
	if (!mapping)
	{
		CloseHandle(file);
		return false;
	}
	auto view = (uint8_t*)MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, 0);
	if (!view)
	{
		CloseHandle(mapping);
		CloseHandle(file);
		return false;
	}

	_file = file;
	_mapping = mapping;
	_view = view;
	_width = width;
	_height = height;
	_fpsNumerator = fpsNumerator;
	_fpsDenominator = fpsDenominator;
	_sequence = 0;
	LARGE_INTEGER freq{};
	QueryPerformanceFrequency(&freq);
	_qpcFrequency = (uint64_t)freq.QuadPart;

	ZeroMemory(_view, (SIZE_T)fileBytes);
	auto header = reinterpret_cast<volatile FluxTransportHeaderWrite*>(_view);
	header->Magic = FLUXVCAM_TRANSPORT_MAGIC;
	header->Version = FLUXVCAM_TRANSPORT_VERSION;
	header->State = FLUXVCAM_STATE_EMPTY;
	header->Width = width;
	header->Height = height;
	header->Stride = width * 3u;
	header->FpsNumerator = fpsNumerator;
	header->FpsDenominator = fpsDenominator;
	header->HeartbeatFrequency = _qpcFrequency;
	header->ProducerPid = GetCurrentProcessId();
	header->PayloadBytes = payloadBytes;
	Heartbeat();
	return true;
}

void FluxTransportWriter::Heartbeat()
{
	if (!_view)
		return;
	LARGE_INTEGER now{};
	QueryPerformanceCounter(&now);
	auto header = reinterpret_cast<volatile FluxTransportHeaderWrite*>(_view);
	InterlockedExchange64((volatile LONG64*)&header->HeartbeatQpc, now.QuadPart);
	header->ProducerPid = GetCurrentProcessId();
}

bool FluxTransportWriter::WriteFrame(const uint8_t* bgr24, size_t bytes, uint64_t frameSequence, uint32_t flags)
{
	if (!_view || !bgr24)
		return false;
	const size_t payloadBytes = (size_t)_width * 3u * _height;
	if (bytes != payloadBytes)
		return false;
	auto header = reinterpret_cast<volatile FluxTransportHeaderWrite*>(_view);
	uint64_t writeSeq = _sequence + 1;
	header->WriteSequence = writeSeq;
	header->EndWriteSequence = writeSeq;
	MemoryBarrier();
	header->State = FLUXVCAM_STATE_LIVE;
	header->Width = _width;
	header->Height = _height;
	header->Stride = _width * 3u;
	header->FpsNumerator = _fpsNumerator;
	header->FpsDenominator = _fpsDenominator;
	header->FrameSequence = frameSequence;
	header->Flags = flags;
	header->PayloadBytes = payloadBytes;
	LARGE_INTEGER now{};
	QueryPerformanceCounter(&now);
	header->CaptureQpc = (uint64_t)now.QuadPart;
	CopyMemory(_view + FLUXVCAM_TRANSPORT_HEADER_BYTES, bgr24, payloadBytes);
	Heartbeat();
	MemoryBarrier();
	header->EndWriteSequence = writeSeq + 1;
	header->WriteSequence = writeSeq + 1;
	_sequence = writeSeq + 1;
	return true;
}

bool FluxTransportWriter::WriteBlack()
{
	if (!_view)
		return false;
	auto header = reinterpret_cast<volatile FluxTransportHeaderWrite*>(_view);
	uint64_t writeSeq = _sequence + 1;
	header->WriteSequence = writeSeq;
	header->EndWriteSequence = writeSeq;
	MemoryBarrier();
	header->State = FLUXVCAM_STATE_BLACK;
	Heartbeat();
	MemoryBarrier();
	header->EndWriteSequence = writeSeq + 1;
	header->WriteSequence = writeSeq + 1;
	_sequence = writeSeq + 1;
	return true;
}
