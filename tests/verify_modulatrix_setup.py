"""Run existing acquisition tests against an isolated copy with OS integration omitted."""
import sys, subprocess, shutil, tempfile
from pathlib import Path

root = Path(__file__).resolve().parents[1]
out = Path(sys.argv[1]).resolve()
assert out.is_relative_to(root / "tests/generated")
work = Path(tempfile.mkdtemp(dir=out,prefix="isolated-"))
installer = root / "packaging/installer"
source = (installer / "Acquisition.cs").read_text(encoding="utf-8-sig")
# Leave selection, verification, installation, extraction and teardown intact.
# Synthetic camera scripts are fixture-owned and consist solely of exit 0.
for name,body in (("SyncSharingFirewallRule",""),("TryWriteInstallStateValues","return true;"),
                  ("DeleteInstallStateValues",""),("CreateStartMenuShortcut",""),("RemoveStartMenuShortcut","")):
    pos = next(line for line in source.splitlines() if "private " in line and " "+name+"(" in line)
    a = source.index("{",source.index(pos))
    b = source.index("\n        }",a)
    source = source[:a]+"{ "+body+source[b:]
source = source.replace(r'Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true)',"(RegistryKey)null")
assert "OpenSubKey(" not in source and "CreateSubKey(" not in source and 'RunNetsh("' not in source
copy = work/"Acquisition.cs"
copy.write_text(source,encoding="utf-8-sig")
exe = work/"Acquisition.Isolated.exe"
compiler=Path("C:/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe")
subprocess.run([compiler,"/nologo","/define:CONSOLE","/platform:x64","/out:"+str(exe),
    *["/reference:System."+ref+".dll" for ref in ("Windows.Forms","Drawing","Web.Extensions","IO.Compression","IO.Compression.FileSystem")],
    copy,installer/"Maintenance.cs",root/"src/ComponentLayout.cs",root/"src/RenderDelivery.cs"],check=True)
shutil.copytree(out/"installer/sharing-runtime",work/"sharing-runtime")
for name in ("verify_acquisition","verify_torrent_sharing"):
    args=[sys.executable,"-B",root/"tests"/(name+".py"),"--acquisition",exe,"--work",work/name]
    if name.endswith("sharing"):
        args.extend(["--seeder",work/"sharing-runtime/FLUXFORM.Seeder.exe"])
    result=subprocess.run(args,timeout=240)
    print(name,result.returncode,flush=True)
    if result.returncode:
        sys.exit(result.returncode)
