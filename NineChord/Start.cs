using System.IO;
using System.Windows;

namespace AIWorkspace;

internal static class Start
{
    [STAThread]
    public static int Main(string[] args)
    {
        if(args.FirstOrDefault()=="--team")return TeamEndpoint.Execute(args[1..]);
        try
        {
            using var instance=new Mutex(true,@"Local\NineChord.SingleInstance",out bool first);
            if(!first)
            {
                if(EventWaitHandle.TryOpenExisting(@"Local\NineChord.Show",out var pending))
                    using(pending)pending.Set();
                return 0;
            }
            using var wake=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\NineChord.Show");
            Clients.Load();
            var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
            var main=new CollaborationWindow();
            app.MainWindow=main;
            var listener=ThreadPool.RegisterWaitForSingleObject(wake,(_,_)=>{
                if(!app.Dispatcher.HasShutdownStarted)app.Dispatcher.BeginInvoke(main.BringForward);
            },null,Timeout.Infinite,false);
            try{return app.Run(main);}
            finally{listener.Unregister(null);}
        }
        catch(Exception ex)
        {
            var text=ex is UnauthorizedAccessException or IOException or InvalidDataException
                ?"无法初始化本机数据，请检查数据目录是否可写。"
                :"无法启动，请将发行包完整解压到本地目录后重试。";
            MessageBox.Show(text+"\n"+ex.GetBaseException().GetType().Name,"NineChord · 启动失败",MessageBoxButton.OK,MessageBoxImage.Warning);
            return 3;
        }
    }
}
