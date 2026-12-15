using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

using Map=System.Collections.Generic.Dictionary<string,object>;

namespace PepeLoad;
partial class App {
    class Item {
        public string Name,Url,Ext,Kind,Cover,Id,Note;
        public int PostIndex;
        public string Alternate;
        public bool Direct,HasSound;
        public string[] Auto=new string[0];
        public int[] Heights=new int[0];
        public string[] Subs=new string[0];
        public override string ToString(){return Name;}
    }
    class Choice {
        public string Label,Type,Ext;
        public Choice(string label,string type,string ext){Label=label;Type=type;Ext=ext;}
        public override string ToString(){return Label;}
    }
    class Entry {
        public string PathName{get;set;}
        public string Date{get;set;}
        public string Kind{get;set;}
        public string Elapsed{get;set;}
    }
    readonly List<Entry> history=new List<Entry>();
    readonly string historyFile=Path.Combine(root,"history.json");
    readonly DispatcherTimer timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};
    static readonly HttpClient client=new HttpClient(new HttpClientHandler{AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate}){Timeout=TimeSpan.FromSeconds(30)};
    static readonly string[] photos={"jpg","jpeg","png","webp","bmp","gif","avif","tif","tiff","heic"};
    static readonly string[] docs={"pdf","zip","rar","7z","txt","csv","json","srt","vtt","ass","docx","xlsx","pptx","epub"};
    List<Item> items=new List<Item>();
    bool probing,pending,closeRequested,historyWarning;
    CancellationTokenSource cancellation;
    int generation;
    static object Decode(JsonElement node)=>node.ValueKind switch{
        JsonValueKind.Array=>node.EnumerateArray().Select(Decode).ToArray(),
        JsonValueKind.Object=>node.EnumerateObject().GroupBy(pair=>pair.Name).ToDictionary(group=>group.Key,group=>Decode(group.Last().Value)),
        JsonValueKind.Number=>node.GetDouble(),
        JsonValueKind.String=>node.GetString(),
        JsonValueKind.True=>true,
        JsonValueKind.False=>false,
        _=>null
    };
    static object ParseData(string text){
        using var doc=JsonDocument.Parse(text,new JsonDocumentOptions{MaxDepth=200});
        return Decode(doc.RootElement);
    }
    // Keep only the format and caption metadata used by the picker.
    static Map ReadMedia(string data){
        using var doc=JsonDocument.Parse(data,new JsonDocumentOptions{MaxDepth=200});
        Map Project(JsonElement row){
            var result=new Map();
            if(row.ValueKind!=JsonValueKind.Object)return result;
            foreach(var pair in row.EnumerateObject()){
                var value=pair.Value;
                switch(pair.Name){
                    case "title":case "id":case "ext":case "thumbnail":case "extractor":case "is_live":case "_has_drm":
                    case "url":case "vcodec":case "acodec":case "height":case "has_drm":
                        result[pair.Name]=Decode(value);break;
                    case "formats":case "entries":case "thumbnails":
                        if(value.ValueKind==JsonValueKind.Array)result[pair.Name]=value.EnumerateArray().Select(Project).ToArray();break;
                    case "subtitles":case "automatic_captions":
                        if(value.ValueKind!=JsonValueKind.Object)break;
                        var langs=new Map();
                        foreach(var lang in value.EnumerateObject())if(lang.Value.ValueKind==JsonValueKind.Array)
                            langs[lang.Name]=lang.Value.EnumerateArray().Where(a=>a.ValueKind==JsonValueKind.Object&&a.TryGetProperty("ext",out _)).Select(a=>new Map{{"ext",a.GetProperty("ext").ToString()}}).ToArray();
                        result[pair.Name]=langs;break;
                }
            }
            return result;
        }
        return Project(doc.RootElement);
    }
    static Map Dict(object obj){return obj as Map??new Map();}
    static object Value(Map data,string key){object result;return data.TryGetValue(key,out result)?result:null;}
    static string Str(Map data,string key){return Convert.ToString(Value(data,key))??"";}
    static object[] ArrayOf(object obj){return obj as object[]??new object[0];}
    static bool Web(string url){
        Uri parsed;
        return Uri.TryCreate(url,UriKind.Absolute,out parsed) && (parsed.Scheme=="http"||parsed.Scheme=="https") && parsed.UserInfo=="" && !url.Contains("\"");
    }
    static string SafeName(string name){
        foreach(char symbol in Path.GetInvalidFileNameChars())name=name.Replace(symbol,'_');
        name=name.Trim().TrimEnd('.');
        if(name.Length>85)name=name.Substring(0,85).TrimEnd();
        if(name==""||Regex.IsMatch(name,@"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)",RegexOptions.IgnoreCase))name="PepeLoad_"+name;
        return name;
    }
    void LoadHistory(){
        if(File.Exists(historyFile)){
            try{history.AddRange(JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(historyFile)).Where(row=>row!=null&&!string.IsNullOrEmpty(row.PathName)));}
            catch{historyWarning=true;Status("Не удалось прочитать историю.");}
        }
        RenderHistory();
    }
    void ClearHistory(){
        history.Clear();RenderHistory();PersistHistory();
    }
    int historyLimit=100;
    void RenderHistory(){
        var files=Get<StackPanel>("Files");
        files.Children.Clear();
        Get<TextBlock>("Empty").IsVisible=history.Count==0;
        Btn("Clear").IsEnabled=history.Count>0||historyWarning;
        foreach(var row in history.Take(historyLimit)){
            var group=new StackPanel{Spacing=3};
            group.Children.Add(new TextBlock{Text=Path.GetFileName(row.PathName),TextTrimming=TextTrimming.CharacterEllipsis});
            var info=new TextBlock{Text=row.Date+"    ·    "+row.Kind+(string.IsNullOrEmpty(row.Elapsed)?"":"    ·    "+row.Elapsed),FontSize=12,TextWrapping=TextWrapping.Wrap};
            info.Foreground=(IBrush)window.Resources["muted"];
            group.Children.Add(info);
            var entry=new Button{Content=group,MinHeight=56,HorizontalContentAlignment=Avalonia.Layout.HorizontalAlignment.Stretch,Margin=new Thickness(0,0,0,6)};
            string path;
            try{path=Path.GetFullPath(row.PathName,home);}catch{continue;}
            entry.Click+=delegate{Reveal(path);};
            files.Children.Add(entry);
        }
        if(history.Count>historyLimit){
            var more=new Button{Content="Показать ещё"};
            more.Click+=delegate{historyLimit+=100;RenderHistory();};
            files.Children.Add(more);
        }
    }
    void Changed(){
        string pasted=(Link.Text??"").Trim().Trim('\u200B','\uFEFF');
        if(pasted!=(Link.Text??"").Trim()){Link.Text=pasted;return;}
        var markdown=Regex.Match(pasted,@"^\[[^\]]+\]\((https?://\S+)\)$",RegexOptions.IgnoreCase);
        if(markdown.Success){Link.Text=markdown.Groups[1].Value;return;}
        timer.Stop();generation++;
        if(busy && probing){pending=true;Stop();}
        items.Clear();
        string value=(Link.Text??"").Trim();

        Get<StackPanel>("Form").IsVisible=false;
        Get<TextBlock>("MediaTitle").Text=value==""?"Что скачать?":"Проверка ссылки";
        Get<TextBlock>("Summary").Text=value==""?"Вставьте ссылку — определю тип и доступные форматы.":"Проверяю доступные файлы…";
        Btn("Start").IsEnabled=false;Btn("Start").Content="Скачать";
        Status(value==""?"YouTube   ·   Instagram   ·   прямые ссылки":"");
        if(value!=""&&!Web(value)){Get<TextBlock>("Summary").Text="Нужна полная ссылка http:// или https://";return;}
        if(value!=""&&!busy)timer.Start();
    }
    void Begin(bool probe){
        probing=probe;busy=true;cancelled=false;

        cancellation=new CancellationTokenSource();
        Link.IsEnabled=Btn("Paste").IsEnabled=probe;
        Get<StackPanel>("Form").IsEnabled=false;
        Btn("Start").IsEnabled=true;Btn("Start").Content="Отменить";
        Bar.IsVisible=true;Bar.IsIndeterminate=true;

    }
    void Stop(){
        cancelled=true;
        if(cancellation!=null)cancellation.Cancel();

    }
    void End(){

        if(cancellation!=null){cancellation.Dispose();cancellation=null;}
        busy=probing=false;
        Link.IsEnabled=Btn("Paste").IsEnabled=Btn("Settings").IsEnabled=Btn("Browse").IsEnabled=Get<StackPanel>("Form").IsEnabled=true;
        Btn("Start").Content=items.Count>0?"Скачать":"Повторить";
        Btn("Start").IsEnabled=Web((Link.Text??"").Trim());
        Bar.IsVisible=false;
        if(closeRequested){FinishClose();return;}
        if(pending){pending=false;Changed();}
    }
    static string CanonicalLink(string text){
        if(!Web(text))return text;
        var uri=new Uri(text);
        if(uri.Host is "youtu.be" or "www.youtu.be"){
            string id=uri.AbsolutePath.Trim('/');
            if(Regex.IsMatch(id,@"^[a-zA-Z0-9_-]{11}$"))return "https://www.youtube.com/watch?v="+id;
        }
        return text;
    }
    async Task Analyze(){
        string url=CanonicalLink((Link.Text??"").Trim());
        int request=generation;
        try{
            Begin(true);
            var result=await Task.Run(()=>CachedInspect(new Uri(url)));
            if(request!=generation||cancelled)throw new OperationCanceledException();
            if(result.Count==0)throw new Exception("Публичных файлов не найдено.");
            items=result;
            changing=true;
            var part=Combo("Part");
            part.ItemsSource=items.Count>1?new[]{"Все файлы  ·  "+items.Count}.Concat(items.Select((item,index)=>(index+1)+"  ·  "+item.Name)).ToArray():new[]{items[0].Name};
            part.IsVisible=items.Count>1;
            part.SelectedIndex=0;
            changing=false;
            Get<StackPanel>("Form").IsVisible=true;
            Options();
            Status(items[0].Note??"");
        }catch(Exception error){
            changing=false;
            items.Clear();
            Get<StackPanel>("Form").IsVisible=false;
            Get<TextBlock>("MediaTitle").Text=cancelled?"Проверка отменена":"Не удалось определить файл";
            Get<TextBlock>("Summary").Text=cancelled?"Нажмите «Повторить», чтобы проверить ссылку.":error.Message;
            Status("");
        }finally{End();}
    }
    Item CurrentItem(){return items.Count==1?items[0]:Combo("Part").SelectedIndex>0?items[Combo("Part").SelectedIndex-1]:null;}
    void Options(){
        if(items.Count==0)return;
        changing=true;
        var item=CurrentItem();
        var choices=new List<Choice>();
        if(item==null)choices.Add(new Choice("Все файлы","batch",""));
        else{
            if(item.Kind=="Фото"||item.Kind=="Файл"||item.Direct)choices.Add(new Choice("Оригинал · "+item.Ext.ToUpperInvariant(),"original",item.Ext));
            if(item.Kind=="Фото")foreach(string ext in new[]{"jpg","png","webp"})if(ext!=item.Ext)choices.Add(new Choice("Фото · "+ext.ToUpperInvariant(),"photo",ext));
            if(item.Kind=="Видео")foreach(string ext in videos)choices.Add(new Choice("Видео · "+ext,"video",ext.ToLowerInvariant()));
            if(item.HasSound || item.Kind=="Аудио")foreach(string ext in audios)choices.Add(new Choice("Звук · "+ext,"audio",ext.ToLowerInvariant()));
            if(Web(item.Cover??""))choices.Add(new Choice("Обложка · JPG","cover","jpg"));
            if(item.Auto.Length>0)choices.Add(new Choice("Автосубтитры · SRT","auto","srt"));
            if(item.Subs.Length>0)choices.Add(new Choice("Субтитры · SRT","subs","srt"));
        }
        var title=Get<TextBlock>("MediaTitle");
        title.Text=item==null?"Публикация":item.Name;ToolTip.SetTip(title,title.Text);
        Get<TextBlock>("Summary").Text=item==null?"Найдено: "+items.Count+"  ·  можно выбрать отдельный файл":item.Kind+(item.Kind=="Видео"?(item.HasSound?" со звуком":" без звука"):"")+(item.Heights.Length>0?"  ·  до "+item.Heights.Max()+"p":"")+(item.Subs.Length+item.Auto.Length>0?"  ·  есть субтитры":"");
        Combo("Format").ItemsSource=choices;Combo("Format").SelectedIndex=0;
        changing=false;Quality();
    }
    void RememberQuality(){
        var choice=Combo("Format").SelectedItem as Choice;
        if(choice!=null && choice.Type=="audio" && Combo("Quality").SelectedIndex>=0 && Combo("Quality").IsVisible){
            bitrate=Combo("Quality").SelectedIndex;Save();
        }
    }
    void Quality(){
        var choice=Combo("Format").SelectedItem as Choice;
        if(choice==null)return;
        changing=true;
        var item=CurrentItem();
        var list=Combo("Quality");
        string[] labels={};
        int selected=0;
        if(choice.Type=="video"&&item.Heights.Length>1&&!item.Direct)labels=new[]{"Лучшее"}.Concat(item.Heights.Select(number=>number+"p")).ToArray();
        if(choice.Type=="audio"&&!new[]{"wav","flac","aiff"}.Contains(choice.Ext)){labels=rates;selected=bitrate;}
        if(choice.Type=="subs")labels=item.Subs;
        if(choice.Type=="auto")labels=item.Auto;
        list.ItemsSource=labels;list.SelectedIndex=labels.Length==0?-1:selected;
        list.IsVisible=labels.Length>0;
        Combo("Format").IsVisible=Combo("Format").Items.Count>1;
        changing=false;
    }
    string Yt(string url,string selection="1"){
        return (new Uri(url).IsLoopback?"--proxy \"\" ":"")+"--ignore-config --no-playlist --playlist-items "+selection+" --no-cache-dir --no-mtime --windows-filenames --encoding utf-8 --no-colors --socket-timeout 15 --retries 2 --extractor-retries 1 --js-runtimes deno:"+Quote(Path.Combine(bin,"deno"+extension))+" --ffmpeg-location "+Quote(bin)+" ";
    }
    string Output(string program,string args,out string failure){
        var buffer=new StringBuilder();
        failure=Run(program,args,root,line=>{if(buffer.Length<32000000)buffer.AppendLine(line);});
        return buffer.ToString();
    }
    static string Extension(Uri uri){return Path.GetExtension(uri.AbsolutePath).TrimStart('.').ToLowerInvariant();}
    static Item Direct(Uri uri,string name,string ext){
        return new Item{Url=uri.AbsoluteUri,Name=SafeName(name),Kind=photos.Contains(ext)?"Фото":docs.Contains(ext)?"Файл":"Видео",Direct=true,Ext=ext};
    }
    List<Item> Inspect(Uri uri){
        string url=uri.AbsoluteUri,ext=Extension(uri);
        if(photos.Contains(ext)||docs.Contains(ext)){
            var file=Direct(uri,Uri.UnescapeDataString(Path.GetFileNameWithoutExtension(uri.AbsolutePath)),ext);
            using(var response=Request(url,true)){
                CheckResponse(response,file);
            }
            return new List<Item>{file};
        }
        bool insta=uri.Host=="instagram.com"||uri.Host.EndsWith(".instagram.com");
        var post=Regex.Match(uri.AbsolutePath,@"^/(?:[^/]+/)?(p|reels?|tv)/([A-Za-z0-9_-]+)/?$");
        if(insta && post.Success){
            uri=new Uri("https://www.instagram.com/"+post.Groups[1].Value+"/"+post.Groups[2].Value+"/");
            string reason;
            var found=Instagram(uri,post.Groups[2].Value,out reason);
            if(found.Count>0)return found;
            Report("Проверяю другие варианты публикации…");
            var gallery=Gallery(uri);
            if(gallery.Count>0)return gallery;
            try{
                var visible=PublicPost(uri);
                if(visible.Count>0)return visible;
            }catch(Exception){cancellation.Token.ThrowIfCancellationRequested();}
            if(!string.IsNullOrEmpty(reason))throw new Exception(Explain(reason));
            throw new Exception("Instagram не вернул файлы. Проверьте доступность поста без входа.");
        }
        if((uri.Host=="youtube.com"||uri.Host.EndsWith(".youtube.com")) && (uri.AbsolutePath.StartsWith("/post/")||uri.Query.Contains("lb=")))return Community(uri);
        string error;
        string data=Output("yt-dlp",Yt(url)+"--skip-download --dump-single-json --no-warnings -- "+Quote(url),out error);
        if(string.IsNullOrWhiteSpace(data)&&uri.Host=="www.youtube.com"&&uri.AbsolutePath=="/watch"&&Regex.IsMatch(error??"","requested format|no video formats",RegexOptions.IgnoreCase)){
            Report("Проверяю доступные форматы YouTube…");
            data=Output("yt-dlp",Yt(url)+"--skip-download --ignore-no-formats-error --dump-single-json --no-warnings -- "+Quote(url),out error);
        }
        if(string.IsNullOrWhiteSpace(data)||data.Trim()=="null")throw new Exception(insta?"Instagram не отдал публикацию. Возможно, требуется вход или доступ ограничен.":Explain(error??""));
        var obj=ReadMedia(data);
        var entries=ArrayOf(Value(obj,"entries"));
        if(entries.Length>0)obj=Dict(entries[0]);
        var item=MediaItem(obj,url);
        if(insta||entries.Length>0)item.Note="Доступен только первый найденный ролик. Другие вложения могли быть скрыты.";
        return new List<Item>{item};
    }
    List<Item> Instagram(Uri uri,string code,out string reason){
        var result=new List<Item>();
        string url=uri.AbsoluteUri;
        string data=Output("yt-dlp",Yt(url,"1:30")+"--ignore-no-formats-error --skip-download --dump-single-json --no-warnings -- "+Quote(url),out reason);
        if(string.IsNullOrWhiteSpace(data)||data.Trim()=="null")return result;
        var post=ReadMedia(data);
        var entries=ArrayOf(Value(post,"entries"));
        bool carousel=entries.Length>0;
        if(!carousel)entries=new object[]{post};
        for(int index=0;index<entries.Length;index++){
            var row=Dict(entries[index]);
            if(Value(row,"_has_drm") as bool?==true)continue;
            var name="Instagram_"+code+"_"+(index+1).ToString("00");
            Item item;
            if(ArrayOf(Value(row,"formats")).Length>0){
                item=MediaItem(row,url);
                item.PostIndex=carousel?index+1:1;
            }else{
                var images=ArrayOf(Value(row,"thumbnails")).Select(Dict).Select(photo=>Str(photo,"url")).Where(Web).ToArray();
                string photoUrl=Str(row,"thumbnail");
                if(!Web(photoUrl))photoUrl=images.LastOrDefault();
                if(string.IsNullOrEmpty(photoUrl))continue;
                var address=new Uri(photoUrl);
                string ext=Extension(address);
                item=Direct(address,name,photos.Contains(ext)?ext:"jpg");
                item.Alternate=images.FirstOrDefault(image=>image!=photoUrl);
            }
            item.Name=name;
            result.Add(item);
        }
        if(result.Count>0&&result.Count<entries.Length)result[0].Note="Доступна только часть вложений.";
        return result;
    }
    Item MediaItem(Map obj,string url){
        string ext=Extension(new Uri(url));
        if(Str(obj,"is_live")=="True")throw new Exception("Для прямого эфира дождитесь готовой записи.");
        var formats=ArrayOf(Value(obj,"formats")).Select(Dict).Where(row=>Str(row,"has_drm")!="True" && Str(row,"ext")!="mhtml" && Str(row,"vcodec")!="images").ToList();
        if(formats.Count==0)throw new Exception("Доступных форматов не найдено.");
        var video=formats.Where(row=>Str(row,"vcodec")!="none" && !audios.Contains(Str(row,"ext"),StringComparer.OrdinalIgnoreCase)).ToList();
        var item=new Item{Name=SafeName(Str(obj,"title")),Id=SafeName(Str(obj,"id")),Url=url,Ext=Str(obj,"ext"),Kind=video.Count>0?"Видео":"Аудио",HasSound=formats.Any(row=>Str(row,"acodec")!="none"),Cover=Str(obj,"thumbnail")};
        item.Heights=video.Select(row=>Convert.ToInt32(Value(row,"height"))).Where(height=>height>0).Distinct().OrderByDescending(height=>height).ToArray();
        item.Subs=Dict(Value(obj,"subtitles")).Where(pair=>Regex.IsMatch(pair.Key,@"^[a-zA-Z0-9_-]+$")&&ArrayOf(pair.Value).Any(track=>new[]{"srt","vtt","ass","ttml"}.Contains(Str(Dict(track),"ext")))).Select(pair=>pair.Key).OrderBy(lang=>lang=="ru"?0:lang=="en"?1:2).ToArray();
        item.Auto=Dict(Value(obj,"automatic_captions")).Where(pair=>Regex.IsMatch(pair.Key,@"^[a-zA-Z0-9_-]+$")&&ArrayOf(pair.Value).Any(track=>Str(Dict(track),"ext")=="vtt")).Select(pair=>pair.Key).OrderBy(lang=>lang=="ru"?0:lang.EndsWith("-orig")?1:lang=="en"?2:3).ToArray();
        if(video.Count>0 && video.All(row=>Str(row,"acodec")==""&&Str(row,"vcodec")==""))Probe(item);
        if(Str(obj,"extractor")=="generic"&&formats.Count==1&&
            (videos.Contains(ext,StringComparer.OrdinalIgnoreCase)||audios.Contains(ext,StringComparer.OrdinalIgnoreCase))&&
            Str(formats[0],"url")==url){item.Direct=true;item.Ext=ext;}
        return item;
    }
    void Probe(Item item){
        string error;
        string output=Output("ffprobe","-v error -protocol_whitelist http,https,tcp,tls,crypto,httpproxy -rw_timeout 8000000 -show_entries stream=codec_type,height -of json "+Quote(item.Url),out error);
        if(error!=null)return;
        var streams=ArrayOf(Value(Dict(ParseData(output)),"streams")).Select(Dict).ToArray();
        item.HasSound=streams.Any(row=>Str(row,"codec_type")=="audio");
        if(!streams.Any(row=>Str(row,"codec_type")=="video")&&item.HasSound)item.Kind="Аудио";
        item.Heights=streams.Select(row=>Convert.ToInt32(Value(row,"height"))).Where(height=>height>0).Distinct().ToArray();
    }
    List<Item> Gallery(Uri uri){
        string error;
        string output=Output("gallery-dl","--config-ignore --no-input -R 1 --http-timeout 12 --range 1-30 -j -- "+Quote(uri.AbsoluteUri),out error);
        var result=new List<Item>();
        if(!output.TrimStart().StartsWith("["))return result;
        var records=ArrayOf(ParseData(output));
        int expected=0;
        foreach(var record in records.Select(ArrayOf)){
            if(record.Length<3||Convert.ToString(record[0])!="3")continue;
            string address=Convert.ToString(record[1]);
            if(!Web(address))continue;
            var meta=Dict(record[2]);
            int count;if(int.TryParse(Str(meta,"count"),out count))expected=Math.Max(count,expected);
            var mediaUri=new Uri(address);
            string ext=Str(meta,"extension").ToLowerInvariant();
            if(ext=="")ext=Extension(mediaUri);
            if(!photos.Contains(ext)&&!new[]{"mp4","webm","mov","m4v"}.Contains(ext))continue;
            string name="Instagram_"+uri.Segments.Last().Trim('/')+"_"+(result.Count+1).ToString("00");
            var item=Direct(mediaUri,name,ext);
            if(item.Kind=="Видео")Probe(item);
            result.Add(item);
        }
        if(result.Count>0&&(expected>result.Count||error!=null))result[0].Note="Сайт вернул только часть публикации.";
        return result;
    }
    List<Item> PublicPost(Uri uri){
        string html;
        using(var response=Request(uri.AbsoluteUri,false))html=response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        var result=new List<Item>();
        string code=uri.Segments.Last().Trim('/');
        foreach(Match script in Regex.Matches(html,@"<script[^>]+application/json[^>]*>(.*?)</script>",RegexOptions.Singleline)){
            string json=script.Groups[1].Value;
            if(!json.Contains(code)||!json.Contains("display_url"))continue;
            object tree;
            try{tree=ParseData(json);}catch{continue;}
            foreach(var post in Find(tree,"shortcode_media").Concat(Find(tree,"xdt_shortcode_media"))){
                if(Str(post,"shortcode")!=code)continue;
                var edges=ArrayOf(Value(Dict(Value(post,"edge_sidecar_to_children")),"edges"));
                var nodes=edges.Length==0?new[]{post}:edges.Select(edge=>Dict(Value(Dict(edge),"node"))).ToArray();
                foreach(var node in nodes){
                    bool video=Str(node,"is_video")=="True";
                    string url=Str(node,video?"video_url":"display_url");
                    if(!Web(url))continue;
                    var item=Direct(new Uri(url),"Instagram_"+code+"_"+(result.Count+1).ToString("00"),video?"mp4":"jpg");
                    if(video){item.Cover=Str(node,"display_url");Probe(item);}
                    result.Add(item);
                }
                if(result.Count>0){
                    if(result.Count<nodes.Length)result[0].Note="Доступна только часть вложений.";
                    return result;
                }
            }
        }
        return result;
    }
    HttpResponseMessage Request(string url,bool headers,Transfer task=null){
        if(!Web(url))throw new Exception("Некорректный адрес вложения.");
        using(var request=new HttpRequestMessage(HttpMethod.Get,url)){
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0 Safari/537.36");
            var response=client.SendAsync(request,headers?HttpCompletionOption.ResponseHeadersRead:HttpCompletionOption.ResponseContentRead,task==null?cancellation.Token:task.Cancel.Token).GetAwaiter().GetResult();
            if(!response.IsSuccessStatusCode){response.Dispose();throw new Exception("Сайт не отдал файл. Проверьте доступность ссылки.");}
            return response;
        }
    }
    static void CheckResponse(HttpResponseMessage response,Item item){
        string type=response.Content.Headers.ContentType==null?"":response.Content.Headers.ContentType.MediaType.ToLowerInvariant();
        if(type=="text/html" || (item.Kind=="Фото"&&type!=""&&!type.StartsWith("image/")&&type!="application/octet-stream"))throw new Exception("Вместо файла сайт вернул страницу или запрос входа.");
    }
    static IEnumerable<Map> Find(object node,string key){
        if(node is Map){
            foreach(var pair in Dict(node)){
                if(pair.Key==key)yield return Dict(pair.Value);
                else foreach(var child in Find(pair.Value,key))yield return child;
            }
        }else foreach(var value in ArrayOf(node))foreach(var child in Find(value,key))yield return child;
    }
    List<Item> Community(Uri uri){
        var result=new List<Item>();
        string id=uri.AbsolutePath.StartsWith("/post/")?uri.Segments.Last().Trim('/'):Regex.Match(uri.Query,@"[?&]lb=([\w-]+)").Groups[1].Value;
        string html;
        using(var response=Request(uri.AbsoluteUri,false))html=response.Content.ReadAsStringAsync().Result;
        var match=Regex.Match(html,@"(?:var\s+)?ytInitialData\s*=\s*(\{.*?\});\s*</script>",RegexOptions.Singleline);
        if(match.Success){
            object tree=ParseData(match.Groups[1].Value);
            foreach(var post in Find(tree,"backstagePostRenderer").Concat(Find(tree,"postRenderer")).Where(obj=>Str(obj,"postId")==id)){
                foreach(var picture in Find(post,"backstageImageRenderer")){
                    var candidates=ArrayOf(Value(Dict(Value(picture,"image")),"thumbnails")).Select(Dict).OrderByDescending(row=>Convert.ToInt32(Value(row,"width")));
                    var best=candidates.FirstOrDefault();
                    if(best==null||!Web(Str(best,"url")))continue;
                    var image=new Uri(Str(best,"url"));
                    if(result.Any(old=>old.Url==image.AbsoluteUri))continue;
                    using(var response=Request(image.AbsoluteUri,true)){
                        var mime=response.Content.Headers.ContentType;
                        string ext=mime==null?"jpg":mime.MediaType.Split('/').Last().ToLowerInvariant();
                        if(photos.Contains(ext))result.Add(Direct(image,"YouTube_"+id+"_"+(result.Count+1),ext));
                    }
                }
            }
        }
        if(result.Count==0)throw new Exception("YouTube не отдал фото этой записи. Попробуйте прямую ссылку на изображение.");
        return result;
    }
    void Report(string message,double percent=-1){
        int request=generation;
        Dispatcher.UIThread.Post(new Action(()=>{
            if(!busy||cancelled||request!=generation)return;
            Status(message);Bar.IsIndeterminate=percent<0;if(percent>=0)Bar.Value=percent;
        }));
    }
    void Fetch(Item item,string target,Transfer task){
        try{FetchFrom(item,item.Url,target,task);}
        catch(Exception){
            if(task.Cancel.IsCancellationRequested||string.IsNullOrEmpty(item.Alternate))throw;
            FetchFrom(item,item.Alternate,target,task);
        }
    }
    void FetchFrom(Item item,string url,string target,Transfer task){
        for(int attempt=0;;attempt++){
            task.Cancel.Token.ThrowIfCancellationRequested();
            try{ReadDirect(item,url,target,task);return;}
            catch(Exception e) when(attempt<2&&!task.Cancel.IsCancellationRequested&&
                (e is IOException or OperationCanceledException||e is HttpRequestException h&&
                    (h.StatusCode==null||(int)h.StatusCode>=500||(int)h.StatusCode==408))){
                WaitRetry(task,attempt+1);
            }
        }
    }
    void ReadDirect(Item item,string url,string target,Transfer task){
        var token=task.Cancel.Token;
        string stamp=target+".etag";
        long start=File.Exists(target)&&File.Exists(stamp)?new FileInfo(target).Length:0;
        var state=start>0?File.ReadAllLines(stamp):Array.Empty<string>();
        var identity=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(url)));
        if(state.Length!=2||state[0]!=identity||!System.Net.Http.Headers.EntityTagHeaderValue.TryParse(state[1],out var tag)||tag.IsWeak)start=0;
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0 Safari/537.36");
        request.Headers.AcceptEncoding.ParseAdd("identity");
        if(start>0){
            request.Headers.Range=new System.Net.Http.Headers.RangeHeaderValue(start,null);
            request.Headers.IfRange=new System.Net.Http.Headers.RangeConditionHeaderValue(System.Net.Http.Headers.EntityTagHeaderValue.Parse(state[1]));
        }
        using var response=client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).GetAwaiter().GetResult();
        if(start>0&&response.StatusCode==HttpStatusCode.RequestedRangeNotSatisfiable){
            File.Delete(stamp);ReadDirect(item,url,target,task);return;
        }
        response.EnsureSuccessStatusCode();CheckResponse(response,item);
        var range=response.Content.Headers.ContentRange;
        var etag=response.Headers.ETag;
        if(response.StatusCode==HttpStatusCode.PartialContent){
            if(range?.From!=start||range.Length==null||range.To!=range.Length-1||start>0&&etag!=null&&etag.ToString()!=state[1]){
                File.Delete(stamp);throw new IOException("Сервер изменил файл. Повторите загрузку.");
            }
        }else start=0;
        long total=range?.Length??response.Content.Headers.ContentLength??0;
        CheckSpace(Path.GetDirectoryName(target),Math.Max(0,total-start));
        using var stream=response.Content.ReadAsStream(token);
        using var output=new FileStream(target,start>0?FileMode.Append:FileMode.Create,FileAccess.Write,FileShare.Read);
        if(etag!=null&&!etag.IsWeak)File.WriteAllLines(stamp,new[]{identity,etag.ToString()});
        else if(start==0)File.Delete(stamp);
        var watch=System.Diagnostics.Stopwatch.StartNew();
        var buffer=new byte[65536];
        long count=start,last=0;
        using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);
        while(true){
            idle.CancelAfter(30000);
            int read=stream.ReadAsync(buffer.AsMemory(),idle.Token).AsTask().GetAwaiter().GetResult();
            if(read==0)break;
            output.Write(buffer,0,read);count+=read;
            Throttle(task,read);
            if(watch.ElapsedMilliseconds-last>250){
                last=watch.ElapsedMilliseconds;
                task.Report((start>0?"Докачка · ":"Загрузка · ")+(count/1048576d).ToString("0.0")+" МБ",total>0?count*100d/total:-1);
            }
        }
        if(count==0||total>0&&count!=total)throw new IOException("Файл получен не полностью.");
    }
    string Download(Item item,Choice choice,string quality,string directory,Transfer task){
        string ext=choice.Ext;
        if(item.Direct||choice.Type=="cover"){
            var attachment=choice.Type=="cover"?Direct(new Uri(item.Cover),"cover","jpg"):item;
            string target=Path.Combine(directory,"file."+attachment.Ext);
            Fetch(attachment,target,task);
            return target;
        }
        string cap=quality.EndsWith("p")?"[height<="+quality.TrimEnd('p')+"]":"";
        string selector=choice.Type=="audio"?"ba/b":"bv*"+cap+"+ba/b"+cap+"/bv"+cap;
        bool subs=choice.Type=="subs"||choice.Type=="auto";
        string mode=subs?"--skip-download "+(choice.Type=="auto"?"--write-auto-subs":"--write-subs")+" --sub-langs "+Quote(quality)+" --sub-format srt/vtt/ass/ttml --convert-subs srt":"--no-simulate -f "+Quote(selector);
        string args=Yt(item.Url,Math.Max(1,item.PostIndex).ToString())+mode+" --continue --newline --progress --progress-delta 0.4 --fragment-retries 3 --abort-on-unavailable-fragments --progress-template "+Quote("download:P:%(progress._percent_str)s | %(progress._speed_str)s")+" -o "+Quote("source.%(ext)s");
        string failure;
        for(int pass=0;;pass++){
        int share=Share();
        int fragments=share>0?1:Math.Max(1,FragmentCount>>pass);
        string options=" --concurrent-fragments "+fragments+(share==0?"":" --limit-rate "+share)+" -- "+Quote(item.Url);
        failure=Run("yt-dlp",args+options,directory,line=>{
            var match=Regex.Match(line,@"^P:\s*([\d.]+)%");
            double percent;
            if(match.Success&&double.TryParse(match.Groups[1].Value,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out percent))task.Report("Загрузка · "+line.Substring(2).Trim(),percent);
        },task,rate:!subs&&pass<3?share:-1);
        if(failure=="rebalance"){task.Report("Перераспределяю скорость…");continue;}
        if(pass>=2||failure==null||!Regex.IsMatch(failure,@"timed out|connection reset|HTTP Error 50[234]",RegexOptions.IgnoreCase))break;
        WaitRetry(task,pass+1);
        }
        if(failure!=null)throw new Exception(Explain(failure));
        string result=Directory.GetFiles(directory,subs?"*.srt":"source.*").Where(path=>!Regex.IsMatch(path,@"\.(part|ytdl|tmp)(-|$)|\.part-Frag|\.temp\.",RegexOptions.IgnoreCase)).OrderBy(path=>Path.GetFileName(path).Count(c=>c=='.')).FirstOrDefault();
        if(result==null)throw new Exception("Сайт не вернул выбранный файл.");
        return result;
    }

    bool CanCopyVideo(string source,string directory,Transfer task,out bool copyAudio,out double duration,out string profile){
        profile="";duration=0;
        copyAudio=false;
        var data=new StringBuilder();
        string error=Run("ffprobe","-v error -protocol_whitelist file,pipe -show_entries format=duration:stream=codec_type,codec_name,pix_fmt,width,height,avg_frame_rate -of json "+Quote(source),directory,line=>data.AppendLine(line),task);
        if(error!=null)return false;
        var meta=Dict(ParseData(data.ToString()));
        double.TryParse(Str(Dict(Value(meta,"format")),"duration"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out duration);
        var streams=ArrayOf(Value(meta,"streams")).Select(Dict);
        var video=streams.FirstOrDefault(row=>Str(row,"codec_type")=="video");
        var audio=streams.FirstOrDefault(row=>Str(row,"codec_type")=="audio");
        if(video!=null)profile=string.Join("/",new[]{"width","height","codec_name","pix_fmt","avg_frame_rate"}.Select(key=>Str(video,key)));
        copyAudio=audio==null||Str(audio,"codec_name")=="aac";
        return video!=null&&Str(video,"codec_name")=="h264"&&Str(video,"pix_fmt")=="yuv420p"
            &&Convert.ToInt32(Value(video,"width"))%2==0&&Convert.ToInt32(Value(video,"height"))%2==0;
    }
    string Prepare(Item item,Choice choice,string quality,string directory,Transfer task,bool fast,int rate){
        string source;
        string saved=Path.Combine(directory,"ready.txt");
        try{
            string previous=File.Exists(saved)?File.ReadAllText(saved):"";
            if(previous.Length>0&&Path.GetFileName(previous)==previous&&File.Exists(Path.Combine(directory,previous)))source=Path.Combine(directory,previous);
            else{
                source=Download(item,choice,quality,directory,task);
                File.WriteAllText(saved,Path.GetFileName(source));
            }
        }
        finally{ReleaseNetwork(task);}
        task.Cancel.Token.ThrowIfCancellationRequested();
        string ext=choice.Ext;
        if(choice.Type=="original"||choice.Type=="subs"||choice.Type=="auto")return source;
        bool picture=choice.Type=="photo"||choice.Type=="cover";
        bool copy=choice.Type=="video"&&fast&&ext!="avi"&&ext!="flv";
        if(copy&&Path.GetExtension(source).ToLowerInvariant()=="."+ext)return source;
        CheckSpace(directory,new FileInfo(source).Length);
        task.Report("Подготовка "+ext.ToUpperInvariant()+"…");
        string result=Path.Combine(directory,"result."+ext);
        string command="-nostdin -v error -nostats -progress pipe:1 -protocol_whitelist file,pipe -i "+Quote(source)+(choice.Type=="audio"?" -map 0:a:0 ":picture?" -frames:v 1 -q:v 2 ":" -map 0:v:0 -map 0:a:0? ")+"-map_metadata -1 ";
        string bitrateValue=rates[rate].Split(' ')[0]+"k";
        int threads=choice.Type=="video"?CpuThreads:2;
        Func<string,string> convert=options=>Run("ffmpeg",command+options+" -threads "+threads+" -y "+Quote(result),directory,line=>{},task);
        task.Report("Ожидание конвертации");
        var gate=picture||choice.Type=="audio"?lightConverters:converters;
        gate.Wait(task.Cancel.Token);
        try{
        string error=copy?convert("-c copy"):"convert";
        bool h264=choice.Type=="video"&&new[]{"mp4","mov","mkv","m4v","ts","flv"}.Contains(ext);
        if(error!=null&&h264){
            bool copyAudio;
            if(CanCopyVideo(source,directory,task,out copyAudio,out var duration,out var profile)){
                task.Report(copyAudio?"Без пересжатия":"Конвертация только звука");
                error=convert("-c:v copy "+(copyAudio?"-c:a copy":"-c:a aac -b:a 192k"));
                if(error!=null&&copyAudio)error=convert("-c:v copy -c:a aac -b:a 192k");
            }
            if(error!=null)error=EncodeVideo(source,directory,result,task,threads,duration,profile);
        }
        if(error!=null&&!h264){
            task.Report("Конвертация в "+ext.ToUpperInvariant()+(h264?" · CPU":"…"));
            error=convert(picture?"":Codec(ext,bitrateValue,false));
        }
        if(error!=null||!File.Exists(result))throw new Exception("Не удалось преобразовать файл. Проверьте место на диске или выберите другой формат.");
        return result;
        }finally{gate.Release();}
    }
}
