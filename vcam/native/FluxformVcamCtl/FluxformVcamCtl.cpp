#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfvirtualcamera.h>
#include <cstdio>
#include <cstdint>
#include <vector>
#include <cstring>
#include "../shared/FluxTransportWriter.h"

#pragma comment(lib, "mfsensorgroup.lib")
#pragma comment(lib, "mfplat.lib")
#pragma comment(lib, "mfuuid.lib")
#pragma comment(lib, "ole32.lib")

// 16fa6ed9-fbc6-4ded-81eb-93f6d1f71437 — FLUXFORM-owned, do not reuse sample CLSIDs.
static const GUID CLSID_FluxformVcam =
{ 0x16fa6ed9, 0xfbc6, 0x4ded, { 0x81, 0xeb, 0x93, 0xf6, 0xd1, 0xf7, 0x14, 0x37 } };

static volatile bool g_stop = false;

static BOOL WINAPI ConsoleCtrlHandler(DWORD type)
{
	if (type == CTRL_C_EVENT || type == CTRL_BREAK_EVENT || type == CTRL_CLOSE_EVENT)
	{
		g_stop = true;
		return TRUE;
	}
	return FALSE;
}

static void Usage()
{
	wprintf(L"FluxformVcamCtl --run [--width N] [--height N] [--fps N]\n");
	wprintf(L"--run creates a session virtual camera and writes a deterministic validation pattern. --host only owns the camera session; frame transport is owned by FLUXFORM.\n");
	wprintf(L"The DLL must already be registered elevated with regsvr32 FluxformVcamSource.dll.\n");
}

static bool ArgValue(int argc, wchar_t** argv, const wchar_t* name, uint32_t& value)
{
	for (int i = 0; i + 1 < argc; i++)
	{
		if (_wcsicmp(argv[i], name) == 0)
		{
			value = (uint32_t)_wtoi(argv[i + 1]);
			return true;
		}
	}
	return false;
}

static void WriteValidationPattern(uint32_t width, uint32_t height, uint64_t frame, std::vector<uint8_t>& pixels)
{
	const uint32_t barX = (uint32_t)((frame * 8) % width);
	for (uint32_t y = 0; y < height; y++)
	{
		for (uint32_t x = 0; x < width; x++)
		{
			size_t o = ((size_t)y * width + x) * 3;
			bool bar = x >= barX && x < barX + 16;
			pixels[o + 0] = (uint8_t)(bar ? 255 : (x * 255 / width));
			pixels[o + 1] = (uint8_t)(bar ? 255 : (y * 255 / height));
			pixels[o + 2] = (uint8_t)(bar ? 255 : 32);
		}
	}
}

int wmain(int argc, wchar_t** argv)
{
	bool run = false, host = false, writeOnly = false;
	for (int i = 1; i < argc; i++)
	{
		if (_wcsicmp(argv[i], L"--run") == 0)
			run = true;
		if (_wcsicmp(argv[i], L"--host") == 0)
			host = true;
		if (_wcsicmp(argv[i], L"--write-only") == 0)
			writeOnly = true;
	}
	if (!run && !host && !writeOnly)
	{
		Usage();
		return 2;
	}

	uint32_t width = 1280, height = 720, fps = 30;
	ArgValue(argc, argv, L"--width", width);
	ArgValue(argc, argv, L"--height", height);
	ArgValue(argc, argv, L"--fps", fps);
	if (width < 2 || height < 2 || fps == 0 || width > 8192 || height > 8192)
	{
		fwprintf(stderr, L"Invalid dimensions or frame rate.\n");
		return 2;
	}

	FluxTransportWriter writer;
	if (!writer.Create(width, height, fps, 1))
	{
		fwprintf(stderr, L"Failed to create transport. error=%lu\n", GetLastError());
		return 1;
	}

	if (writeOnly)
	{
		wprintf(L"FLUXFORM transport writer proof running at %lux%lu@%lu. Press Ctrl+C to stop; kill the process to test watchdog black.\n", width, height, fps);
		SetConsoleCtrlHandler(ConsoleCtrlHandler, TRUE);
		std::vector<uint8_t> pixels((size_t)width * 3u * height);
		uint64_t frame = 0;
		DWORD frameMs = max(1u, 1000u / fps);
		while (!g_stop)
		{
			WriteValidationPattern(width, height, frame, pixels);
			writer.WriteFrame(pixels.data(), pixels.size(), frame, 0);
			writer.Heartbeat();
			frame++;
			Sleep(frameMs);
		}
		writer.WriteBlack();
		writer.Close();
		return 0;
	}

	HRESULT hr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
	if (FAILED(hr))
	{
		fwprintf(stderr, L"CoInitializeEx failed: 0x%08lx\n", hr);
		return 1;
	}
	hr = MFStartup(MF_VERSION);
	if (FAILED(hr))
	{
		fwprintf(stderr, L"MFStartup failed: 0x%08lx\n", hr);
		CoUninitialize();
		return 1;
	}

	wchar_t clsidText[64]{};
	StringFromGUID2(CLSID_FluxformVcam, clsidText, _countof(clsidText));
	IMFVirtualCamera* vcam = nullptr;
	hr = MFCreateVirtualCamera(
		MFVirtualCameraType_SoftwareCameraSource,
		MFVirtualCameraLifetime_Session,
		MFVirtualCameraAccess_CurrentUser,
		L"FLUXFORM Camera",
		clsidText,
		nullptr,
		0,
		&vcam);
	if (FAILED(hr))
	{
		fwprintf(stderr, L"MFCreateVirtualCamera failed: 0x%08lx. Is FluxformVcamSource.dll registered in HKLM and readable by Frame Server?\n", hr);
		MFShutdown();
		CoUninitialize();
		return 1;
	}

	hr = vcam->Start(nullptr);
	if (FAILED(hr))
	{
		fwprintf(stderr, L"IMFVirtualCamera::Start failed: 0x%08lx. Check service-readable DLL path and registration.\n", hr);
		vcam->Remove();
		vcam->Release();
		MFShutdown();
		CoUninitialize();
		return 1;
	}

	wprintf(L"FLUXFORM Camera proof session running at %lux%lu@%lu. Press Ctrl+C to stop; kill the process to test watchdog black.\n", width, height, fps);
	SetConsoleCtrlHandler(ConsoleCtrlHandler, TRUE);
	std::vector<uint8_t> pixels((size_t)width * 3u * height);
	uint64_t frame = 0;
	DWORD frameMs = max(1u, 1000u / fps);
	while (!g_stop)
	{
		if (!host)
		{
			WriteValidationPattern(width, height, frame, pixels);
			writer.WriteFrame(pixels.data(), pixels.size(), frame, 0);
			writer.Heartbeat();
			frame++;
		}
		Sleep(frameMs);
	}

	writer.WriteBlack();
	writer.Heartbeat();
	vcam->Remove();
	vcam->Release();
	MFShutdown();
	CoUninitialize();
	writer.Close();
	wprintf(L"stopped\n");
	return 0;
}
