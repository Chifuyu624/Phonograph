// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.Win32;

namespace Phonograph.Launcher
{
    // Values pinned from Microsoft's dotnet/release-metadata/10.0/releases.json.
    // The desktop ZIP contains only the desktop shared framework.
    internal sealed class RuntimeFiles
    {
        internal const string VersionNumber = "10.0.16";
        internal const string Host = "builds.dotnet.microsoft.com";
        internal readonly string Arch, Cache, Offline;
        internal readonly Part[] Parts;
        internal string Location;
        internal sealed class Part
        {
            internal readonly string FileName, Hash, Url;
            internal readonly long Length;
            internal Part(string arch, bool desktop, long length, string hash)
            {
                Length = length;
                Hash = hash;
                FileName = (desktop ? "windowsdesktop-runtime-" : "dotnet-runtime-") + VersionNumber + "-win-" + arch + ".zip";
                Url = "https://" + Host + "/dotnet/" + (desktop ? "WindowsDesktop/" : "Runtime/") + VersionNumber + "/" + FileName;
            }
        }

        internal RuntimeFiles(string arch, string cache, string offline)
        {
            Arch = arch;
            Cache = Path.Combine(cache, VersionNumber, arch);
            Offline = offline;
            if (arch != "x86" && arch != "x64") throw new ArgumentException("architecture");
            Parts = arch == "x86" ? new[] {
                new Part(arch, false, 33980506, "6d3b64c0d059c54f6515fe70fed11c2304f7e2c2492e81d5f9120b1352db27c18bf9eb5512f2cf8ea190258285f7d5bf80de27db80a87f27b58c6d9125e3594a"),
                new Part(arch, true, 36709144, "5078e7aa24c99e8d4f22e7ffc0c5d17aa161d2412b2e0fb50ce0154389898a211d05d977561dc851ca3d74abe2a711022aad154a4779b79ee3a53f3cac4cff59")
            } : new[] {
                new Part(arch, false, 36983775, "49d59abed15d08c1369a9b8b4441dc472ef95a915d38c0c1090d0b2d6b5fa9e430cf4e6a410629afeab54dac4b3b0d102ebcdc07ae3930f5954dcf8fe0c30858"),
                new Part(arch, true, 39173088, "081637c3a6da892d79d44b7590bbfb5d773788999b91b56dc3a944bc292f5c52a158861b3d71f685037702604aec89e48b2d938407d44b582eb80513de361a76")
            };
        }

        internal void Find()
        {
            // Prefer a serviced system installation, including newer patches.
            var folder=Arch=="x86" ? Environment.SpecialFolder.ProgramFilesX86 : Environment.SpecialFolder.ProgramFiles;
            string registered=null;
            using (var view = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
            using (var key = view.OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions\" + Arch))
                if (key != null) registered = key.GetValue("InstallLocation") as string;
            foreach (string path in new[]{registered, Path.Combine(Environment.GetFolderPath(folder),"dotnet")})
                if (!String.IsNullOrWhiteSpace(path) && Path.IsPathRooted(path) && Usable(path)) { Location=path; return; }
            Location=Usable(Cache) ? Cache : null;
        }

        bool IsHost(string path)
        {
            try
            {
                using (var pe=new BinaryReader(File.OpenRead(path)))
                {
                    if (pe.ReadUInt16()!=0x5a4d) return false;
                    pe.BaseStream.Position=0x3c;
                    int offset=pe.ReadInt32();
                    if (offset<64 || offset>pe.BaseStream.Length-6) return false;
                    pe.BaseStream.Position=offset;
                    return pe.ReadUInt32()==0x4550 && pe.ReadUInt16()==(Arch=="x86" ? 0x14c : 0x8664);
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        internal bool Usable(string dir)
        {
            if (!IsHost(Path.Combine(dir,"dotnet.exe"))) return false;
            var fx = Path.Combine(dir, "shared", "Microsoft.WindowsDesktop.App");
            if (!Directory.Exists(fx)) return false;
            foreach (var path in Directory.GetDirectories(fx,"10.0.*"))
            {
                var name=Path.GetFileName(path);
                Version v;
                if (!Version.TryParse(name,out v) || v.Major!=10 || v.Minor!=0 || v<new Version(VersionNumber)) continue;
                if (File.Exists(Path.Combine(path,"PresentationFramework.dll")) &&
                    File.Exists(Path.Combine(path,"Microsoft.WindowsDesktop.App.runtimeconfig.json")) &&
                    IsHost(Path.Combine(dir,"host","fxr",name,"hostfxr.dll")) &&
                    IsHost(Path.Combine(dir,"shared","Microsoft.NETCore.App",name,"coreclr.dll"))) return true;
            }
            return false;
        }

        internal string LocalFile(Part p)
        {
            var path=Path.Combine(Offline,p.FileName);
            if (File.Exists(path)) return path;
            var cached=Cache+"-"+p.FileName;
            return File.Exists(cached) ? cached : null;
        }

        internal long DownloadBytes()
        {
            return Location!=null ? 0 : Parts.Where(p=>LocalFile(p)==null).Sum(p=>p.Length);
        }

        static void Verify(Part part, Stream file)
        {
            using (var hash=SHA512.Create())
                if (file.Length!=part.Length || !String.Equals(BitConverter.ToString(hash.ComputeHash(file)).Replace("-",""),part.Hash,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SHA-512 mismatch: "+part.FileName);
            file.Position=0;
        }

        static void Download(Part part,string target,Action<long> progress,CancellationToken cancel)
        {
            var request=(HttpWebRequest)WebRequest.Create(part.Url);
            request.AllowAutoRedirect=false;
            request.Timeout=30000;
            request.ReadWriteTimeout=30000;
            using (cancel.Register(request.Abort))
            using (var response=(HttpWebResponse)request.GetResponse())
            using (var source=response.GetResponseStream())
            using (var dest=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                if (response.StatusCode!=HttpStatusCode.OK) throw new IOException("HTTP "+(int)response.StatusCode);
                byte[] buffer=new byte[81920];
                int n;
                while ((n=source.Read(buffer,0,buffer.Length))>0)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (dest.Length+n>part.Length) throw new InvalidDataException(part.FileName);
                    dest.Write(buffer,0,n);
                    progress(n);
                }
            }
        }

        internal void Prepare(bool allowNetwork,Action<long> progress,CancellationToken cancel)
        {
            if (Location!=null) return;
            var parent=Directory.CreateDirectory(Path.GetDirectoryName(Cache));
            using (var guard=new FileStream(Cache+".lock",FileMode.OpenOrCreate,FileAccess.Write,FileShare.None))
            {
                if (Usable(Cache)) { Location=Cache; return; }
                string stage=Path.Combine(parent.FullName,Arch+"-"+Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(stage);
                try
                {
                    foreach (Part part in Parts)
                    {
                        cancel.ThrowIfCancellationRequested();
                        string zip=LocalFile(part);
                        string saved=Cache+"-"+part.FileName;
                        bool downloaded=zip==null;
                        if (downloaded)
                        {
                            if (!allowNetwork) throw new FileNotFoundException(part.FileName);
                            zip=Path.Combine(stage,part.FileName);
                            Download(part,zip,progress,cancel);
                        }
                        try
                        {
                            using (var source=File.Open(zip,FileMode.Open,FileAccess.Read,FileShare.Read))
                            {
                                Verify(part,source);
                                using (var archive=new ZipArchive(source,ZipArchiveMode.Read,true))
                                {
                                    foreach (var entry in archive.Entries)
                                    {
                                        cancel.ThrowIfCancellationRequested();
                                        string path=Path.GetFullPath(Path.Combine(stage,entry.FullName));
                                        if (!path.StartsWith(stage+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                                            throw new InvalidDataException("Invalid runtime entry");
                                        if (entry.Name.Length==0) continue;
                                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                                        entry.ExtractToFile(path);
                                    }
                                }
                            }
                        }
                        catch (InvalidDataException)
                        {
                            // Never remove a user-supplied offline file.
                            if (zip==saved && File.Exists(saved)) File.Delete(saved);
                            throw;
                        }
                        if (downloaded) File.Move(zip,saved);
                    }
                    cancel.ThrowIfCancellationRequested();
                    if (!Usable(stage)) throw new InvalidDataException("Incomplete .NET runtime");
                    if (Directory.Exists(Cache)) Directory.Move(Cache,Cache+".old-"+Guid.NewGuid().ToString("N"));
                    Directory.Move(stage,Cache);
                    Location=Cache;
                    foreach (var part in Parts)
                    {
                        var saved=Cache+"-"+part.FileName;
                        if (File.Exists(saved)) File.Delete(saved);
                    }
                }
                finally
                {
                    // Only our random, private staging subdirectory can be removed.
                    if (Directory.Exists(stage) && Path.GetDirectoryName(Path.GetFullPath(stage))==parent.FullName)
                        Directory.Delete(stage,true);
                }
            }
        }
    }
}
