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
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

[assembly:System.Reflection.AssemblyVersion("3.1.0.0")]
partial class App {
    sealed class Transfer {
        public Item Source;
        public Choice Format;
        public string Quality,Folder,Target;
        public int Rate,Reserved;
        public bool CpuOnly,Fast,AddId,Running,Done,Network;
        public readonly Stopwatch Clock=new Stopwatch();
        public readonly CancellationTokenSource Cancel=new CancellationTokenSource();
        public IntPtr Handle;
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
    readonly SemaphoreSlim converters=new SemaphoreSlim(1);
    readonly object bandwidthLock=new object();
    readonly DispatcherTimer pulse=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(350)};
    int parallel=3,cap,activeDirect,reserved;
    Task historySave=Task.FromResult(0);
    static string Duration(TimeSpan elapsed){
        return ((long)elapsed.TotalHours>0?((long)elapsed.TotalHours).ToString()+":":"")+elapsed.Minutes.ToString("00")+":"+elapsed.Seconds.ToString("00")+"."+ (elapsed.Milliseconds/100);
    }
    void InitializeQueue(){
        Combo("Parallel").ItemsSource=new[]{"1 файл","2 файла","3 файла · оптимально","4 файла","5 файлов","6 файлов"};
        Combo("Parallel").SelectionChanged+=delegate{if(ready&&!changing){ConfigureQueue();Save();}};
        Btn("RemoveDone").Click+=delegate{
            foreach(var item in transfers.Where(entry=>entry.Done).ToList()){
                Get<StackPanel>("Jobs").Children.Remove(item.Row);
                transfers.Remove(item);
            }
            RefreshQueue();
        };
        Btn("Updates").Click+=async delegate{await Updates();};
        pulse.Tick+=delegate{RefreshQueue();};
    }
    void ConfigureQueue(){
        parallel=Math.Max(1,Combo("Parallel").SelectedIndex+1);
        lock(bandwidthLock)cap=new[]{0,1,3,5,10,20}[Math.Max(0,Combo("Speed").SelectedIndex)]*1048576;
        Pump();
    }
    void Allocate(Transfer transfer){
        lock(bandwidthLock){
            transfer.Network=true;
            if(transfer.Source.Direct||transfer.Format.Type=="cover")activeDirect++;
            else{
                transfer.Reserved=cap==0?0:Math.Max(1024,Math.Min(cap/parallel,cap-reserved));
                reserved+=transfer.Reserved;
            }
        }
    }
    void ReleaseNetwork(Transfer transfer){
        lock(bandwidthLock){
            if(!transfer.Network)return;
            transfer.Network=false;
            if(transfer.Source.Direct||transfer.Format.Type=="cover")activeDirect--;
            else reserved-=transfer.Reserved;
        }
    }
    void Throttle(Transfer transfer,int bytes){
        double remaining=bytes;
        while(remaining>0){
            int share;
            lock(bandwidthLock){
                if(cap==0)return;
                share=Math.Max(1024,(cap-reserved)/Math.Max(1,activeDirect));
            }
            int ms=Math.Min(150,(int)Math.Ceiling(remaining*1000/share));
            if(transfer.Cancel.Token.WaitHandle.WaitOne(ms))throw new OperationCanceledException();
            remaining-=share*ms/1000.0;
        }
    }
    void EnqueueSelection(){
        if(busy||items.Count==0||closeRequested)return;
        var choice=Combo("Format").SelectedItem as Choice;
        if(choice==null)return;
        var selected=Current()==null?items:new List<Item>{Current()};
        int count=selected.Count;
        foreach(var item in selected){
            var format=choice.Type=="batch"?(item.Direct?new Choice("","original",item.Ext):new Choice("","video","mp4")):choice;
            var transfer=new Transfer{Source=item,Format=format,Quality=Combo("Quality").SelectedItem as string??"",Folder=folder,Rate=bitrate,CpuOnly=Combo("Encoder").SelectedIndex==2,Fast=Combo("Encoder").SelectedIndex==0,AddId=Flag("AddID")};
            transfers.Add(transfer);
            AddRow(transfer);
        }
        Link.Clear();
        Status("Добавлено в очередь: "+count+" · можно вставить следующую ссылку");
        Pump();
    }
    void AddRow(Transfer transfer){
        var card=new Border{Margin=new Thickness(0,7,0,0),Padding=new Thickness(11,8,8,9),CornerRadius=new CornerRadius(10)};
        card.SetResourceReference(Border.BackgroundProperty,"panel");
        var dock=new DockPanel();
        var action=new Button{Content="Отмена",Height=30,FontSize=12,Width=75,Margin=new Thickness(6,0,0,0)};
        DockPanel.SetDock(action,Dock.Right);
        dock.Children.Add(action);
        var main=new StackPanel();
        var name=new TextBlock{Text=transfer.Source.Name+" · "+transfer.Format.Ext.ToUpperInvariant(),TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=transfer.Source.Name,FontSize=13};
        var info=new TextBlock{FontSize=12,Margin=new Thickness(0,2,0,4),TextTrimming=TextTrimming.CharacterEllipsis};
        info.SetResourceReference(TextBlock.ForegroundProperty,"muted");
        var progress=new ProgressBar{Height=3,BorderThickness=new Thickness(0)};
        progress.SetResourceReference(ProgressBar.ForegroundProperty,"accent");
        progress.SetResourceReference(ProgressBar.BackgroundProperty,"field");
        main.Children.Add(name);main.Children.Add(info);main.Children.Add(progress);
        dock.Children.Add(main);card.Child=dock;
        transfer.Row=card;transfer.Info=info;transfer.Progress=progress;transfer.Action=action;
        action.Click+=delegate{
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
            if(transfer.Handle!=IntPtr.Zero)TerminateJobObject(transfer.Handle,1);
        }else Complete(transfer,"Отменено");
    }
    void Complete(Transfer transfer,string message){
        transfer.Clock.Stop();
        transfer.Running=false;transfer.Done=true;
        transfer.Report(message);
        transfer.Action.IsEnabled=true;transfer.Action.Content=transfer.Target==null?"Убрать":"Показать";
        transfer.Progress.Visibility=Visibility.Collapsed;
        transfer.Info.Text=Duration(transfer.Clock.Elapsed)+" · "+message;transfer.Info.ToolTip=message;
        transfer.Cancel.Dispose();
        if(transfer.Handle!=IntPtr.Zero){CloseHandle(transfer.Handle);transfer.Handle=IntPtr.Zero;}
    }
    void RefreshQueue(){
        int running=0,waiting=0;
        foreach(var transfer in transfers){
            if(transfer.Done)continue;
            if(transfer.Running)running++;else waiting++;
            transfer.Info.Text=transfer.Running?Duration(transfer.Clock.Elapsed)+" · "+transfer.Message:"В очереди";
            transfer.Progress.IsIndeterminate=transfer.Running&&transfer.Percent<0;
            transfer.Progress.Value=Math.Max(0,transfer.Percent);
        }
        Get<TextBlock>("Totals").Text=running+waiting==0?"Очередь":"В работе: "+running+"   ·   ждут: "+waiting;
        Get<TextBlock>("EmptyQueue").Visibility=transfers.Count==0?Visibility.Visible:Visibility.Collapsed;
        Btn("RemoveDone").IsEnabled=transfers.Any(entry=>entry.Done);
        if(running==0)pulse.Stop();else pulse.Start();
    }
    void Pump(){
        if(closeRequested){FinishClose();return;}
        int free=parallel-transfers.Count(entry=>entry.Running);
        foreach(var transfer in transfers.Where(entry=>!entry.Done&&!entry.Running).Take(Math.Max(0,free)).ToArray())Execute(transfer);
        RefreshQueue();
    }
    string ProcessFile(Transfer transfer){
        var item=transfer.Source;
        var option=transfer.Format;
        string directory=Path.Combine(transfer.Folder,".lime-"+Guid.NewGuid().ToString("N"));
        try{
            Directory.CreateDirectory(directory);
            string result=Prepare(item,option,transfer.Quality,directory,transfer,transfer.Fast,transfer.Rate);
            transfer.Cancel.Token.ThrowIfCancellationRequested();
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
            try{if(Directory.Exists(directory))Directory.Delete(directory,true);}catch{}
        }
    }
    async void Execute(Transfer transfer){
        transfer.Running=true;transfer.Clock.Start();transfer.Report("Подключение…");
        transfer.Handle=CreateJobObject(IntPtr.Zero,null);
        if(transfer.Handle==IntPtr.Zero){Complete(transfer,"Не удалось создать задачу.");await Task.Yield();Pump();return;}
        Allocate(transfer);
        try{
            transfer.Target=await Task.Run(()=>ProcessFile(transfer));
            Complete(transfer,"Готово");
            history.Insert(0,new Entry{PathName=transfer.Target,Date=DateTime.Now.ToString("dd.MM.yyyy   HH:mm"),Kind=transfer.Format.Ext.ToUpperInvariant(),Elapsed=Duration(transfer.Clock.Elapsed)});
            PersistHistory();
            if(Get<StackPanel>("HistoryPage").IsVisible)RenderHistory();
            if(!closeRequested&&Flag("ShowFolder")&&!transfers.Any(entry=>!entry.Done))Reveal(transfer.Target);
        }catch(Exception error){
            if(!transfer.Done)Complete(transfer,transfer.Cancel.IsCancellationRequested?"Отменено":error.GetBaseException().Message);
            else Status("Ошибка при обновлении истории.");
        }finally{Pump();}
    }
    void PersistHistory(){
        var snapshot=history.ToArray();
        historySave=historySave.ContinueWith(previous=>{
            try{
                string temp=historyFile+".tmp";
                if(snapshot.Length==0){File.Delete(historyFile);File.Delete(temp);return;}
                File.WriteAllText(temp,Json().Serialize(snapshot),Encoding.UTF8);
                if(File.Exists(historyFile))File.Replace(temp,historyFile,null);else File.Move(temp,historyFile);
            }catch{window.Dispatcher.BeginInvoke(new Action(()=>Status("История не сохранена. Проверьте права на папку.")));}
        },TaskScheduler.Default);
    }
    void CloseQueue(CancelEventArgs evt){
        if(closeRequested){evt.Cancel=busy||transfers.Any(entry=>entry.Running)||!historySave.IsCompleted;return;}
        if(transfers.Any(entry=>!entry.Done)&&MessageBox.Show(window,"Отменить все незавершённые загрузки и выйти?","LimeDrop",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes){evt.Cancel=true;return;}
        timer.Stop();pulse.Stop();closeRequested=true;
        foreach(var transfer in transfers.Where(entry=>!entry.Done))CancelOne(transfer);
        if(busy)Stop();
        evt.Cancel=busy||transfers.Any(entry=>entry.Running)||!historySave.IsCompleted;
        if(evt.Cancel){window.IsEnabled=false;window.Dispatcher.BeginInvoke(new Action(FinishClose));}
    }
    async void FinishClose(){
        if(busy||transfers.Any(entry=>entry.Running))return;
        await historySave;
        if(window.IsLoaded)window.Close();
    }
    async Task Updates(){
        var label=Get<TextBlock>("UpdateInfo");
        Btn("Updates").IsEnabled=false;
        try{
            string file=Path.Combine(root,"repository.txt");
            string repo=File.Exists(file)?File.ReadAllText(file).Trim():"";
            if(!Regex.IsMatch(repo,@"^[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9][A-Za-z0-9_.-]*$")){
                label.Text="Канал обновлений пока не подключён. Версия 3.1.0.";return;
            }
            label.Text="Проверяю GitHub · "+repo;
            using(var request=new HttpRequestMessage(HttpMethod.Get,"https://api.github.com/repos/"+repo+"/releases/latest")){
                request.Headers.UserAgent.ParseAdd("LimeDrop/3.1.0");
                using(var response=await client.SendAsync(request)){
                    response.EnsureSuccessStatusCode();
                    var data=Dict(Json().DeserializeObject(await response.Content.ReadAsStringAsync()));
                    Version version;
                    if(!Version.TryParse(Str(data,"tag_name").TrimStart('v','V'),out version))throw new Exception();
                    if(version<=new Version("3.1.0")){label.Text="Установлена актуальная версия · "+repo;return;}
                    label.Text="Доступна версия "+version;
                    if(MessageBox.Show(window,"Открыть выпуск "+version+" в браузере?\nGitHub: "+repo,"LimeDrop",MessageBoxButton.YesNo)==MessageBoxResult.Yes)
                        Process.Start("https://github.com/"+repo+"/releases/latest");
                }
            }
        }catch{label.Text="Не удалось проверить выпуск. Проверьте подключение и адрес репозитория.";}
        finally{Btn("Updates").IsEnabled=true;}
    }
}
