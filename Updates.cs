using System;
using System.IO;
using System.IO.Compression;
using System.Diagnostics;
using System.Net.Http;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
namespace PepeLoad;
partial class App {
    const string repo="allinex1337/PepeLoad";
    static string rid=>RuntimeInformation.RuntimeIdentifier;
    static string store=>Path.Combine(home,"versions",rid);
    static string pointer=>Path.Combine(store,"active.txt");
    static string relative=>OperatingSystem.IsMacOS()?"PepeLoad.app/Contents/MacOS/PepeLoad":"PepeLoad/PepeLoad"+extension;
    static string[] tools={"yt-dlp","gallery-dl","ffprobe","ffmpeg","deno"};
    static bool Valid(string value)=>value!=null&&Regex.IsMatch(value,@"\A\d{1,5}\.\d{1,5}\.\d{1,5}\z");
    static readonly HttpClient github=new(){Timeout=TimeSpan.FromMinutes(45)};
    static readonly bool testing=Environment.GetCommandLineArgs().Contains("--smoke");
    bool installing,checking;
    record Release(string Version,string Url,long Size,string Hash,Release Core=null);
    Release offered;
    string dismissedVersion;
    readonly DispatcherTimer poll=new(){Interval=TimeSpan.FromHours(6)};
    CancellationTokenSource download;
    static string restart;
    static bool Forward(){
        if(testing||!File.Exists(pointer))return false;
        try{
            var active=File.ReadAllText(pointer);
            if(!Valid(active)||Version.Parse(active)<=Version.Parse(version))return false;
            var target=Path.Combine(store,active,relative);
            if(!File.Exists(target)||Path.GetFullPath(target)==Environment.ProcessPath)return false;
            return Process.Start(new ProcessStartInfo(target){WorkingDirectory=Path.GetDirectoryName(target)})!=null;
        }catch{return false;}
    }
    static void MarkReady(){
        try{
            if(Path.GetFullPath(Path.Combine(store,version,relative))==Environment.ProcessPath){
                File.WriteAllText(pointer+".new",version);
                File.Move(pointer+".new",pointer,true);
            }
        }catch{}
    }
    void InitializeUpdates(){
        github.DefaultRequestHeaders.UserAgent.ParseAdd("PepeLoad/"+version);
        Get<TextBlock>("VersionText").Text="v"+version;
        Btn("UpdateTools").Click+=async delegate{await UpdateTools();};
        Btn("UpdateHub").Click+=async delegate{
            Navigate("Help");
            if(offered==null)await Updates(true);
        };
        Btn("InstallFromHelp").Click+=async delegate{await Install();};
        Btn("Updates").Click+=async delegate{await Updates(true);};
        Btn("Install").Click+=async delegate{await Install();};
        Btn("Dismiss").Click+=delegate{
            if(installing)download?.Cancel();
            else{dismissedVersion=offered?.Version;Get<Border>("Notice").IsVisible=false;}
        };
        poll.Tick+=async delegate{await Updates(false);};
        window.Closed+=delegate{poll.Stop();};
    }
    static Release SelectRelease(string json){
        using var document=JsonDocument.Parse(json);
        var release=document.RootElement;
        string tag=release.GetProperty("tag_name").GetString();
        if(release.GetProperty("draft").GetBoolean()||release.GetProperty("prerelease").GetBoolean()||!tag.StartsWith("v")||!Valid(tag[1..])||Version.Parse(tag[1..])<=Version.Parse(version))return null;
        string filename=$"PepeLoad-{tag[1..]}-{rid}.zip";
        var full=Asset(release,tag,filename)??throw new InvalidDataException();
        return full with{Core=Asset(release,tag,$"Core-{rid}.zip")};
    }
    void Notice(string text){
        Get<TextBlock>("NoticeText").Text=text;
        if(installing)Get<TextBlock>("UpdateInfo").Text=text;
        Get<Border>("Notice").IsVisible=true;
    }
    void ShowRelease(Release release,bool manual){
        offered=release;
        Btn("InstallFromHelp").IsVisible=release!=null;
        Btn("UpdateHub").Content=release==null?"Обновления":"Есть обновление";
        var info=Get<TextBlock>("UpdateInfo");
        if(release==null){
            info.Text=$"Установлена актуальная версия {version} · проверено в {DateTime.Now:HH:mm}";
            Get<Border>("Notice").IsVisible=false;
            return;
        }
        Btn("Install").IsVisible=true;
        Btn("InstallFromHelp").Content="Обновить до "+release.Version;
        info.Text=$"Доступна версия {release.Version} · {Math.Ceiling((release.Core??release).Size/1048576d)} МБ";
        if(manual||release.Version!=dismissedVersion)Notice(info.Text);
    }
    void CheckFailed(Exception error){
        string reason=error switch{
            OperationCanceledException=>"GitHub не ответил вовремя.",
            HttpRequestException {StatusCode:System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests}=>"GitHub временно ограничил запросы.",
            HttpRequestException=>"Нет связи с GitHub. Проверьте подключение.",
            _=>"Не удалось подтвердить выпуск для этой системы."
        };
        Get<TextBlock>("UpdateInfo").Text=reason+" Повтор через 15 минут или по кнопке ниже.";
        if(offered==null)Btn("UpdateHub").Content="Обновления · !";
        poll.Interval=TimeSpan.FromMinutes(15);
    }
    async Task Updates(bool manual){
        if(checking||installing||closeRequested)return;
        checking=true;
        poll.Stop();
        Btn("Updates").IsEnabled=false;
        Btn("UpdateTools").IsEnabled=Btn("Install").IsEnabled=Btn("InstallFromHelp").IsEnabled=false;
        Get<TextBlock>("UpdateInfo").Text="Проверяю обновления…";
        try{
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(18));
            using var request=new HttpRequestMessage(HttpMethod.Get,$"https://api.github.com/repos/{repo}/releases/latest");
            request.Headers.CacheControl=new(){NoCache=true};
            using var response=await github.SendAsync(request,timeout.Token);
            response.EnsureSuccessStatusCode();
            var json=await response.Content.ReadAsStringAsync(timeout.Token);
            ShowRelease(SelectRelease(json),manual);
            poll.Interval=TimeSpan.FromHours(6);
        }catch(Exception error){CheckFailed(error);}
        finally{
            checking=false;
            Btn("Updates").IsEnabled=true;
            Btn("UpdateTools").IsEnabled=Btn("Install").IsEnabled=Btn("InstallFromHelp").IsEnabled=true;
            if(!testing&&!closeRequested)poll.Start();
        }
    }
    static string Unpack(string zip,string stage,Release release,CancellationToken token,bool reuse=false){
        using(var input=File.OpenRead(zip)){
            if(input.Length!=release.Size||!Convert.ToHexString(SHA256.HashData(input)).Equals(release.Hash,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
        }
        using var archive=ZipFile.OpenRead(zip);
        long total=0;
        foreach(var entry in archive.Entries){
            token.ThrowIfCancellationRequested();
            string name=entry.FullName;
            total+=entry.Length;
            if(total>2600000000L||!name.StartsWith(relative.Split('/')[0]+"/",StringComparison.Ordinal)||name.Contains('\\')||name.Contains(':')||name.Split('/').Any(piece=>piece==".."||piece==".")||((entry.ExternalAttributes>>16)&0xf000)==0xa000)throw new InvalidDataException();
            if(name.EndsWith('/'))continue;
            string path=Path.GetFullPath(Path.Combine(stage,name));
            if(!path.StartsWith(stage+Path.DirectorySeparatorChar,StringComparison.Ordinal))throw new InvalidDataException();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            entry.ExtractToFile(path);
        }
        string target=Path.Combine(stage,relative);
        if(reuse)ReuseTools(target,token);
        foreach(string path in tools.Select(tool=>Path.Combine(Path.GetDirectoryName(target),"bin",tool+extension)).Append(target)){
            if(!File.Exists(path))throw new InvalidDataException();
            if(!OperatingSystem.IsWindows())File.SetUnixFileMode(path,UnixFileMode.UserRead|UnixFileMode.UserExecute|UnixFileMode.UserWrite|UnixFileMode.GroupRead|UnixFileMode.GroupExecute|UnixFileMode.OtherRead|UnixFileMode.OtherExecute);
        }
        return target;
    }
    async Task FetchPackage(Release release,string zip,CancellationToken token,string title){
            using var headers=CancellationTokenSource.CreateLinkedTokenSource(token);
            headers.CancelAfter(TimeSpan.FromSeconds(45));
            using(var response=await github.GetAsync(release.Url,HttpCompletionOption.ResponseHeadersRead,headers.Token)){
                headers.CancelAfter(Timeout.InfiniteTimeSpan);
                response.EnsureSuccessStatusCode();
                using var input=await response.Content.ReadAsStreamAsync(token);
                await using var output=new FileStream(zip,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true);
                byte[] buffer=new byte[131072];
                int count,percent=-1;
                while(true){
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(60));
                    count=await input.ReadAsync(buffer,timeout.Token);
                    if(count==0)break;
                    if(output.Position+count>release.Size)throw new InvalidDataException();
                    await output.WriteAsync(buffer.AsMemory(0,count),token);
                    int next=(int)(output.Position*100/release.Size);
                    if(next!=percent){percent=next;Notice(title+" · "+next+"%");}
                }
            }
        if(new FileInfo(zip).Length!=release.Size)throw new InvalidDataException();
    }
    async Task Install(){
        if(installing||offered==null||checking||confirming||closeRequested)return;
        var release=offered;
        installing=true;
        Btn("Updates").IsEnabled=false;
        Btn("InstallFromHelp").IsVisible=false;
        Btn("UpdateTools").IsEnabled=false;
        Btn("UpdateHub").Content="Установка…";
        Btn("Install").IsVisible=false;
        ToolTip.SetTip(Btn("Dismiss"),"Отменить обновление");
        Btn("Start").IsEnabled=false;
        download=new CancellationTokenSource();
        var token=download.Token;
        string temp=Path.Combine(store,"stage-"+Guid.NewGuid().ToString("N"));
        string zip=temp+".zip";
        try{
            Directory.CreateDirectory(temp);
            Notice("Скачиваю обновление…");
            string target=await Stage(release,temp,zip,token);
            using(var test=Process.Start(new ProcessStartInfo(target){ArgumentList={"--verify"},CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(target),RedirectStandardOutput=true})){
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(40));
                try{await test.WaitForExitAsync(timeout.Token);}
                catch{try{test.Kill(true);}catch{} throw;}
                if(test.ExitCode!=0||test.StandardOutput.ReadToEnd().Trim()!=release.Version)throw new InvalidDataException();
            }
            await Dispatcher.UIThread.InvokeAsync(async ()=>{
                Notice("Жду завершения загрузок…");
                while(busy||transfers.Any(entry=>!entry.Done&&!entry.Paused))await Task.Delay(350,token);
                timer.Stop();
                await Task.WhenAll(historySave,journal);
                token.ThrowIfCancellationRequested();
                string final=Path.Combine(store,release.Version);
                if(Directory.Exists(final))Directory.Move(final,temp+".previous");
                Directory.Move(temp,final);
                Save();
                restart=Path.Combine(final,relative);
                installing=false;
                window.Close();
            });
        }catch(Exception error){
            await Dispatcher.UIThread.InvokeAsync(()=>{
                Notice(token.IsCancellationRequested?"Обновление отменено":error is InvalidDataException?"Пакет не прошёл проверку":"Обновление не установлено. Проверьте сеть и место на диске.");
                Btn("Install").IsVisible=true;
                Btn("Updates").IsEnabled=true;
                Btn("InstallFromHelp").IsVisible=true;
                Btn("UpdateTools").IsEnabled=true;
                Btn("UpdateHub").Content="Есть обновление";
                Btn("Start").IsEnabled=busy||Web(Link.Text??"");
                installing=false;
                ToolTip.SetTip(Btn("Dismiss"),"Закрыть");
            });
        }finally{
            try{File.Delete(zip);if(Directory.Exists(temp))Directory.Delete(temp,true);}catch{}
            download.Dispose();
        }
    }
    static int Verify(bool print=true){
        if(tools.Any(tool=>!File.Exists(Path.Combine(bin,tool+extension))))return 1;
        if(print)Console.WriteLine(version);
        return 0;
    }
    static void CheckPackages(){
        string temp=Path.Combine(root,"lime-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try{
            string zip=Path.Combine(temp,"test.zip");
            using(var archive=ZipFile.Open(zip,ZipArchiveMode.Create)){
                foreach(string file in tools.Select(tool=>relative.Substring(0,relative.LastIndexOf('/')+1)+"bin/"+tool+extension).Append(relative)){
                    using var writer=new StreamWriter(archive.CreateEntry(file).Open());
                    writer.Write("test");
                }
            }
            Release Example()=>new("4.3.0","",new FileInfo(zip).Length,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip))).ToLowerInvariant());
            string name=$"PepeLoad-4.3.0-{rid}.zip";
            var data=JsonSerializer.Serialize(new{tag_name="v4.3.0",draft=false,prerelease=false,assets=new[]{new{name,state="uploaded",browser_download_url=$"https://github.com/{repo}/releases/download/v4.3.0/{name}",size=Example().Size,digest="sha256:"+Example().Hash}}});
            var accepted=SelectRelease(data)??throw new Exception("Release missing");
            if(SelectRelease(data.Replace("v4.3.0","v3.0.0"))!=null)throw new Exception("Downgrade");
            var stage=Path.Combine(temp,"stage");
            Unpack(zip,stage,accepted,CancellationToken.None);
            void Reject(Release info){
                try{Unpack(zip,Path.Combine(temp,"blocked"),info,CancellationToken.None);}
                catch(InvalidDataException){return;}
                throw new Exception("Unsafe archive");
            }
            Reject(accepted with{Hash=new string('0',64)});
            using(var archive=ZipFile.Open(zip,ZipArchiveMode.Update))archive.CreateEntry(relative.Split('/')[0]+"/../bad");
            Reject(Example());
        }finally{Directory.Delete(temp,true);}
    }
    async Task TestRecovery(int port){
        string url="http://127.0.0.1:"+port+"/resume.pdf";
        var first=new Transfer{Source=Direct(new Uri(url),"resume","pdf"),Format=new Choice("Original","original","pdf"),Quality="",Folder=defaultFolder};
        transfers.Add(first);SavePending();await journal;
        transfers.Remove(first);first.Cancel.Dispose();
        RestoreQueue();
        var restored=transfers.Single(t=>t.Key==first.Key);
        if(!restored.Paused||restored.Format.Ext!="pdf"||restored.Folder!=defaultFolder)throw new Exception("Recovery failed");
        Resume(restored);
        while(restored.Running)await Task.Delay(50);
        await journal;
        if(!restored.Done||restored.Target==null||File.Exists(pendingPath))throw new Exception("Resume failed "+restored.Info.Text);
        byte[] bytes=File.ReadAllBytes(restored.Target);
        if(bytes.Length!=262144||bytes.Where((b,i)=>b!=(byte)(i%251)).Any())throw new Exception("Incorrect resumed content");
        Console.WriteLine("Recovered queue and exact bytes after interrupted connection");
    }

    async Task Smoke(){
        CheckPackages();
        int savedMode=Combo("Performance").SelectedIndex;
        for(int i=0;i<5;i++){
            Combo("Performance").SelectedIndex=i;
            if(performance!=i||FragmentCount<1||CpuThreads<1||DownloadSlots<1)throw new Exception("Invalid profile");
        }
        Combo("Performance").SelectedIndex=savedMode;
        Load(false);
        if(performance!=savedMode)throw new Exception("Profile did not persist");
        if(CanonicalLink("https://youtu.be/abcdefghijk?si=test")!="https://www.youtube.com/watch?v=abcdefghijk")throw new Exception("Short URL");
        if(int.TryParse(Environment.GetEnvironmentVariable("PEPELOAD_TEST_PORT"),out int port)){
            await Task.Run(()=>TestEncoders(Path.Combine(home,"fixture.mp4")));
            Link.Text="http://127.0.0.1:"+port+"/test.mp4";
            await Task.Delay(1300);
            while(busy)await Task.Delay(100);
            if(items.Count!=1)throw new Exception(Get<TextBlock>("Summary").Text);
            EnqueueSelection();
            while(transfers.Any(entry=>!entry.Done&&!entry.Paused))await Task.Delay(100);
            if(transfers.Any(t=>t.Paused))throw new Exception(transfers.First(t=>t.Paused).Info.Text);
            await historySave;
            var saved=transfers.Single().Target;
            if(!File.Exists(saved)||Path.GetDirectoryName(saved)!=defaultFolder||!File.Exists(historyFile))throw new Exception("Portable download failed");
            await TestRecovery(port);
        }
        Navigate("Settings");
        int previousIcon=iconChoice;
        var grid=Get<Avalonia.Controls.Primitives.UniformGrid>("IconGrid");
        if(grid.Children.Count!=10)throw new Exception("Missing window icons");
        for(int index=0;index<grid.Children.Count;index++){
            ((Button)grid.Children[index]).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            if(iconChoice!=index||window.Icon!=titleLoops[index][tick])throw new Exception("Icon selection failed");
            if(loops[index].Distinct().Count()<2||previews[index].Source!=loops[index][tick])throw new Exception("Missing animation");
        }
        var animate=Get<CheckBox>("AnimateIcons");
        bool priorMotion=Flag("AnimateIcons");
        animate.IsChecked=false;SyncAnimation();Save();Load(false);
        if(Flag("AnimateIcons")||iconTimer.IsEnabled||tick!=0)throw new Exception("Animation toggle failed");
        animate.IsChecked=true;SyncAnimation();
        await Task.Delay(350);
        if(tick==0||window.Icon!=titleLoops[iconChoice][tick])throw new Exception("Animation clock failed");
        animate.IsChecked=priorMotion;SyncAnimation();Save();
        Load(false);
        if(iconChoice!=9)throw new Exception("Icon did not persist");
        SetIcon(previousIcon);
        Save();
        int previous=Combo("ThemeChoice").SelectedIndex;
        Combo("ThemeChoice").SelectedIndex=3;
        Load(false);
        if(Combo("ThemeChoice").SelectedIndex!=3||((SolidColorBrush)window.Resources["bg"]).Color!=Parse(forest[0]))throw new Exception("Forest theme did not persist");
        Combo("ThemeChoice").SelectedIndex=previous;
        Navigate("History");Navigate("Help");Navigate("Home");
        var sample=new Release("4.3.0","",1048576,"");
        ShowRelease(sample,false);
        if(!Get<Border>("Notice").IsVisible)throw new Exception("Missing offer");
        poll.Start();
        await Task.Delay(500);
        Btn("Dismiss").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if(Get<Border>("Notice").IsVisible)throw new Exception("Notification still visible");
        if(!poll.IsEnabled||!Btn("InstallFromHelp").IsVisible)throw new Exception("Dismiss disabled updates");
        poll.Stop();
        ShowRelease(sample,false);
        if(Get<Border>("Notice").IsVisible)throw new Exception("Repeated notification");
        ShowRelease(sample,true);
        if(!Get<Border>("Notice").IsVisible)throw new Exception("Manual check hidden");
        ShowRelease(sample with {Version="4.3.1"},false);
        CheckFailed(new HttpRequestException());
        if(poll.Interval!=TimeSpan.FromMinutes(15)||!Btn("InstallFromHelp").IsVisible)throw new Exception("Retry failed");
        ShowRelease(null,false);
        if(Btn("InstallFromHelp").IsVisible||Get<Border>("Notice").IsVisible)throw new Exception("Stale offer");
        window.Close();
    }
}
