using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
namespace PepeLoad;
partial class App {
    static readonly string[] sharedTools={"ffmpeg","ffprobe","deno"};
    static string componentRoot=>Path.Combine(root,"Components",rid,version);
    static string ToolPath(string name){
        if(name is "gallery-dl" or "yt-dlp"){
            try{
                string hash=File.ReadAllText(Path.Combine(componentRoot,"current"));
                if(Regex.IsMatch(hash,@"\A[a-f0-9]{64}\z")){
                    string path=Path.Combine(componentRoot,hash,name+extension);
                    if(File.Exists(path))return path;
                }
            }catch{}
        }
        return Path.Combine(bin,name+extension);
    }
    static string Digest(string file){
        using var stream=File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
    static Release Asset(JsonElement release,string tag,string name){
        string url=$"https://github.com/{repo}/releases/download/{tag}/{name}";
        foreach(var item in release.GetProperty("assets").EnumerateArray()){
            if(item.GetProperty("name").GetString()!=name||item.GetProperty("state").GetString()!="uploaded"||item.GetProperty("browser_download_url").GetString()!=url)continue;
            var digest=item.GetProperty("digest").GetString();
            long size=item.GetProperty("size").GetInt64();
            if(size>0&&size<1200000000&&Regex.IsMatch(digest??"",@"\Asha256:[a-f0-9]{64}\z"))return new(tag.TrimStart('v'),url,size,digest[7..]);
        }
        return null;
    }
    static void ReuseTools(string target,CancellationToken token){
        string directory=Path.Combine(Path.GetDirectoryName(target),"bin");
        var hashes=JsonSerializer.Deserialize<string[]>(File.ReadAllText(Path.Combine(directory,"reuse.json")));
        if(hashes.Length!=sharedTools.Length)throw new InvalidDataException();
        for(int i=0;i<sharedTools.Length;i++){
            token.ThrowIfCancellationRequested();
            string filename=sharedTools[i]+extension;
            string dest=Path.Combine(directory,filename);
            File.Copy(Path.Combine(bin,filename),dest);
            if(Digest(dest)!=hashes[i])throw new InvalidDataException();
        }
        File.Delete(Path.Combine(directory,"reuse.json"));
    }
    async Task<string> Stage(Release release,string temp,string zip,CancellationToken token){
        foreach(var part in new[]{release.Core,release}){
            if(part==null)continue;
            try{
                Directory.CreateDirectory(temp);
                CheckSpace(temp,part.Size+650000000);
                await FetchPackage(part,zip,token,part==release?"Обновление":"Только изменения");
                Notice("Проверяю обновление…");
                return await Task.Run(()=>Unpack(zip,temp,part,token,part!=release),token);
            }catch(Exception) when(part!=release&&!token.IsCancellationRequested){
                await Task.Run(()=>{File.Delete(zip);if(Directory.Exists(temp))Directory.Delete(temp,true);});
                Notice("Загружаю полный пакет…");
            }
        }
        throw new InvalidDataException();
    }
    async Task UpdateTools(){
        if(installing||checking||closeRequested||confirming)return;
        var label=Get<TextBlock>("ToolInfo");
        var button=Btn("UpdateTools");
        button.IsEnabled=false;installing=true;
        Btn("Updates").IsEnabled=false;Btn("InstallFromHelp").IsEnabled=false;
        Btn("Install").IsVisible=false;
        download=new CancellationTokenSource();
        var token=download.Token;
        string temp=Path.Combine(componentRoot,Guid.NewGuid().ToString("N"));
        string zip=temp+".zip";
        try{
            label.Text="Проверяю yt-dlp и gallery-dl…";
            Notice(label.Text);
            string tag="tools-v"+version;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(20000);
            using var response=await github.GetAsync($"https://api.github.com/repos/{repo}/releases/tags/{tag}",timeout.Token);
            if(response.StatusCode==System.Net.HttpStatusCode.NotFound){label.Text="Для этой версии отдельных обновлений пока нет.";return;}
            response.EnsureSuccessStatusCode();
            using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            var package=Asset(doc.RootElement,tag,$"Tools-{rid}.zip")??throw new InvalidDataException();
            string dest=Path.Combine(componentRoot,package.Hash);
            var active=Path.Combine(componentRoot,"current");
            if(File.Exists(active)&&File.ReadAllText(active)==package.Hash&&new[]{"yt-dlp","gallery-dl"}.All(n=>File.Exists(Path.Combine(dest,n+extension)))){
                label.Text="Последний пакет инструментов уже установлен.";return;
            }
            Directory.CreateDirectory(temp);
            await FetchPackage(package,zip,token,"Инструменты");
            await Task.Run(()=>{
                if(Digest(zip)!=package.Hash)throw new InvalidDataException();
                using var archive=ZipFile.OpenRead(zip);
                foreach(var name in new[]{"yt-dlp","gallery-dl"}){
                    var entry=archive.GetEntry(name+extension)??throw new InvalidDataException();
                    if(entry.Length>150000000)throw new InvalidDataException();
                    string file=Path.Combine(temp,name+extension);
                    entry.ExtractToFile(file);
                    if(!OperatingSystem.IsWindows())File.SetUnixFileMode(file,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
                    using var proc=Process.Start(new ProcessStartInfo(file,"--version"){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=temp});
                    using var cancel=token.Register(()=>{try{proc.Kill(true);}catch{}});
                    if(!proc.WaitForExit(30000)){proc.Kill(true);throw new TimeoutException();}
                    if(proc.ExitCode!=0)throw new InvalidDataException();
                }
            },token);
            token.ThrowIfCancellationRequested();
            if(Directory.Exists(dest))Directory.Move(dest,temp+".old");
            Directory.Move(temp,dest);
            File.WriteAllText(active+".new",package.Hash);
            File.Move(active+".new",active,true);
            lock(recent)recent.Clear();
            label.Text="yt-dlp и gallery-dl обновлены.";
        }catch(Exception){label.Text=token.IsCancellationRequested?"Обновление отменено.":"Не удалось обновить инструменты. Проверьте сеть и место на диске.";}
        finally{
            try{File.Delete(zip);if(Directory.Exists(temp))Directory.Delete(temp,true);}catch{}
            installing=false;download.Dispose();
            Get<Border>("Notice").IsVisible=false;
            Btn("Updates").IsEnabled=Btn("InstallFromHelp").IsEnabled=button.IsEnabled=true;
            if(offered!=null)ShowRelease(offered,false);
        }
    }
}
