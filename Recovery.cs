using System;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace PepeLoad;
partial class App {
    record Pending(string Key,Item Source,Choice Format,string Quality,string Folder,int Rate,bool PreferGpu,bool CpuOnly,bool Fast,bool AddId);
    static readonly JsonSerializerOptions stateJson=new(){IncludeFields=true};
    static string pendingPath=>Path.Combine(root,"queue.json");
    static string Parts(Transfer t)=>Path.Combine(root,"Parts",t.Key);
    static void CheckSpace(string folder,long bytes){
        var drive=DriveInfo.GetDrives().Where(d=>folder.StartsWith(d.Name,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal)).OrderByDescending(d=>d.Name.Length).FirstOrDefault();
        if(drive==null)return;
        if(drive.IsReady&&drive.AvailableFreeSpace<bytes+32L*1024*1024)
            throw new IOException("Недостаточно места на диске. Освободите место и повторите.");
    }
    static void Discard(Transfer t){
        try{
            var path=Parts(t);
            if(Directory.Exists(path)&&!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))Directory.Delete(path,true);
        }catch{}
    }
    Task journal=Task.CompletedTask;
    void SavePending(){
        var snapshot=transfers.Where(t=>!t.Done).Select(t=>new Pending(t.Key,t.Source,t.Format,t.Quality,Path.GetRelativePath(home,t.Folder),t.Rate,t.PreferGpu,t.CpuOnly,t.Fast,t.AddId)).ToArray();
        journal=journal.ContinueWith(_=>{
            try{
                if(snapshot.Length==0){File.Delete(pendingPath);return;}
                File.WriteAllBytes(pendingPath+".tmp",JsonSerializer.SerializeToUtf8Bytes(snapshot,stateJson));
                File.Move(pendingPath+".tmp",pendingPath,true);
            }catch{Dispatcher.UIThread.Post(()=>Status("Не удалось сохранить очередь. Проверьте место на диске."));}
        },TaskScheduler.Default);
    }
    void RestoreQueue(){
        if(!File.Exists(pendingPath))return;
        try{
            var ids=new HashSet<string>();
            foreach(var p in JsonSerializer.Deserialize<Pending[]>(File.ReadAllBytes(pendingPath),stateJson)){
                if(p?.Source==null||p.Format==null||!Guid.TryParseExact(p.Key,"N",out _)||!ids.Add(p.Key)
                    ||!Web(p.Source.Url)||p.Source.Name==null||p.Rate<0||p.Rate>=rates.Length
                    ||!Regex.IsMatch(p.Format.Ext??"",@"\A[a-z0-9]{1,10}\z")
                    ||(p.Source.Direct&&!Regex.IsMatch(p.Source.Ext??"",@"\A[a-z0-9]{1,10}\z"))
                    ||!Regex.IsMatch(p.Quality??"",@"\A[\p{L}\d._() -]{0,100}\z")
                    ||p.Format.Type is not ("original" or "photo" or "audio" or "video" or "cover" or "subs" or "auto"))continue;
                var t=new Transfer{Key=p.Key,Source=p.Source,Format=p.Format,Quality=p.Quality,Folder=ResolveFolder(p.Folder),
                    Rate=p.Rate,PreferGpu=p.PreferGpu,CpuOnly=p.CpuOnly,Fast=p.Fast,AddId=p.AddId,Paused=true};
                transfers.Add(t);AddRow(t);Pause(t,"Задание восстановлено");
            }
            if(transfers.Count>0)Status("Очередь восстановлена. Нажмите «Продолжить» у нужных файлов.");
            RefreshQueue();
        }catch{Status("Не удалось прочитать сохранённую очередь.");}
    }
    void Pause(Transfer t,string reason){
        t.Clock.Stop();t.Running=false;t.Paused=true;t.Action.Content="Продолжить";t.Action.IsEnabled=true;
        t.Info.Text=reason;t.Progress.IsVisible=false;t.Drop.IsVisible=true;
    }
    void Resume(Transfer t){
        if(installing||closeRequested)return;
        t.Paused=false;t.Progress.IsVisible=true;t.Drop.IsVisible=false;t.Action.Content="Отмена";
        Pump();
    }
    volatile int performance;
    int DownloadSlots{get{
        var memory=GC.GetGCMemoryInfo();
        if(memory.HighMemoryLoadThresholdBytes>0&&memory.MemoryLoadBytes>=memory.HighMemoryLoadThresholdBytes)return 1;
        return performance switch{1 or 3=>1,2=>6,_=>parallel};
    }}
    int CpuThreads=>performance switch{1=>2,3=>Math.Max(1,Environment.ProcessorCount/4),2=>Math.Min(32,Environment.ProcessorCount),_=>Math.Clamp(Environment.ProcessorCount-2,1,16)};
    int FragmentCount=>performance switch{1 or 3=>1,2=>Math.Clamp(12/Math.Max(1,networkCount),2,8),4=>customFragments,_=>Math.Clamp(6/Math.Max(1,networkCount),1,4)};
    volatile int customFragments=3,networkCount;
    int Share(){lock(bandwidthLock)return cap==0?0:Math.Max(1024,cap/Math.Max(1,networkCount));}
    static void WaitRetry(Transfer t,int attempt){
        t.Report("Соединение прервано · повтор "+attempt+" из 2");
        if(t.Cancel.Token.WaitHandle.WaitOne(1000*attempt*attempt))throw new OperationCanceledException();
    }
    readonly Dictionary<string,(DateTime Time,List<Item> Items)> recent=new();
    List<Item> CachedInspect(Uri uri){
        var key=uri.AbsoluteUri;
        lock(recent)if(recent.TryGetValue(key,out var hit)&&DateTime.UtcNow-hit.Time<TimeSpan.FromMinutes(2))return hit.Items;
        var found=Inspect(uri);
        if(found.Count>0&&found.Count<100)lock(recent){
            if(recent.Count>=12)recent.Remove(recent.MinBy(x=>x.Value.Time).Key);
            recent[key]=(DateTime.UtcNow,found);
        }
        return found;
    }
}
