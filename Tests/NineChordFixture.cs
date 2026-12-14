using System;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.Linq;
using System.Web.Script.Serialization;

// 由回归脚本编译在临时目录，模拟三个进程协议。没有网络请求，不读取本机 CLI 配置。
class NineChordFixture
{
    static int Main(string[] args)
    {
        var root=Environment.GetEnvironmentVariable("NINECHORD_TEST_OUT");
        if(string.IsNullOrEmpty(root))return 9;
        Console.InputEncoding=new UTF8Encoding(false);
        Console.OutputEncoding=new UTF8Encoding(false);
        string input=Console.In.ReadToEnd();
        bool codex=args.Contains("exec"),claude=args.Contains("--print");
        string service=codex?"codex":claude?"claude":"agy";
        string response="离线回声-"+service;
        if(input.Contains("模拟故障")){Console.Error.WriteLine("模拟 CLI 暂时不可用");return 17;}
        if(input.Contains("你是协作指挥，先判断用户的需求"))
        {
            response="{\"mode\":\"work\",\"assignments\":[{\"slot\":1,\"job\":\"第一项\",\"effort\":\"high\",\"after\":[]},{\"slot\":2,\"job\":\"第二项\",\"effort\":\"high\",\"after\":[]}]}";
            service="planner";
        }
        else if(Environment.GetEnvironmentVariable("AIW_STUDIO_CHANNEL")!=null)
        {
            string tool=Environment.GetEnvironmentVariable("AIW_STUDIO");
            if(Path.GetFileName(tool)!="NineChord.exe")return 21;
            var config=new ProcessStartInfo(tool,"--team status"){
                UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true
            };
            using(var child=Process.Start(config))
            {
                string text=child.StandardOutput.ReadToEnd();
                if(!child.WaitForExit(6000)||child.ExitCode!=0||!text.Contains("\"ok\":true"))return 22;
            }
            service+="-team";
        }
        else if(codex&&args.Contains("fixture-model"))service+="-override";
        if(codex&&!args.Contains("read-only")||claude&&!args.Contains("plan")||!claude&&!codex&&!args.Contains("plan"))return 23;
        File.WriteAllText(Path.Combine(root,service+".ok"),"ok");
        var json=new JavaScriptSerializer();
        if(codex)Console.WriteLine(json.Serialize(new {type="item.completed",item=new {type="agent_message",text=response}}));
        else if(claude)Console.WriteLine(json.Serialize(new {type="result",subtype="success",result=response}));
        else Console.WriteLine(json.Serialize(new {@event="result",result=new {status="SUCCESS",response=response}}));
        return 0;
    }
}
