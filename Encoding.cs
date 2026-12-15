using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;

namespace PepeLoad;
partial class App {
    record Engine(string Name,string Options,string Device="",bool Upload=false,bool Cpu=false){
        public string Command(string source,int threads){
            string filter="pad=ceil(iw/2)*2:ceil(ih/2)*2,format="+(Cpu?"yuv420p":"nv12")+(Upload?",hwupload":"");
            return "-nostdin -v error -nostats -progress pipe:1 "+Device+" -protocol_whitelist file,pipe -i "+Quote(source)
                +" -map 0:v:0 -vf "+filter+" -c:v "+Options+" -threads:v "+threads;
        }
    }
    static readonly Engine software=new("CPU","libx264 -preset veryfast -crf 18",Cpu:true);
    readonly Dictionary<string,List<Engine>> rankings=new();

    static IEnumerable<Engine> Hardware(){
        foreach(var engine in Devices())yield return engine;
        foreach(var engine in Devices())if(!engine.Upload)
            yield return engine with{Name=engine.Name+" + HW decode",Device="-hwaccel auto "+engine.Device};
    }
    static IEnumerable<Engine> Devices(){
        if(OperatingSystem.IsMacOS()){
            yield return new("Apple VideoToolbox","h264_videotoolbox -allow_sw 0 -q:v 65");
            yield break;
        }
        yield return new("NVIDIA NVENC","h264_nvenc -preset p4 -rc vbr -cq 19 -b:v 0");
        yield return new("Intel Quick Sync","h264_qsv -preset veryfast -global_quality 19");
        yield return new("AMD AMF","h264_amf -quality balanced -rc cqp -qp_i 18 -qp_p 20");
        if(OperatingSystem.IsWindows()){
            yield return new("GPU · Windows MF","h264_mf -hw_encoding 1 -rate_control quality -quality 85");
            for(int index=0;index<2;index++)
                yield return new("GPU "+index+" · Direct3D","h264_d3d12va -qp 20 -g 120","-init_hw_device d3d12va=gpu:"+index+" -filter_hw_device gpu",true);
        }
        if(OperatingSystem.IsLinux()&&Directory.Exists("/dev/dri")){
            foreach(var path in Directory.GetFiles("/dev/dri","renderD*").OrderBy(name=>name).Take(4)){
                if(!System.Text.RegularExpressions.Regex.IsMatch(path,@"^/dev/dri/renderD[0-9]+$"))continue;
                yield return new("GPU · VA-API","h264_vaapi -qp 20","-vaapi_device "+path,true);
            }
        }
    }

    List<Engine> Rank(string source,string directory,Transfer task,int threads,string profile,double duration){
        if(task.CpuOnly)return new(){software};
        if(rankings.TryGetValue(profile,out var existing))return existing;
        string key=profile+"|"+performance+"|"+Environment.ProcessorCount+"|"+Environment.OSVersion+"|"+new FileInfo(Path.Combine(bin,"ffmpeg"+extension)).Length;
        string file=Path.Combine(root,"encoders.json");
        if(!testing&&profile!="")try{
            var saved=JsonSerializer.Deserialize<string[]>(File.ReadAllText(file));
            if(saved[0]==key&&DateTime.UtcNow-File.GetLastWriteTimeUtc(file)<TimeSpan.FromDays(7)){
                var candidates=Hardware().Append(software).ToList();
                var ranked=saved.Skip(1).Select(name=>candidates.FirstOrDefault(e=>e.Name==name)).Where(e=>e!=null).Distinct().ToList();
                if(ranked.Contains(software))return rankings[profile]=ranked;
            }
        }catch{}
        var times=new List<(Engine encoder,double seconds)>();
        var timer=Stopwatch.StartNew();
        foreach(var engine in Hardware().Append(software)){
            if(timer.Elapsed.TotalSeconds>25)break;
            task.Report("Проверка · "+engine.Name);
            var watch=Stopwatch.StartNew();
            int frames=0;
            string failure=Run("ffmpeg",engine.Command(source,threads)+" -frames:v 48 -an -f null -",directory,line=>{
                if(line.StartsWith("frame="))int.TryParse(line.Substring(6).Trim(),out frames);
            },task,6500);
            if(failure==null&&frames>0)times.Add((engine,watch.Elapsed.TotalSeconds));
        }
        var order=times.OrderBy(pair=>pair.seconds).Select(pair=>pair.encoder).ToList();
        if(!order.Contains(software))order.Add(software);
        if(profile!=""&&duration>=2){
            rankings[profile]=order;
            if(!testing)try{File.WriteAllText(file,JsonSerializer.Serialize(order.Select(e=>e.Name).Prepend(key).ToArray()));}catch{}
        }
        return order;
    }

    string EncodeVideo(string source,string directory,string result,Transfer task,int threads,double duration,string profile){
        var order=Rank(source,directory,task,threads,profile,duration);
        var candidates=task.PreferGpu?order.OrderBy(engine=>engine.Cpu).ToArray():order.ToArray();
        string failure="No encoder";
        foreach(var engine in candidates){
            task.Cancel.Token.ThrowIfCancellationRequested();
            string label=engine.Name;
            task.Engine=label;
            task.Report(label+" · H.264",0);
            var clock=Stopwatch.StartNew();
            bool encoded=false;
            failure=Run("ffmpeg",engine.Command(source,threads)+" -map 0:a:0? -map_metadata -1 -c:a aac -b:a 192k -y "+Quote(result),directory,line=>{
                if(line.StartsWith("frame=")&&int.TryParse(line[6..].Trim(),out int frames)&&frames>0)encoded=true;
                if(!line.StartsWith("out_time_us=")||!long.TryParse(line[12..],NumberStyles.Integer,CultureInfo.InvariantCulture,out long micros)||micros<=0)return;
                double elapsed=clock.Elapsed.TotalSeconds;
                double fraction=micros/1000000d/duration;
                if(!double.IsFinite(fraction)||fraction<=0)return;
                int percent=(int)Math.Clamp(fraction*100,0,99);
                double left=elapsed*(1/fraction-1);
                string eta=elapsed>3&&left>0&&left<864000?" · ~"+TimeSpan.FromSeconds(left).ToString(left>=86400?@"d\.hh\:mm\:ss":left>=3600?@"hh\:mm\:ss":@"mm\:ss"):"";
                task.Report(label+" · "+percent+"%"+eta,percent);
            },task);
            if(failure==null&&encoded&&File.Exists(result)&&new FileInfo(result).Length>0)return null;
            failure??="Empty output";
            if(!engine.Cpu){order.Remove(engine);if(!testing)try{File.Delete(Path.Combine(root,"encoders.json"));}catch{}}
        }
        return failure;
    }

    void TestEncoders(string source){
        var test=new Transfer{PreferGpu=true};
        string dir=Path.GetDirectoryName(source);
        string output=Path.Combine(dir,Guid.NewGuid().ToString("N")+".mp4");
        int threads=Math.Clamp(Environment.ProcessorCount-2,1,16);
        string profile="fixture";
        var engines=Rank(source,dir,test,threads,profile,3);
        Console.WriteLine("Available: "+string.Join(", ",engines.Select(engine=>engine.Name)));
        void Check(string mode){
            var timer=Stopwatch.StartNew();
            string error=EncodeVideo(source,dir,output,test,threads,3,profile);
            if(error!=null)throw new Exception(error);
            var result="";
            if(Run("ffprobe","-v error -select_streams v:0 -show_entries stream=codec_name,nb_frames -of csv=p=0 "+Quote(output),dir,line=>result=line,test)!=null||result!="h264,75")throw new Exception("Invalid video "+result);
            Console.WriteLine(mode+" "+test.Engine+" "+timer.Elapsed.TotalSeconds+" "+test.Percent+"%");
        }
        Check("GPU");
        test.PreferGpu=false;
        Check("Auto");
        rankings[profile]=new(){new("Unavailable","unavailable_encoder"),software};
        Check("Fallback");
        if(test.Engine!="CPU")throw new Exception("CPU fallback failed");
        File.Delete(output);
    }
}
