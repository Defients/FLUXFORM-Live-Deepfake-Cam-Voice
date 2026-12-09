using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Fluxform
{
    // FLUX//NEXUS dependency inventory. Mirrors engine/dependencies.py — the two
    // tables must stay in sync; the Python copy is authoritative for worker-side
    // checks, this copy drives the desktop experience. A hash match establishes
    // integrity relative to a known artifact only, never legal eligibility.
    internal sealed class DependencyEntry
    {
        public string Id, Name, Engine, RelPath, License, Restrictions, Acquisition;
        public long Size;
        public string Sha256;
        public bool Required, ActiveDefault;
        public string RoleGroup
        {
            get
            {
                if (Engine == "audio") return "voice_runtime";
                if (Id == "gpen-restoration" || Id == "retinaface-detector") return "restoration";
                return Required ? "core_visual_swap" : "optional_inactive";
            }
        }
        public string Provider { get { return RoleGroup == "restoration" ? "gpen-legacy" : "core"; } }

        public DependencyEntry(string id, string name, string engine, bool required, bool activeDefault,
            string relPath, long size, string sha256, string license, string restrictions, string acquisition)
        {
            Id = id; Name = name; Engine = engine; Required = required; ActiveDefault = activeDefault;
            RelPath = relPath; Size = size; Sha256 = sha256; License = license;
            Restrictions = restrictions; Acquisition = acquisition;
        }
    }

    internal enum DependencyState { NotInstalled, OptionalInactive, Installed, SizeMismatch, HashMismatch, Verifying, Verified }

    internal static class Dependencies
    {
        internal static readonly DependencyEntry[] Entries =
        {
            new DependencyEntry("simswap-generator", "SimSwap 224 generator checkpoint", "visual", true, true,
                @"vendor\dot\saved_models\simswap\checkpoints\people\latest_net_G.pth", 220243703,
                "24caf144e9aabd5acd1127b06f13ed3528240adb9e747d77a94ac3f33e672330",
                "CC-BY-NC 4.0", "Non-commercial use only. Attribution required.",
                "SimSwap project (neuralchen/SimSwap) official release channels"),
            new DependencyEntry("arcface-identity", "ArcFace identity checkpoint", "visual", true, true,
                @"vendor\dot\saved_models\simswap\arcface_model\arcface_checkpoint.tar", 209280521,
                "52ea5ce4902017b77a2bb811dd9a82f57dee3883e06c18a42d288437263c7a20",
                "Non-commercial research (InsightFace model policy)",
                "Non-commercial research only. Commercial licensing exists via InsightFace.",
                "SimSwap project release channels (insightface lineage)"),
            new DependencyEntry("retinaface-detector", "RetinaFace detector checkpoint", "visual", true, true,
                @"vendor\dot\saved_models\gpen\weights\RetinaFace-R50.pth", 109497761,
                "6d1de9c2944f2ccddca5f5e010ea5ae64a39845a86311af6fdf30841b0a5a16d",
                "Implementation MIT; weights trained on WIDER FACE (non-commercial data lineage)",
                "Treat as non-commercial pending weight-level grant verification.",
                "GPEN/Pytorch_Retinaface project release channels"),
            new DependencyEntry("gpen-restoration", "GPEN-BFR-256 restoration checkpoint", "visual", true, true,
                @"vendor\dot\saved_models\gpen\weights\GPEN-BFR-256.pth", 75573183,
                "56ba6ed9d19e1e1c2ec36bc63e1ef9d54ed1bc544b4f8f0769222660d255ddc5",
                "No license granted upstream (all rights reserved)",
                "No redistribution grant; commercial use explicitly constrained by the author. Personal use only.",
                "GPEN project (yangxy/GPEN) release channels"),
            new DependencyEntry("bisenet-parsing", "BiSeNet face parsing checkpoint (optional)", "visual", false, false,
                @"vendor\dot\saved_models\simswap\parsing_model\checkpoint\79999_iter.pth", 53289463,
                "468e13ca13a9b43cc0881a9f99083a430e9c0a38abd935431d1c28ee94b26567",
                "Implementation MIT; CelebAMask-HQ training lineage (non-commercial)",
                "Non-commercial. Inactive: FLUXFORM runs use_mask=false, this file is never loaded.",
                "face-parsing.PyTorch project release channels"),
            new DependencyEntry("resnet18-backbone", "torchvision ResNet18 backbone (optional)", "visual", false, false,
                @"vendor\dot\saved_models\simswap\resnet18-5c106cde.pth", 46827520,
                null,
                "torchvision/ImageNet lineage",
                "Inactive: only reachable with use_mask=true, which FLUXFORM never enables.",
                "torchvision automatic download (standard PyTorch channel)"),
            new DependencyEntry("contentvec-encoder", "ContentVec 500-class speech encoder (VOXTRIX)", "audio", true, true,
                @"voxtrix\worker\rvc_core\assets\hubert_base\pytorch_model.bin", 189206711,
                "cc8c20f4b90a520757260197a3ff2505705a7adbd20ad9eeaa4e1a9b38442ef5",
                "MIT (ContentVec, auspicious3000/contentvec — mislabeled hubert_base in RVC lineage)",
                "MIT attribution. Tensor identity with upstream checkpoint_best_legacy_500.pt verified 2026-12-06; release use still requires owner license sign-off.",
                "auspicious3000/contentvec release channels or RVC hubert_base distribution"),
            new DependencyEntry("rmvpe-pitch", "RMVPE pitch extraction model (VOXTRIX)", "audio", true, true,
                @"voxtrix\worker\rvc_core\assets\rmvpe\rmvpe.pt", 181184272,
                "6d62215f4306e3ca278246188607209f09af3dc77ed4232efdd069798c4ec193",
                "Apache-2.0 implementation (Dream-High/RMVPE); weight is user-acquired from the pinned RVC upstream mirror and is not asserted as redistributable",
                "Do not bundle or source-export. Explicit user-initiated download must come from the pinned upstream URL and pass byte/SHA-256 verification before use.",
                "https://huggingface.co/lj1995/VoiceConversionWebUI/resolve/59fba2c8198440c5efa520db869023ca8b12a815/rmvpe.pt"),
        };

        internal static string Sha256Of(string path)
        {
            using (var hasher = SHA256.Create())
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024))
                return BitConverter.ToString(hasher.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        // Fast state: presence and size only. Hash verification is explicit.
        internal static DependencyState QuickState(string root, DependencyEntry entry)
        {
            string target = Path.Combine(root, entry.RelPath);
            if (!File.Exists(target))
                return entry.Required || entry.ActiveDefault ? DependencyState.NotInstalled : DependencyState.OptionalInactive;
            long size = new FileInfo(target).Length;
            if (entry.Size > 0 && size != entry.Size) return DependencyState.SizeMismatch;
            return DependencyState.Installed;
        }

        internal static DependencyState VerifiedState(string root, DependencyEntry entry)
        {
            var quick = QuickState(root, entry);
            if (quick != DependencyState.Installed) return quick;
            string target = Path.Combine(root, entry.RelPath);
            return string.Equals(Sha256Of(target), entry.Sha256, StringComparison.OrdinalIgnoreCase)
                ? DependencyState.Verified : DependencyState.HashMismatch;
        }

        internal static bool CoreVisualReady(string root)
        {
            return Entries.Where(e => e.Engine == "visual" && e.RoleGroup == "core_visual_swap" && e.Required)
                .All(e => QuickState(root, e) == DependencyState.Installed);
        }

        internal static List<DependencyEntry> CoreVisualMissing(string root)
        {
            return Entries.Where(e => e.Engine == "visual" && e.RoleGroup == "core_visual_swap" && e.Required &&
                QuickState(root, e) != DependencyState.Installed).ToList();
        }

        internal static bool RestorationReady(string root)
        {
            return Entries.Where(e => e.Engine == "visual" && e.RoleGroup == "restoration" && e.ActiveDefault)
                .All(e => QuickState(root, e) == DependencyState.Installed);
        }

        internal static List<DependencyEntry> RestorationMissing(string root)
        {
            return Entries.Where(e => e.Engine == "visual" && e.RoleGroup == "restoration" && e.ActiveDefault &&
                QuickState(root, e) != DependencyState.Installed).ToList();
        }

        internal static bool RestorationImplementationPresent(string root)
        {
            return File.Exists(Path.Combine(root, "vendor", "dot", "src", "dot", "gpen", "face_enhancement.py"));
        }

        // A public core without the GPEN implementation may run an explicitly
        // degraded SimSwap-only path. A present restoration provider remains
        // fail-closed until its required artifacts are installed.
        internal static bool VisualReady(string root)
        {
            return CoreVisualReady(root) &&
                (!RestorationImplementationPresent(root) || RestorationReady(root));
        }

        internal static bool VisualDegraded(string root)
        {
            return CoreVisualReady(root) && !RestorationImplementationPresent(root);
        }

        internal static List<DependencyEntry> VisualMissing(string root)
        {
            var missing = CoreVisualMissing(root);
            if (RestorationImplementationPresent(root)) missing.AddRange(RestorationMissing(root));
            return missing;
        }

        internal static string MissingSummary(string root)
        {
            var core = CoreVisualMissing(root);
            var restoration = RestorationMissing(root);
            bool implementationPresent = RestorationImplementationPresent(root);
            var parts = new List<string>();
            if (core.Any())
                parts.Add("core visual swap checkpoints missing: " +
                    string.Join(", ", core.Select(d => d.Name.Split('(')[0].Trim())));
            if (implementationPresent && restoration.Any())
                parts.Add("GPEN Legacy restoration artifacts missing: " +
                    string.Join(", ", restoration.Select(d => d.Name.Split('(')[0].Trim())));
            if (!implementationPresent)
                parts.Add("GPEN Legacy restoration implementation not installed; run first-run setup to acquire it, or continue in degraded SimSwap-only mode without neural restoration");
            else if (restoration.Any() && !core.Any())
                parts.Add("the core visual swap checkpoints are present; restoration is the remaining unavailable capability");
            return string.Join("; ", parts);
        }

        // Atomic user-artifact import: verify first, install never-executed bytes
        // via same-volume staging + replace. Refuses mismatches outright.
        internal static string Import(string root, DependencyEntry entry, string sourceFile)
        {
            string target = Path.Combine(root, entry.RelPath);
            string normalizedRoot = Path.GetFullPath(root);
            string normalizedTarget = Path.GetFullPath(target);
            if (!normalizedTarget.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Refusing to install outside the FLUXFORM folder.");
            if (!File.Exists(sourceFile)) throw new FileNotFoundException("Import source does not exist.", sourceFile);

            string digest = Sha256Of(sourceFile);
            if (!string.Equals(digest, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "Integrity verification failed for " + entry.Name + ".\r\nExpected SHA-256 " + entry.Sha256 +
                    "\r\nGot      " + digest + "\r\nThe file was NOT installed. Acquire the exact artifact from: " + entry.Acquisition);
            long size = new FileInfo(sourceFile).Length;
            if (entry.Size > 0 && size != entry.Size)
                throw new InvalidDataException("Size mismatch for " + entry.Name + ": expected " + entry.Size +
                    " bytes, got " + size + ". The file was NOT installed.");

            Directory.CreateDirectory(Path.GetDirectoryName(target));
            var drive = new DriveInfo(Path.GetPathRoot(target));
            if (drive.AvailableFreeSpace < size * 2)
                throw new IOException("Insufficient disk space: need ~" + (size / 1048576) + " MB plus staging headroom.");
            string staged = target + ".nexus-import-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                File.Copy(sourceFile, staged, false);
                if (!string.Equals(Sha256Of(staged), digest, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Staging copy corrupted during import; nothing was installed.");
                if (File.Exists(target)) File.Delete(target);
                File.Move(staged, target);
            }
            finally
            {
                try { if (File.Exists(staged)) File.Delete(staged); } catch (IOException) { }
            }
            return digest;
        }
    }

    internal sealed partial class Portal
    {
        private bool firstRunSetupRunning;

        private bool VisualDependenciesReady()
        {
            return Dependencies.VisualReady(root);
        }

        private bool VisualDependenciesDegraded()
        {
            return Dependencies.VisualDegraded(root);
        }

        private static string FirstRunSetupArguments(string script, string setupRoot, string statusPath)
        {
            return Engine.Join("-u", script, "--root", setupRoot, "--status-json", statusPath);
        }

        private void LaunchFirstRunSetup()
        {
            if (firstRunSetupRunning)
            {
                SetStatus("First-run model setup is already running.", false);
                return;
            }
            string python = Path.Combine(root, "runtime", "python.exe");
            string script = Path.Combine(root, "engine", "first_run_setup.py");
            if (!File.Exists(python) || !File.Exists(script))
            {
                SetStatus("First-run setup is incomplete. Repair the installation.", true);
                return;
            }
            int choice = FluxDialog.Show(this, "First-run model setup",
                "Download the core visual checkpoints now?",
                "FLUXFORM will download the official SimSwap release artifacts and the upstream GPEN restoration provider, verify their pinned SHA-256 bytes, and install them locally. These are non-commercial research artifacts; use them only within their upstream license terms. Restoration files are acquired from the upstream project on your behalf; FLUXFORM never redistributes them.",
                FluxIcon.Warning,
                new FluxDialog.ActionSpec { Text = "Download models", Kind = FluxButtonKind.Primary, Default = true },
                new FluxDialog.ActionSpec { Text = "Not now", Kind = FluxButtonKind.Ghost, Cancel = true });
            if (choice != 0) return;
            System.Diagnostics.Process process = null;
            string statusPath = Path.Combine(root, "settings", "first-run-setup.json");
            try
            {
                process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo {
                    FileName = python,
                    Arguments = FirstRunSetupArguments(script, root, statusPath),
                    WorkingDirectory = root,
                    UseShellExecute = true,
                    Verb = "runas"
                });
            }
            catch (System.ComponentModel.Win32Exception error)
            {
                SetStatus(error.NativeErrorCode == 1223 ? "Administrator approval was cancelled; model setup did not start." :
                    "Could not start first-run model setup. " + error.Message, true);
                return;
            }
            catch (Exception error)
            {
                SetStatus("Could not start first-run model setup. " + error.Message, true);
                return;
            }
            firstRunSetupRunning = true;
            SetStatus("First-run model setup opened. FLUXFORM will recheck the visual runtime when it finishes.", false);
            if (process == null) { firstRunSetupRunning = false; return; }
            Task.Run(delegate {
                try { process.WaitForExit(); } catch (Exception) { }
                int code = -1;
                try { code = process.ExitCode; } catch (Exception) { }
                try { process.Dispose(); } catch (Exception) { }
                try
                {
                    BeginInvoke((Action)(() => {
                        firstRunSetupRunning = false;
                        SetStatus(code == 0 && VisualDependenciesReady() ?
                            (VisualDependenciesDegraded() ?
                                "Core visual checkpoints are installed; neural restoration is unavailable, so degraded SimSwap mode is ready." :
                                "Visual model checkpoints are verified and ready.") :
                            "First-run setup finished, but the visual runtime is still incomplete.", code != 0);
                        RefreshContextChips();
                    }));
                }
                catch (Exception) { firstRunSetupRunning = false; }
            });
        }

        private void DrawDependencies()
        {
            TextBlock("FLUX//NEXUS — dependency center", Theme.Gold);
            TextBlock("Visual and voice inference models are user-acquired dependencies. FLUXFORM does not bundle them. " +
                "Review each license, acquire the artifact from its upstream project, then import it here. " +
                "Integrity is verified by SHA-256 before installation; a mismatch is never installed. " +
                "Core visual checkpoints enable transformation; restoration artifacts belong to the selected restoration provider and are shown separately by role.", Theme.Ash);
            foreach (var entry in Dependencies.Entries)
            {
                var state = Dependencies.QuickState(root, entry);
                string stateText = state == DependencyState.Verified || state == DependencyState.Installed ? "installed" :
                    state == DependencyState.OptionalInactive ? "optional — not required" :
                    state == DependencyState.SizeMismatch ? "size mismatch — re-import" :
                    state == DependencyState.HashMismatch ? "hash mismatch — re-import" : "not installed";
                Color color = state == DependencyState.Installed || state == DependencyState.Verified ? Theme.Cyan :
                    state == DependencyState.OptionalInactive ? Theme.Ash :
                    state == DependencyState.NotInstalled ? Ui.Warning : Theme.Crimson;
                var row = new Panel { Width = RowWidth, Height = 46, BackColor = Ui.Obsidian, Margin = new Padding(0, 0, 0, 4) };
                var label = new Label { Left = 8, Top = 4, Width = row.Width - 16, Height = 20, Font = Ui.Body,
                    ForeColor = Ui.Spectral, Text = entry.Name + "  —  " + stateText, UseMnemonic = false, AutoEllipsis = true };
                var sub = new Label { Left = 8, Top = 24, Width = row.Width - 16, Height = 18, Font = Ui.Small,
                    ForeColor = color, UseMnemonic = false, AutoEllipsis = true,
                    Text = entry.RoleGroup.Replace('_', ' ') + "  •  " + entry.Provider + "  •  " + entry.License + "  •  " + entry.Acquisition };
                row.Controls.Add(label); row.Controls.Add(sub);
                row.Resize += (s, e) => { label.Width = row.Width - 16; sub.Width = row.Width - 16; };
                right.Controls.Add(row);
                if (state == DependencyState.NotInstalled || state == DependencyState.SizeMismatch || state == DependencyState.HashMismatch)
                {
                    var captured = entry;
                    Add("Import " + entry.Name.Split('(')[0].Trim() + "…", () => ImportDependencyInteractive(captured), engine == null && !querying);
                }
            }
            var coreMissing = Dependencies.CoreVisualMissing(root);
            var restorationMissing = Dependencies.RestorationMissing(root);
            TextBlock(coreMissing.Count == 0 ?
                "Core visual swap checkpoints are present. Integrity is verified in depth by portable validation." :
                "Core visual swap unavailable: " + coreMissing.Count + " required checkpoint(s) missing.",
                coreMissing.Count == 0 ? Theme.Cyan : Ui.Warning);
            bool restorationImplementationPresent = Dependencies.RestorationImplementationPresent(root);
            TextBlock(restorationImplementationPresent ?
                "GPEN Legacy restoration implementation is present in this private/full tree." :
                "GPEN Legacy restoration implementation is not part of this distribution. Core SimSwap can run in degraded mode without neural restoration; importing GPEN checkpoints alone cannot enable restoration.",
                restorationImplementationPresent ? Theme.Cyan : Ui.Warning);
            TextBlock(restorationImplementationPresent && restorationMissing.Count == 0 ?
                "GPEN Legacy restoration artifacts are present for the currently qualified provider." :
                restorationImplementationPresent ?
                    "Restoration capability unavailable: " + restorationMissing.Count + " GPEN Legacy artifact(s) missing. The core visual swap checkpoints are " +
                    (coreMissing.Count == 0 ? "present; transformation stays blocked until restoration is complete." : "also incomplete.") :
                    "Restoration capability unavailable: the permission-restricted GPEN implementation is absent from this build. To restore full quality, use a build with a qualified restoration provider.",
                restorationImplementationPresent && restorationMissing.Count == 0 ? Theme.Cyan : Ui.Warning);
        }

        private async void ImportDependencyInteractive(DependencyEntry entry)
        {
            string filter = Path.GetFileName(entry.RelPath) + "|" + Path.GetFileName(entry.RelPath) + "|All files|*.*";
            using (var dialog = new OpenFileDialog { Filter = filter, RestoreDirectory = true,
                Title = "Import " + entry.Name + " — acquired from: " + entry.Acquisition })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                Clear("Verifying " + entry.Name + " integrity…");
                string source = dialog.FileName;
                try
                {
                    await Task.Run(() => Dependencies.Import(root, entry, source));
                    Clear(entry.Name + " verified and installed.", false);
                }
                catch (Exception error)
                {
                    Details("Import refused", error.Message);
                    Clear("Import refused — nothing was installed.", true);
                }
                Navigate(page);
            }
        }
    }
}
