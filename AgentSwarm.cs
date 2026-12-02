// DDtop C# adaptation of OpenAI Swarm's merge_chunk and run_and_stream.
// https://github.com/openai/swarm/tree/6af0b4caf37dca4526dfd98e9fbd8ce36e7eeb22/swarm
// Copyright (c) 2024 OpenAI. MIT license, see AgentSwarm.LICENSE.txt.
// The port consumes Chat Completions over HTTP directly. Local tool dispatch is
// sequential and bounded; a tool is invoked only after its complete turn arrives.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace DDtop
{
    internal static class AgentSwarm
    {
        internal sealed class Function
        {
            public string name { get; set; }
            public string arguments { get; set; }
        }
        internal sealed class Call
        {
            public string id { get; set; }
            public string type { get; set; }
            public Function function { get; set; }
        }
        internal sealed class DeltaCall
        {
            public int index { get; set; }
            public string id { get; set; }
            public string type { get; set; }
            public Function function { get; set; }
        }
        internal sealed class Delta
        {
            public string content { get; set; }
            public string refusal { get; set; }
            public DeltaCall[] tool_calls { get; set; }
        }
        internal sealed class Choice
        {
            public int index { get; set; }
            public Delta delta { get; set; }
            public Delta message { get; set; }
            public string finish_reason { get; set; }
        }
        internal sealed class Packet
        {
            public Choice[] choices { get; set; }
            public object error { get; set; }
        }

        private sealed class PendingCall
        {
            public string Id, Type, Name = "";
            public readonly StringBuilder Args = new StringBuilder();

            public void Merge(DeltaCall item)
            {
                // Providers can repeat an identity on every chunk or omit it
                // after the first. Only the argument bytes belong to the JSON stream.
                if (!String.IsNullOrEmpty(item.id))
                {
                    if (item.id.Length > 256) throw new InvalidDataException("工具调用 ID 过长。");
                    if (Id != null && Id != item.id) throw new InvalidDataException("同一工具调用的 ID 不一致。");
                    Id = item.id;
                }
                if (!String.IsNullOrEmpty(item.type))
                {
                    if (item.type != "function") throw new InvalidDataException("模型返回了不支持的工具调用类型。");
                    Type = item.type;
                }
                var function = item.function;
                if (function == null) return;
                if (!String.IsNullOrEmpty(function.name) && function.name != Name)
                {
                    if (function.name.Length > 128 - Name.Length) throw new InvalidDataException("工具名称过长。");
                    Name += function.name;
                }
                if (function.arguments == null) return;
                if (function.arguments.Length > 128000 - Args.Length)
                    throw new InvalidDataException("模型生成的单次工具参数超过 128000 字符，请拆分任务。");
                Args.Append(function.arguments);
            }
        }
        internal sealed class Turn
        {
            private readonly SortedDictionary<int, PendingCall> calls = new SortedDictionary<int, PendingCall>();
            private readonly StringBuilder text = new StringBuilder();
            private string finish;
            public string Text { get { return text.ToString(); } }

            public void Merge(Packet packet, Action<string> deltaText)
            {
                if (packet == null || packet.error != null || packet.choices == null)
                    throw new InvalidDataException("模型返回了无效的分片或流内错误。");
                var choice = packet.choices.FirstOrDefault(c => c != null && c.index == 0);
                if (choice == null) return; // usage-only chunk
                var chunk = choice.delta ?? choice.message;
                if (chunk != null)
                {
                    string next = chunk.content ?? chunk.refusal;
                    if (!String.IsNullOrEmpty(next))
                    {
                        text.Append(next);
                        if (text.Length > 100000) throw new InvalidDataException("单轮回复过长。");
                        deltaText(next);
                    }
                    if (chunk.tool_calls != null)
                    {
                        int ordinal = 0;
                        foreach (var item in chunk.tool_calls)
                        {
                            int index = choice.message != null ? ordinal++ : item.index;
                            if (index < 0 || index >= 8) throw new InvalidDataException("单轮工具数量超出上限。");
                            PendingCall call;
                            if (!calls.TryGetValue(index, out call)) calls.Add(index, call = new PendingCall());
                            call.Merge(item);
                        }
                    }
                }
                if (choice.finish_reason != null) finish = choice.finish_reason;
                // Some compatible servers return a single complete JSON reply without finish_reason.
                if (choice.message != null && calls.Count == 0 && finish == null) finish = "stop";
            }

            public Call[] Finish(bool ended)
            {
                if (finish == "length") throw new InvalidDataException("模型输出达到长度限制，请缩小任务后重试。");
                if (calls.Count == 0 && (finish == "stop" || (ended && finish == null)) && text.Length > 0) return new Call[0];
                if (finish != "tool_calls" || calls.Count == 0) throw new InvalidDataException("模型回复不完整。");
                var result = calls.Values.Select(c => new Call { id = c.Id, type = c.Type,
                    function = new Function { name = c.Name, arguments = c.Args.ToString() } }).ToArray();
                if (result.Any(c => c.type != "function" || String.IsNullOrEmpty(c.id) || c.function.name.Length == 0)
                    || result.Select(c => c.id).Distinct().Count() != result.Length)
                    throw new InvalidDataException("工具调用标识无效。");
                return result;
            }
        }

        internal static async Task<string> Run(List<object> history,
            Func<List<object>, Action<string>, CancellationToken, Task<TurnResult>> request,
            Func<string, string, CancellationToken, Task<string>> dispatch, Action<string> publish, CancellationToken token)
        {
            var visible = new StringBuilder();
            int executed = 0;
            for (int round = 0; round < 9; round++)
            {
                token.ThrowIfCancellationRequested();
                var turn = await request(history, s => { visible.Append(s); publish(visible.ToString()); }, token);
                if (turn.Calls.Length == 0) return visible.ToString().Trim();
                if (round == 8 || executed + turn.Calls.Length > 16)
                    throw new InvalidOperationException("已达到本次工具调用上限，请拆分任务后继续。");
                if (turn.Text.Length > 0) visible.AppendLine().AppendLine();
                history.Add(new { role = "assistant", content = turn.Text.Length == 0 ? null : turn.Text, tool_calls = turn.Calls });
                foreach (var call in turn.Calls)
                {
                    token.ThrowIfCancellationRequested();
                    string value;
                    try { value = await dispatch(call.function.name, call.function.arguments, token); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { value = "工具失败：" + ex.Message; }
                    history.Add(new { role = "tool", tool_call_id = call.id, content = value });
                    executed++;
                }
            }
            throw new InvalidOperationException("已达到本次工具调用上限。");
        }

        internal sealed class TurnResult
        {
            public string Text;
            public Call[] Calls;
        }

        // A bounded UTF-8 SSE reader. Handles fragmented network reads, comments,
        // multiple data fields, CRLF and optional usage-only events.
        internal static async Task<TurnResult> Parse(HttpContent content, JavaScriptSerializer json,
            Action<string> emit, CancellationToken token)
        {
            var turn = new Turn();
            var mediaType = content.Headers.ContentType;
            bool whole = mediaType != null && mediaType.MediaType.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0;
            bool done = false;
            using (var stream = await content.ReadAsStreamAsync())
            using (token.Register(stream.Dispose))
            using (var reader = new StreamReader(stream, new UTF8Encoding(false, true)))
            {
                var line = new StringBuilder();
                var data = new StringBuilder();
                int total = 0;
                Action flush = delegate
                {
                    string s = data.ToString().Trim();
                    data.Clear();
                    if (s.Length == 0) return;
                    if (s == "[DONE]") { done = true; return; }
                    turn.Merge(json.Deserialize<Packet>(s), emit);
                };
                Action consume = delegate
                {
                    string s = line.ToString().TrimEnd('\r'); line.Clear();
                    if (s.Length == 0) flush();
                    else if (s.StartsWith("data:", StringComparison.Ordinal))
                    { if (data.Length > 0) data.Append('\n'); data.Append(s.Substring(5).TrimStart(' ')); }
                };
                char[] buffer = new char[4096];
                while (!done)
                {
                    token.ThrowIfCancellationRequested();
                    int n = await reader.ReadAsync(buffer, 0, buffer.Length);
                    if (n == 0) break;
                    total += n;
                    if (total > 3 * 1024 * 1024) throw new InvalidDataException("模型返回的数据过大。");
                    if (whole) { data.Append(buffer, 0, n); continue; }
                    for (int i = 0; i < n && !done; i++)
                    {
                        if (buffer[i] == '\n') consume();
                        else line.Append(buffer[i]);
                    }
                }
                token.ThrowIfCancellationRequested();
                if (line.Length > 0) consume();
                if (!done) flush();
            }
            return new TurnResult { Text = turn.Text, Calls = turn.Finish(done) };
        }
    }
}
