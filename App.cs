using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

partial class App {
    static readonly string root = AppDomain.CurrentDomain.BaseDirectory;
    static readonly string bin = Path.Combine(root,"bin");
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
    Window window;
    bool changing, busy, ready;
    volatile bool cancelled;
    string folder;
    int videoFormat, audioFormat, resolution, bitrate;
    IntPtr job;
    [DllImport("kernel32.dll")] static extern IntPtr CreateJobObject(IntPtr attributes,string name);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr handle,IntPtr process);
    [DllImport("kernel32.dll")] static extern bool TerminateJobObject(IntPtr handle,uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    T Get<T>(string name) where T:class {return window.FindName(name) as T;}
    Button Btn(string name){return Get<Button>(name);}
    ComboBox Combo(string name){return Get<ComboBox>(name);}
    bool Flag(string name){return Get<CheckBox>(name).IsChecked==true;}
    TextBox Link {get{return Get<TextBox>("Link");}}
    ProgressBar Bar {get{return Get<ProgressBar>("Progress");}}
    void Status(string text){Get<TextBlock>("Status").Text=text;}
    [STAThread] static void Main(string[] args){
        bool owner;
        using(var mutex=new System.Threading.Mutex(true,@"Local\LimeDrop-"+root.ToUpperInvariant().GetHashCode().ToString("X8"),out owner)){
        if(!owner){MessageBox.Show("LimeDrop уже открыт. Переключитесь на окно приложения.","LimeDrop");return;}
        System.Net.ServicePointManager.DefaultConnectionLimit=24;
        var application=new Application();
        var app=new App();
        try{
            app.Init();

            application.Run(app.window);
        }catch(Exception error){
#if TEST
            File.WriteAllText(Path.Combine(root,"test-error.txt"),error.ToString());
#else
            MessageBox.Show(error.GetBaseException().Message,"LimeDrop");
#endif
        }
        }
    }
    void Init(){
        using(var stream=typeof(App).Assembly.GetManifestResourceStream("main.xaml"))
            window=(Window)XamlReader.Load(stream);
        window.ResizeMode=ResizeMode.CanResizeWithGrip;
        Get<DockPanel>("Header").MouseLeftButtonDown+=(sender,evt)=>{
            if(evt.ClickCount==2) Maximize(); else if(evt.LeftButton==MouseButtonState.Pressed) window.DragMove();
        };
        Btn("Min").Click+=delegate{window.WindowState=WindowState.Minimized;};
        Btn("Max").Click+=delegate{Maximize();};
        Btn("CloseBtn").Click+=delegate{window.Close();};
        window.Closing+=(sender,evt)=>{
            CloseQueue(evt);
        };
        foreach(string name in navigation){string page=name;Btn(name).Click+=delegate{Navigate(page);};}
        Btn("Paste").Click+=delegate{
            try{string value=Clipboard.GetText().Trim();if(value==Link.Text)Changed();else Link.Text=value;Link.Focus();Link.SelectAll();}
            catch{Status("Попробуйте Ctrl + V.");}
        };
        Link.TextChanged+=delegate{Changed();};
        Link.KeyDown+=(sender,evt)=>{if(evt.Key==Key.Enter && !busy){if(items.Count>0)EnqueueSelection();else Changed();}};
        Btn("Start").Click+= delegate{
            if(busy){Stop();Status("Отмена…");}
            else if(items.Count>0)EnqueueSelection();else Changed();
        };
        Btn("Clear").Click+=delegate{
            if(MessageBox.Show(window,"Удалить все записи истории? Сами файлы останутся на диске.","LimeDrop",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)ClearHistory();
        };
        Combo("Part").SelectionChanged+=delegate{if(!changing)Options();};
        Combo("Format").SelectionChanged+=delegate{if(!changing)Quality();};
        Combo("Quality").SelectionChanged+=delegate{if(!changing)RememberQuality();};
        timer.Tick+=async delegate{timer.Stop();if(!busy)await Analyze();};
        InitializeQueue();
        LoadHistory();
        Btn("Browse").Click+=delegate{
            using(var dialog=new Forms.FolderBrowserDialog()){
                dialog.Description="Папка для скачанных файлов";
                dialog.SelectedPath=folder;
                if(dialog.ShowDialog()==Forms.DialogResult.OK){SetFolder(dialog.SelectedPath);Save();}
            }
        };
        Btn("Open").Click+=delegate{Reveal(null);};
        Btn("Manual").Click+=delegate{try{Process.Start(Path.Combine(root,"Инструкция.txt"));}catch{MessageBox.Show("Инструкция не найдена.");}};
        Combo("Theme").ItemsSource=new[]{"Тёмная","Светлая","Полночь"};
        Combo("ColorChoice").ItemsSource=new[]{"Лайм","Лёд","Сирень","Персик","Роза"};
        Combo("Speed").ItemsSource=new[]{"Без ограничений","1 МБ/с","3 МБ/с","5 МБ/с","10 МБ/с","20 МБ/с"};
        Combo("Encoder").ItemsSource=new[]{"Быстро · без пересжатия, если возможно","Для монтажа · H.264 + AAC (MP4 / MOV)","Для монтажа · только CPU"};
        Load(false);
        foreach(string key in new[]{"ColorChoice","Theme","Speed","Encoder"})
            Combo(key).SelectionChanged+=delegate{if(!changing){Theme();ConfigureQueue();Save();}};
        foreach(string key in new[]{"ShowFolder","AddID","OnTop"})
            Get<CheckBox>(key).Click+=delegate{window.Topmost=Flag("OnTop");Save();};
        Btn("Reset").Click+=delegate{Load(true);ConfigureQueue();Save();if(items.Count>0)Options();};
        ConfigureQueue();
        Navigate("Home");
    }
    void Maximize(){window.WindowState=window.WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;}
    void Highlight(string name,bool active){
        Btn(name).SetResourceReference(Control.BackgroundProperty,active?"tint":"bg");
        Btn(name).SetResourceReference(Control.ForegroundProperty,active?"accent":"muted");
    }
    void Navigate(string page){
        for(int index=0;index<pages.Length;index++){
            bool active=navigation[index]==page;
            Get<StackPanel>(pages[index]).Visibility=active?Visibility.Visible:Visibility.Collapsed;
            Highlight(navigation[index],active);
        }
        if(page=="History")RenderHistory();
        Get<ScrollViewer>("Scroll").ScrollToTop();
    }
    void SetFolder(string value){
        folder=value;
        var block=Get<TextBlock>("Folder");
        block.Text=value;block.ToolTip=value;
    }
    Color Parse(string hex){return (Color)ColorConverter.ConvertFromString(hex);}
    void Theme(){
        int index=Combo("Theme").SelectedIndex;
        string[] palette=index==1?light:index==2?midnight:dark;
        string[] keys={"bg","panel","field","ink","muted"};
        for(int number=0;number<keys.Length;number++)window.Resources[keys[number]]=new SolidColorBrush(Parse(palette[number]));
        int selected=Combo("ColorChoice").SelectedIndex;
        Color accent=Parse(accents[selected]);
        window.Resources["tint"]=new SolidColorBrush(Color.FromArgb(38,accent.R,accent.G,accent.B));
        window.Resources["accent"]=new SolidColorBrush(index==1?Parse(new[]{"#527400","#006887","#7740AD","#994B00","#A32A62"}[selected]):accent);
        Btn("Start").Foreground=index==1?Brushes.White:Brushes.Black;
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
        Combo("Theme").SelectedIndex=read(4,3);Combo("ColorChoice").SelectedIndex=read(5,5);
        Combo("Speed").SelectedIndex=read(6,limits.Length);Combo("Encoder").SelectedIndex=read(7,3);
        Get<CheckBox>("ShowFolder").IsChecked=read(8,2)==1;
        Get<CheckBox>("AddID").IsChecked=read(9,2)==1;
        window.Topmost=read(10,2)==1;Get<CheckBox>("OnTop").IsChecked=window.Topmost;
        SetFolder(values.Length>12 && Path.IsPathRooted(values[12])?values[12]:Path.Combine(root,"Downloads"));
        Combo("Parallel").SelectedIndex=values.Length>13?read(13,6):2;
        changing=false;Theme();ready=true;
    }
    void Save(){
        if(!ready)return;
        try{
            int[] values={videoFormat,audioFormat,resolution,bitrate,Combo("Theme").SelectedIndex,Combo("ColorChoice").SelectedIndex,Combo("Speed").SelectedIndex,Combo("Encoder").SelectedIndex,Flag("ShowFolder")?1:0,Flag("AddID")?1:0,Flag("OnTop")?1:0,0};
            string savedFolder=folder==Path.Combine(root,"Downloads")?"":folder;
            File.WriteAllText(config,string.Join("\r\n",values)+"\r\n"+savedFolder+"\r\n"+Combo("Parallel").SelectedIndex,Encoding.UTF8);
        }catch{Status("Не удалось сохранить настройки. Проверьте права на папку.");}
    }
    void Reveal(string file){
        try{
            if(file!=null && File.Exists(file))Process.Start("explorer.exe","/select,"+Quote(file));
            else if(file!=null)MessageBox.Show(window,"Файл был перемещён или удалён.","LimeDrop");
            else{Directory.CreateDirectory(folder);Process.Start("explorer.exe",Quote(folder));}
        }catch{Status("Не удалось открыть папку.");}
    }
    static string Quote(string value){return "\""+value.Replace("\"","")+"\"";}
    string Run(string name,string arguments,string directory,Action<string> receive,Transfer task=null){
        var handle=task==null?job:task.Handle;
        var error=new StringBuilder();
        var info=new ProcessStartInfo(Path.Combine(bin,name+".exe"),arguments){
            WorkingDirectory=directory,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
        };
        info.EnvironmentVariables["PYTHONIOENCODING"]="utf-8";
        info.EnvironmentVariables["DENO_DIR"]=Path.Combine(root,"cache");
        info.EnvironmentVariables["PATH"]=bin+";"+Environment.GetEnvironmentVariable("PATH");
        using(var process=new Process{StartInfo=info}){
            process.OutputDataReceived+=(sender,evt)=>{if(evt.Data!=null)receive(evt.Data);};
            process.ErrorDataReceived+=(sender,evt)=>{if(evt.Data!=null && error.Length<16000)error.AppendLine(evt.Data);};
            if(task==null?cancelled:task.Cancel.IsCancellationRequested)throw new OperationCanceledException();
            process.Start();
            if(!AssignProcessToJobObject(handle,process.Handle) && !process.HasExited){
                process.Kill();throw new Exception("Не удалось включить безопасную отмену.");
            }
            if(task==null?cancelled:task.Cancel.IsCancellationRequested)TerminateJobObject(handle,1);
            process.BeginOutputReadLine();process.BeginErrorReadLine();
            process.WaitForExit();
            if(task==null?cancelled:task.Cancel.IsCancellationRequested)throw new OperationCanceledException();
#if TEST
            if(process.ExitCode!=0 && process.ExitCode!=101)File.AppendAllText(Path.Combine(root,"test-log.txt"),error.ToString());
#endif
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
        if(message.Contains("unsupported url"))return "Эта ссылка не поддерживается. Скопируйте адрес самого ролика.";
        if(message.Contains("requested format"))return "Такое качество недоступно. Выберите «Лучшее» или другой режим.";
        if(message.Contains("space left"))return "Недостаточно места на диске.";
        if(message.Contains("timed out")||message.Contains("resolve")||message.Contains("connection"))return "Не удалось подключиться. Проверьте интернет и доступность сайта.";
        return "Не удалось загрузить. Проверьте ссылку и доступность видео. Инструкция — в разделе «?»";
    }
}
