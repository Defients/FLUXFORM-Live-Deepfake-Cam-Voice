// FLUXFORM virtual camera — in-process session host.
//
// The proof topology used a separate FluxformVcamCtl --host process to own the
// MFCreateVirtualCamera session.  Product hosting creates the session camera
// inside FLUXFORM.exe itself: the camera device is invalidated by Frame Server
// when the owning process dies (proven behavior in the proof matrix), and no
// orphan process can exist because there is no separate process.  The transport
// watchdog remains as defense in depth beneath the device-invalidation law.

using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Fluxform
{
    internal sealed class VirtualCameraHost
    {
        internal const string CameraName = "FLUXFORM Camera";
        // CLSID_FluxformVcam — the HKLM-registered media source COM class.
        private const string SourceClsid = "{16fa6ed9-fbc6-4ded-81eb-93f6d1f71437}";

        private const int MFVirtualCameraTypeSoftwareCameraSource = 0;
        private const int MFVirtualCameraLifetimeSession = 0;
        private const int MFVirtualCameraAccessCurrentUser = 0;

        [DllImport("mfsensorgroup.dll", CharSet = CharSet.Unicode)]
        private static extern int MFCreateVirtualCamera(
            int type, int lifetime, int access,
            string friendlyName, string sourceId,
            IntPtr categories, uint categoryCount,
            out IntPtr virtualCamera);

        [DllImport("mfplat.dll")]
        private static extern int MFStartup(int version, int flags);

        [DllImport("mfplat.dll")]
        private static extern int MFShutdown();

        [DllImport("ole32.dll")]
        private static extern int CoInitializeEx(IntPtr reserved, int coinit);

        [DllImport("ole32.dll")]
        private static extern void CoUninitialize();

        private const int MF_VERSION = 0x00020070;
        private const int MFSTARTUP_FULL = 0;
        private const int COINIT_MULTITHREADED = 0;

        // IMFVirtualCamera : IMFAttributes : IUnknown.
        // Only Start/Stop/Remove/Shutdown are ever invoked; the attribute
        // methods exist solely to hold correct vtable slots.
        [ComImport, Guid("1C08A864-EF6C-4C75-AF59-5F2D68DA9563"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMFVirtualCamera
        {
            // IMFAttributes slots 0-29 (never invoked; order is what matters).
            void GetItem(); void GetItemType(); void CompareItem(); void Compare();
            void GetUINT32(); void GetUINT64(); void GetDouble(); void GetGUID();
            void GetStringLength(); void GetString(); void GetAllocatedString();
            void GetBlobSize(); void GetBlob(); void GetAllocatedBlob(); void GetUnknown();
            void SetItem(); void DeleteItem(); void DeleteAllItems();
            void SetUINT32(); void SetUINT64(); void SetDouble(); void SetGUID();
            void SetString(); void SetBlob(); void SetUnknown();
            void LockStore(); void UnlockStore(); void GetCount(); void GetItemByIndex();
            void CopyAllItems();
            // IMFVirtualCamera methods.
            void AddDeviceSourceInfo();
            void AddProperty();
            void AddRegistryEntry();
            [PreserveSig] int Start(IntPtr callback);
            [PreserveSig] int Stop();
            [PreserveSig] int Remove();
            void GetMediaSource();
            void SendCameraProperty();
            void CreateSyncEvent();
            void CreateSyncSemaphore();
            [PreserveSig] int Shutdown();
        }

        private IntPtr vcamPtr;
        private IMFVirtualCamera vcam;
        private bool mfStarted;
        private bool comInitialized;
        private string failure;
        public string Failure { get { return failure; } }

        public bool Start()
        {
            if (vcam != null) return true;
            try
            {
                // COM/MF initialization on the calling thread; the sink calls this
                // from its dedicated worker thread, which lives as long as the host.
                // Initialize COM once even across host-start retries — every successful
                // CoInitializeEx call increments a per-thread reference count.
                if (!comInitialized) comInitialized = CoInitializeEx(IntPtr.Zero, COINIT_MULTITHREADED) >= 0;
                int hr = MFStartup(MF_VERSION, MFSTARTUP_FULL);
                if (hr < 0)
                {
                    failure = "MFStartup 0x" + hr.ToString("x8");
                    Cleanup();
                    return false;
                }
                mfStarted = true;
                IntPtr raw;
                hr = MFCreateVirtualCamera(
                    MFVirtualCameraTypeSoftwareCameraSource,
                    MFVirtualCameraLifetimeSession,
                    MFVirtualCameraAccessCurrentUser,
                    CameraName, SourceClsid,
                    IntPtr.Zero, 0, out raw);
                if (hr < 0)
                {
                    failure = "MFCreateVirtualCamera 0x" + hr.ToString("x8");
                    Cleanup();
                    return false;
                }
                vcamPtr = raw;
                vcam = (IMFVirtualCamera)Marshal.GetObjectForIUnknown(raw);
                hr = vcam.Start(IntPtr.Zero);
                if (hr < 0)
                {
                    failure = "IMFVirtualCamera::Start 0x" + hr.ToString("x8");
                    Cleanup();
                    return false;
                }
                return true;
            }
            catch (Exception error)
            {
                failure = error.Message;
                Cleanup();
                return false;
            }
        }

        public void Stop()
        {
            if (vcam == null) return;
            try { vcam.Remove(); } catch (Exception) { }
            Cleanup();
        }

        private void Cleanup()
        {
            var local = vcam;
            vcam = null;
            if (local != null)
            {
                try { Marshal.FinalReleaseComObject(local); } catch (Exception) { }
            }
            if (vcamPtr != IntPtr.Zero)
            {
                try { Marshal.Release(vcamPtr); } catch (Exception) { }
                vcamPtr = IntPtr.Zero;
            }
            if (mfStarted)
            {
                mfStarted = false;
                try { MFShutdown(); } catch (Exception) { }
            }
            if (comInitialized)
            {
                comInitialized = false;
                try { CoUninitialize(); } catch (Exception) { }
            }
        }
    }
}
