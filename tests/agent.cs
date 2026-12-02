// Compile with tests/agent.ps1. All data stays under that script's temporary directory.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace DDtop
{
    internal static class LocalStorage { public static string Root { get { return Environment.GetEnvironmentVariable("DDTOP_DATA_DIR"); } } }

    internal static class AgentTest
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        private static readonly ManualResetEvent FirstVisible = new ManualResetEvent(false);
        private static readonly ManualResetEvent CancelVisible = new ManualResetEvent(false);
        private static void Check(bool value, string msg) { if (!value) throw new InvalidOperationException(msg); }
        private static void Send(Stream stream, string text) { var bytes = Encoding.UTF8.GetBytes(text); stream.Write(bytes,0,bytes.Length); stream.Flush(); }
        private static string ReadLine(Stream stream)
        {
            var data = new List<byte>(); int c;
            while ((c = stream.ReadByte()) != 10) { if (c < 0) throw new EndOfStreamException(); if(c != 13)data.Add((byte)c); }
            return Encoding.ASCII.GetString(data.ToArray());
        }
        private static string Request(Stream stream)
        {
            Check(ReadLine(stream) == "POST /v1/chat/completions HTTP/1.1","endpoint");
            var headers = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            string line;
            while ((line = ReadLine(stream)).Length != 0)
            { int n = line.IndexOf(':'); headers[line.Substring(0,n)] = line.Substring(n+1).Trim(); }
            Check(headers["Authorization"] == "Bearer local-fixture", "DPAPI bearer header");
            if(headers.ContainsKey("Expect")) Send(stream, "HTTP/1.1 100 Continue\r\n\r\n");
            var buffer = new byte[Int32.Parse(headers["Content-Length"])];
            for(int i=0;i<buffer.Length;) { int n=stream.Read(buffer,i,buffer.Length-i); if(n<=0)throw new EndOfStreamException();i+=n; }
            return Encoding.UTF8.GetString(buffer);
        }

        private static void Chunk(Stream s, object delta, string finish)
        {
            Send(s, "data: " + Json.Serialize(new { choices = new[] { new { index=0,delta=delta,finish_reason=finish } } }) + "\r\n\r\n");
        }

        private static void Call(Stream s, string[] names, string[] args)
        {
            for (int i=0;i<names.Length;i++)
            {
                string id = names[i] + "_id";
                Chunk(s,new { tool_calls = new[]{new {index=i,id=id,type="function",function=new { name=names[i],arguments=args[i].Substring(0,3)}}}},null);
            }
            for (int i=names.Length-1;i>=0;i--)
                Chunk(s,new { tool_calls = new[]{new {index=i,function=new {arguments=args[i].Substring(3)}}}},null);
            Chunk(s,new {}, "tool_calls");
            Send(s,"data: [DONE]\n\n");
        }

        // Bailian repeats the call identity on argument deltas. The repeated
        // characters in the filename are real argument data and must all survive.
        private static void QwenSummaryCall(Stream stream)
        {
            const string args = "{\"name\":\"会议aaa.txt\"}";
            for (int i = -1; i < args.Length; i++)
                Chunk(stream, new { tool_calls = new[] { new {
                    index = 0, id = "call_summary", type = "function",
                    function = new { name = i == -1 ? "read_file" : null,
                        arguments = i == -1 ? "" : args[i].ToString() }
                } } }, null);
            Chunk(stream, new {}, "tool_calls");
            Send(stream, "data: [DONE]\n\n");
        }

        private static void VerifyMetadataMerge()
        {
            var turn = new AgentSwarm.Turn();
            Action<string, string, string, string> push = (id, type, name, args) =>
                turn.Merge(new AgentSwarm.Packet { choices = new[] { new AgentSwarm.Choice {
                    delta = new AgentSwarm.Delta { tool_calls = new[] { new AgentSwarm.DeltaCall {
                        index = 0, id = id, type = type,
                        function = new AgentSwarm.Function { name = name, arguments = args }
                    } } }
                } } }, ignored => {});
            push("call_exact", "function", "read_", "");
            push("call_exact", "function", "file", "");
            push("", "function", "read_file", "{");
            push(null, "function", null, " ");
            push("call_exact", "function", null, " ");
            push("call_exact", "function", null, "}");
            turn.Merge(new AgentSwarm.Packet { choices = new[] { new AgentSwarm.Choice {
                finish_reason = "tool_calls" } } }, ignored => {});
            var call = turn.Finish(true).Single();
            Check(call.id == "call_exact" && call.type == "function" &&
                call.function.name == "read_file" && call.function.arguments == "{  }", "Qwen stream metadata");
            try { push("call_other", "function", null, ""); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Conflicting call IDs must be rejected before tool execution.");
        }

        private static void Server(TcpListener listener)
        {
            for (int turn=0;turn<16;turn++) using (var socket=listener.AcceptTcpClient()) using(var s=socket.GetStream())
            {
                string body = Request(s);
                Check(body.Contains("\"reasoning_effort\":\"none\""),"Qwen 3.8 preserve_thinking off");
                if(turn==6)
                {
                    Check(body.Contains("\"tools\":"),"tools offered on first round");
                    Send(s,"HTTP/1.1 400 Bad Request\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n{\"error\":{\"message\":\"This model does not support tools\"}}");
                    continue;
                }
                if(turn==7)
                {
                    Check(!body.Contains("\"tools\":"),"unsupported tools removed for single retry");
                    Send(s,"HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nConnection: close\r\n\r\n");
                    Chunk(s,new {content="退回文本模式"},"stop");continue;
                }
                if (turn == 4)
                {
                    // Non-streaming JSON from a compatible server that ignored stream=true.
                    Check(body.Contains("已完成") && body.Contains("memory-marker"),"history reloaded after restart");
                    string reply=Json.Serialize(new { choices=new[]{new {message=new {role="assistant",content="记得。"}}}});
                    Send(s,"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n"+reply);
                    continue;
                }
                Send(s,"HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nConnection: close\r\n\r\n: heartbeat\r\n\r\n");
                switch(turn)
                {
                    case 0:
                        Check(body.Contains("\"stream\":true") && body.Contains("read_file") && body.Contains("input.txt") && !body.Contains("corrected total: 39"),"attachment consent and tools");
                        Chunk(s,new {content="我来读文件。"},null);
                        Check(FirstVisible.WaitOne(5000),"first text streamed before tool round completes");
                        Call(s,new[]{"read_file","list_tasks"},new[]{"{\"name\":\"input.txt\"}","{ }"});break;
                    case 1:
                        Check(body.Contains("corrected total: 39") && body.Contains("read_file_id") && body.Contains("\"role\":\"tool\""),"actual tool result in follow-up");
                        Call(s,new[]{"write_file"},new[]{"{\"name\":\"report.md\",\"content\":\"总计 39\"}"});break;
                    case 2:
                        Check(body.Contains("已保存") && body.Contains("write_file_id"),"write result");
                        Call(s,new[]{"read_file"},new[]{"{\"name\":\"../unattached.txt\"}"});break;
                    case 3:
                        Check(body.Contains("工具失败"),"unattached files rejected");
                        Chunk(s,new {content="已完成"},null); Chunk(s,new {content="。"},"stop"); Send(s,"data: [DONE]\n\n");break;
                                        case 8:
                        Call(s,new[]{"inspect_image"},new[]{"{\"name\":\"sample.png\",\"question\":\"读图\"}"});break;
                    case 9:
                        Check(body.Contains("data:image/jpeg;base64,") && body.Contains("\"modalities\":[\"text\"]") &&
                            !body.Contains("\"tools\":"), "vision input and Qwen text-only response");
                        Chunk(s,new {content="图片内容 456"},"stop");break;
                    case 10:
                        Check(body.Contains("图片内容 456"),"vision result reached agent");
                        Chunk(s,new {content="读图：456"},"stop");break;
                    case 11:
                        Check(body.Contains("这个文件简要总结下"), "file summary prompt");
                        QwenSummaryCall(s); break;
                    case 12:
                        Check(body.Contains("\"tool_call_id\":\"call_summary\"") && body.Contains("周五交付验收材料"),
                            "Qwen tool result pairs with the original ID and includes the attachment text");
                        Chunk(s, new { content = "摘要：周五交付验收材料。" }, "stop"); break;
                    case 13:
                        Check(body.Contains("learn_memory") && body.Contains("pet_action"), "new tools advertised");
                        Call(s, new[]{"learn_memory","pet_action"}, new[]{
                            "{\"key\":\"preference.workflow\",\"op\":\"upsert\",\"value\":\"审稿先核实数据再决定标题\",\"evidence\":\"我审稿总是比对数据后才拟标题。\"}",
                            "{\"action\":\"wave\"}"});
                        break;
                    case 14:
                        Check(body.Contains("排队更新") && body.Contains("已接到动作"),"gesture and memory tool results");
                        Chunk(s,new {content="收到，挥挥手！"},"stop"); break;
                    case 15:
                        Check(body.Contains("审稿先核实数据再决定标题"),"abstracted preference recalled after restart");
                        Chunk(s,new {content="先核实数据。"},"stop"); break;
                    case 5:
                        Chunk(s,new {content="正在处理…"},null);
                        Check(CancelVisible.WaitOne(5000),"cancellation before EOF");Thread.Sleep(125);break;
                }
            }
        }

        private static void Pump(Task work)
        {
            var until = DateTime.UtcNow.AddSeconds(15);
            while(!work.IsCompleted && DateTime.UtcNow<until) { Application.DoEvents();Thread.Sleep(5); }
            Check(work.IsCompleted,"request timed out"); work.GetAwaiter().GetResult();
        }

        [STAThread]
        public static int Main()
        {
            try
            {
                Check(!String.IsNullOrWhiteSpace(LocalStorage.Root), "requires isolated data root");
                VerifyMetadataMerge();
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                Directory.CreateDirectory(LocalStorage.Root);
                var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
                var mock=Task.Run(()=>Server(listener));
                try
                {
                    var config=new AssistantService.ApiSettings {ChatModel="qwen3.8-omni-flash",VisionModel="qwen3.8-omni-flash",Address="http://127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port+"/v1",
                        Secret=Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes("local-fixture"),null,DataProtectionScope.CurrentUser))};
                    File.WriteAllText(Path.Combine(LocalStorage.Root,"api.json"),Json.Serialize(config));
                    File.WriteAllText(Path.Combine(LocalStorage.Root,"conversation.json"),"{\"Notes\":\"memory-marker\",\"History\":[]}");
                    string path=Path.Combine(LocalStorage.Root,"input.txt");File.WriteAllText(path,"corrected total: 39");
                    using(var tasks=new TaskBook()) using(var agent=new AssistantService(tasks))
                    {
                        agent.Files.Stage(new[]{path}); bool saved=false;
                        agent.ChatLine += (role,value)=>{if (role=="assistant" && value=="我来读文件。") FirstVisible.Set();};
                        agent.ArtifactReady += file=>{saved=File.ReadAllText(file)=="总计 39";};
                        Pump(agent.SendFromPet("请整理成一份报告"));
                        Check(saved && agent.RecentEntries.Last().content.Contains("已完成。"),"real artifact and rendered text");
                    }
                    using(var tasks=new TaskBook()) using(var agent=new AssistantService(tasks))
                    {
                        Pump(agent.SendFromPet("还记得吗？"));
                        Check(agent.RecentEntries.Count()==4 && agent.RecentEntries.Last().content=="记得。","JSON compatibility and persistence");
                        agent.ChatLine+=(role,value)=>{if(value=="正在处理…"){agent.CancelChat();CancelVisible.Set();}};
                        Pump(agent.SendFromPet("取消测试"));
                        Check(!agent.Busy && agent.RecentEntries.Last().content.Contains("已取消"),"stream cancellation");
                        Pump(agent.SendFromPet("仅文本测试"));
                        Check(agent.RecentEntries.Last().content.Contains("退回文本模式"), "explicit unsupported-tools fallback");
                        var image = Path.Combine(LocalStorage.Root, "sample.png");
                        using(var bitmap = new System.Drawing.Bitmap(4,4)) bitmap.Save(image,System.Drawing.Imaging.ImageFormat.Png);
                        agent.Files.Stage(new[]{image});
                        Pump(agent.SendFromPet("读图"));
                        Check(agent.RecentEntries.Last().content.Contains("读图：456"), "multimodal agent");
                        string attachment = Path.Combine(LocalStorage.Root,"会议aaa.txt");
                        File.WriteAllText(attachment, "周五交付验收材料");
                        agent.Files.Stage(new[]{attachment});
                        Pump(agent.SendFromPet("这个文件简要总结下"));
                        Check(agent.RecentEntries.Last().content == "摘要：周五交付验收材料。", "Qwen attachment summary");
                        var played = new List<string>();
                        agent.PlayGesture = (action,target) => { played.Add(action+" "+target); return Task.FromResult("已接到动作"); };
                        Pump(agent.SendFromPet("我审稿总是比对数据后才拟标题。跟我挥挥手吧。"));
                        Pump(agent.SendFromPet("/pet run left"));
                        Check(played.SequenceEqual(new[]{"wave ","run left"}),"model and offline commands share the gesture port");
                    }
                    using(var tasks=new TaskBook()) using(var agent=new AssistantService(tasks))
                    {
                        Pump(agent.SendFromPet("看一下我的报告吧。"));
                        Check(agent.RecentEntries.Last().content == "先核实数据。","model received the recalled preference");
                    }
                    mock.GetAwaiter().GetResult();
                    Console.WriteLine("PASS streaming and fragmented Qwen tool calls, file operations, cancellation, text fallback, vision, attachment summary, model gestures, offline commands and abstract memory after restart.");
                    return 0;
                }
                catch { if(mock.IsFaulted) mock.GetAwaiter().GetResult(); throw; }
                finally {listener.Stop();}
            }
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
