using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;

// Only project-owned worker sources are embedded. Fetch third-party files directly.
internal static class RenderDelivery
{
    internal const string Version = "py31210-av1610-np226";
    private static readonly string[] Sources = {
        "https://www.python.org/ftp/python/3.12.10/python-3.12.10-embed-amd64.zip",
        "https://files.pythonhosted.org/packages/c8/b9/275df9607f7fb44317ccb1d4be74827185c0d410f52b6e2cd770fe209118/av-16.1.0-cp312-cp312-win_amd64.whl",
        "https://files.pythonhosted.org/packages/36/fa/8c9210162ca1b88529ab76b41ba02d433fd54fecaf6feb70ef9f124683f1/numpy-2.2.6-cp312-cp312-win_amd64.whl"
    };
    private static readonly long[] Sizes = {11133606,31752045,12614190};
    private static readonly string[] Pins = {
        "4ACBED6DD1C744B0376E3B1CF57CE906F9DC9E95E68824584C8099A63025A3C3",
        "F49243B1D27C91CD8C66FDba90A674E344EB8EB917264F36117BF2B6879118FD",
        "C1F9540BE57940698ED329904DB803CF7A402F3FC200BFE599334C9BD84A40B2"
    };
    private static void Fetch(int i, string cache, string dest, Action cancel)
    {
        string path = Path.Combine(cache, Pins[i]+".part");
        using(var file = new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
        {
            if(file.Length>Sizes[i]) file.SetLength(0);
            if(file.Length<Sizes[i])
            {
                var req = (HttpWebRequest)WebRequest.Create(Sources[i]);
                req.AllowAutoRedirect=false;
                req.Timeout=req.ReadWriteTimeout=30000;
                if(file.Length>0) req.AddRange(file.Length);
                using(var res=(HttpWebResponse)req.GetResponse())
                using(var input=res.GetResponseStream())
                {
                    if(res.StatusCode==HttpStatusCode.OK) file.SetLength(0);
                    else if(res.StatusCode!=HttpStatusCode.PartialContent ||
                        res.Headers["Content-Range"]!="bytes "+file.Length+"-"+(Sizes[i]-1)+"/"+Sizes[i])
                        throw new IOException("Unexpected Render Studio download range.");
                    file.Position=file.Length;
                    byte[] buffer=new byte[65536];
                    int count;
                    while((count=input.Read(buffer,0,buffer.Length))>0)
                    {
                        cancel();
                        if(file.Position+count>Sizes[i]) throw new IOException("Oversized runtime download.");
                        file.Write(buffer,0,count);
                    }
                }
            }
            file.Position=0;
            using(var hash=SHA256.Create())
            if(file.Length!=Sizes[i] || !String.Equals(BitConverter.ToString(hash.ComputeHash(file)).Replace("-",""),Pins[i],StringComparison.OrdinalIgnoreCase))
            {
                file.SetLength(0);
                throw new IOException("Runtime verification failed. Retry to download a clean copy.");
            }
            file.Position=0;
            using(var zip=new ZipArchive(file,ZipArchiveMode.Read,true))
            foreach(var item in zip.Entries)
            {
                cancel();
                if(item.Name.Length==0) continue;
                string name=Path.GetFullPath(Path.Combine(dest,item.FullName));
                if(!name.StartsWith(Path.GetFullPath(dest)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Unsafe archive entry.");
                Directory.CreateDirectory(Path.GetDirectoryName(name));
                using(var src=item.Open())
                using(var dst=new FileStream(name,FileMode.CreateNew,FileAccess.Write)) src.CopyTo(dst);
            }
        }
    }

    internal static void Stage(string folder,string cache,Action<string> report,Action cancel)
    {
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(cache);
        string runtime=Path.Combine(folder,"runtime");
        string[] labels={"Python 3.12","PyAV and FFmpeg","NumPy"};
        for(int i=0;i<3;i++)
        {
            cancel();
            report("Preparing Render Studio ( "+(i+1)+" / 3 )  "+labels[i]);
            Fetch(i,cache,i==0?runtime:Path.Combine(runtime,"Lib","site-packages"),cancel);
        }
        File.AppendAllText(Path.Combine(runtime,"python312._pth"),"\r\nLib\\site-packages\r\n");
        foreach(string name in new[]{"worker.py","media.py","transform.py","subjects.py","checksubjects.py","restyle.py"})
        using(var src=typeof(RenderDelivery).Assembly.GetManifestResourceStream("Render."+name))
        using(var dst=new FileStream(Path.Combine(folder,name),FileMode.CreateNew,FileAccess.Write))
            src.CopyTo(dst);
        File.WriteAllText(Path.Combine(folder,"managed.version"),Version);
    }
}
