using System;
using System.IO;
using System.Windows.Forms;
using System.Reflection;
[assembly: AssemblyVersion("2.0.0.0")]
[assembly: AssemblyFileVersion("2.0.0.0")]
[assembly: AssemblyInformationalVersion("2.0.0-rc.1")]
[assembly: AssemblyTitle("FLUXFORM Offline Setup")]
namespace Fluxform.Acquisition {
 internal static class Offline {
  internal static string Manifest() {
   using (var input = Assembly.GetExecutingAssembly().GetManifestResourceStream("release.json"))
   using (var reader = new StreamReader(input))
    return reader.ReadToEnd().Replace("file:///local-payload/",new Uri(AppDomain.CurrentDomain.BaseDirectory).AbsoluteUri);
  }
  [STAThread] static int Main(string[] args) {
   bool test=args.Length==2 && args[0]=="--test-install";
   try {
    string parent;
    if(test) parent=Path.GetFullPath(args[1]);
    else {
     Application.EnableVisualStyles();
     using(var dialog=new FolderBrowserDialog {Description="Choose a parent folder for a new FLUXFORM 2.0.0-rc.1 folder. Private offline build with Render Studio, Voice and camera files. No driver registration or sharing. Allow 22 GB free."}) {
      if(dialog.ShowDialog()!=DialogResult.OK)return 2;
      parent=dialog.SelectedPath;
     }
    }
    string root=Path.Combine(parent,"FLUXFORM 2.0.0-rc.1");
    if(Directory.Exists(root)||File.Exists(root)) throw new IOException("The destination exists. Choose another parent folder to protect your files.");
    var rc=Program.Main(new[]{"--manifest","embedded","--install-root",root,"--skip-registration","--skip-driver-registration","--torrent-transport","off","--sharing","off","--voice-policy","on","--vcam-policy","on","--result-json",Path.Combine(root,"result.json"),"--log",Path.Combine(root,"setup.log"),test?"--quiet":"--progress-ui"});
    if(rc==0&&!test)System.Diagnostics.Process.Start("explorer.exe","\""+Path.Combine(root,"app")+"\"");
    return rc;
   } catch(Exception e) {if(!test) MessageBox.Show(e.Message,"FLUXFORM Offline Setup",MessageBoxButtons.OK,MessageBoxIcon.Error);return 1;}
  }
 }
}
