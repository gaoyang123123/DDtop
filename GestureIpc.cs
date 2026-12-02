using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System;
using System.Runtime.InteropServices;

namespace DDtop
{
    // WM_COPYDATA is restricted to a small gesture vocabulary. Never interpret
    // a request as a shell command, path to launch, or file operation.
    internal static class GestureIpc
    {
        private const int Tag = 0x44445033;
        private const string Marker = "DDtop.Motion.V3";
        internal const int MessageId = 0x004A;
        [StructLayout(LayoutKind.Sequential)] private struct CopyData
        {
            internal IntPtr Tag;
            internal int Bytes;
            internal IntPtr Data;
        }
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string cls,string title);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr h, string name);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern bool SetProp(IntPtr h, string name, IntPtr value);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr RemoveProp(IntPtr h, string name);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr sender,
            ref CopyData data, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="SendMessageTimeoutW")] private static extern IntPtr Query(IntPtr h,int msg,IntPtr ticket,IntPtr unused,uint flags,uint timeout,out IntPtr result);
        internal static readonly int StatusMessage = RegisterWindowMessage("DDtop.Motion.V3.QueryStatus");
        private sealed class Ticket { internal Task<bool> Work; internal Stopwatch Age; }
        private static readonly Dictionary<int,Ticket> pending = new Dictionary<int,Ticket>();
        private static int nextTicket=2;

        // WM_COPYDATA returns 0/1 for an immediate rejection/admission; asynchronous
        // lookups get a short-lived ticket. Only the foreground pet's UI thread owns this table.
        internal static IntPtr Accept(Task<bool> result)
        {
            if (result.IsCompleted) return new IntPtr(result.Status==TaskStatus.RanToCompletion && result.Result ? 1 : 0);
            foreach (int key in pending.Where(p=>p.Value.Age.ElapsedMilliseconds>10000).Select(p=>p.Key).ToArray()) pending.Remove(key);
            if(nextTicket==Int32.MaxValue)nextTicket=2;
            int id=nextTicket++; pending[id]=new Ticket{Work=result,Age=Stopwatch.StartNew()};
            return new IntPtr(id);
        }

        internal static IntPtr Status(IntPtr value)
        {
            Ticket entry;
            if (value.ToInt64()<2 || value.ToInt64()>Int32.MaxValue || !pending.TryGetValue((int)value.ToInt64(),out entry)) return IntPtr.Zero;
            if (!entry.Work.IsCompleted) return new IntPtr(2);
            pending.Remove((int)value.ToInt64());
            return new IntPtr(entry.Work.Status==TaskStatus.RanToCompletion && entry.Work.Result ? 1 : 0);
        }
        internal static void Register(IntPtr hwnd) { SetProp(hwnd,Marker,new IntPtr(1)); }
        internal static void Unregister(IntPtr hwnd) { RemoveProp(hwnd,Marker); }
        internal static int Forward(string line)
        {
            string action,target;
            if (!PetCommand.Parse(line, out action, out target)) return 2;
            IntPtr handle = IntPtr.Zero;
            do
            {
                handle = FindWindowEx(IntPtr.Zero,handle,null,"DDtop · 奶娃");
                if (handle == IntPtr.Zero) return 3;
            } while (GetProp(handle,Marker) == IntPtr.Zero);
            return Send(handle,line);
        }

        private static int Send(IntPtr handle,string line)
        {
            var data = new CopyData { Tag = new IntPtr(Tag), Bytes = (line.Length+1)*2, Data = Marshal.StringToHGlobalUni(line) };
            try
            {
                IntPtr accepted;
                if (SendMessageTimeout(handle,MessageId,IntPtr.Zero,ref data,2,2000,out accepted)==IntPtr.Zero || accepted==IntPtr.Zero) return 4;
                if (accepted==new IntPtr(1)) return 0;
                var wait=Stopwatch.StartNew();
                while(wait.ElapsedMilliseconds<5000)
                {
                    Thread.Sleep(45);
                    IntPtr state;
                    if(Query(handle,StatusMessage,accepted,IntPtr.Zero,2,1000,out state)==IntPtr.Zero || state==IntPtr.Zero)return 4;
                    if(state==new IntPtr(1))return 0;
                }
                return 4;
            }
            finally { Marshal.FreeHGlobal(data.Data); }
        }
        internal static bool Receive(IntPtr ptr, out string action, out string target)
        {
            action = target = "";
            if (ptr == IntPtr.Zero) return false;
            var data = (CopyData)Marshal.PtrToStructure(ptr,typeof(CopyData));
            if (data.Tag.ToInt64() != Tag || data.Data == IntPtr.Zero || data.Bytes < 4 || data.Bytes > 600 || data.Bytes%2 != 0) return false;
            string line = Marshal.PtrToStringUni(data.Data, data.Bytes/2);
            if (line[line.Length-1] != '\0' || line.IndexOf('\0') != line.Length-1) return false;
            return PetCommand.Parse(line.Substring(0,line.Length-1),out action,out target);
        }
    }
}
