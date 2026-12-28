
internal class MainWindow : Control
{
    static string PathFor(string name) { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name); }
    static void Write(string name) { File.WriteAllText(PathFor(name),name); }
    public void OnInstanceRequest(bool close)
    {
        if (!close) { Write("open"); return; }
        Write("stop");
        Application.ExitThread();
    }
    [STAThread]
    public static int Main(string[] args)
    {
        bool first;
        using(var mutex = new Mutex(true, @"Local\Session-TESTID", out first))
        {
            if(args.Length == 0) {
                if(!first) return 1;
                using(var window = new MainWindow())
                using(var session = new Session(window)) {
                    Write("ready");
                    var timer = new System.Windows.Forms.Timer {Interval=10000};
                    timer.Tick += delegate { Application.ExitThread(); };
                    timer.Start();
                    Application.Run();
                }
                Thread.Sleep(120);
                Write("cleanup");
                mutex.ReleaseMutex();
                return 0;
            }
            if(first) return 2;
            if(Session.Acquire(mutex)) {
                Write("acquired");
                mutex.ReleaseMutex();
                return args[0]=="replace" && File.Exists(PathFor("cleanup")) ? 0 : 3;
            }
            return args[0]=="open" ? 0 : 4;
        }
    }
}