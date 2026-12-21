using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using MonoTorrent;
using MonoTorrent.Client;

namespace Fluxform.Seeder
{
    internal static class Program
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
        private static string stateRoot;
        private static string logPath;
        private static Mutex seedInstanceMutex;

        private static int Main(string[] args)
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
            try
            {
                var options = Options.Parse(args);
                if (options.Help)
                {
                    Console.Out.WriteLine("FLUXFORM.Seeder.exe --mode acquire|seed --manifest <file> --cache <dir> --state <dir> --components core[,voice] [--install-root <dir>] [--parent-pid <pid>] [--peer host:port] [--disable-webseeds] [--autostart]");
                    return 0;
                }
                return MainAsync(options).GetAwaiter().GetResult();
            }
            catch (Exception error)
            {
                Console.Error.WriteLine("error: " + error.Message);
                return 1;
            }
        }

        private static bool IsLoopbackFixture(string manifest)
        {
            var row=Json.Deserialize<Dictionary<string,object>>(File.ReadAllText(manifest));
            foreach (Dictionary<string,object> mirror in (System.Collections.IEnumerable)row["mirrors"])
                if (!new Uri(Convert.ToString(mirror["base_url"])).IsLoopback) return false;
            return true;
        }

        private static async Task<int> MainAsync(Options options)
        {
            stateRoot = Path.GetFullPath(options.StateRoot);
            bool loopback = options.Mode == "seed" && !String.IsNullOrEmpty(options.InstallRoot) &&
                File.Exists(options.ManifestPath) && IsLoopbackFixture(options.ManifestPath);
            Directory.CreateDirectory(stateRoot);
            logPath = Path.Combine(stateRoot, "seeder.log");
            Log("seeder starting mode=" + options.Mode);
            if (options.Mode == "seed")
            {
                string mutexName = "Local\\FLUXFORM.Seeder." + Sha256Bytes(Encoding.UTF8.GetBytes((Path.GetFullPath(options.CacheRoot) + "|" + Path.GetFullPath(options.InstallRoot ?? "")).ToUpperInvariant()));
                try
                {
                    bool created;
                    seedInstanceMutex = new Mutex(true, mutexName, out created);
                    if (!created && !seedInstanceMutex.WaitOne(0))
                    {
                        Log("another sharing helper already owns this installation; exiting");
                        return 0;
                    }
                }
                catch (Exception error)
                {
                    Log("sharing helper instance mutex unavailable: " + error.Message);
                    return 0;
                }
            }
            if (options.Mode == "seed")
            {
                if (string.IsNullOrWhiteSpace(options.InstallRoot)) throw new ArgumentException("--install-root is required in seed mode");
                var initial = SharingSettings.Load(options.InstallRoot);
                if (File.Exists(StopPath(options)) && !options.Autostart) return 0;
                if (!initial.Enabled || (options.Autostart && !initial.StartAtLogon))
                {
                    Log("sharing is not enabled for this invocation; exiting");
                    WriteStatus(options, "disabled", new List<TorrentManager>(), 0, 0, null);
                    return 0;
                }
            }

            if (options.Mode == "seed")
            {
                string home = Path.GetFullPath(options.InstallRoot);
                if (!String.Equals(Fluxform.ComponentLayout.UserState(home), stateRoot, StringComparison.OrdinalIgnoreCase) ||
                    !String.Equals(Path.GetFullPath(options.CacheRoot), Path.Combine(home,"download-cache"), StringComparison.OrdinalIgnoreCase) ||
                    !String.Equals(Path.GetFullPath(options.ManifestPath), Path.Combine(home,"acquisition-manifest.json"), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Invalid installed sharing paths.");
                if (options.Autostart && File.Exists(StopPath(options))) File.Delete(StopPath(options));
                options.DisableWebseeds = true;
            }
            var manifest = TorrentManifest.Load(options.ManifestPath);
            var selected = string.IsNullOrWhiteSpace(options.Components)
                ? new HashSet<string>(manifest.Components.Select(row => row.Id), StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(options.Components.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
            var cacheRoot = Path.GetFullPath(options.CacheRoot);
            Directory.CreateDirectory(cacheRoot);
            // Acquire mode is download-only: no listening sockets, so it never
            // raises the Windows Firewall prompt while the installer is running.
            // Seed mode keeps the listener — that is the point of sharing.
            bool listen = options.Mode == "seed";
            int port = listen ? FreeTcpPort() : 0;
            var engineSettings = new EngineSettingsBuilder
            {
                AllowPortForwarding = false,
                AllowLocalPeerDiscovery = false,
                AutoSaveLoadDhtCache = !loopback,
                AutoSaveLoadFastResume = true,
                AutoSaveLoadMagnetLinkMetadata = true,
                CacheDirectory = Path.Combine(stateRoot, "engine-cache"),
                DhtEndPoint = listen && !loopback ? new IPEndPoint(IPAddress.Any, 0) : null,
                ListenEndPoints = listen ? new Dictionary<string, IPEndPoint> { { "ipv4", new IPEndPoint(loopback ? IPAddress.Loopback : IPAddress.Any, port) } } : new Dictionary<string, IPEndPoint>(),
                MaximumConnections = 100,
                MaximumOpenFiles = 64,
                MaximumUploadRate = 0,
                UsePartialFiles = true,
                WebSeedDelay = TimeSpan.Zero,
                WebSeedSpeedTrigger = 0,
                WebSeedConnectionTimeout = TimeSpan.FromSeconds(30),
                StaleRequestTimeout = TimeSpan.FromSeconds(45)
            }.ToSettings();

            using (var engine = new ClientEngine(engineSettings))
            {
                var managers = new List<TorrentManager>();
                foreach (var component in manifest.Components)
                {
                    if (!selected.Contains(component.Id)) continue;
                    if (options.Mode == "seed")
                    {
                        if (component.Id != "core" && component.Id != "voice" && component.Id != "vcam") continue;
                        bool complete = component.Parts.Count > 0;
                        WriteStatus(options, "checking cache", managers, port, 0, null);
                        foreach (var part in component.Parts)
                        {
                            if (!System.Text.RegularExpressions.Regex.IsMatch(part.Name, @"\AFLUXFORM-[a-zA-Z0-9-]+\.zip(\.part[0-9]+)?\z"))
                                throw new InvalidDataException("Invalid release file name.");
                            var info = new FileInfo(Path.Combine(cacheRoot,part.Name));
                            if (!info.Exists || info.Length != part.Bytes || (info.Attributes & FileAttributes.ReparsePoint) != 0 ||
                                !String.Equals(Fluxform.ComponentLayout.Digest(info.FullName),part.Hash,StringComparison.OrdinalIgnoreCase))
                            { complete = false; break; }
                            if (File.Exists(StopPath(options)) || !SharingSettings.Load(options.InstallRoot).Enabled) return 0;
                        }
                        if (!complete) continue;
                    }
                    string torrentPath = Path.Combine(stateRoot, component.Id + ".torrent");
                    byte[] metadata = Convert.FromBase64String(component.TorrentBase64);
                    if (!StringComparer.OrdinalIgnoreCase.Equals(Sha256Bytes(metadata), component.TorrentSha256))
                        throw new InvalidDataException("torrent metadata SHA-256 mismatch for " + component.Id);
                    File.WriteAllBytes(torrentPath, metadata);
                    Torrent torrent = Torrent.Load(torrentPath);
                    ValidateTorrentLayout(component, torrent);
                    if (options.DisableWebseeds) torrent.HttpSeeds.Clear();
                    var torrentSettings = new TorrentSettingsBuilder
                    {
                        AllowDht = listen && !loopback,
                        AllowPeerExchange = !loopback,
                        CreateContainingDirectory = false,
                        MaximumConnections = 60,
                        MaximumUploadRate = listen ? checked(SharingSettings.Load(options.InstallRoot).UploadLimitKiBps * 1024) : 0,
                        UploadSlots = 8
                    }.ToSettings();
                    var manager = await engine.AddAsync(torrent, cacheRoot, torrentSettings).ConfigureAwait(false);
                    foreach (string peer in options.Peers)
                    {
                        try { await manager.AddPeerAsync(new PeerInfo(new Uri("ipv4://" + peer))).ConfigureAwait(false); }
                        catch (Exception error) { Log("manual peer rejected " + peer + ": " + error.Message); }
                    }
                    managers.Add(manager);
                }
                if (managers.Count == 0 && listen)
                {
                    WriteStatus(options,"no verified cache",managers,port,0,null);
                    return 0;
                }
                if (managers.Count == 0) throw new ArgumentException("no selected components have torrent metadata");
                if (listen && (File.Exists(StopPath(options)) || !SharingSettings.Load(options.InstallRoot).Enabled)) return 0;
                foreach (var manager in managers) await manager.StartAsync().ConfigureAwait(false);

                long uploadedBase = 0;
                int idleLoops = 0;
                while (true)
                {
                    long completePieces = 0, totalPieces = 0;
                    foreach (var manager in managers)
                    {
                        totalPieces += manager.Bitfield.Length;
                        for (int i = 0; i < manager.Bitfield.Length; i++) if (manager.Bitfield[i]) completePieces++;
                    }
                    string state = managers.TrueForAll(m => m.Complete) ? "seeding" : "downloading";
                    WriteStatus(options, state, managers, port, uploadedBase, null);
                    if (options.Mode == "acquire" && managers.TrueForAll(m => m.Complete)) break;

                    if (options.Mode == "seed" && File.Exists(StopPath(options))) break;
                    if (options.Mode == "seed")
                    {
                        var settings = SharingSettings.Load(options.InstallRoot);
                        if (!settings.Enabled) break;
                        if (options.ParentPid > 0 && !settings.ContinueAfterExit && !ProcessAlive(options.ParentPid)) break;
                        int rate = settings.UploadLimitKiBps <= 0 ? 0 : settings.UploadLimitKiBps * 1024;
                        foreach (var manager in managers)
                        {
                            if (manager.Settings.MaximumUploadRate != rate)
                            {
                                var updated = new TorrentSettingsBuilder(manager.Settings) { MaximumUploadRate = rate }.ToSettings();
                                await manager.UpdateSettingsAsync(updated).ConfigureAwait(false);
                            }
                        }
                    }
                    await Task.Delay(1000).ConfigureAwait(false);
                    idleLoops++;
                    if (options.Mode == "acquire" && idleLoops > 6 * 60 * 60) throw new TimeoutException("torrent acquisition timed out");
                }

                WriteStatus(options, "stopping", managers, port, uploadedBase, null);
                foreach (var manager in managers) await manager.StopAsync().ConfigureAwait(false);
                WriteStatus(options, options.Mode == "acquire" ? "complete" : "stopped", managers, port, uploadedBase, null);
                Log("seeder finished");
                return 0;
            }
        }

        private static void ValidateTorrentLayout(TorrentComponent component, Torrent torrent)
        {
            var expected = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in component.Parts) expected[part.Name] = part.Bytes;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (torrent.Files.Count != expected.Count) throw new InvalidDataException("torrent file count does not match manifest for " + component.Id);
            foreach (var file in torrent.Files)
            {
                string path = (file.Path ?? "").Replace('\\', '/');
                if (path.IndexOf('/') >= 0 || path.IndexOf(':') >= 0 || path == "." || path == ".." || !seen.Add(path))
                    throw new InvalidDataException("unsafe or duplicate torrent file path: " + path);
                long wanted;
                if (!expected.TryGetValue(path, out wanted)) throw new InvalidDataException("unexpected torrent payload file: " + path);
                if (file.Length != wanted) throw new InvalidDataException("torrent length mismatch for " + path);
            }
        }

        private static void WriteStatus(Options options, string state, List<TorrentManager> managers, int port, long uploaded, string error)
        {
            try
            {
                var components = new List<Dictionary<string, object>>();
                long cacheBytes = 0;
                foreach (var manager in managers)
                {
                    long size = manager.Torrent == null ? 0 : manager.Torrent.Size;
                    cacheBytes += (long)((manager.Progress / 100.0) * size);
                    components.Add(new Dictionary<string, object> {
                        { "id", manager.Torrent == null ? "unknown" : manager.Torrent.Name },
                        { "state", manager.State.ToString() }, { "progress", manager.Progress },
                        { "complete", manager.Complete }, { "size", size }
                    });
                }
                var row = new Dictionary<string, object> {
                    { "schema_version", 1 }, { "kind", "fluxform-torrent-sharing-status" },
                    { "updated_utc", DateTime.UtcNow.ToString("o") }, { "state", state },
                    { "pid", Process.GetCurrentProcess().Id }, { "listen_port", port },
                    { "cache_bytes", cacheBytes }, { "bytes_uploaded", uploaded },
                    { "components", components }, { "error", error }
                };
                string path = Path.Combine(stateRoot, "status.json");
                // Status is transient telemetry. A reader must tolerate an incomplete sample.
                using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(Json.Serialize(row)+"\n");
                    output.Write(bytes,0,bytes.Length);
                }
                File.WriteAllText(Path.Combine(stateRoot, "seeder.pid"), Process.GetCurrentProcess().Id.ToString(), Encoding.ASCII);
                Console.Out.WriteLine(Json.Serialize(row));
                Console.Out.Flush();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static string StopPath(Options options)
        {
            return Path.Combine(stateRoot, "stop.request");
        }

        private static bool ProcessAlive(int pid)
        {
            try { Process.GetProcessById(pid); return true; }
            catch (ArgumentException) { return false; }
        }

        private static int FreeTcpPort()
        {
            var listener = new TcpListener(IPAddress.Any, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static string Sha256Bytes(byte[] data)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }

        private static void Log(string line)
        {
            try { File.AppendAllText(logPath, DateTime.UtcNow.ToString("o") + " " + line + Environment.NewLine, new UTF8Encoding(false)); }
            catch { }
        }

        private sealed class Options
        {
            public string Mode, ManifestPath, CacheRoot, StateRoot, InstallRoot, Components;
            public bool Help, DisableWebseeds, Autostart;
            public int ParentPid;
            public readonly List<string> Peers = new List<string>();
            public static Options Parse(string[] args)
            {
                var result = new Options { Mode = "seed" };
                for (int i = 0; i < args.Length; i++)
                {
                    string value;
                    switch (args[i])
                    {
                        case "--help": result.Help = true; break;
                        case "--mode": result.Mode = Need(args, ref i).ToLowerInvariant(); break;
                        case "--manifest": result.ManifestPath = Need(args, ref i); break;
                        case "--cache": result.CacheRoot = Need(args, ref i); break;
                        case "--state": result.StateRoot = Need(args, ref i); break;
                        case "--install-root": result.InstallRoot = Need(args, ref i); break;
                        case "--components": result.Components = Need(args, ref i); break;
                        case "--parent-pid": result.ParentPid = int.Parse(Need(args, ref i)); break;
                        case "--peer": value = Need(args, ref i); result.Peers.Add(value); break;
                        case "--disable-webseeds": result.DisableWebseeds = true; break;
                        case "--autostart": result.Autostart = true; break;
                        default: throw new ArgumentException("unknown argument " + args[i]);
                    }
                }
                if (result.Help) return result;
                if (result.Mode != "acquire" && result.Mode != "seed") throw new ArgumentException("unsupported mode");
                if (string.IsNullOrWhiteSpace(result.ManifestPath) || string.IsNullOrWhiteSpace(result.CacheRoot) || string.IsNullOrWhiteSpace(result.StateRoot))
                    throw new ArgumentException("--manifest, --cache and --state are required");
                return result;
            }
            private static string Need(string[] args, ref int i)
            {
                string name = args[i];
                if (++i >= args.Length) throw new ArgumentException(name + " requires a value");
                return args[i];
            }
        }

        private sealed class SharingSettings
        {
            public bool Enabled, ContinueAfterExit, StartAtLogon;
            public int UploadLimitKiBps;
            public static SharingSettings Load(string installRoot)
            {
                var result = new SharingSettings();
                string path = Path.Combine(Fluxform.ComponentLayout.UserState(installRoot), "torrent-sharing.json");
                if (!File.Exists(path)) return result;
                try
                {
                    var row = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
                    object value;
                    if (!row.TryGetValue("consent_version",out value) || !Object.Equals(value,"sharing-v1")) return result;
                    if (row.TryGetValue("enabled", out value)) result.Enabled = true.Equals(value);
                    if (row.TryGetValue("continue_after_exit", out value)) result.ContinueAfterExit = Convert.ToBoolean(value);
                    if (row.TryGetValue("start_at_logon", out value)) result.StartAtLogon = Convert.ToBoolean(value);
                    if (row.TryGetValue("upload_limit_kibps", out value)) result.UploadLimitKiBps = Convert.ToInt32(value);
                    if (result.UploadLimitKiBps<0 || result.UploadLimitKiBps>1048576) return new SharingSettings();
                }
                catch { return new SharingSettings(); }
                return result;
            }
        }

        private sealed class TorrentPart { public string Name, Hash; public long Bytes; }
        private sealed class TorrentComponent
        {
            public string Id, TorrentBase64, TorrentSha256;
            public readonly List<TorrentPart> Parts = new List<TorrentPart>();
        }
        private sealed class TorrentManifest
        {
            public readonly List<TorrentComponent> Components = new List<TorrentComponent>();
            public static TorrentManifest Load(string path)
            {
                var root = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
                var transports = (Dictionary<string, object>)root["transports"];
                var bt = (Dictionary<string, object>)transports["bittorrent"];
                if (!Convert.ToBoolean(bt["enabled"])) throw new InvalidDataException("manifest does not enable BitTorrent");
                var comps = (Dictionary<string, object>)bt["components"];
                var rows = new Dictionary<string, TorrentComponent>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in comps)
                {
                    var value = (Dictionary<string, object>)pair.Value;
                    rows[pair.Key] = new TorrentComponent {
                        Id = pair.Key,
                        TorrentBase64 = Convert.ToString(value["torrent_base64"]),
                        TorrentSha256 = Convert.ToString(value["torrent_sha256"]).ToLowerInvariant()
                    };
                }
                var result = new TorrentManifest();
                foreach (Dictionary<string, object> crow in (System.Collections.IEnumerable)root["components"])
                {
                    string id = Convert.ToString(crow["id"]);
                    TorrentComponent component;
                    if (!rows.TryGetValue(id, out component)) continue;
                    foreach (Dictionary<string, object> part in (System.Collections.IEnumerable)crow["parts"])
                        component.Parts.Add(new TorrentPart { Hash = Convert.ToString(part["sha256"]), Name = Convert.ToString(part["name"]), Bytes = Convert.ToInt64(part["bytes"]) });
                    result.Components.Add(component);
                }
                return result;
            }
        }
    }
}

