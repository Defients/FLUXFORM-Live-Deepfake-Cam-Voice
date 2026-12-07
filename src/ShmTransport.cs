using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Threading;

namespace Fluxform
{
    internal static class ShmProtocol
    {
        public const uint RingMagic = 0x46585348;          // "FXSH"
        public const uint SlotMagic = 0x58554C46;          // "FLUX"
        public const int ProtocolVersion = 1;
        public const int SlotCount = 4;
        public const int RingHeaderBytes = 64;
        public const int SlotHeaderBytes = 64;
        public const int NotifyBytes = 40;                 // kind=6 payload <IIqIIqq
        public const int JpegHeaderBytes = 40;             // kind=7 header <qIIqqII
        public const int PixelFormatBgr24 = 1;
        public const int MinPayloadBytes = 1280 * 720 * 3;
        public const int MaxPayloadBytes = 3840 * 2160 * 3;

        public const int SlotFree = 0, SlotWriting = 1, SlotReady = 2, SlotReading = 3;

        public const uint ProvSessionToken = 0x01;
        public const uint ProvSequenceMono = 0x02;
        public const uint ProvFaceDetected = 0x04;
        public const uint ProvSimswapInferred = 0x08;
        public const uint ProvComposited = 0x10;
        public const uint ProvPixelChanged = 0x20;
        public const uint ProvFreshDeadline = 0x40;
        public const uint ProvSynthetic = 0x80;
        public const uint ProvCosmetrixRendered = 0x100;
        public const uint ProvCameraBase = 0x200;
        public const uint ProvTrackingPassthrough = 0x400;
        public const uint ProvManualCamera = 0x800;
        public const uint ProvSplitReference = 0x1000;
        public const uint ProvReplaceRequired = 0x7F;
        public const uint ProvSyntheticRequired = 0xE2;
        public const uint ProvPassthroughRequired = ProvSessionToken | ProvSequenceMono |
            ProvFreshDeadline | ProvTrackingPassthrough;
        public const uint ProvManualCameraRequired = ProvSessionToken | ProvSequenceMono |
            ProvFreshDeadline | ProvCameraBase | ProvManualCamera;
        public const uint ProvSplitReferenceRequired = ProvSessionToken | ProvSequenceMono |
            ProvFreshDeadline | ProvCameraBase | ProvSplitReference;

        public static bool ProvenanceAccepted(uint provenance, uint required, bool allowTrackingPassthrough = false)
        {
            if ((provenance & required) == required) return true;
            if (required != ProvReplaceRequired) return false;
            if ((provenance & ProvSplitReference) != 0)
                return (provenance & ProvSplitReferenceRequired) == ProvSplitReferenceRequired;
            if ((provenance & ProvManualCamera) != 0)
                return (provenance & ProvManualCameraRequired) == ProvManualCameraRequired;
            if ((provenance & ProvCameraBase) != 0)
            {
                const uint cameraRequired = ProvSessionToken | ProvSequenceMono | ProvFreshDeadline | ProvCameraBase;
                return (provenance & cameraRequired) == cameraRequired;
            }
            return allowTrackingPassthrough && (provenance & ProvPassthroughRequired) == ProvPassthroughRequired;
        }

        public static int Align64(int value) { return (value + 63) & ~63; }

        public static int SlotPayloadBytes(int width, int height)
        {
            long needed = Math.Max((long)width * height * 3, MinPayloadBytes);
            if (needed > MaxPayloadBytes)
                throw new ArgumentOutOfRangeException("Requested capture mode exceeds the shared-memory capacity.");
            return Align64((int)needed);
        }

        public static long TotalBytes(int payloadBytes)
        {
            return RingHeaderBytes + (long)SlotCount * (SlotHeaderBytes + payloadBytes);
        }
    }

    internal static class Crc32
    {
        private static readonly uint[] table = Build();

        private static uint[] Build()
        {
            var result = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint crc = i;
                for (int bit = 0; bit < 8; bit++)
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
                result[i] = crc;
            }
            return result;
        }

        // zlib.crc32-compatible: pass the previous return value to chain calls.
        public static uint Append(uint crc, byte[] data, int offset, int length)
        {
            crc ^= 0xFFFFFFFF;
            int end = offset + length;
            for (int i = offset; i < end; i++)
                crc = table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFF;
        }

        public static uint Compute(byte[] data, int offset, int length)
        {
            return Append(0, data, offset, length);
        }
    }

    // One reusable frame buffer. BGR24 pixel bytes only; ownership moves between
    // the engine reader thread, the Studio UI thread and the Clean Output STA
    // thread via explicit release, never by concurrent access.
    internal sealed class PooledFrame
    {
        public byte[] Data;
        public int Length, Width, Height, Stride;
        public long Sequence;
        public int Generation;
        public uint Provenance;
        public System.Drawing.Bitmap Decoded;    // alternate payload for the JPEG path
        internal FrameBufferPool Pool;
        internal int refCount = 1;

        // Frames can be shared between the Studio pending slot and the Clean
        // Output STA queue; the buffer returns to the pool only after the last
        // owner releases.
        public void AddRef()
        {
            Interlocked.Increment(ref refCount);
        }

        public void Release()
        {
            if (Interlocked.Decrement(ref refCount) != 0) return;
            var pool = Pool;
            Pool = null;
            if (Decoded != null) { Decoded.Dispose(); Decoded = null; }
            if (pool != null) pool.Return(this);
        }
    }

    internal sealed class FrameBufferPool
    {
        private readonly PooledFrame[] buffers;
        private readonly bool[] free;
        private readonly object sync = new object();
        public int Capacity { get { return buffers.Length; } }

        public FrameBufferPool(int count, int payloadBytes)
        {
            buffers = new PooledFrame[count];
            free = new bool[count];
            for (int i = 0; i < count; i++)
            {
                buffers[i] = new PooledFrame { Data = new byte[payloadBytes], Pool = this };
                free[i] = true;
            }
        }

        public PooledFrame Rent()
        {
            lock (sync)
            {
                for (int i = 0; i < buffers.Length; i++)
                    if (free[i])
                    {
                        free[i] = false;
                        buffers[i].Pool = this;
                        buffers[i].refCount = 1;
                        return buffers[i];
                    }
                return null;
            }
        }

        internal void Return(PooledFrame frame)
        {
            lock (sync)
            {
                for (int i = 0; i < buffers.Length; i++)
                    if (ReferenceEquals(buffers[i], frame)) { free[i] = true; return; }
            }
        }

        public int FreeCount()
        {
            lock (sync)
            {
                int count = 0;
                foreach (bool slot in free) if (slot) count++;
                return count;
            }
        }
    }

    internal enum SlotReadResult { Accepted, Overwritten, Invalid, Abandoned, Busy }

    // Consumer side of the session-scoped ShmProtocol v1 ring. The mapping and
    // mutex are created before the worker is spawned; the named objects live
    // exactly as long as this instance.
    internal sealed class ShmRing : IDisposable
    {
        private MemoryMappedFile map;
        private MemoryMappedViewAccessor view;
        private MemoryMappedViewStream stream;
        private Mutex mutex;
        public string MapName { get; private set; }
        public string MutexName { get; private set; }
        public int SlotPayloadBytes { get; private set; }
        public int MaxWidth { get; private set; }
        public int MaxHeight { get; private set; }

        private long SlotOffset(int index)
        {
            return ShmProtocol.RingHeaderBytes + (long)index * (ShmProtocol.SlotHeaderBytes + SlotPayloadBytes);
        }

        public void Create(int width, int height)
        {
            string id = Guid.NewGuid().ToString("N");
            MapName = "Local\\fluxform-shm-" + id;
            MutexName = "Local\\fluxform-shmlock-" + id;
            SlotPayloadBytes = ShmProtocol.SlotPayloadBytes(width, height);
            MaxWidth = Math.Max(width, 1280);
            MaxHeight = Math.Max(height, 720);
            map = MemoryMappedFile.CreateNew(MapName, ShmProtocol.TotalBytes(SlotPayloadBytes),
                MemoryMappedFileAccess.ReadWrite, MemoryMappedFileOptions.None, HandleInheritability.None);
            view = map.CreateViewAccessor();
            stream = map.CreateViewStream(0, ShmProtocol.TotalBytes(SlotPayloadBytes),
                MemoryMappedFileAccess.ReadWrite);
            mutex = new Mutex(false, MutexName);
            view.Write(0, ShmProtocol.RingMagic);
            view.Write(4, (uint)ShmProtocol.ProtocolVersion);
            view.Write(8, (uint)ShmProtocol.SlotCount);
            view.Write(12, (uint)ShmProtocol.SlotHeaderBytes);
            view.Write(16, (uint)SlotPayloadBytes);
            view.Write(20, (uint)MaxWidth);
            view.Write(24, (uint)MaxHeight);
            view.Write(28, (uint)ShmProtocol.PixelFormatBgr24);
            for (int i = 0; i < ShmProtocol.SlotCount; i++)
                view.Write(32 + i * 4, (uint)ShmProtocol.SlotFree);
            view.Write(48, Stopwatch.Frequency);
            view.Write(56, (long)0);
        }

        public uint SlotState(int index) { return view.ReadUInt32(32 + index * 4); }
        private void SetSlotState(int index, uint state) { view.Write(32 + index * 4, state); }

        private bool Acquire(int waitMs)
        {
            try { return mutex.WaitOne(waitMs); }
            catch (AbandonedMutexException) { throw; }
        }

        // Consumer steps 3-7: verify header under the mutex, mark READING, copy
        // outside the mutex, then mark FREE. Returns the pooled frame filled
        // with verified contiguous BGR24 pixels on Accepted.
        public SlotReadResult ReadSlot(int slotIndex, uint writeSeq, long frameSequence,
                                       int revision, int generation, uint avatarGeneration,
                                       uint requiredProvenance, PooledFrame frame, out double copyMs,
                                       bool allowTrackingPassthrough = false)
        {
            copyMs = 0;
            bool held;
            try { held = Acquire(20); }
            catch (AbandonedMutexException) { return SlotReadResult.Abandoned; }
            if (!held) return SlotReadResult.Busy;
            int width, height, stride;
            uint checksum;
            try
            {
                if (SlotState(slotIndex) != ShmProtocol.SlotReady) return SlotReadResult.Overwritten;
                long at = SlotOffset(slotIndex);
                uint magic = view.ReadUInt32(at);
                uint seq = view.ReadUInt32(at + 4);
                int slotRevision = view.ReadInt32(at + 8);
                int slotGeneration = view.ReadInt32(at + 12);
                width = view.ReadInt32(at + 16);
                height = view.ReadInt32(at + 20);
                stride = view.ReadInt32(at + 24);
                checksum = view.ReadUInt32(at + 28);
                long slotCapture = view.ReadInt64(at + 40);
                long slotFrame = view.ReadInt64(at + 48);
                uint slotAvatar = view.ReadUInt32(at + 56);
                uint provenance = view.ReadUInt32(at + 60);
                if (seq != writeSeq || slotFrame != frameSequence) return SlotReadResult.Overwritten;
                if (magic != ShmProtocol.SlotMagic || slotRevision != revision ||
                    slotGeneration != generation || slotAvatar != avatarGeneration ||
                    slotCapture == 0) return SlotReadResult.Invalid;
                if (width <= 0 || width > MaxWidth || height <= 0 || height > MaxHeight ||
                    stride != width * 3 || (long)width * height * 3 > SlotPayloadBytes)
                    return SlotReadResult.Invalid;
                if (!ShmProtocol.ProvenanceAccepted(provenance, requiredProvenance, allowTrackingPassthrough))
                    return SlotReadResult.Invalid;
                SetSlotState(slotIndex, ShmProtocol.SlotReading);
                frame.Width = width; frame.Height = height; frame.Stride = stride;
                frame.Sequence = frameSequence; frame.Generation = generation; frame.Provenance = provenance;
                frame.Length = stride * height;
            }
            finally { mutex.ReleaseMutex(); }
            long started = Stopwatch.GetTimestamp();
            stream.Position = SlotOffset(slotIndex) + ShmProtocol.SlotHeaderBytes;
            int remaining = frame.Length, offset = 0;
            while (remaining > 0)
            {
                int got = stream.Read(frame.Data, offset, remaining);
                if (got <= 0) break;
                offset += got;
                remaining -= got;
            }
            uint actual = Crc32.Compute(frame.Data, 0, stride);
            int middle = height / 2;
            actual = Crc32.Append(actual, frame.Data, middle * stride, stride);
            actual = Crc32.Append(actual, frame.Data, (height - 1) * stride, stride);
            copyMs = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            bool valid = remaining == 0 && actual == checksum;
            try { held = Acquire(20); }
            catch (AbandonedMutexException) { return SlotReadResult.Abandoned; }
            if (!held) return SlotReadResult.Invalid;
            try
            {
                if (SlotState(slotIndex) != ShmProtocol.SlotReading ||
                    view.ReadUInt32(SlotOffset(slotIndex) + 4) != writeSeq)
                    return SlotReadResult.Overwritten;
                SetSlotState(slotIndex, ShmProtocol.SlotFree);
            }
            finally { mutex.ReleaseMutex(); }
            return valid ? SlotReadResult.Accepted : SlotReadResult.Invalid;
        }

        // Test hooks for the alpha1 adversarial suite: forge slot contents and
        // states exactly as a producer would leave them.
        internal void WriteRingForTest(int slotStates0, int slotStates1, int slotStates2, int slotStates3)
        {
            view.Write(32, (uint)slotStates0); view.Write(36, (uint)slotStates1);
            view.Write(40, (uint)slotStates2); view.Write(44, (uint)slotStates3);
        }

        internal void WriteSlotForTest(int index, uint magic, uint writeSeq, int revision, int generation,
                                       int width, int height, int stride, uint checksum, long captureQpc,
                                       long frameSequence, uint avatarGeneration, uint provenance, byte[] payload)
        {
            long at = SlotOffset(index);
            view.Write(at, magic); view.Write(at + 4, writeSeq); view.Write(at + 8, revision);
            view.Write(at + 12, generation); view.Write(at + 16, width); view.Write(at + 20, height);
            view.Write(at + 24, stride); view.Write(at + 28, checksum); view.Write(at + 32, (double)1.0);
            view.Write(at + 40, captureQpc); view.Write(at + 48, frameSequence);
            view.Write(at + 56, avatarGeneration); view.Write(at + 60, provenance);
            if (payload != null)
                view.WriteArray(at + ShmProtocol.SlotHeaderBytes, payload, 0, payload.Length);
        }

        internal void ReleaseSlotForTest(int index)
        {
            SetSlotState(index, ShmProtocol.SlotFree);
        }

        public void Dispose()
        {
            if (stream != null) { stream.Dispose(); stream = null; }
            if (view != null) { view.Dispose(); view = null; }
            if (map != null) { map.Dispose(); map = null; }
            if (mutex != null) { mutex.Dispose(); mutex = null; }
        }
    }

    // In-process adversarial harness for --alpha1-test. Forges slot contents
    // exactly as the Python producer would leave them, then drives the real
    // consumer path in ReadSlot.
    internal static class ShmSelfTest
    {
        private static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("SHM self-test failed: " + name);
        }

        private static uint Checksum(byte[] data, int stride, int height)
        {
            uint crc = Crc32.Compute(data, 0, stride);
            crc = Crc32.Append(crc, data, (height / 2) * stride, stride);
            return Crc32.Append(crc, data, (height - 1) * stride, stride);
        }

        public static void Run()
        {
            Check(ShmProtocol.Align64(1) == 64 && ShmProtocol.Align64(64) == 64 &&
                ShmProtocol.Align64(65) == 128, "align64");
            Check(Crc32.Compute(Encoding.ASCII.GetBytes("123456789"), 0, 9) == 0xCBF43926u, "crc32-answer");
            Check(ShmProtocol.SlotPayloadBytes(640, 480) == ShmProtocol.MinPayloadBytes, "slot-min");
            Check(ShmProtocol.TotalBytes(64) == 64 + 4 * 128L, "total-bytes");
            bool threw = false;
            try { ShmProtocol.SlotPayloadBytes(8192, 8192); }
            catch (ArgumentOutOfRangeException) { threw = true; }
            Check(threw, "slot-cap");

            const uint Prov = ShmProtocol.ProvSyntheticRequired;
            const int Revision = 5, Generation = 7;
            const int Width = 8, Height = 4, Bytes = Width * Height * 3;
            var payload = new byte[Bytes];
            for (int i = 0; i < Bytes; i++) payload[i] = (byte)(i * 7 + 3);

            var pool = new FrameBufferPool(4, ShmProtocol.MinPayloadBytes);
            using (var ring = new ShmRing())
            {
                ring.Create(640, 480);
                Check(ring.MapName.StartsWith("Local\\fluxform-shm-"), "map-name");
                Check(ring.MutexName.StartsWith("Local\\fluxform-shmlock-"), "mutex-name");
                Check(ring.MaxWidth == 1280 && ring.MaxHeight == 720, "max-dims");
                for (int i = 0; i < 4; i++)
                    Check(ring.SlotState(i) == ShmProtocol.SlotFree, "initial-free-" + i);

                double copy;
                var frame = pool.Rent();
                ring.WriteSlotForTest(0, ShmProtocol.SlotMagic, 1, Revision, Generation,
                    Width, Height, Width * 3, Checksum(payload, Width * 3, Height), 1000, 9, 0, Prov, payload);
                ring.WriteRingForTest(ShmProtocol.SlotReady, 0, 0, 0);
                Check(ring.ReadSlot(0, 1, 9, Revision, Generation, 0, Prov, frame, out copy) ==
                    SlotReadResult.Accepted, "accept");
                for (int i = 0; i < Bytes; i++) Check(frame.Data[i] == payload[i], "pixel-" + i);
                Check(frame.Width == Width && frame.Height == Height && frame.Sequence == 9, "frame-meta");
                Check(ring.SlotState(0) == ShmProtocol.SlotFree, "free-after-read");
                frame.Release();

                // Superseded WriteSeq -> Overwritten.
                frame = pool.Rent();
                ring.WriteSlotForTest(0, ShmProtocol.SlotMagic, 2, Revision, Generation,
                    Width, Height, Width * 3, Checksum(payload, Width * 3, Height), 2000, 12, 0, Prov, payload);
                ring.WriteRingForTest(ShmProtocol.SlotReady, 0, 0, 0);
                Check(ring.ReadSlot(0, 1, 9, Revision, Generation, 0, Prov, frame, out copy) ==
                    SlotReadResult.Overwritten, "superseded");
                ring.ReleaseSlotForTest(0);
                frame.Release();

                // Bad magic -> Invalid; bad stride -> Invalid; oversized dims -> Invalid.
                frame = pool.Rent();
                ring.WriteSlotForTest(0, 0xDEADBEEF, 3, Revision, Generation,
                    Width, Height, Width * 3, 0, 3000, 15, 0, Prov, payload);
                ring.WriteRingForTest(ShmProtocol.SlotReady, 0, 0, 0);
                Check(ring.ReadSlot(0, 3, 15, Revision, Generation, 0, Prov, frame, out copy) ==
                    SlotReadResult.Invalid, "bad-magic");
                ring.WriteSlotForTest(0, ShmProtocol.SlotMagic, 4, Revision, Generation,
                    Width, Height, 1, 0, 3000, 18, 0, Prov, payload);
                Check(ring.ReadSlot(0, 4, 18, Revision, Generation, 0, Prov, frame, out copy) ==
                    SlotReadResult.Invalid, "bad-stride");
                ring.WriteSlotForTest(0, ShmProtocol.SlotMagic, 5, Revision, Generation,
                    99999, 99999, 99999 * 3, 0, 3000, 21, 0, Prov, payload);
                Check(ring.ReadSlot(0, 5, 21, Revision, Generation, 0, Prov, frame, out copy) ==
                    SlotReadResult.Invalid, "bad-dims");
                ring.ReleaseSlotForTest(0);
                frame.Release();

                // Obsolete generation -> Invalid. Wrong avatar generation -> Invalid.
                frame = pool.Rent();
                ring.WriteSlotForTest(0, ShmProtocol.SlotMagic, 6, Revision, 6,
                    Width, Height, Width * 3, 0, 3000, 24, 0, Prov, payload);
                ring.WriteRingForTest(ShmProtocol.SlotReady, 0, 0, 0);
                Check(ring.ReadSlot(0, 6, 24, Revision, Generation, 0, Prov, frame, out copy) ==
                    SlotReadResult.Invalid, "stale-generation");
                ring.WriteSlotForTest(0, ShmProtocol.SlotMagic, 7, Revision, Generation,
                    Width, Height, Width * 3, 0, 3000, 27, 9, Prov, payload);
                ring.WriteRingForTest(ShmProtocol.SlotReady, 0, 0, 0);
                Check(ring.ReadSlot(0, 7, 27, Revision, Generation, 0, Prov, frame, out copy) ==
                    SlotReadResult.Invalid, "bad-avatar");
                ring.ReleaseSlotForTest(0);
                frame.Release();

                // Missing provenance bits -> Invalid.
                frame = pool.Rent();
                ring.WriteSlotForTest(0, ShmProtocol.SlotMagic, 8, Revision, Generation,
                    Width, Height, Width * 3, 0, 3000, 30, 0, Prov & ~ShmProtocol.ProvPixelChanged, payload);
                ring.WriteRingForTest(ShmProtocol.SlotReady, 0, 0, 0);
                Check(ring.ReadSlot(0, 8, 30, Revision, Generation, 0, Prov, frame, out copy) ==
                    SlotReadResult.Invalid, "missing-provenance");
                ring.ReleaseSlotForTest(0);
                frame.Release();

                // Live-camera passthrough provenance is accepted only for replace-mode
                // output when the shell policy explicitly allows it.
                const uint PassProv = ShmProtocol.ProvPassthroughRequired;
                Check(!ShmProtocol.ProvenanceAccepted(PassProv, ShmProtocol.ProvReplaceRequired),
                    "passthrough-rejected-by-default");
                Check(ShmProtocol.ProvenanceAccepted(PassProv, ShmProtocol.ProvReplaceRequired, true),
                    "passthrough-accepted-when-allowed");
                Check(!ShmProtocol.ProvenanceAccepted(PassProv, ShmProtocol.ProvSyntheticRequired, true),
                    "passthrough-never-synthetic");
                Check(!ShmProtocol.ProvenanceAccepted(PassProv & ~ShmProtocol.ProvSessionToken,
                    ShmProtocol.ProvReplaceRequired, true), "passthrough-missing-session");
                const uint ManualProv = ShmProtocol.ProvManualCameraRequired;
                Check(ShmProtocol.ProvenanceAccepted(ManualProv, ShmProtocol.ProvReplaceRequired),
                    "manual-camera-accepted-for-replace");
                Check(!ShmProtocol.ProvenanceAccepted(ManualProv & ~ShmProtocol.ProvCameraBase,
                    ShmProtocol.ProvReplaceRequired), "manual-camera-missing-camera-base");
                Check(!ShmProtocol.ProvenanceAccepted(ManualProv & ~ShmProtocol.ProvFreshDeadline,
                    ShmProtocol.ProvReplaceRequired), "manual-camera-missing-freshness");
                Check(!ShmProtocol.ProvenanceAccepted(ManualProv, ShmProtocol.ProvSyntheticRequired),
                    "manual-camera-never-synthetic");
                frame = pool.Rent();
                ring.WriteSlotForTest(0, ShmProtocol.SlotMagic, 11, Revision, Generation,
                    Width, Height, Width * 3, Checksum(payload, Width * 3, Height), 3000, 39, 0, PassProv, payload);
                ring.WriteRingForTest(ShmProtocol.SlotReady, 0, 0, 0);
                Check(ring.ReadSlot(0, 11, 39, Revision, Generation, 0, ShmProtocol.ProvReplaceRequired,
                    frame, out copy) == SlotReadResult.Invalid, "passthrough-slot-rejected");
                Check(ring.ReadSlot(0, 11, 39, Revision, Generation, 0, ShmProtocol.ProvReplaceRequired,
                    frame, out copy, true) == SlotReadResult.Accepted, "passthrough-slot-accepted");
                ring.ReleaseSlotForTest(0);
                frame.Release();

                // Corrupted payload (checksum mismatch) -> Invalid.
                var torn = (byte[])payload.Clone();
                torn[5] ^= 0xFF;
                frame = pool.Rent();
                ring.WriteSlotForTest(0, ShmProtocol.SlotMagic, 9, Revision, Generation,
                    Width, Height, Width * 3, Checksum(payload, Width * 3, Height), 3000, 33, 0, Prov, torn);
                ring.WriteRingForTest(ShmProtocol.SlotReady, 0, 0, 0);
                Check(ring.ReadSlot(0, 9, 33, Revision, Generation, 0, Prov, frame, out copy) ==
                    SlotReadResult.Invalid, "torn-payload");
                ring.ReleaseSlotForTest(0);
                frame.Release();

                // Slot still WRITING -> Overwritten (superseded before ready).
                frame = pool.Rent();
                ring.WriteRingForTest(ShmProtocol.SlotWriting, 0, 0, 0);
                Check(ring.ReadSlot(0, 9, 33, Revision, Generation, 0, Prov, frame, out copy) ==
                    SlotReadResult.Overwritten, "writing-state");
                ring.ReleaseSlotForTest(0);
                frame.Release();

                // Worker dies holding the mutex -> Abandoned fail-closed, no deadlock.
                var dropper = new Mutex(false, ring.MutexName);
                var killer = new Thread(() => { dropper.WaitOne(5000); }) { IsBackground = true };
                killer.Start();
                Check(killer.Join(5000) && !killer.IsAlive, "abandon-setup");
                frame = pool.Rent();
                ring.WriteRingForTest(ShmProtocol.SlotReady, 0, 0, 0);
                ring.WriteSlotForTest(0, ShmProtocol.SlotMagic, 10, Revision, Generation,
                    Width, Height, Width * 3, Checksum(payload, Width * 3, Height), 4000, 36, 0, Prov, payload);
                Check(ring.ReadSlot(0, 10, 36, Revision, Generation, 0, Prov, frame, out copy) ==
                    SlotReadResult.Abandoned, "abandoned-mutex");
                ring.ReleaseSlotForTest(0);
                frame.Release();

                // Pool exhaustion -> Rent() returns null (caller falls back / counts drop).
                var held = new PooledFrame[4];
                for (int i = 0; i < 4; i++) held[i] = pool.Rent();
                Check(pool.Rent() == null, "pool-drain free=" + pool.FreeCount());
                for (int i = 0; i < 4; i++) if (held[i] != null) held[i].Release();
                Check(pool.FreeCount() == 4, "pool-return free=" + pool.FreeCount());
            }
        }
    }
}
