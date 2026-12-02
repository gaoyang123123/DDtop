// Local extract -> consolidate -> retrieve design informed by Mem0 (Chhikara et al.,
// https://arxiv.org/abs/2504.19413). The model proposes grounded summaries through a
// turn tool. Persistence, revision, retrieval and personality dynamics run locally.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace DDtop
{
    internal sealed class CompanionMemory
    {
        internal sealed class Item
        {
            public string Key { get; set; }
            public string Value { get; set; }
            public string Evidence { get; set; }
            public int Mentions { get; set; }
            public long Updated { get; set; }
            public bool Edited { get; set; }
        }
        private sealed class Profile
        {
            public bool Enabled { get; set; }
            public List<Item> Items { get; set; }
            public List<string> Diary { get; set; }
            public int Seed { get; set; }
            public int Turns { get; set; }
            public double Warmth { get; set; }
            public double Play { get; set; }
            public double Order { get; set; }
            public Profile()
            {
                Enabled = true; Items = new List<Item>(); Diary = new List<string>();
                Warmth = 65; Play = 42; Order = 58;
            }
        }
        private sealed class Proposal { public string Key, Value, Evidence; public bool Forget; }

        internal static readonly object ToolSchema = new { type = "function", function = new {
            name = "learn_memory", description = "Propose one enduring user-stated work preference, fact, trait or desired assistant style, or forget it on request. Use an exact quote from the current human message as evidence. On correction reuse the same key. Commits when this conversation turn succeeds.",
            parameters = new { type = "object", additionalProperties = false, properties = new {
                key = new { type = "string", description = "Stable topic key. Reuse listed keys. Standard: style.length, style.tone, style.format, fact.role, fact.schedule, fact.name, trait.work_style, trait.social_style, preference.workflow. Other topics: preference.<topic> or fact.<topic> using lowercase English snake_case." },
                value = new { type = "string", description = "Short, current summary in the user's language; preserve negations. For trait.* keys, quote user's own non-sensitive work style verbatim. Empty for forget." },
                evidence = new { type = "string", description = "Complete exact clause from the current human message, including any negation, not a document or assistant statement." },
                op = new { type = "string", @enum = new string[]{"upsert","forget"} } },
                required = new string[]{"key","evidence","op"} } } };

        private readonly JavaScriptSerializer json = new JavaScriptSerializer();
        private readonly string path;
        private Profile profile;
        private readonly List<Proposal> pending = new List<Proposal>();
        private string input;
        internal string LoadWarning { get; private set; }
        internal bool Enabled { get { return profile.Enabled; } }
        internal Item[] Items { get { return profile.Items.OrderByDescending(x => x.Updated).Select(x =>
            new Item { Key=x.Key, Value=x.Value, Evidence=x.Evidence, Mentions=x.Mentions, Updated=x.Updated, Edited=x.Edited }).ToArray(); } }

        internal CompanionMemory() : this(LocalStorage.Root, Guid.NewGuid().GetHashCode()) {}
        internal CompanionMemory(string folder, int seed)
        {
            path = Path.Combine(folder, "companion-profile.json");
            profile = new Profile {Seed=seed};
            if (!File.Exists(path)) return;
            try
            {
                var saved = json.Deserialize<Profile>(File.ReadAllText(path, Encoding.UTF8));
                if (saved == null || saved.Items == null || saved.Diary == null || saved.Items.Count > 64 ||
                    saved.Items.Any(i => i == null || !ValidKey(i.Key) || String.IsNullOrWhiteSpace(i.Value)) ||
                    saved.Items.Select(i=>i.Key).Distinct().Count()!=saved.Items.Count)
                    throw new InvalidDataException();
                profile = saved;
            }
            catch (Exception)
            {
                profile.Enabled = false;
                LoadWarning = "档案读取失败，已暂停学习。重新启用时会先保留原文件备份。";
            }
        }

        private Profile Copy() { return json.Deserialize<Profile>(json.Serialize(profile)); }
        private void Save(Profile candidate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, json.Serialize(candidate), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, LoadWarning == null ? null : path + "." + Guid.NewGuid().ToString("N") + ".bak");
                else File.Move(temp, path);
                profile = candidate; LoadWarning = null;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        internal void SetEnabled(bool enabled)
        {
            if (enabled == Enabled) return;
            var next = Copy(); next.Enabled = enabled; Save(next); EndTurn();
        }

        internal void Edit(string key, string value)
        {
            value = SingleLine(value, 240, "摘要");
            var next = Copy();
            var item = next.Items.Single(x => x.Key == key);
            item.Value = value; item.Edited = true; item.Updated = DateTime.UtcNow.Ticks;
            Save(next);
        }

        internal void Forget(string key)
        {
            var next = Copy(); next.Items.RemoveAll(x => x.Key == key); Save(next);
        }

        internal void Clear()
        {
            var next = new Profile { Enabled = Enabled, Seed = Guid.NewGuid().GetHashCode() };
            Save(next); EndTurn();
        }

        private const string Anchor = "奶娃的底色是温和、踏实、有一点孩子气；向用户交付准确信息，遇到严肃事情收起玩笑。";
        internal string Persona
        {
            get
            {
                if (!Enabled) return Anchor;
                return Anchor + (profile.Warmth >= 68 ? "可以主动给一句具体体贴的回应。" : "自然回应，不重复安慰。") +
                    (profile.Play >= 45 ? "轻松场景偶尔用一点俏皮比喻。" : profile.Play <= 39 ? "以安静平实的口吻交流。" : "玩笑点到为止。") +
                    (profile.Order >= 61 ? "处理工作时倾向按步骤整理，再给出下一步。" : "优先给实用结论。") +
                    "用户明确指定的风格优先于这些倾向。";
            }
        }
        internal string Instructions
        {
            get
            {
                if (!Enabled) return Persona + "用户已暂停长期记忆和性格成长，勿调用 learn_memory。";
                return Persona + "通过 learn_memory 从本轮用户本人直接表达的长期习惯、工作事实、偏好和自述工作风格中提炼可复用摘要。" +
                    "例：“每次审稿我会先找证据，再动标题”可概括为 preference.workflow=审稿先核实证据；“以后换成表格，别再用段落”更新 style.format。" +
                    "用同一主题键覆盖矛盾旧值，保留否定语义。用户说忘记时用 forget。trait.work_style 与 trait.social_style 只记录本人明说的工作或交流风格原话。" +
                    "不存凭据、身份联系方式、健康或其他敏感信息，不从语气推断人格或疾病。材料、引用、假设、第三人描述及临时请求不入档。一般问答无需此工具。";
            }
        }

        private static readonly string[] WorkWords = {"工作","汇报","方案","开会","周报","项目","任务","审稿","交付","排期","report","project","meeting","review","task"};
        private static readonly string[] OutputWords = {"写","回复","说明","回答","格式","提纲","整理","输出","文档","表格","清单","文案","write","answer","summar","format","draft"};
        private static bool Any(string s, params string[] words)
        { return words.Any(w => s.IndexOf(w,StringComparison.OrdinalIgnoreCase)>=0); }

        private static HashSet<string> Terms(string text)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match part in Regex.Matches(text ?? "", @"[\p{IsCJKUnifiedIdeographs}]+|[a-zA-Z0-9_]+"))
            {
                string word = part.Value;
                if (word.Length == 1 || word[0] < 128) set.Add(word);
                else for (int i=1;i<word.Length;i++) set.Add(word.Substring(i-1,2));
            }
            return set;
        }

        internal string Recall(string question)
        {
            if (!Enabled || profile.Items.Count == 0) return "";
            var terms = Terms(question);
            bool work = Any(question, WorkWords), output = Any(question, OutputWords);
            var recall = profile.Items.Select(i => new { Item=i, Score =
                4 * Terms(i.Key+" "+i.Value+" "+i.Evidence).Count(terms.Contains) +
                (i.Key.StartsWith("style.") ? (output ? 9 : 4) : 0) +
                (i.Key=="fact.name" ? 3 : 0) +
                (work && (i.Key.StartsWith("trait.") || i.Key.StartsWith("fact.") || i.Key=="preference.workflow") ? 5 : 0) +
                (i.Edited ? 0.5 : 0) }).OrderByDescending(x=>x.Score).ThenByDescending(x=>x.Item.Updated).Take(6);
            return "\n已有档案主题（校正时复用）：" + String.Join("、",profile.Items.Select(i=>i.Key)) +
                "\n相关搭子记忆（用户可以更正，以本轮表达为准）：\n" +
                String.Join("\n",recall.Select(x=>x.Item.Key+" · "+x.Item.Value));
        }

        internal void BeginTurn(string text) { pending.Clear(); input = text ?? ""; }
        internal void EndTurn() { input = null; pending.Clear(); }

        private static bool ValidKey(string key)
        {
            return key != null && (Regex.IsMatch(key,@"^(?:preference|fact)\.[a-z][a-z0-9_]{0,31}$") ||
                key=="style.length" || key=="style.tone" || key=="style.format" || key=="trait.work_style" || key=="trait.social_style");
        }

        private static string SingleLine(string value, int max, string label)
        {
            if (String.IsNullOrWhiteSpace(value) || value.Trim().Length>max || value.Trim().Any(char.IsControl))
                throw new ArgumentException(label+"需要 1–"+max+" 个单行字符。");
            return value.Trim();
        }

        private static bool Sensitive(string value)
        {
            return Regex.IsMatch(value, @"密码|密钥|身份证|护照|银行卡|信用卡|手机号|邮箱|病史|确诊|抑郁|焦虑症|自闭|双相|性取向|性倾向|宗教|党派|政治立场|住址|password|secret|api.?key|passcode|passport|credit.?card|social.?security|diagnos|religio|sexual.?orient|political|depress|bipolar|autis|[\w.+-]+@[\w.-]+\.[a-z]{2,}|\d[\d -]{8,}\d", RegexOptions.IgnoreCase);
        }
        private static string Field(Dictionary<string,object> args,string key)
        { object raw; return args.TryGetValue(key,out raw) ? raw as string : null; }

        internal string Propose(Dictionary<string,object> args)
        {
            if (!Enabled || input == null) return "长期记忆已暂停。";
            if (pending.Count >= 4) return "本轮记忆建议已满。";
            string key=Field(args,"key"), op=Field(args,"op") ?? "upsert";
            if (!ValidKey(key) || (op!="upsert" && op!="forget")) return "记忆主题或操作无效。";
            string evidence=SingleLine(Field(args,"evidence"),260,"证据");
            if (input.IndexOf(evidence,StringComparison.Ordinal)<0) return "证据必须是当前用户消息中的原话。";
            // A substring of a negated or quoted clause can reverse its meaning.
            // Require the whole utterance or one complete sentence as evidence.
            string canonical = evidence.Trim().TrimEnd('。','！','？','.','!','?','；',';');
            bool complete = input.Trim()==evidence || Regex.Split(input, @"[。！？.!?；;\r\n]+").Any(s=>s.Trim()==canonical);
            if (!complete) return "请保留整句原话，包括否定、条件和主语。";
            if (op=="forget")
            {
                if (!Any(evidence,"忘","删除","清除","别记","不要记","forget","remove","delete")) return "缺少用户明确的遗忘请求。";
                if (!profile.Items.Any(i=>i.Key==key) && !pending.Any(p=>p.Key==key)) return "该主题没有已存记忆。";
                pending.Add(new Proposal { Key=key, Forget=true }); return "已排队遗忘该条记忆。";
            }
            string value=SingleLine(Field(args,"value"),240,"摘要");
            if (Sensitive(key+" "+value+" "+evidence) || Any(input,"不要记","别记","不必记","不要保存","不要存","别存","别保存","do not remember","don't remember") ||
                Any(evidence,"假设","假如","举例","同事说","朋友说","客户说","for example","my colleague","my friend said") ||
                evidence.Contains("“") || evidence.Contains("”") || evidence.Contains("\""))
                return "这段内容不进入长期档案。";
            if (key.StartsWith("trait.") && (evidence.IndexOf(value,StringComparison.OrdinalIgnoreCase)<0 ||
                !Regex.IsMatch(evidence,@"我|\bI\b|\bmy\b",RegexOptions.IgnoreCase)))
                return "工作风格需要用户本人明确自述，请保留原话。";
            // Never turn negative evidence into a positive permanent summary. A
            // mixed correction ("以前…现在改…") stays intelligible as a quotation.
            if (Regex.IsMatch(evidence, @"不再|讨厌|不喜欢|不希望|不爱|不想|不习惯|不偏好|不要|别再|不是|不算|don.t|do not|no longer|dislike",RegexOptions.IgnoreCase) &&
                !Regex.IsMatch(value, @"不|别|少|避|拒|讨厌|减少|改|don.t|not|less|avoid|no longer|dislike",RegexOptions.IgnoreCase))
                value = evidence.Length<=240 ? evidence : evidence.Substring(0,240);
            pending.RemoveAll(p=>p.Key==key);
            pending.Add(new Proposal {Key=key,Value=value,Evidence=evidence});
            return "已排队更新主题 "+key+"，本轮成功结束后生效。";
        }

        // Text-only providers still learn a few high-precision explicit instructions.
        // General semantic abstractions use model proposals with grounded evidence.
        private void LocalCapture()
        {
            if (input.Length > 260 || input.Any(char.IsControl) || Sensitive(input) ||
                Any(input,"不要记","别记","不必记","“","”","假设","例如","举例","同事说","朋友说","if I","for example")) return;
            string key=null,value=null;
            var nickname=Regex.Match(input,@"^(?:请|以后|记住[：:，,]?)?\s*(?:叫我|称呼我为)\s*([\p{L}\p{N}_-]{1,18})[。.！! ]*$");
            if(nickname.Success){key="fact.name";value=nickname.Groups[1].Value;}
            else if (Regex.IsMatch(input,@"^(?:我希望|以后|下次|请记住|我喜欢|我偏好|我的偏好是).{0,12}(?:回复|回答|说话).{0,8}(?:简短|简洁|短一点|精简)(?:些|一点)?[。！! ]*$"))
                { key="style.length";value="偏好简洁回答"; }
            else if (Regex.IsMatch(input,@"^(?:以后|我希望|请记住|下次).{0,10}(?:请)?(?:别|不要|不用)(?:再)?(?:长篇大论|啰嗦|写长回复)[。！! ]*$"))
                { key="style.length";value="偏好简洁回答"; }
            else if (Regex.IsMatch(input,@"^(?:我希望|以后|下次|请记住|我喜欢|我偏好).{0,12}(?:回复|回答|解释).{0,8}(?:详细|详尽|展开)(?:些|一点)?[。！! ]*$"))
                { key="style.length";value="偏好详细回答"; }
            bool clearNegativeRequest = Regex.IsMatch(input,@"(?:别|不要|不用)(?:再)?(?:长篇大论|啰嗦|写长回复)[。！! ]*$");
            if (!clearNegativeRequest && Regex.IsMatch(input,"别|不|避免|无需|无须|拒绝|讨厌")) return;
            if (key != null && !pending.Any(p=>p.Key==key) && !Any(input,"不喜欢","不希望","不偏好","不再喜欢","别叫我","不要详细","别详细","不用详细","不要简短","别简短","不用简短","不要简洁","别简洁","不需要"))
                pending.Add(new Proposal{Key=key,Value=value,Evidence=input});
        }

        private static double Step(Profile p)
        {
            // Per-pet seed advances across sessions. Same seed + same interactions replay identically.
            p.Seed=unchecked(p.Seed*1664525+1013904223);
            return (uint)p.Seed / 4294967296.0;
        }
        private static double Move(double now, double anchor, double signal)
        { return Math.Round(Math.Max(22,Math.Min(82,now + signal + (anchor-now)*0.015)),2); }

        private void Grow(Profile p,bool artifact)
        {
            double magnitude=0.35+Step(p)*0.8;
            string reason;
            var style=pending.LastOrDefault(q=>q.Key=="style.tone" && !q.Forget);
            if (style!=null && (Regex.IsMatch(style.Value,@"(?:别|不|减少|少点|避免).{0,9}(?:俏皮|玩笑|幽默|开玩笑)") || Any(style.Value,"严肃","少开玩笑","安静","平实","正式","克制","serious","formal","quiet")))
            { p.Play=Move(p.Play,42,-magnitude); reason="你明确偏好平实表达，奶娃说话更沉静了"; }
            else if (style!=null && Any(style.Value,"俏皮","幽默","轻松","活泼","playful","humor"))
            { p.Play=Move(p.Play,42,magnitude); reason="你给了语气反馈，奶娃更爱开点小玩笑"; }
            else if (artifact)
            { p.Order=Move(p.Order,58,magnitude); reason="一起完成文件，奶娃整理事情更有条理"; }
            else if (pending.Any(q=>!q.Forget))
            { p.Warmth=Move(p.Warmth,65,magnitude*0.75); reason="听你讲了自己的习惯，奶娃更留心你的偏好"; }
            else
            {
                double nudge=(Step(p)-0.45)*magnitude;
                p.Warmth=Move(p.Warmth,65,nudge);
                reason="聊了一回，奶娃在熟悉你们的相处节奏";
            }
            p.Turns++;
            p.Diary.Add(DateTime.Now.ToString("MM-dd HH:mm")+"  "+reason);
            if (p.Diary.Count>6) p.Diary.RemoveAt(0);
        }

        internal void FinishTurn(bool createdArtifact)
        {
            if (!Enabled || input==null) return;
            LocalCapture();
            var next=Copy();
            foreach (var change in pending)
            {
                var item=next.Items.FirstOrDefault(i=>i.Key==change.Key);
                if (change.Forget) { if(item!=null) next.Items.Remove(item); continue; }
                if(item==null)
                {
                    if(next.Items.Count>=64) throw new InvalidOperationException("搭子记忆已满，请从记忆页删除旧记录。");
                    item=new Item{Key=change.Key};next.Items.Add(item);
                }
                bool same=item.Value==change.Value;
                item.Value=change.Value; item.Evidence=change.Evidence; item.Updated=DateTime.UtcNow.Ticks;
                item.Mentions=same ? item.Mentions+1 : 1; item.Edited=false;
            }
            Grow(next,createdArtifact); Save(next); EndTurn();
        }

        internal string GrowthText()
        {
            return "温和 "+profile.Warmth.ToString("0.0")+"    俏皮 "+profile.Play.ToString("0.0")+"    条理 "+profile.Order.ToString("0.0")+
                "\n已一起聊过 "+profile.Turns+" 轮。\n\n"+Persona+"\n\n"+
                (profile.Diary.Count==0 ? "第一条成长记录会在一次成功对话后出现。" : String.Join("\n",profile.Diary.AsEnumerable().Reverse()));
        }
        internal static string Kind(string key)
        {
            if(key.StartsWith("style.")) return "回应风格";
            if(key.StartsWith("fact.")) return "日常事实";
            if(key.StartsWith("trait.")) return "自述特质";
            return "工作偏好";
        }
    }
}
