using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace DDtop
{
    internal static class LocalStorage { internal static string Root { get { return Environment.GetEnvironmentVariable("DDTOP_DATA_DIR"); } } }
    internal static class MemoryTests
    {
        static void Check(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
        static Dictionary<string,object> Change(string key,string value,string evidence,string op)
        {
            return new Dictionary<string,object>{{"key",key},{"value",value},{"evidence",evidence},{"op",op}};
        }
        static string Learn(CompanionMemory m,string input,string k,string v,string evidence)
        {
            m.BeginTurn(input);string result=m.Propose(Change(k,v,evidence,"upsert"));m.FinishTurn(false);return result;
        }
        static double Numeric(string folder,string key)
        {
            var data=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(Path.Combine(folder,"companion-profile.json")));
            return Convert.ToDouble(data[key]);
        }
        public static int Main()
        {
            try
            {
                string root=LocalStorage.Root; var m=new CompanionMemory(root,100);
                string q="每次审稿，标题我放最后拍板，总得先对照一下数据。";
                string result=Learn(m,q,"preference.workflow","审稿优先核对数据，最后确定标题",q);
                Check(result.Contains("排队") && m.Items.Length==1,"semantic extraction via grounded proposal");
                Check(m.Recall("能帮我看下这份周报吗？").Contains("核对数据"),"relevant retrieval");
                q="我不再先看数据了，现在先看读者问题。";
                Learn(m,q,"preference.workflow","改为优先判断读者问题",q);
                Check(m.Items.Length==1 && !m.Recall("周报").Contains("核对数据"),"superseded summary replaced");
                q="我不喜欢咖啡。";
                Learn(m,q,"preference.drink","喜欢咖啡","喜欢咖啡");
                Check(m.Items.Length==1,"cannot drop negation by clipping evidence");
                Learn(m,q,"preference.drink","喜欢咖啡",q);
                Check(m.Items.Any(x=>x.Key=="preference.drink" && x.Value.Contains("不喜欢")),"negative preference retained");
                q="我更习惯先写下想法，再开口。";
                Learn(m,q,"trait.work_style","我更习惯先写下想法，再开口",q);
                Learn(m,q,"trait.social_style","内向",q);
                Check(m.Items.Any(x=>x.Key=="trait.work_style") && !m.Items.Any(x=>x.Key=="trait.social_style"),"self descriptions only");
                q="我的邮箱是 user@example.test";
                Learn(m,q,"fact.contact","user@example.test",q);
                Check(!m.Items.Any(x=>x.Key=="fact.contact"),"sensitive guard");
                q="以后别再长篇大论。";m.BeginTurn(q);m.FinishTurn(false);
                Check(m.Items.Any(x=>x.Key=="style.length" && x.Value.Contains("简洁")),"explicit offline fallback");
                q="我希望回答不要太详细。";m.BeginTurn(q);m.FinishTurn(false);
                Check(!m.Items.Any(x=>x.Key=="style.length" && x.Value.Contains("详细")),"local capture honors negation");
                m.BeginTurn("叫我阿远");m.EndTurn();Check(!m.Items.Any(x=>x.Key=="fact.name"),"cancel discards changes");
                var restored=new CompanionMemory(root,7);
                Check(restored.Items.Length==m.Items.Length && restored.Recall("工作").Contains("读者"),"restart persistence");
                restored.Edit("preference.drink","喝茶");Check(restored.Items.Any(x=>x.Edited && x.Value=="喝茶"),"manual editing");
                q="忘记我有关饮料的偏好";restored.BeginTurn(q);restored.Propose(Change("preference.drink","",q,"forget"));restored.FinishTurn(false);
                Check(!restored.Items.Any(x=>x.Key=="preference.drink"),"explicit forgetting");
                restored.SetEnabled(false);string quiet=File.ReadAllText(Path.Combine(root,"companion-profile.json"));
                restored.BeginTurn("以后叫我阿远");restored.FinishTurn(true);restored.EndTurn();
                Check(restored.Recall("工作")=="" && File.ReadAllText(Path.Combine(root,"companion-profile.json"))==quiet,"pause retrieval, learning and growth");
                var dirs=new[]{Path.Combine(root,"one"),Path.Combine(root,"two"),Path.Combine(root,"three")};
                for(int i=0;i<dirs.Length;i++)
                {
                    var pet=new CompanionMemory(dirs[i], i==2 ? 93456 : 123);
                    double last=58;
                    for(int n=0;n<32;n++)
                    {
                        pet.BeginTurn("帮我整理文件");pet.FinishTurn(true);
                        double order=Numeric(dirs[i],"Order");Check(Math.Abs(order-last)<1.2 && order<=82,"gradual bounded growth");last=order;
                    }
                    Check(pet.Persona.Contains("按步骤") && pet.GrowthText().Contains("一起完成文件"),"growth changes behavior with causal feedback");
                }
                Check(Numeric(dirs[0],"Order")==Numeric(dirs[1],"Order") && Numeric(dirs[0],"Order")!=Numeric(dirs[2],"Order"),"seeded variation");
                restored.Clear();Check(restored.Items.Length==0,"reset");
                Console.WriteLine("PASS grounded abstraction, revisions, negation, self-report, sensitive fields, cancellation, local fallback, edit/forget/pause, restart and bounded seeded growth.");
                return 0;
            }
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
