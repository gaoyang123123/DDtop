using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace DDtop
{
    // Finite gestures share one clock. When a run leads into a pat, the hand
    // targets the same screen coordinate that the run approached.
    internal sealed class MotionTrack
    {
        internal string Action { get; private set; }
        internal double Phase { get; private set; }
        internal Point Position { get; private set; }
        internal Point Focus { get; private set; }
        internal bool Running { get { return Action != null; } }
        private string requested;
        private Point start, end;
        private double began, travel, gesture;

        internal void Stop() { Action = requested = null; }
        internal void Play(string action, Point origin, Point destination, Point focus, double now)
        {
            start = origin; end = destination; Focus = focus; began = now; requested = action;
            double distance = Math.Sqrt(Math.Pow(end.X-start.X,2) + Math.Pow(end.Y-start.Y,2));
            travel = distance > 2 ? Math.Max(.34, Math.Min(4, distance / 330.0)) : 0;
            gesture = action == "wave" ? 1.8 : action == "pat" ? 1.6 : action == "look" ? 2.1 : 0;
            Position = start;
            Advance(now);
        }
        internal void Advance(double now)
        {
            if (requested == null) return;
            double elapsed = Math.Max(0, now - began);
            if (elapsed < travel)
            {
                double t = elapsed / travel;
                // Ease acceleration and braking over the first and last fifth of the trip.
                double p = t < .2 ? t*t/.32 : t > .8 ? 1 - (1-t)*(1-t)/.32 : (t-.1)/.8;
                Position = new Point(start.X + (int)Math.Round((end.X-start.X)*p), start.Y + (int)Math.Round((end.Y-start.Y)*p));
                Action = "run"; Phase = (p * Math.Sqrt(Math.Pow(end.X-start.X,2) + Math.Pow(end.Y-start.Y,2)) / 96.0) % 1; return;
            }
            Position = end;
            if (elapsed >= travel + gesture) { Stop(); return; }
            Action = requested; Phase = (elapsed-travel)/gesture;
        }
    }

    internal static class DesktopItemLocator
    {
        private delegate bool EnumCallback(IntPtr handle, IntPtr unused);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumCallback callback, IntPtr unused);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr handle, StringBuilder name, int max);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flag);

        // A blocked third-party Explorer provider cannot be cancelled from managed UIA.
        // Run this read-only query in a short-lived copy of our own executable.
        internal static Point? LocateIsolated(string label, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(label));
            var start = new ProcessStartInfo(typeof(DesktopItemLocator).Assembly.Location, "--locate-icon " + encoded)
            { CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, UseShellExecute = false, RedirectStandardOutput = true };
            return ReadWorker(start,token);
        }

        private static Point? ReadWorker(ProcessStartInfo start,CancellationToken token)
        {
            using (var process = Process.Start(start))
            {
                try
                {
                    var elapsed = Stopwatch.StartNew();
                    while (!process.WaitForExit(40))
                    {
                        token.ThrowIfCancellationRequested();
                        if (elapsed.ElapsedMilliseconds > 2400) throw new TimeoutException();
                    }
                    token.ThrowIfCancellationRequested();
                    if (process.ExitCode != 0) return null;
                    string line = process.StandardOutput.ReadLine();
                    string[] xy = (line ?? "").Split(',');
                    int x,y;
                    if (xy.Length == 2 && Int32.TryParse(xy[0],NumberStyles.Integer,CultureInfo.InvariantCulture,out x) &&
                        Int32.TryParse(xy[1],NumberStyles.Integer,CultureInfo.InvariantCulture,out y)) return new Point(x,y);
                    return null;
                }
                finally
                {
                    // The worker also has its own lifetime bound if the parent exits abruptly.
                    if (!process.HasExited) { try { process.Kill(); } catch (InvalidOperationException) {} }
                }
            }
        }

        internal static int WorkerMain(string encoded)
        {
            if (encoded.Length > 1400) return 2;
            try
            {
                string label = new UTF8Encoding(false,true).GetString(Convert.FromBase64String(encoded));
                if (String.IsNullOrWhiteSpace(label) || label.Length>255 || label.IndexOfAny(Path.GetInvalidFileNameChars())>=0) return 2;
                using (var watchdog=new System.Threading.Timer(_=>Environment.Exit(4),null,4000,Timeout.Infinite))
                {
                    var point=System.Threading.Tasks.Task.Run(()=>Locate(label)).GetAwaiter().GetResult();
                    if (!point.HasValue) return 3;
                    Console.WriteLine(String.Format(CultureInfo.InvariantCulture,"{0},{1}",point.Value.X,point.Value.Y));
                    return 0;
                }
            }
            catch (SystemException) { return 4; }
        }
        // UI Automation returns physical screen bounds. Inspect only Explorer
        // item labels matching the requested name; their contents stay unopened.
        internal static Point? Locate(string label)
        {
            if (String.IsNullOrWhiteSpace(label) || label.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            var roots = new List<IntPtr>();
            EnumWindows(delegate(IntPtr h, IntPtr unused)
            {
                if (!IsWindowVisible(h) || IsIconic(h)) return true;
                var cls = new StringBuilder(80);
                GetClassName(h,cls,cls.Capacity);
                string kind = cls.ToString();
                if (kind == "CabinetWClass" || kind == "ExploreWClass") roots.Add(h);
                if (kind == "Progman" || kind == "WorkerW")
                {
                    IntPtr view = FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (view != IntPtr.Zero) roots.Add(view);
                }
                return true;
            }, IntPtr.Zero);
            var match = new PropertyCondition(AutomationElement.NameProperty,label,PropertyConditionFlags.IgnoreCase);
            foreach (IntPtr root in roots)
            {
                try
                {
                    var itemRoot = AutomationElement.FromHandle(root);
                    var all = itemRoot.FindAll(TreeScope.Descendants,new AndCondition(match,
                        new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
                                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem))));
                    foreach (AutomationElement item in all)
                    {
                        var rect = item.Current.BoundingRectangle;
                        if (item.Current.IsOffscreen || rect.IsEmpty || rect.Width < 1 || rect.Height < 1) continue;
                        var center = new Point((int)(rect.Left + Math.Min(rect.Width/2,36)), (int)(rect.Top+rect.Height/2));
                        if (GetAncestor(WindowFromPoint(center),2) == GetAncestor(root,2)) return center;
                    }
                }
                catch (ElementNotAvailableException) { }
                catch (InvalidOperationException) { }
                catch (COMException) { }
            }
            return null;
        }
    }
}
