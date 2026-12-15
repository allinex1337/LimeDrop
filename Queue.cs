using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PepeLoad;
partial class App {
    sealed class Transfer {
        public Item Source;
        public Choice Format;
        public string Quality,Folder,Target;
        public int Rate;
        public string Key=Guid.NewGuid().ToString("N");
        public bool Paused;
        public Button Drop;
        public string Engine;
        public bool PreferGpu,CpuOnly,Fast,AddId,Running,Done,Network;
        public readonly Stopwatch Clock=new Stopwatch();
        public readonly CancellationTokenSource Cancel=new CancellationTokenSource();

        public volatile string Message="В очереди";
        public volatile int Percent=-1;
        public Border Row;
        public TextBlock Info;
        public ProgressBar Progress;
        public Button Action;
        public void Report(string message,double percent=-1){
            Message=message;
            Percent=(int)percent;
        }
    }
    readonly List<Transfer> transfers=new List<Transfer>();
    readonly SemaphoreSlim lightConverters=new SemaphoreSlim(1);
    readonly SemaphoreSlim converters=new SemaphoreSlim(1);
    readonly object bandwidthLock=new object();
    readonly DispatcherTimer pulse=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(350)};
    int parallel=3,cap;
    Task historySave=Task.FromResult(0);
    static string Duration(TimeSpan elapsed){
        return ((long)elapsed.TotalHours>0?((long)elapsed.TotalHours).ToString()+":":"")+elapsed.Minutes.ToString("00")+":"+elapsed.Seconds.ToString("00")+"."+ (elapsed.Milliseconds/100);
    }
    void InitializeQueue(){
        Combo("Performance").ItemsSource=new[]{"Сбалансированный","Экономичный","Максимальный","Фоновый","Пользовательский"};
        Combo("Fragments").ItemsSource=new[]{"1 поток","2 потока","3 потока","4 потока","5 потоков","6 потоков","7 потоков","8 потоков"};
        foreach(var key in new[]{"Performance","Fragments"})Combo(key).SelectionChanged+=delegate{if(ready&&!changing){ConfigureQueue();Save();}};
        Combo("Parallel").ItemsSource=new[]{"1 файл","2 файла","3 файла · оптимально","4 файла","5 файлов","6 файлов"};
        Combo("Parallel").SelectionChanged+=delegate{if(ready&&!changing){ConfigureQueue();Save();}};
        Btn("RemoveDone").Click+=delegate{
            foreach(var item in transfers.Where(entry=>entry.Done).ToList()){
                Get<StackPanel>("Jobs").Children.Remove(item.Row);
                transfers.Remove(item);
            }
            RefreshQueue();
        };

        pulse.Tick+=delegate{RefreshQueue();};
    }
    void ConfigureQueue(){
        performance=Math.Max(0,Combo("Performance").SelectedIndex);
        customFragments=Math.Max(1,Combo("Fragments").SelectedIndex+1);
        Combo("Fragments").IsVisible=performance==4;
        Combo("Parallel").IsVisible=Get<TextBlock>("ConcurrentLabel").IsVisible=performance is 0 or 4;
        pulse.Interval=TimeSpan.FromMilliseconds(performance is 1 or 3?800:350);
        parallel=Math.Max(1,Combo("Parallel").SelectedIndex+1);
        lock(bandwidthLock)cap=new[]{0,1,3,5,10,20}[Math.Max(0,Combo("Speed").SelectedIndex)]*1048576;
        Pump();
    }
    void Allocate(Transfer transfer){
        lock(bandwidthLock){
            transfer.Network=true;
            networkCount++;
        }
    }
    void ReleaseNetwork(Transfer transfer){
        lock(bandwidthLock){
            if(!transfer.Network)return;
            transfer.Network=false;networkCount--;
        }
        Dispatcher.UIThread.Post(Pump);
    }
    void Throttle(Transfer transfer,int bytes){
        double remaining=bytes;
        while(remaining>0){
            int share=Share();
            if(share==0)return;
            int ms=Math.Min(150,(int)Math.Ceiling(remaining*1000/share));
            if(transfer.Cancel.Token.WaitHandle.WaitOne(ms))throw new OperationCanceledException();
            remaining-=share*ms/1000.0;
        }
    }
    void EnqueueSelection(){
        if(installing||busy||items.Count==0||closeRequested)return;
        var choice=Combo("Format").SelectedItem as Choice;
        if(choice==null)return;
        var selected=CurrentItem()==null?items:new List<Item>{CurrentItem()};
        int count=selected.Count;
        foreach(var item in selected){
            var format=choice.Type=="batch"?(item.Direct?new Choice("","original",item.Ext):new Choice("","video","mp4")):choice;
            var transfer=new Transfer{Source=item,Format=format,Quality=Combo("Quality").SelectedItem as string??"",Folder=folder,Rate=bitrate,PreferGpu=Combo("Encoder").SelectedIndex==3,CpuOnly=Combo("Encoder").SelectedIndex==2,Fast=Combo("Encoder").SelectedIndex==0,AddId=Flag("AddID")};
            transfers.Add(transfer);
            AddRow(transfer);
        }
        SavePending();
        Link.Text="";
        Status("Добавлено в очередь: "+count+" · можно вставить следующую ссылку");
        Pump();
    }
    void AddRow(Transfer transfer){
        var card=new Border{Margin=new Thickness(0,7,0,0),Padding=new Thickness(11,8,8,9),CornerRadius=new CornerRadius(10)};
        card.Background=(IBrush)window.Resources["panel"];
        var dock=new DockPanel();
        var action=new Button{Content="Отмена",MinHeight=36,VerticalAlignment=Avalonia.Layout.VerticalAlignment.Center,FontSize=13,MinWidth=86,Padding=new Thickness(10,5),Margin=new Thickness(6,0,0,0)};
        DockPanel.SetDock(action,Dock.Right);
        var drop=new Button{Content="×",MinWidth=28,Padding=new Thickness(4),IsVisible=false,VerticalAlignment=Avalonia.Layout.VerticalAlignment.Center};
        transfer.Drop=drop;ToolTip.SetTip(drop,"Убрать задание и удалить его временные файлы");
        drop.Click+=delegate{CancelOne(transfer);Pump();};
        DockPanel.SetDock(drop,Dock.Right);dock.Children.Add(drop);
        dock.Children.Add(action);
        var main=new StackPanel();
        var name=new TextBlock{Text=transfer.Source.Name+" · "+transfer.Format.Ext.ToUpperInvariant(),TextTrimming=TextTrimming.CharacterEllipsis,FontSize=13};
        var info=new TextBlock{FontSize=12,Margin=new Thickness(0,2,0,4),TextWrapping=TextWrapping.Wrap};
        info.Foreground=(IBrush)window.Resources["muted"];
        var progress=new ProgressBar{Height=3,BorderThickness=new Thickness(0)};
        progress.Foreground=(IBrush)window.Resources["accent"];
        progress.Background=(IBrush)window.Resources["field"];
        main.Children.Add(name);main.Children.Add(info);main.Children.Add(progress);
        dock.Children.Add(main);card.Child=dock;
        transfer.Row=card;transfer.Info=info;transfer.Progress=progress;transfer.Action=action;
        action.Click+=delegate{
            if(transfer.Paused){Resume(transfer);return;}
            if(transfer.Done){
                if(transfer.Target!=null)Reveal(transfer.Target);
                else{transfers.Remove(transfer);Get<StackPanel>("Jobs").Children.Remove(card);RefreshQueue();}
            }else{CancelOne(transfer);Pump();}
        };
        Get<StackPanel>("Jobs").Children.Add(card);
    }
    void CancelOne(Transfer transfer){
        if(transfer.Done)return;
        transfer.Action.IsEnabled=false;
        if(transfer.Running){
            transfer.Cancel.Cancel();

        }else Complete(transfer,"Отменено");
    }
    void Complete(Transfer transfer,string message){
        transfer.Clock.Stop();
        transfer.Running=false;transfer.Done=true;transfer.Paused=false;transfer.Drop.IsVisible=false;
        if(!closeRequested){SavePending();_ = Task.Run(()=>Discard(transfer));}
        transfer.Report(message);
        transfer.Action.IsEnabled=true;transfer.Action.Content=transfer.Target==null?"Убрать":"Показать";
        transfer.Progress.IsVisible=false;
        transfer.Info.Text=Duration(transfer.Clock.Elapsed)+" · "+message;ToolTip.SetTip(transfer.Info,message);
        transfer.Cancel.Dispose();

    }
    void RefreshQueue(){
        int running=0,waiting=0;
        foreach(var transfer in transfers){
            if(transfer.Done||transfer.Paused)continue;
            if(transfer.Running)running++;else waiting++;
            if(window.WindowState==WindowState.Minimized||currentPage!="Home")continue;
            transfer.Info.Text=transfer.Running?Duration(transfer.Clock.Elapsed)+" · "+transfer.Message:"В очереди";
            transfer.Progress.IsIndeterminate=transfer.Running&&transfer.Percent<0;
            transfer.Progress.Value=Math.Max(0,transfer.Percent);
        }
        Get<TextBlock>("Totals").Text=running+waiting==0?"Очередь":"В работе: "+running+"   ·   ждут: "+waiting;
        Get<TextBlock>("EmptyQueue").IsVisible=transfers.Count==0;
        Btn("RemoveDone").IsEnabled=transfers.Any(entry=>entry.Done);
        if(running==0)pulse.Stop();else pulse.Start();
    }
    void Pump(){
        if(closeRequested){FinishClose();return;}
        int free=Math.Min(DownloadSlots-networkCount,DownloadSlots+2-transfers.Count(entry=>entry.Running));
        foreach(var transfer in transfers.Where(entry=>!entry.Done&&!entry.Running&&!entry.Paused).Take(Math.Max(0,free)).ToArray())Execute(transfer);
        RefreshQueue();
    }
    string ProcessFile(Transfer transfer){
        var item=transfer.Source;
        var option=transfer.Format;
        string directory=Parts(transfer);
        try{
            Directory.CreateDirectory(transfer.Folder);
            Directory.CreateDirectory(directory);
            if(File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))throw new IOException("Недоступная папка задания");
            CheckSpace(directory,0);
            string result=Prepare(item,option,transfer.Quality,directory,transfer,transfer.Fast,transfer.Rate);
            transfer.Cancel.Token.ThrowIfCancellationRequested();
            if(transfer.Format.Type is "video" or "audio"){
                transfer.Report("Проверяю файл…");
                bool stream=false;
                string expected=transfer.Format.Type;
                var error=Run("ffprobe","-v error -protocol_whitelist file,pipe -show_entries stream=codec_type -of csv=p=0 "+Quote(result),directory,line=>{if(line.StartsWith(expected,StringComparison.Ordinal))stream=true;},transfer,30000);
                if(error!=null||!stream){File.Delete(Path.Combine(directory,"ready.txt"));throw new InvalidDataException("Проверка медиапотока не пройдена. Повторите загрузку.");}
            }
            if(new FileInfo(result).Length==0)throw new Exception("Получен пустой файл.");
            string title=SafeName(item.Name+(transfer.AddId&&!string.IsNullOrEmpty(item.Id)?" ["+item.Id+"]":""));
            if(option.Type=="cover")title+=" — обложка";
            if(option.Type=="subs"||option.Type=="auto")title+="."+transfer.Quality;
            for(int suffix=1;;suffix++){
                string target=Path.Combine(transfer.Folder,title+(suffix==1?"":" ("+suffix+")")+"."+option.Ext);
                transfer.Cancel.Token.ThrowIfCancellationRequested();
                try{File.Move(result,target);return target;}
                catch(IOException){if(!File.Exists(target)&&!Directory.Exists(target))throw;}
            }
        }finally{
            ReleaseNetwork(transfer);

        }
    }
    async void Execute(Transfer transfer){
        transfer.Running=true;transfer.Clock.Start();transfer.Report("Подключение…");

        Allocate(transfer);
        try{
            await journal;
            transfer.Target=await Task.Run(()=>ProcessFile(transfer));
            Complete(transfer,transfer.Engine==null?"Готово":"Готово · "+transfer.Engine);
            history.Insert(0,new Entry{PathName=Path.GetRelativePath(home,transfer.Target),Date=DateTime.Now.ToString("dd.MM.yyyy   HH:mm"),Kind=transfer.Format.Ext.ToUpperInvariant(),Elapsed=Duration(transfer.Clock.Elapsed)});
            PersistHistory();
            if(Get<StackPanel>("HistoryPage").IsVisible)RenderHistory();
            if(!closeRequested&&Flag("ShowFolder")&&!transfers.Any(entry=>!entry.Done))Reveal(transfer.Target);
        }catch(Exception error){
            if(!transfer.Done){
                ReleaseNetwork(transfer);
                if(transfer.Cancel.IsCancellationRequested)Complete(transfer,"Отменено");
                else Pause(transfer,error.GetBaseException().Message);
            }
            else Status("Ошибка при обновлении истории.");
        }finally{Pump();}
    }
    void PersistHistory(){
        var snapshot=history.ToArray();
        historySave=historySave.ContinueWith(previous=>{
            try{
                string temp=historyFile+".tmp";
                if(snapshot.Length==0){File.Delete(historyFile);File.Delete(temp);return;}
                File.WriteAllText(temp,JsonSerializer.Serialize(snapshot),Encoding.UTF8);
                if(File.Exists(historyFile))File.Replace(temp,historyFile,null);else File.Move(temp,historyFile);
            }catch{Dispatcher.UIThread.Post(new Action(()=>Status("История не сохранена. Проверьте права на папку.")));}
        },TaskScheduler.Default);
    }
    bool confirming;
    async void Closing(object sender,WindowClosingEventArgs evt){
        if(installing||confirming){evt.Cancel=true;return;}
        if(closeRequested){evt.Cancel=busy||transfers.Any(entry=>entry.Running)||!historySave.IsCompleted||!journal.IsCompleted;return;}
        if(transfers.Any(entry=>!entry.Done&&!entry.Paused)){
            evt.Cancel=true;
            confirming=true;
            bool accepted=await Confirm("Сохранить очередь и выйти? Продолжить загрузки можно при следующем запуске.");
            confirming=false;
            if(!accepted)return;
            closeRequested=true;
            timer.Stop();pulse.Stop();
            foreach(var entry in transfers.Where(entry=>!entry.Done))CancelOne(entry);
            if(busy)Stop();
            FinishClose();
            return;
        }
        timer.Stop();pulse.Stop();closeRequested=true;
        foreach(var transfer in transfers.Where(entry=>!entry.Done))CancelOne(transfer);
        if(busy)Stop();
        evt.Cancel=busy||transfers.Any(entry=>entry.Running)||!historySave.IsCompleted||!journal.IsCompleted;
        if(evt.Cancel){window.IsEnabled=false;Dispatcher.UIThread.Post(new Action(FinishClose));}
    }
    async void FinishClose(){
        if(busy||transfers.Any(entry=>entry.Running))return;
        await Task.WhenAll(historySave,journal);
        if(window.IsLoaded)window.Close();
    }
}

