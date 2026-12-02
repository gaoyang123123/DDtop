using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class GestureRegression
{
    private const BindingFlags Instance=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private const BindingFlags Static=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    private static void Check(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
    private static object Field(object o,string name){return o.GetType().GetField(name,Instance).GetValue(o);}
    private static void Set(object o,string name,object value){o.GetType().GetField(name,Instance).SetValue(o,value);}
    private static object Invoke(object o,string name,params object[] args){return o.GetType().GetMethod(name,Instance).Invoke(o,args);}
    private static T Wait<T>(Task<T> task)
    {
        var timer=Stopwatch.StartNew();
        while(!task.IsCompleted && timer.ElapsedMilliseconds<7500){Application.DoEvents();Thread.Sleep(8);}
        Check(task.IsCompleted,"UI/IPC operation timed out");
        return task.GetAwaiter().GetResult();
    }
    private static int Send(Type ipc,IntPtr hwnd,string command)
    {
        return Wait(Task.Run(()=>(int)ipc.GetMethod("Send",Static).Invoke(null,new object[]{hwnd,command})));
    }
    private static double Now(object pet){return ((Stopwatch)Field(pet,"clock")).Elapsed.TotalSeconds;}

    private static void VerifyPat(Form pet)
    {
        object animator=Field(pet,"animator");
        // Check projection independently of this machine's physical monitor layout.
        var negative=new Rectangle(-1920,-1080,1920,1040);
        foreach(Point focus in new[]{new Point(-1884,-1040),new Point(-26,-62)})
        {
            Point origin=(Point)Invoke(pet,"PatDestination",focus,negative);
            int side=(int)Field(pet,"patSide");
            Invoke(animator,"Render","pat",.5,(double)side,0.0,(Math.PI*.5-side*.85)/9,false,0.0);
            var hand=(PointF)animator.GetType().GetProperty("Hand",Instance).GetValue(animator,null);
            Check(Math.Abs(origin.X+hand.X-focus.X)<1 && Math.Abs(origin.Y+hand.Y-focus.Y)<1,"negative-monitor projected contact");
        }
        Invoke(pet,"StopMotion");
        var work=Screen.FromControl(pet).WorkingArea;
        var goal=new Point(work.Left+36,work.Top+40);
        var cueType=pet.GetType().GetNestedType("Cue",BindingFlags.NonPublic);
        var cue=Activator.CreateInstance(cueType,true);Set(cue,"Action","pat");Set(cue,"Target","icon.txt");Set(cue,"Focus",goal);
        Invoke(Field(pet,"cues"),"Enqueue",cue);
        Invoke(pet,"StartNextCue",Now(pet));
        object motion=Field(pet,"motion");
        Set(motion,"began",Now(pet)-(double)Field(motion,"travel")-.05);
        double best=Double.MaxValue;var sample=Stopwatch.StartNew();
        while(sample.ElapsedMilliseconds<900)
        {
            Invoke(pet,"TickPet");
            var hand=(PointF)animator.GetType().GetProperty("Hand",Instance).GetValue(animator,null);
            double dx=pet.Left+hand.X-goal.X,dy=pet.Top+hand.Y-goal.Y;
            best=Math.Min(best,Math.Sqrt(dx*dx+dy*dy));
            Thread.Sleep(10);
        }
        Check(best<3,"actual rendered hand missed top-row icon, distance "+best);
        Check(pet.Top<work.Top,"transparent top margin never crossed edge");
        Set(motion,"began",Now(pet)-10);Invoke(pet,"TickPet");
        Set(motion,"began",Now(pet)-10);Invoke(pet,"TickPet");
        Check(work.Contains(pet.Bounds),"pet did not return inside monitor after edge pat");
    }

    [STAThread]
    public static int Main(string[] args)
    {
        if(args.Length==2 && args[0]=="--hang"){
            File.WriteAllText(args[1],Process.GetCurrentProcess().Id.ToString());Thread.Sleep(Timeout.Infinite);return 0;
        }
        try
        {
            var assembly=Assembly.LoadFrom(args[0]);string folder=Environment.GetEnvironmentVariable("DDTOP_DATA_DIR");
            Check(!String.IsNullOrEmpty(folder),"requires isolated data directory");
            var locator=assembly.GetType("DDtop.DesktopItemLocator");
            string record=Path.Combine(folder,"fixture.pid");
            var start=new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,"--hang \""+record+"\"")
                { CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true };
            var elapsed=Stopwatch.StartNew();
            try { locator.GetMethod("ReadWorker",Static).Invoke(null,new object[]{start,CancellationToken.None});throw new Exception("hung worker unexpectedly succeeded"); }
            catch(TargetInvocationException e){Check(e.InnerException is TimeoutException,"incorrect worker timeout");}
            Check(elapsed.ElapsedMilliseconds<5000,"hung worker remained open");
            int pid=Int32.Parse(File.ReadAllText(record));
            try { using(var worker=Process.GetProcessById(pid)){Check(worker.WaitForExit(1000),"timed-out worker still running");} }
            catch(ArgumentException) { }

            Application.EnableVisualStyles();
            using(var pet=(Form)Activator.CreateInstance(assembly.GetType("DDtop.PetWindow"),true))
            {
                pet.Show();Application.DoEvents();
                ((System.Windows.Forms.Timer)Field(pet,"animation")).Stop();
                VerifyPat(pet);
                Type ipc=assembly.GetType("DDtop.GestureIpc");
                Check(Send(ipc,pet.Handle,"wave")==0,"valid immediate gesture rejected");
                pet.Hide();
                Check(Send(ipc,pet.Handle,"run left")==4,"hidden pet acknowledged movement");
                pet.Show();Application.DoEvents();
                var search=(Task<string>)Invoke(pet,"RequestGesture","pat","DDtop-test-missing-"+Guid.NewGuid().ToString("N")+".txt");
                Check(Field(pet,"search")!=null,"lookup was not pending");
                Wait((Task<string>)Invoke(pet,"RequestGesture","idle",""));
                Check(!Wait(search).Contains("接到"),"stale lookup accepted after idle");
                Check((int)Field(pet,"cues").GetType().GetProperty("Count").GetValue(Field(pet,"cues"),null)==0,"stale queued gesture");
                Check(Send(ipc,pet.Handle,"look DDtop-missing-"+Guid.NewGuid().ToString("N"))==4,"missing file returned success");
                Check(Send(ipc,pet.Handle,"wave")==0,"IPC unusable after asynchronous failure");
            }
            Console.WriteLine("PASS hung worker termination, cancellation, IPC admission/lookup rejection, projected hand at screen edges and on-screen release");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
