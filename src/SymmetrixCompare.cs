using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Fluxform
{
    internal enum SymmetrixCompareLifecycleState
    {
        Empty,
        Ready,
        Holding
    }

    // Facts are supplied by the host at the moment of capture or hold.  The
    // controller deliberately has no Engine, Studio, output-sink, profile or
    // preference dependency: the frozen reference is session memory only, and
    // this type can never route it anywhere but the local paint surface.
    internal sealed class SymmetrixCompareFrameFacts
    {
        public SymmetrixCompareFrameFacts()
        {
            BitmapCurrent = true;
            EngineRunning = true;
            SameEngineSession = true;
            VerifiedOutput = true;
            RequireAcknowledgement = true;
            FrameDeadlineQpc = long.MaxValue;
            CaptureDeadlineQpc = long.MaxValue;
            FrameGeneration = 1;
            ExpectedFrameGeneration = 1;
            FrameRevision = 1;
            RequestedRevision = 1;
            AppliedRevision = 1;
            AvatarGeneration = 1;
            ExpectedAvatarGeneration = 1;
        }

        public Bitmap Bitmap { get; set; }
        public bool BitmapCurrent { get; set; }
        public bool EngineRunning { get; set; }
        public bool SameEngineSession { get; set; }
        public bool Applying { get; set; }
        public bool HeldFrame { get; set; }
        public bool PassthroughFrame { get; set; }
        public bool ManualCameraFrame { get; set; }
        public bool SyntheticOrDemo { get; set; }
        public bool IdentityTransition { get; set; }
        public bool ProgramBlack { get; set; }
        public bool UncertainOutput { get; set; }
        public bool VerifiedOutput { get; set; }
        public bool RequireAcknowledgement { get; set; }
        public long NowQpc { get; set; }
        public long FrameDeadlineQpc { get; set; }
        public long CaptureDeadlineQpc { get; set; }
        public long FrameSequence { get; set; }
        public int FrameGeneration { get; set; }
        public int ExpectedFrameGeneration { get; set; }
        public int FrameRevision { get; set; }
        public int RequestedRevision { get; set; }
        public int AppliedRevision { get; set; }
        public uint AvatarGeneration { get; set; }
        public uint ExpectedAvatarGeneration { get; set; }
    }

    internal enum SymmetrixCompareInvalidationReason
    {
        None,
        OperatorReleased,
        IdentityOrAvatarChange,
        EngineSessionChange,
        TrackingOrVerificationLost,
        PassthroughOrManualCamera,
        OutputHardInvalidation,
        PrivacyInterlock,
        ExpiredOrStaleFrame,
        ReplacementCapture,
        Disposed
    }

    internal sealed class SymmetrixCompareController : IDisposable
    {
        private readonly object sync = new object();
        private Bitmap reference;
        private SymmetrixCompareLifecycleState state = SymmetrixCompareLifecycleState.Empty;
        private long referenceSignature;
        private int referenceRevision, referenceGeneration;
        private uint referenceAvatarGeneration;
        private long referenceSequence;
        private long referenceCapturedAtQpc;
        private bool disposed;

        public SymmetrixCompareLifecycleState State { get { lock (sync) return state; } }
        public bool Holding { get { lock (sync) return state == SymmetrixCompareLifecycleState.Holding && reference != null; } }
        public bool HasReference { get { lock (sync) return reference != null; } }
        public long ReferenceSignature { get { lock (sync) return referenceSignature; } }
        public int ReferenceWidth { get { lock (sync) return reference == null ? 0 : reference.Width; } }
        public int ReferenceHeight { get { lock (sync) return reference == null ? 0 : reference.Height; } }
        public int ReferenceRevision { get { lock (sync) return referenceRevision; } }
        public int ReferenceGeneration { get { lock (sync) return referenceGeneration; } }
        public uint ReferenceAvatarGeneration { get { lock (sync) return referenceAvatarGeneration; } }
        public long ReferenceSequence { get { lock (sync) return referenceSequence; } }
        public long ReferenceCapturedAtQpc { get { lock (sync) return referenceCapturedAtQpc; } }
        public SymmetrixCompareInvalidationReason LastInvalidationReason { get; private set; }

        private static string ValidateLiveFrame(SymmetrixCompareFrameFacts facts, bool forHold)
        {
            if (facts == null) return "No live frame facts are available.";
            string subject = forHold ? "The current result" : "The comparison reference";
            if (facts.Bitmap == null || facts.Bitmap.Width <= 0 || facts.Bitmap.Height <= 0 || !facts.BitmapCurrent)
                return subject + " is not a current bitmap frame.";
            if (!facts.EngineRunning || !facts.SameEngineSession)
                return subject + " does not belong to the current engine session.";
            if (facts.SyntheticOrDemo)
                return "Demo and synthetic input cannot be used for an authored-before comparison.";
            if (facts.Applying)
                return subject + " is uncertain while an edit application is in flight.";
            if (facts.HeldFrame)
                return subject + " is a held frame rather than a fresh verified transformation.";
            if (facts.PassthroughFrame || facts.ManualCameraFrame)
                return subject + " is raw camera or passthrough imagery, not authored transformed output.";
            if (facts.IdentityTransition)
                return subject + " is inside an identity transition.";
            if (facts.ProgramBlack || facts.UncertainOutput || !facts.VerifiedOutput)
                return subject + " is black, uncertain or unverified.";
            if (facts.NowQpc >= Math.Min(facts.FrameDeadlineQpc, facts.CaptureDeadlineQpc))
                return subject + " has crossed its freshness deadline.";
            if (facts.FrameRevision <= 0 || facts.FrameRevision != facts.RequestedRevision)
                return subject + " does not carry the exact currently requested edit revision.";
            if (facts.RequireAcknowledgement && facts.AppliedRevision != facts.FrameRevision)
                return subject + " has not been acknowledged as the exact applied edit revision.";
            if (facts.FrameGeneration != facts.ExpectedFrameGeneration)
                return subject + " belongs to a stale engine generation.";
            if (facts.AvatarGeneration != facts.ExpectedAvatarGeneration)
                return subject + " belongs to a stale avatar generation.";
            return null;
        }

        internal static long BitmapSignature(Bitmap bitmap)
        {
            var area = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
            var data = bitmap.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                unchecked
                {
                    ulong hash = 14695981039346656037UL;
                    int rowBytes = bitmap.Width * 3;
                    var row = new byte[rowBytes];
                    for (int y = 0; y < bitmap.Height; y++)
                    {
                        System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, rowBytes);
                        for (int x = 0; x < rowBytes; x++)
                        {
                            hash ^= row[x];
                            hash *= 1099511628211UL;
                        }
                    }
                    hash ^= (ulong)bitmap.Width;
                    hash *= 1099511628211UL;
                    hash ^= (ulong)bitmap.Height;
                    hash *= 1099511628211UL;
                    return (long)hash;
                }
            }
            finally { bitmap.UnlockBits(data); }
        }

        public bool TryCapture(SymmetrixCompareFrameFacts facts, out string error)
        {
            error = ValidateLiveFrame(facts, false);
            if (error != null) return false;
            Bitmap copy = null;
            try
            {
                copy = facts.Bitmap.Clone(new Rectangle(0, 0, facts.Bitmap.Width, facts.Bitmap.Height),
                    PixelFormat.Format24bppRgb);
            }
            catch (OutOfMemoryException)
            {
                error = "There is not enough memory to retain the comparison reference.";
                return false;
            }
            long signature;
            try { signature = BitmapSignature(copy); }
            catch
            {
                copy.Dispose();
                throw;
            }
            Bitmap previous;
            lock (sync)
            {
                if (disposed)
                {
                    copy.Dispose();
                    error = "The comparison controller has been disposed.";
                    return false;
                }
                previous = reference;
                reference = copy;
                referenceSignature = signature;
                referenceRevision = facts.FrameRevision;
                referenceGeneration = facts.FrameGeneration;
                referenceAvatarGeneration = facts.AvatarGeneration;
                referenceSequence = facts.FrameSequence;
                referenceCapturedAtQpc = facts.NowQpc;
                state = SymmetrixCompareLifecycleState.Ready;
                LastInvalidationReason = SymmetrixCompareInvalidationReason.None;
            }
            // The old bitmap is released only after the new reference is fully
            // installed, so replacement capture is atomic and never leaves the
            // comparison empty because of an allocation or pixel-copy failure.
            if (previous != null) previous.Dispose();
            return true;
        }

        public bool TryBeginHold(SymmetrixCompareFrameFacts facts, out string error)
        {
            lock (sync)
            {
                if (reference == null || state == SymmetrixCompareLifecycleState.Empty)
                {
                    error = "Set a before reference before holding the comparison.";
                    return false;
                }
            }
            error = ValidateLiveFrame(facts, true);
            if (error != null) return false;
            lock (sync)
            {
                if (reference == null || state == SymmetrixCompareLifecycleState.Empty)
                {
                    error = "Set a before reference before holding the comparison.";
                    return false;
                }
                if (facts.FrameGeneration != referenceGeneration || facts.AvatarGeneration != referenceAvatarGeneration)
                {
                    error = "The frozen reference no longer belongs to the current identity and engine generation.";
                    return false;
                }
                if (facts.Bitmap.Width != reference.Width || facts.Bitmap.Height != reference.Height)
                {
                    error = "The current result resolution no longer matches the frozen reference.";
                    return false;
                }
                state = SymmetrixCompareLifecycleState.Holding;
            }
            return true;
        }

        public void EndHold()
        {
            lock (sync)
                if (state == SymmetrixCompareLifecycleState.Holding)
                    state = SymmetrixCompareLifecycleState.Ready;
        }

        public void Invalidate(SymmetrixCompareInvalidationReason reason)
        {
            Bitmap old;
            lock (sync)
            {
                old = reference;
                reference = null;
                referenceSignature = 0;
                referenceRevision = referenceGeneration = 0;
                referenceAvatarGeneration = 0;
                referenceSequence = 0;
                referenceCapturedAtQpc = 0;
                state = SymmetrixCompareLifecycleState.Empty;
                if (reason != SymmetrixCompareInvalidationReason.None) LastInvalidationReason = reason;
            }
            if (old != null) old.Dispose();
        }

        // Paint-only access to the frozen pixels.  The bitmap itself is never
        // exposed, so hosts cannot accidentally clone it into output frames,
        // screenshots, undo payloads, profiles or persisted state.
        public bool DrawFrozenReference(Graphics graphics, Rectangle destination, bool mirror)
        {
            Bitmap current;
            lock (sync)
            {
                if (!Holding || reference == null) return false;
                current = reference;
            }
            var points = mirror ?
                new[] { new Point(destination.Right, destination.Top), new Point(destination.Left, destination.Top), new Point(destination.Right, destination.Bottom) } :
                new[] { new Point(destination.Left, destination.Top), new Point(destination.Right, destination.Top), new Point(destination.Left, destination.Bottom) };
            var oldMode = graphics.InterpolationMode;
            graphics.InterpolationMode = InterpolationMode.Bilinear;
            graphics.DrawImage(current, points, new Rectangle(0, 0, current.Width, current.Height), GraphicsUnit.Pixel);
            graphics.InterpolationMode = oldMode;
            return true;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Invalidate(SymmetrixCompareInvalidationReason.Disposed);
        }
    }
}
