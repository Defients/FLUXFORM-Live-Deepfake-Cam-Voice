using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Fluxform
{
    internal sealed partial class Portal
    {
        private static Dictionary<string,string> InstalledPins()
        {
            using (var input=typeof(Portal).Assembly.GetManifestResourceStream("ComponentPins"))
            using (var reader=new StreamReader(input))
                return new JavaScriptSerializer().Deserialize<Dictionary<string,string>>(reader.ReadToEnd());
        }

        private static bool MatchesPin(string path,string pin)
        {
            return (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0 &&
                String.Equals(ComponentLayout.Digest(path),pin,StringComparison.OrdinalIgnoreCase);
        }

        private string CameraEvidence(out bool registered)
        {
            registered=true;
            string file=Path.Combine(root,"vcam","native","FluxformVcamSource.dll");
            using (var key=Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"CLSID\{16fa6ed9-fbc6-4ded-81eb-93f6d1f71437}\InprocServer32")) {
                registered=key!=null;
                if (key==null) return File.Exists(file) ? "Files staged. Register the driver in Clean output settings." : "Camera files are missing.";
                string server=Convert.ToString(key.GetValue(null)).Trim('"');
                string expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"FLUXFORM","vcam","native","FluxformVcamSource.dll");
                if (!String.Equals(server,expected,StringComparison.OrdinalIgnoreCase)) return "Another driver path is registered. Review Clean output settings.";
                if (!File.Exists(server)) return "Registered driver is missing.";
                if (!File.Exists(file)) return "Driver registered. Local camera files are missing.";
                return "Driver registered. Check video in your receiving app.";
            }
        }

        private void ComponentRow(string id,string label,string detail,bool present,bool service,bool removable)
        {
            TextBlock(label, Theme.Gold);
            TextBlock(detail, Theme.Ash);
            if (!service) return;
            string verb=present?"Repair":"Install";
            Add(verb+" "+label,()=>ReviewComponent(id,label,verb.ToLowerInvariant()));
            if (present && removable) Add("Remove "+label,()=>ReviewComponent(id,label,"remove"));
        }

        private void DrawComponents()
        {
            string home=ComponentLayout.Managed(root);
            bool service=ComponentLayout.IsServiceRoot(home) && File.Exists(Path.Combine(root,"updater","FLUXFORM.Updater.exe"));
            TextBlock("FLUXFORM "+Version+"  /  Core",Theme.Gold);
            TextBlock(service ? "Installed for this PC. Changes require Windows approval." :
                "Machine maintenance needs matching setup in Program Files. Portable and custom copies can still use their existing tools.",Theme.Ash);
            try {
                bool registered;
                string camera=CameraEvidence(out registered);
                ComponentRow("vcam","Virtual Camera",camera,File.Exists(Path.Combine(root,"vcam","native","FluxformVcamSource.dll")),service,!registered);
                Add("Review camera driver",()=>Navigate("Output"));
                string voice=VoiceRuntimeProblem();
                if (!VoiceUsingDeveloperOverride && !File.Exists(Path.Combine(root,"voxtrix","addon.json")) && !File.Exists(VoiceHostExe))
                    voice="Optional runtime not detected. Saved voices can be reused after installation.";
                ComponentRow("voice","Voice Conversion",VoiceUsingDeveloperOverride ? "External runtime selected. Check its location before servicing." :
                    voice ?? "Runtime files detected. Model and audio devices are checked in Voice.",
                    File.Exists(Path.Combine(root,"voxtrix","addon.json")) || File.Exists(VoiceHostExe),service && !VoiceUsingDeveloperOverride,true);
                bool local=!String.Equals(RenderRoot,Path.Combine(root,"chronotrix"),StringComparison.OrdinalIgnoreCase);
                bool render=File.Exists(Path.Combine(RenderRoot,"managed.version"));
                bool complete=render && File.ReadAllText(Path.Combine(RenderRoot,"managed.version")).Trim()==RenderDelivery.Version &&
                    File.Exists(RenderPython) && File.Exists(Path.Combine(RenderRoot,"worker.py"));
                ComponentRow("render","Render Studio",(local?"Account or custom runtime selected. ":"")+
                    (complete?"Runtime files detected. Open Render Studio to check decoding.":render?"Runtime incomplete or outdated.":"Runtime not detected."),
                    render,service && !local,true);
                if (!service || local) Add("Set up for this account",InstallRenderRuntime,!renderInstalling && Environment.GetEnvironmentVariable("FLUXFORM_CHRONOTRIX_ROOT")==null);
                bool sharing=File.Exists(Path.Combine(SharingInstallRoot(),"sharing-runtime","FLUXFORM.Seeder.exe"));
                ComponentRow("sharing","Peer Sharing",SharingProblem() ?? (LoadSharingSettings().Enabled ?
                    "Enabled for this account. "+SharingStatusText() : "Runtime detected. Uploads are off for this account."),
                    sharing,service && ComponentLayout.SharingMetadataProblem(home)==null,!LoadSharingSettings().Enabled && !SharingHelperRunning());
                Add("Sharing preferences",()=>Navigate("Sharing"));
            } catch (Exception e) { TextBlock("Check interrupted. "+e.Message,Theme.Gold); }
            Add("Recheck components",()=>Navigate("Components"));
        }

        private void ReviewComponent(string id,string label,string action)
        {
            if (testRun || engine!=null || renderActiveId!=null || renderInstalling || renderBusy || SharingHelperRunning()) {
                FluxDialog.Inform(this,"Components","Finish live output, rendering and sharing before maintenance.",FluxIcon.Info);
                return;
            }
            string cost=action=="remove"?"No download. User files are retained.":id=="voice"?
                "Up to 4.47 GiB from GitHub plus 5.87 GiB unpacked.":id=="vcam"?
                "Up to 319 KiB from GitHub. Register separately in Clean output settings.":id=="render"?
                "Up to 53 MiB from Python.org and PyPI. Allow 400 MiB for staging.":"Included locally. No uploads are enabled by installation.";
            if (FluxDialog.Show(this,"Review component change",label+"  /  "+action,cost+
                "\nMatching cached files are verified first. This affects all users. Save work and close FLUXFORM normally after Windows approval. Reopen after maintenance.",
                FluxIcon.Info,
                new FluxDialog.ActionSpec { Text="Continue", Kind=FluxButtonKind.Primary, Default=true },
                new FluxDialog.ActionSpec { Text="Cancel", Kind=FluxButtonKind.Ghost, Cancel=true })!=0) return;
            try {
                const string relative=@"updater\FLUXFORM.Updater.exe";
                string exe=Path.Combine(root,relative);
                if (!ComponentLayout.IsServiceRoot(ComponentLayout.Managed(root)) ||
                    !MatchesPin(exe,InstalledPins()[relative])) throw new InvalidDataException("Maintenance helper mismatch. Repair with matching setup.");
                Process.Start(new ProcessStartInfo(exe,"--service-component "+id+" "+action) {
                    UseShellExecute=true,Verb="runas",WorkingDirectory=Path.GetDirectoryName(exe) });
            } catch (System.ComponentModel.Win32Exception e) {
                FluxDialog.Inform(this,"Components",e.NativeErrorCode==1223?"Windows approval cancelled. No changes made.":e.Message,FluxIcon.Warning);
            } catch (Exception e) { FluxDialog.Inform(this,"Components",e.Message,FluxIcon.Error); }
        }
    }
}
