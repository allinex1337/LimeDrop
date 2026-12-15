global using Avalonia;
global using Avalonia.Controls;
global using Avalonia.Media;
global using Avalonia.Threading;
global using Avalonia.Input;
global using Avalonia.Controls.ApplicationLifetimes;
global using Avalonia.Platform.Storage;
global using Avalonia.Markup.Xaml;
global using Avalonia.Styling;
global using System.Text.Json;
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia.Input.Platform;
namespace PepeLoad;
partial class App : Application {
    static string PortableRoot(){
        var here=new DirectoryInfo(AppContext.BaseDirectory);
        if(OperatingSystem.IsMacOS()&&here.Name=="MacOS"&&here.Parent?.Name=="Contents")
            here=here.Parent.Parent;
        var parent=here.Parent;
        if(parent?.Parent?.Name==System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier&&parent.Parent.Parent?.Name=="versions"&&Valid(parent.Name))
            here=parent.Parent.Parent.Parent;
        else if(OperatingSystem.IsMacOS()&&here.Name.EndsWith(".app"))return Path.Combine(here.Parent.FullName,"PepeLoad Files");
        return here.FullName;
    }
    static readonly string home=PortableRoot();
    static readonly string root=Path.Combine(home,"Data");
    static readonly string bin=Path.Combine(AppContext.BaseDirectory,"bin");
    static string ResolveFolder(string value){
        if(string.IsNullOrWhiteSpace(value))return defaultFolder;
        try{
            string path=Path.GetFullPath(value,home);
            string relative=Path.GetRelativePath(home,path);
            if(relative==".."||relative.StartsWith(".."+Path.DirectorySeparatorChar)||Path.IsPathRooted(relative))return defaultFolder;
            return path;
        }catch{return defaultFolder;}
    }
    static readonly string extension = OperatingSystem.IsWindows()?".exe":"";
    static readonly string defaultFolder=Path.Combine(home,"Downloads");
    static readonly string version=typeof(App).Assembly.GetName().Version.ToString(3);
    static readonly string config = Path.Combine(root,"settings.txt");
    static readonly string[] videos = {"MP4","MKV","WebM","MOV","AVI","M4V","FLV","TS"};
    static readonly string[] audios = {"MP3","M4A","WAV","FLAC","AAC","OGG","Opus","AIFF","WMA"};
    static readonly string[] sizes = {"Лучшее","4320p · 8K","2160p · 4K","1440p","1080p","720p","480p","360p"};
    static readonly string[] rates = {"320 кбит/с","256 кбит/с","192 кбит/с","128 кбит/с","96 кбит/с"};
    static readonly string[] limits = {"","1M","3M","5M","10M","20M"};
    static readonly string[] navigation = {"Home","History","Settings","Help"};
    static readonly string[] pages = {"DownloadPage","HistoryPage","SettingsPage","HelpPage"};
    static readonly string[] accents = {"#BCDC4D","#66DBF8","#C197FF","#FFAB61","#FA8AB2"};
    static readonly string[] dark = {"#090A09","#151615","#222322","#F5F6F4","#A6A9A3"};
    static readonly string[] light = {"#F4F5F5","#FFFFFF","#E9EBEC","#171920","#535965"};
    static readonly string[] midnight = {"#0C111C","#141D2C","#222D40","#F2F6FF","#A9B6CD"};
    static readonly string[] forest = {"#0A1713","#12271F","#204034","#EEFBF2","#A3C6B4"};
    Window window;
    bool changing, busy, ready;
    volatile bool cancelled;
    string folder;
    int videoFormat, audioFormat, resolution, bitrate;
    T Get<T>(string name) where T:Control => window.FindControl<T>(name)??throw new InvalidOperationException(name);
    Button Btn(string name){return Get<Button>(name);}
    ComboBox Combo(string name){return Get<ComboBox>(name);}
    bool Flag(string name){return Get<CheckBox>(name).IsChecked==true;}
    TextBox Link {get{return Get<TextBox>("Link");}}
    ProgressBar Bar {get{return Get<ProgressBar>("Progress");}}
    void Status(string text){Get<TextBlock>("Status").Text=text;}
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr handle,int command);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr handle);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsIconic(IntPtr handle);
    [System.Runtime.InteropServices.DllImport("user32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)] static extern int MessageBoxW(IntPtr parent,string text,string title,uint flags);
    static void Alert(string text){
        if(OperatingSystem.IsWindows()&&!testing)MessageBoxW(IntPtr.Zero,text,"PepeLoad",0x40);
        else Console.Error.WriteLine(text);
    }
    static int ActivateExisting(){
        if(!OperatingSystem.IsWindows())return 0;
        using var current=Process.GetCurrentProcess();
        for(int attempt=0;attempt<15;attempt++){
            foreach(var other in Process.GetProcesses()){
                using(other){
                    try{
                        if(other.Id==current.Id||other.SessionId!=current.SessionId||!other.ProcessName.StartsWith("PepeLoad",StringComparison.OrdinalIgnoreCase)||other.MainWindowTitle!="PepeLoad")continue;
                        if(other.MainModule?.FileName!=Environment.ProcessPath)continue;
                        var handle=other.MainWindowHandle;
                        if(handle==IntPtr.Zero)continue;
                        if(IsIconic(handle))ShowWindowAsync(handle,9);
                        if(!SetForegroundWindow(handle))Alert("PepeLoad уже открыт. Переключитесь на него на панели задач.");
                        return 0;
                    }catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
                }
            }
            System.Threading.Thread.Sleep(180);
        }
        Alert("PepeLoad уже запущен. Дождитесь открытия окна или закройте предыдущую копию.");
        return 0;
    }
    [STAThread] static int Main(string[] args){
        try{return Launch(args);}
        catch(Exception error){
            string log=Path.Combine(root,"startup.log");
            try{File.WriteAllText(log,error.ToString());}catch{log="";}
            Alert("Не удалось запустить PepeLoad. "+error.GetBaseException().Message+Environment.NewLine+log);
            return 1;
        }
    }
    static int Launch(string[] args){
        if(args.Contains("--verify"))return Verify();
        Directory.CreateDirectory(root);
        Directory.SetCurrentDirectory(home);
        Directory.CreateDirectory(defaultFolder);
        if(Forward())return 0;
        using var guard=new System.Threading.Mutex(true,"PepeLoad4-"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(root)))[..16],out bool owner);
        if(!owner)return ActivateExisting();
        if(Verify(false)!=0){Alert("Не найдены компоненты PepeLoad. Распакуйте весь ZIP вместе с папкой bin.");return 2;}
        int result=AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
        guard.ReleaseMutex();
        if(restart!=null){
            try{Process.Start(new ProcessStartInfo(restart){WorkingDirectory=Path.GetDirectoryName(restart)});}
            catch{Process.Start(Environment.ProcessPath);}
        }
        return result;
    }
    public override void Initialize(){Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());}
    public override void OnFrameworkInitializationCompleted(){
        if(ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime){
            window=new Shell();
            lifetime.MainWindow=window;
            Init();
            window.Opened+=delegate{Dispatcher.UIThread.Post(async ()=>{
                if(lifetime.Args.Contains("--smoke")){await Smoke();return;}
                MarkReady();
                await Updates(false);
            });};
        }
        base.OnFrameworkInitializationCompleted();
    }
    async Task<bool> Confirm(string question){
        var dialog=new Window{Title="PepeLoad",Icon=window.Icon,Width=375,MinHeight=164,SizeToContent=SizeToContent.Height,CanResize=false,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var yes=new Button{Content="Да"};
        var no=new Button{Content="Отмена",IsCancel=true};
        yes.Click+=delegate{dialog.Close(true);};
        no.Click+=delegate{dialog.Close(false);};
        dialog.Content=new StackPanel{Spacing=20,Margin=new Thickness(22),Children={new TextBlock{Text=question,TextWrapping=TextWrapping.Wrap},new StackPanel{Orientation=Avalonia.Layout.Orientation.Horizontal,Spacing=10,Children={no,yes}}}};
        return await dialog.ShowDialog<bool>(window);
    }
    void Init(){
        window.Closing+=Closing;
        InitializeUpdates();
        foreach(string name in navigation){string page=name;Btn(name).Click+=delegate{Navigate(page);};}
        Btn("Paste").Click+=async delegate{
            try{string value=(await window.Clipboard.TryGetTextAsync()??"").Trim();if(value==Link.Text)Changed();else Link.Text=value;Link.Focus();Link.SelectAll();}
            catch{Status("Попробуйте Ctrl + V.");}
        };
        Link.TextChanged+=delegate{Changed();};
        Link.KeyDown+=(sender,evt)=>{if(evt.Key==Key.Enter && !busy){if(items.Count>0)EnqueueSelection();else Changed();}};
        Btn("Start").Click+= delegate{
            if(busy){Stop();Status("Отмена…");}
            else if(items.Count>0)EnqueueSelection();else Changed();
        };
        Btn("Clear").Click+=async delegate{if(await Confirm("Очистить историю? Файлы останутся на диске."))ClearHistory();};
        Combo("Part").SelectionChanged+=delegate{if(!changing)Options();};
        Combo("Format").SelectionChanged+=delegate{if(!changing)Quality();};
        Combo("Quality").SelectionChanged+=delegate{if(!changing)RememberQuality();};
        timer.Tick+=async delegate{timer.Stop();if(!busy)await Analyze();};
        InitializeQueue();
        LoadHistory();
        Btn("Browse").Click+=async delegate{
            var result=await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions{Title="Папка загрузок"});
            if(result.FirstOrDefault()?.TryGetLocalPath() is string path){
                if(ResolveFolder(path)!=path){Status("Выберите подпапку внутри "+home);return;}
                SetFolder(path);Save();
            }
        };
        Btn("Open").Click+=delegate{Reveal(null);};
        Btn("Manual").Click+=delegate{try{Process.Start(new ProcessStartInfo("https://github.com/allinex1337/PepeLoad#readme"){UseShellExecute=true});}catch{Status("Не удалось открыть браузер.");}};
        Combo("ThemeChoice").ItemsSource=new[]{"Тёмная","Светлая","Полночь","Лес"};
        Combo("ColorChoice").ItemsSource=new[]{"Лайм","Лёд","Сирень","Персик","Роза"};
        Combo("Speed").ItemsSource=new[]{"Без ограничений","1 МБ/с","3 МБ/с","5 МБ/с","10 МБ/с","20 МБ/с"};
        Combo("Encoder").ItemsSource=new[]{"Быстро · без пересжатия, если возможно","Для монтажа · Авто GPU / CPU","Для монтажа · только CPU","Для монтажа · приоритет GPU"};
        SetupIcons();
        Load(false);
        foreach(string key in new[]{"ColorChoice","ThemeChoice","Speed","Encoder"})
            Combo(key).SelectionChanged+=delegate{if(!changing){Theme();ConfigureQueue();Save();}};
        foreach(string key in new[]{"ShowFolder","AddID","OnTop"})
            Get<CheckBox>(key).Click+=delegate{window.Topmost=Flag("OnTop");Save();};
        Btn("Reset").Click+=delegate{Load(true);ConfigureQueue();Save();if(items.Count>0)Options();};
        ConfigureQueue();
        Navigate("Home");
        if(!testing)RestoreQueue();
    }
    static readonly string[] iconNames={"Росток","Метеор","Планер","Кассета","Лягушка","Призма","Разряд","Пульс","Байт","Лис"};
    int iconChoice;
    const int Frog=4;
    readonly DispatcherTimer iconTimer=new(){Interval=TimeSpan.FromMilliseconds(100)};
    readonly List<Image> previews=new();
    readonly List<Avalonia.Media.Imaging.Bitmap[]> loops=new();
    readonly List<WindowIcon[]> titleLoops=new();
    int tick;
    void DrawIcons(){
        if(currentPage=="Settings")
            for(int i=0;i<previews.Count;i++)previews[i].Source=loops[i][tick];
        var next=titleLoops[iconChoice][tick];
        if(window.Icon!=next)window.Icon=next;
    }
    void SyncAnimation(){
        iconTimer.Stop();
        if(!Flag("AnimateIcons"))tick=0;
        DrawIcons();
        if(window.IsVisible&&window.WindowState!=WindowState.Minimized&&Flag("AnimateIcons"))iconTimer.Start();
    }
    void SetupIcons(){
        var grid=Get<Avalonia.Controls.Primitives.UniformGrid>("IconGrid");
        using var reader=new BinaryReader(Avalonia.Platform.AssetLoader.Open(new Uri("avares://PepeLoad/Icons/loops.bin")));
        for(int index=0;index<iconNames.Length;index++){
            int choice=index;
            string number=(index+1).ToString("00");
            int count=reader.ReadByte();
            var order=reader.ReadBytes(32);
            var frames=new Avalonia.Media.Imaging.Bitmap[count];
            var titles=new WindowIcon[count];
            for(int i=0;i<count;i++){
                using var stream=new MemoryStream(reader.ReadBytes(reader.ReadUInt16()));
                frames[i]=new Avalonia.Media.Imaging.Bitmap(stream);
                titles[i]=new WindowIcon(frames[i]);
            }
            loops.Add(order.Select(i=>frames[i]).ToArray());
            titleLoops.Add(order.Select(i=>titles[i]).ToArray());
            var image=new Image{Source=frames[0],Width=32,Height=32};
            RenderOptions.SetBitmapInterpolationMode(image,Avalonia.Media.Imaging.BitmapInterpolationMode.None);
            var button=new Button{Content=image};
            button.Classes.Add("pixel");
            string label=number+" · "+iconNames[index];
            Avalonia.Automation.AutomationProperties.SetName(button,label);
            ToolTip.SetTip(button,label);
            button.Click+=delegate{SetIcon(choice);Save();};
            grid.Children.Add(button);
            previews.Add(image);
        }
        iconTimer.Tick+=delegate{tick=(tick+1)%32;DrawIcons();};
        window.Opened+=delegate{SyncAnimation();};
        window.PropertyChanged+=(_,e)=>{
            if(e.Property==Window.WindowStateProperty||e.Property==Visual.IsVisibleProperty)SyncAnimation();
        };
        window.Closed+=delegate{iconTimer.Stop();};
        Get<CheckBox>("AnimateIcons").Click+=delegate{SyncAnimation();Save();};
    }
    void SetIcon(int choice){
        iconChoice=choice;
        DrawIcons();
        Get<TextBlock>("IconLabel").Text="Значок окна · "+(choice+1).ToString("00")+" "+iconNames[choice];
        var buttons=Get<Avalonia.Controls.Primitives.UniformGrid>("IconGrid").Children;
        for(int index=0;index<buttons.Count;index++)buttons[index].Classes.Set("chosen",index==choice);
    }
    string currentPage;
    void Highlight(string name,bool active){
        Btn(name).Background=(IBrush)window.Resources[active?"tint":"bg"];
        Btn(name).Foreground=(IBrush)window.Resources[active?"accent":"muted"];
    }
    void Navigate(string page){
        currentPage=page;
        DrawIcons();
        for(int index=0;index<pages.Length;index++){
            bool active=navigation[index]==page;
            Get<StackPanel>(pages[index]).IsVisible=active;
            Highlight(navigation[index],active);
        }
        if(page=="History")RenderHistory();
        Get<ScrollViewer>("Scroll").ScrollToHome();
    }
    void SetFolder(string value){
        folder=value;
        var block=Get<TextBlock>("Folder");
        block.Text=Path.GetRelativePath(home,value);ToolTip.SetTip(block,value);
    }
    Color Parse(string hex){return Color.Parse(hex);}
    void Theme(){
        int index=Combo("ThemeChoice").SelectedIndex;
        RequestedThemeVariant=index==1?ThemeVariant.Light:ThemeVariant.Dark;
        string[] palette=index==1?light:index==2?midnight:index==3?forest:dark;
        string[] keys={"bg","panel","field","ink","muted"};
        for(int number=0;number<keys.Length;number++)window.Resources[keys[number]]=new SolidColorBrush(Parse(palette[number]));
        int selected=Combo("ColorChoice").SelectedIndex;
        Color accent=Parse(accents[selected]);
        window.Resources["tint"]=new SolidColorBrush(Color.FromArgb(38,accent.R,accent.G,accent.B));
        window.Resources["accent"]=new SolidColorBrush(index==1?Parse(new[]{"#527400","#006887","#7740AD","#994B00","#A32A62"}[selected]):accent);
        if(currentPage!=null)foreach(string name in navigation)Highlight(name,currentPage==name);
        window.Resources["actionInk"]=index==1?Brushes.White:Brushes.Black;
        Btn("Start").Foreground=index==1?Brushes.White:Brushes.Black;
        foreach(var entry in transfers){
            entry.Row.Background=(IBrush)window.Resources["panel"];
            entry.Info.Foreground=(IBrush)window.Resources["muted"];
            entry.Progress.Foreground=(IBrush)window.Resources["accent"];
            entry.Progress.Background=(IBrush)window.Resources["field"];
        }
    }
    void Load(bool reset){
        ready=false;changing=true;
        string[] values={};
        try{if(!reset)values=File.ReadAllLines(config);}catch{}
        Func<int,int,int> read=(index,maximum)=>{
            int value;
            return index<values.Length && int.TryParse(values[index],out value) && value>=0 && value<maximum?value:0;
        };
        videoFormat=read(0,videos.Length);audioFormat=read(1,audios.Length);resolution=read(2,sizes.Length);bitrate=read(3,rates.Length);
        Combo("ThemeChoice").SelectedIndex=read(4,4);Combo("ColorChoice").SelectedIndex=read(5,5);
        Combo("Speed").SelectedIndex=read(6,limits.Length);Combo("Encoder").SelectedIndex=read(7,4);
        Get<CheckBox>("ShowFolder").IsChecked=read(8,2)==1;
        Get<CheckBox>("AddID").IsChecked=read(9,2)==1;
        window.Topmost=read(10,2)==1;Get<CheckBox>("OnTop").IsChecked=window.Topmost;
        Get<CheckBox>("AnimateIcons").IsChecked=values.Length<=14||values[14]!="0";
        SetIcon(values.Length>11&&int.TryParse(values[11],out var id)&&id>=0&&id<iconNames.Length?id:Frog);
        SyncAnimation();
        SetFolder(values.Length>12?ResolveFolder(values[12]):defaultFolder);
        Combo("Parallel").SelectedIndex=values.Length>13?read(13,6):2;
        Combo("Performance").SelectedIndex=read(15,5);
        Combo("Fragments").SelectedIndex=values.Length>16?read(16,8):2;
        changing=false;Theme();ready=true;
    }
    void Save(){
        if(!ready)return;
        try{
            int[] values={videoFormat,audioFormat,resolution,bitrate,Combo("ThemeChoice").SelectedIndex,Combo("ColorChoice").SelectedIndex,Combo("Speed").SelectedIndex,Combo("Encoder").SelectedIndex,Flag("ShowFolder")?1:0,Flag("AddID")?1:0,Flag("OnTop")?1:0,iconChoice};
            string savedFolder=folder==defaultFolder?"":Path.GetRelativePath(home,folder);
            File.WriteAllText(config,string.Join("\r\n",values)+"\r\n"+savedFolder+"\r\n"+Combo("Parallel").SelectedIndex+"\r\n"+(Flag("AnimateIcons")?"1":"0")+"\r\n"+Combo("Performance").SelectedIndex+"\r\n"+Combo("Fragments").SelectedIndex,Encoding.UTF8);
        }catch{Status("Не удалось сохранить настройки. Проверьте права на папку.");}
    }
    void Reveal(string file){
        try{
            if(file!=null&&!File.Exists(file)){Status("Файл перемещён или удалён.");return;}
            if(file==null)Directory.CreateDirectory(folder);
            if(file!=null&&OperatingSystem.IsWindows())Process.Start("explorer.exe","/select,"+Quote(file));
            else if(file!=null&&OperatingSystem.IsMacOS())Process.Start(new ProcessStartInfo("open"){ArgumentList={"-R",file}});
            else Process.Start(new ProcessStartInfo(file==null?folder:Path.GetDirectoryName(file)){UseShellExecute=true});
        }catch{Status("Не удалось открыть папку.");}
    }
    static string Quote(string value){return "\""+value.Replace("\"","")+"\"";}
    string Run(string name,string arguments,string directory,Action<string> receive,Transfer task=null,int timeoutMs=0,int rate=-1){
        var token=task==null?cancellation.Token:task.Cancel.Token;
        var error=new StringBuilder();
        var info=new ProcessStartInfo(ToolPath(name),arguments){
            WorkingDirectory=directory,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
        };
        info.EnvironmentVariables["PYTHONIOENCODING"]="utf-8";
        var cache=Path.Combine(root,"Cache");
        var temp=Path.Combine(root,"Temp");
        Directory.CreateDirectory(temp);
        Directory.CreateDirectory(cache);
        foreach(var key in new[]{"TEMP","TMP","TMPDIR"})info.EnvironmentVariables[key]=temp;
        info.EnvironmentVariables["DENO_DIR"]=Path.Combine(cache,"deno");
        info.EnvironmentVariables["XDG_CACHE_HOME"]=cache;
        info.EnvironmentVariables["XDG_CONFIG_HOME"]=root;
        info.EnvironmentVariables["PYTHONDONTWRITEBYTECODE"]="1";
        info.EnvironmentVariables["PATH"]=bin+Path.PathSeparator+Environment.GetEnvironmentVariable("PATH");
        using(var process=new Process{StartInfo=info}){
            long last=Environment.TickCount64;
            process.OutputDataReceived+=(sender,evt)=>{if(evt.Data!=null){System.Threading.Interlocked.Exchange(ref last,Environment.TickCount64);receive(evt.Data);}};
            process.ErrorDataReceived+=(sender,evt)=>{if(evt.Data!=null && error.Length<16000)error.AppendLine(evt.Data);};
            if(task==null?cancelled:task.Cancel.IsCancellationRequested)throw new OperationCanceledException();
            process.Start();
            if(performance is 1 or 3)try{process.PriorityClass=ProcessPriorityClass.BelowNormal;}catch{}
            using var registration=token.Register(()=>{try{process.Kill(true);}catch{}});
            process.BeginOutputReadLine();process.BeginErrorReadLine();
            if(timeoutMs==0&&name is "yt-dlp" or "gallery-dl" or "ffmpeg" or "ffprobe"){
                long changed=0;
                while(!process.WaitForExit(600)){
                    long now=Environment.TickCount64;
                    bool stalled=now-System.Threading.Interlocked.Read(ref last)>(name=="ffmpeg"?600000:task==null?90000:180000);
                    if(rate>=0&&rate!=Share()){if(changed==0)changed=now;}else changed=0;
                    bool adjust=changed!=0&&now-changed>8000&&task.Percent is >0 and <85&&Directory.EnumerateFiles(directory,"*.part").Any()&&!Directory.EnumerateFiles(directory,"*.ytdl").Any();
                    if(!stalled&&!adjust)continue;
                    try{process.Kill(true);}catch(InvalidOperationException){}
                    process.WaitForExit();token.ThrowIfCancellationRequested();
                    return stalled?"Download timed out":"rebalance";
                }
            }
            if(timeoutMs>0&&!process.WaitForExit(timeoutMs)){
                try{process.Kill(true);}catch(InvalidOperationException){}
                process.WaitForExit();
                token.ThrowIfCancellationRequested();
                return "Encoder test timed out";
            }
            process.WaitForExit();
            if(task==null?cancelled:task.Cancel.IsCancellationRequested)throw new OperationCanceledException();

            return process.ExitCode==0?null:error.ToString();
        }
    }
    static string Codec(string ext,string rate,bool copy){
        switch(ext){
            case "mp3":return "-vn -c:a libmp3lame -b:a "+rate;
            case "m4a":case "aac":return "-vn -c:a aac -b:a "+rate;
            case "wav":return "-vn -c:a pcm_s16le";
            case "flac":return "-vn -c:a flac";
            case "aiff":return "-vn -c:a pcm_s16be";
            case "ogg":return "-vn -c:a libvorbis -q:a "+(rate=="320k"?9:rate=="256k"?8:rate=="192k"?6:rate=="128k"?4:2);
            case "opus":return "-vn -ac 2 -ar 48000 -c:a libopus -b:a "+rate;
            case "wma":return "-vn -ar 44100 -ac 2 -c:a wmav2 -b:a "+rate;
            default:
                if(copy)return "-c copy";
                if(ext=="webm")return "-c:v libvpx-vp9 -row-mt 1 -cpu-used 4 -crf 30 -b:v 0 -c:a libopus";
                if(ext=="avi")return "-c:v mpeg4 -q:v 3 -c:a libmp3lame";
                return "-vf pad=ceil(iw/2)*2:ceil(ih/2)*2 -c:v libx264 -preset veryfast -crf 18 -pix_fmt yuv420p -c:a aac -b:a 192k";
        }
    }
    static string Explain(string error){
        string message=error.ToLowerInvariant();
        if(message.Contains("private")||message.Contains("login")||message.Contains("sign in")||message.Contains("403")||message.Contains("429"))return "Сайт ограничил доступ или требует вход. Попробуйте другую открытую ссылку.";
        if(message.Contains("unavailable"))return "Видео недоступно. Проверьте ссылку в браузере без входа в аккаунт.";
        if(message.Contains("no video formats"))return "Сайт не вернул доступных форматов видео.";
        if(message.Contains("permission denied")||message.Contains("access is denied"))return "Нет доступа к файлам. Распакуйте всю папку в место, доступное для записи.";
        if(message.Contains("certificate"))return "Ошибка проверки сертификата сайта. Проверьте дату и время компьютера.";
        if(message.Contains("unsupported url"))return "Эта ссылка не поддерживается. Скопируйте адрес самого ролика.";
        if(message.Contains("requested format"))return "Такое качество недоступно. Выберите «Лучшее» или другой режим.";
        if(message.Contains("space left"))return "Недостаточно места на диске.";
        if(message.Contains("timed out")||message.Contains("resolve")||message.Contains("connection"))return "Не удалось подключиться. Проверьте интернет и доступность сайта.";
        return "Не удалось загрузить. Проверьте ссылку и доступность видео. Откройте раздел «Справка».";
    }
}
public partial class Shell : Window {
    public Shell(){AvaloniaXamlLoader.Load(this);}
}
