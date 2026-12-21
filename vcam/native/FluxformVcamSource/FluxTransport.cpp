#include "pch.h"
#include "FluxTransport.h"

#pragma pack(push, 1)
struct FluxTransportHeader
{
	ULONGLONG WriteSequence;
	ULONG Magic;
	ULONG Version;
	ULONG State;
	ULONG Width;
	ULONG Height;
	ULONG Stride;
	ULONG FpsNumerator;
	ULONG FpsDenominator;
	ULONGLONG FrameSequence;
	ULONGLONG CaptureQpc;
	ULONGLONG HeartbeatQpc;
	ULONGLONG HeartbeatFrequency;
	ULONG ProducerPid;
	ULONG Flags;
	ULONGLONG PayloadBytes;
	ULONGLONG Reserved;
	ULONGLONG EndWriteSequence;
};
#pragma pack(pop)
static_assert(sizeof(FluxTransportHeader) == 104, "transport header prefix size");

FluxTransportReader::~FluxTransportReader()
{
	Close();
}

bool FluxTransportReader::GetTransportPath(wchar_t* path, size_t pathChars)
{
	if (!path || !pathChars)
		return false;
	DWORD overrideLength = GetEnvironmentVariableW(L"FLUXFORM_VCAM_TRANSPORT", path, (DWORD)pathChars);
	if (overrideLength != 0 && overrideLength < pathChars)
		return true;
	auto length = ExpandEnvironmentStringsW(L"%ProgramData%\\FLUXFORM\\vcam\\transport.bin", path, (DWORD)pathChars);
	return length != 0 && length < pathChars;
}

void FluxTransportReader::Close()
{
	if (_view)
	{
		UnmapViewOfFile((void*)_view);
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
	_size = 0;
}

bool FluxTransportReader::ProbeFormat(FluxTransportFormat& format)
{
	wchar_t path[MAX_PATH];
	if (!GetTransportPath(path, _countof(path)))
		return false;
	wil::unique_handle file(CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
		nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr));
	if (!file)
		return false;
	BYTE headerBytes[FLUXVCAM_TRANSPORT_HEADER_BYTES]{};
	DWORD read = 0;
	if (!ReadFile(file.get(), headerBytes, sizeof(headerBytes), &read, nullptr) || read < sizeof(headerBytes))
		return false;
	auto header = reinterpret_cast<const FluxTransportHeader*>(headerBytes);
	if (header->Magic != FLUXVCAM_TRANSPORT_MAGIC || header->Version != FLUXVCAM_TRANSPORT_VERSION ||
		header->Width < 2 || header->Height < 2 || header->Width > 8192 || header->Height > 8192 ||
		header->FpsNumerator == 0 || header->FpsDenominator == 0)
		return false;
	format.Width = header->Width;
	format.Height = header->Height;
	format.FpsNumerator = header->FpsNumerator;
	format.FpsDenominator = header->FpsDenominator;
	format.Present = true;
	return true;
}

bool FluxTransportReader::EnsureOpen(UINT width, UINT height)
{
	auto now = GetTickCount();
	if (_view)
		return true;
	if ((int)(now - _nextOpenAttempt) < 0)
		return false;

	wchar_t path[MAX_PATH];
	if (!GetTransportPath(path, _countof(path)))
	{
		_nextOpenAttempt = now + 500;
		return false;
	}

	Close();
	HANDLE file = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
		nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
	if (file == INVALID_HANDLE_VALUE)
	{
		_nextOpenAttempt = now + 500;
		return false;
	}
	LARGE_INTEGER size{};
	if (!GetFileSizeEx(file, &size) || size.QuadPart < (LONGLONG)FLUXVCAM_TRANSPORT_HEADER_BYTES)
	{
		CloseHandle(file);
		_nextOpenAttempt = now + 500;
		return false;
	}
	HANDLE mapping = CreateFileMappingW(file, nullptr, PAGE_READONLY, 0, 0, nullptr);
	if (!mapping)
	{
		CloseHandle(file);
		_nextOpenAttempt = now + 500;
		return false;
	}
	auto view = (const BYTE*)MapViewOfFile(mapping, FILE_MAP_READ, 0, 0, 0);
	if (!view)
	{
		CloseHandle(mapping);
		CloseHandle(file);
		_nextOpenAttempt = now + 500;
		return false;
	}

	_file = file;
	_mapping = mapping;
	_view = view;
	_size = (ULONGLONG)size.QuadPart;
	return true;
}

bool FluxTransportReader::ReadBgr24(UINT width, UINT height, BYTE* destination, size_t destinationBytes, bool* live)
{
	if (!destination)
		return false;
	const size_t payloadBytes = (size_t)width * 3u * height;
	if (live)
		*live = false;
	ZeroMemory(destination, destinationBytes);
	if (payloadBytes > destinationBytes || !EnsureOpen(width, height))
		return false;

	ULONGLONG expectedSize = FLUXVCAM_TRANSPORT_HEADER_BYTES + (ULONGLONG)payloadBytes;
	if (_size < expectedSize)
		return false;

	auto header = reinterpret_cast<const volatile FluxTransportHeader*>(_view);
	// Retry patience must exceed the longest possible write window: at
			// 1280x720 the 2.7MB payload copy into the file-backed mapping takes
			// ~6ms, so 4x1ms exhausted mid-write and needlessly emitted black
			// (measured live as the Discord flicker).  40ms covers the write
			// with wide margin while staying well inside one sample period.
			for (int attempt = 0; attempt < 40; attempt++)
	{
		ULONGLONG begin = header->WriteSequence;
		if ((begin & 1) != 0)
		{
			Sleep(1);
			continue;
		}

		ULONG magic = header->Magic;
		ULONG version = header->Version;
		ULONG state = header->State;
		ULONG frameWidth = header->Width;
		ULONG frameHeight = header->Height;
		ULONG stride = header->Stride;
		ULONGLONG heartbeatQpc = header->HeartbeatQpc;
		ULONGLONG heartbeatFrequency = header->HeartbeatFrequency;
		ULONGLONG storedBytes = header->PayloadBytes;
		BYTE local[4];
		(void)local;
		std::vector<BYTE> copy;
		if (state == FLUXVCAM_STATE_LIVE && frameWidth == width && frameHeight == height &&
			stride == width * 3u && storedBytes == payloadBytes)
		{
			copy.resize(payloadBytes);
			CopyMemory(copy.data(), _view + FLUXVCAM_TRANSPORT_HEADER_BYTES, payloadBytes);
		}
		MemoryBarrier();
		ULONGLONG end = header->EndWriteSequence;
		if (begin == end && magic == FLUXVCAM_TRANSPORT_MAGIC && version == FLUXVCAM_TRANSPORT_VERSION)
		{
			if (!heartbeatFrequency || !heartbeatQpc)
				return true;
			LARGE_INTEGER now{};
			QueryPerformanceCounter(&now);
			ULONGLONG elapsedTicks = now.QuadPart >= (LONGLONG)heartbeatQpc ? (ULONGLONG)now.QuadPart - heartbeatQpc : ~0ull;
			ULONGLONG elapsedMs = elapsedTicks == ~0ull ? ~0ull : elapsedTicks * 1000ull / heartbeatFrequency;
			if (elapsedMs <= FLUXVCAM_WATCHDOG_MILLISECONDS && state == FLUXVCAM_STATE_LIVE && !copy.empty())
			{
				CopyMemory(destination, copy.data(), payloadBytes);
				if (live)
					*live = true;
			}
			return true;
		}
	}
	return false;
}
