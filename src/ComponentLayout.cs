using System;
using System.IO;
using System.Text;
using System.Security.Cryptography;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace Fluxform
{
    internal static class ComponentLayout
    {
        internal static string Managed(string root)
        {
            var app = new DirectoryInfo(Path.GetFullPath(root));
            if (app.Parent == null || !app.Name.Equals("app", StringComparison.OrdinalIgnoreCase)) return null;
            string home = app.Parent.FullName;
            try
            {
                var receipt = new FileInfo(Path.Combine(home, "install-state.json"));
                if (!receipt.Exists || receipt.Length > 1024 * 1024 ||
                    ((app.Attributes | app.Parent.Attributes | receipt.Attributes) & FileAttributes.ReparsePoint) != 0) return null;
                var row = new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(receipt.FullName));
                if ((string)row["kind"] == "fluxform-install-state" && ((string)row["layout"] == "machine-portable-v1" || (string)row["layout"] == "per-user-portable-v1") &&
                    (int)row["schema_version"] == 1 && String.Equals(home, Path.GetFullPath((string)row["install_root"]).TrimEnd('\\','/'), StringComparison.OrdinalIgnoreCase)) return home;
            }
            catch (Exception) { } // Unreadable or malformed receipts never grant servicing authority.
            return null;
        }

        internal static string SharingMetadataProblem(string install)
        {
            string path=Path.Combine(install,"acquisition-manifest.json");
            try
            {
                var info=new FileInfo(path);
                if (info.Length>2*1024*1024 || (info.Attributes&FileAttributes.ReparsePoint)!=0)
                    return "Unsupported sharing metadata. Check release setup.";
                var row=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(path));
                if ((string)row["kind"]!="fluxform-acquisition-manifest" || (int)row["schema_version"]!=1)
                    return "Unsupported release manifest. Use matching setup.";
                var transports=(Dictionary<string,object>)row["transports"];
                var peer=(Dictionary<string,object>)transports["bittorrent"];
                if (!true.Equals(peer["enabled"]))
                    return "This release is HTTP-only. Update to a release with peer metadata to enable sharing.";
                var entries=(Dictionary<string,object>)peer["components"];
                if (entries.Count==0 || !entries.ContainsKey("core")) return "Peer metadata is incomplete. Repair setup.";
                foreach (var item in entries) {
                    if (item.Key!="core" && item.Key!="vcam" && item.Key!="voice") return "Unknown sharing component.";
                    var detail=(Dictionary<string,object>)item.Value;
                    byte[] bytes=Convert.FromBase64String((string)detail["torrent_base64"]);
                    using (var hash=SHA256.Create())
                        if (bytes.Length==0 || !String.Equals(BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-",""),
                            (string)detail["torrent_sha256"],StringComparison.OrdinalIgnoreCase))
                            return "Peer metadata failed verification. Repair setup.";
                }
                return null;
            }
            catch (FileNotFoundException) { return "Release metadata is missing. Repair setup to restore it."; }
            catch (UnauthorizedAccessException) { return "Access denied reading the release manifest. Review installation permissions."; }
            catch (Exception) { return "Release metadata is incomplete or unreadable. Repair setup."; }
        }

        internal static string UserState(string install)
        {
            using (var hash = SHA256.Create())
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "FLUXFORM", "Sharing", BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(
                        Path.GetFullPath(install).TrimEnd('\\','/').ToUpperInvariant()))).Replace("-","").Substring(0,24));
        }

        internal static bool IsServiceRoot(string home)
        {
            return String.Equals(home, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "FLUXFORM"), StringComparison.OrdinalIgnoreCase);
        }

        internal static string Digest(string file)
        {
            using (var hash = SHA256.Create())
            using (var stream = File.OpenRead(file))
                return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        internal static void Atomic(string path, string contents)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N");
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(contents);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
    }
}
