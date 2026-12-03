using System;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace HeroChess.Report5.Tests
{
    // Runtime scripts use Assembly-CSharp. Reflection tests that assembly without moving game code into new assemblies.
    static class Runtime
    {
        public static Type Type(string name) => AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType(name)).FirstOrDefault(t => t != null)
            ?? throw new InvalidOperationException("Runtime type not loaded: " + name);
        public static object New(string name) => Activator.CreateInstance(Type(name));
        public static object Call(object target, string method, params object[] args) => target.GetType()
            .GetMethods().Single(m => m.Name == method && m.GetParameters().Length == args.Length).Invoke(target, args);
        public static object Static(string type, string method, params object[] args) => Type(type)
            .GetMethods().Single(m => m.IsStatic && m.Name == method && m.GetParameters().Length == args.Length).Invoke(null, args);
        public static object Get(object target, string property) => target.GetType().GetProperty(property).GetValue(target);
        public static void Set(object target, string field, object value) => target.GetType().GetField(field).SetValue(target, value);
    }

    public sealed class TurnClockTests
    {
        [TestCase("00:20",20)] [TestCase("1:00",60)] [TestCase("90",90)] [TestCase("90s",90)]
        [TestCase(" 20 S ",20)] [TestCase("",-1)] [TestCase(null,-1)] [TestCase("-1",-1)]
        [TestCase("1:60",-1)] [TestCase("0",0)] [TestCase("2147483648",-1)] [TestCase("10:05",605)]
        public void ParseSeconds_validates_clock_text(string text,int expected) =>
            Assert.AreEqual(expected,Runtime.Static("HeroChess.UI.TurnClockWarningState","ParseSeconds",new object[]{text}));

        [TestCase(21,true,true,false)] [TestCase(20,true,true,true)] [TestCase(1,true,true,true)]
        [TestCase(0,true,true,false)] [TestCase(-1,true,true,false)]
        [TestCase(10,false,true,false)] [TestCase(10,true,false,false)]
        public void Warning_is_limited_to_live_local_turn_at_threshold(int seconds,bool local,bool live,bool expected)
        {
            var clock=Runtime.New("HeroChess.UI.TurnClockWarningState");
            Assert.AreEqual(expected,Runtime.Call(clock,"Update","turn1",seconds,local,live));
            Assert.AreEqual(expected,Runtime.Get(clock,"Visible"));
        }
        [Test]
        public void Repeated_snapshots_warn_once_but_a_new_turn_or_reset_can_warn_again()
        {
            var clock=Runtime.New("HeroChess.UI.TurnClockWarningState");
            Assert.AreEqual(true,Runtime.Call(clock,"Update","turn1",20,true,true));
            Assert.AreEqual(false,Runtime.Call(clock,"Update","turn1",19,true,true));
            Assert.AreEqual(false,Runtime.Call(clock,"Update","turn1",25,true,true));
            Assert.AreEqual(false,Runtime.Call(clock,"Update","turn1",20,true,true));
            Assert.AreEqual(true,Runtime.Call(clock,"Update","turn2",20,true,true));
            Runtime.Call(clock,"Reset");
            Assert.AreEqual(false,Runtime.Get(clock,"Visible"));
            Assert.AreEqual(true,Runtime.Call(clock,"Update","turn2",20,true,true));
        }
    }

    public sealed class ReplayTimelineTests
    {
        static JObject Page(int sequence,string kind="move",string match="m") => JObject.Parse(
            "{\"matchId\":\""+match+"\",\"entries\":[{\"sequenceNo\":"+sequence+",\"kind\":\""+kind+"\",\"stateAfter\":{\"pieces\":[]}}]}");
        [Test]
        public void Append_keeps_order_and_defensive_copies()
        {
            var timeline=Runtime.New("HeroChess.Backend.ReplayTimeline");var start=Page(0,"start");
            Runtime.Call(timeline,"Append",start,"m");start["entries"][0]["kind"]="corrupt";
            Runtime.Call(timeline,"Append",Page(1),"m");
            Assert.AreEqual(2,Runtime.Get(timeline,"Count"));Assert.AreEqual(1,Runtime.Get(timeline,"LastSequence"));
            var first=(JObject)Runtime.Call(timeline,"Entry",0);Assert.AreEqual("start",(string)first["kind"]);
            first["kind"]="changed";Assert.AreEqual("start",(string)((JObject)Runtime.Call(timeline,"Entry",0))["kind"]);
        }
        [TestCase("wrong_match")] [TestCase("missing_start")] [TestCase("gap")]
        [TestCase("duplicate")] [TestCase("missing_pieces")] [TestCase("bad_cursor")]
        public void Append_rejects_invalid_pages_without_partial_changes(string error)
        {
            var timeline=Runtime.New("HeroChess.Backend.ReplayTimeline");
            if(error!="missing_start")Runtime.Call(timeline,"Append",Page(0,"start"),"m");
            var count=Runtime.Get(timeline,"Count");
            var page=Page(error=="gap"?3:error=="duplicate"?0:1);
            if(error=="wrong_match")page["matchId"]="other";
            if(error=="missing_pieces")((JObject)page["entries"][0]["stateAfter"]).Remove("pieces");
            if(error=="bad_cursor")page["nextAfterSequence"]=8;
            var thrown=Assert.Throws<TargetInvocationException>(()=>Runtime.Call(timeline,"Append",page,"m"));
            Assert.IsInstanceOf<InvalidOperationException>(thrown.InnerException);
            Assert.AreEqual(count,Runtime.Get(timeline,"Count"));
        }
    }

    public sealed class HeroCooldownTests
    {
        [TestCase("{}",0)] [TestCase("{\"traitState\":{\"heroCooldownRemaining\":5}}",5)]
        [TestCase("{\"traitState\":{\"quangTrungCooldownRemaining\":7}}",7)]
        [TestCase("{\"traitState\":{\"heroCooldownRemaining\":2,\"quangTrungCooldownRemaining\":4}}",4)]
        [TestCase("{\"traitState\":{\"heroCooldownRemaining\":-3}}",0)]
        [TestCase("{\"traitState\":{\"heroCooldownRemaining\":\"3\"}}",3)]
        public void Remaining_reads_authoritative_fields_without_local_countdown(string json,int expected) =>
            Assert.AreEqual(expected,Runtime.Static("HeroCooldownMemory","Remaining",JObject.Parse(json)));
        [TestCase(7,5,7)] [TestCase(2,5,5)] [TestCase(0,0,0)]
        public void Total_never_shows_less_than_remaining(int configured,int remaining,int expected) =>
            Assert.AreEqual(expected,Runtime.Static("HeroCooldownMemory","Total",JObject.Parse("{\"traitParameters\":{\"cooldownTurns\":"+configured+"}}"),remaining));
    }

    public sealed class MatchReportTests
    {
        [TestCase("draw",true)] [TestCase("DRAW",true)] [TestCase("Hòa",true)]
        [TestCase(" draw ",true)] [TestCase("red_win",false)] [TestCase(null,false)]
        public void Draw_labels_are_recognized(string result,bool expected) =>
            Assert.AreEqual(expected,Runtime.Static("MatchReport","IsDrawOutcome",new object[]{result}));
        [Test]
        public void Clear_removes_previous_match_data()
        {
            Runtime.Static("MatchReport","Clear");
            Assert.AreEqual(false,Runtime.Type("MatchReport").GetProperty("HasData").GetValue(null));
            Assert.AreEqual("",Runtime.Type("MatchReport").GetProperty("Result").GetValue(null));
        }
    }

    public sealed class FormationTests
    {
        [TestCase(49,true)] [TestCase(50,true)] [TestCase(51,false)]
        public void Readiness_respects_configured_SP_budget(int points,bool expected)
        {
            var formation=Runtime.New("HeroChess.Formations.FormationData");
            var count=(int)Runtime.Type("HeroChess.Formations.FormationData").GetProperty("SlotCount").GetValue(null);
            Runtime.Set(formation,"heroIds",Enumerable.Range(0,count).Select(i=>"hero"+i).ToArray());
            Runtime.Set(formation,"setupBudget",50);Runtime.Set(formation,"teamPower",points);
            Assert.AreEqual(expected,Runtime.Get(formation,"IsReadyForMatch"));
            Assert.AreEqual(!expected,Runtime.Get(formation,"IsOverBudget"));
        }
        [Test]
        public void Server_rejection_or_missing_slot_prevents_readiness()
        {
            var formation=Runtime.New("HeroChess.Formations.FormationData");
            var count=(int)Runtime.Type("HeroChess.Formations.FormationData").GetProperty("SlotCount").GetValue(null);
            Runtime.Set(formation,"heroIds",Enumerable.Repeat("hero",count).ToArray());
            Runtime.Set(formation,"serverValidationKnown",true);Runtime.Set(formation,"serverValid",false);
            Assert.AreEqual(false,Runtime.Get(formation,"IsReadyForMatch"));
            Runtime.Set(formation,"serverValid",true);Assert.AreEqual(true,Runtime.Get(formation,"IsReadyForMatch"));
            Runtime.Set(formation,"heroIds",new string[count]);Assert.AreEqual(false,Runtime.Get(formation,"IsReadyForMatch"));
        }
        [TestCase(-1)] [TestCase(100)]
        public void RoleName_rejects_out_of_range_slot(int index)
        {
            var error=Assert.Throws<TargetInvocationException>(()=>Runtime.Static("HeroChess.Formations.FormationData","RoleName",index));
            Assert.IsInstanceOf<ArgumentOutOfRangeException>(error.InnerException);
        }
    }

    public sealed class PieceMovementTests
    {
        static object Board()
        {
            var board=Runtime.New("XiangqiRules");Runtime.Call(board,"Clear");
            Place(board,4,0,"King",true);Place(board,4,9,"King",false);Place(board,4,5,"Pawn",true);return board;
        }
        static void Place(object board,int x,int y,string kind,bool red) =>
            Runtime.Call(board,"Place",x,y,Enum.Parse(Runtime.Type("XiangqiKind"),kind),red);
        [TestCase("Rook",0,0,0,5,true)] [TestCase("Rook",0,0,1,1,false)]
        [TestCase("Horse",1,0,2,2,true)] [TestCase("Horse",1,0,1,2,false)]
        [TestCase("Elephant",2,0,0,2,true)] [TestCase("Elephant",2,4,0,6,false)]
        [TestCase("Advisor",3,0,4,1,true)] [TestCase("Advisor",3,0,2,1,false)]
        [TestCase("Pawn",0,3,0,4,true)] [TestCase("Pawn",0,3,1,3,false)]
        [TestCase("Pawn",0,5,1,5,true)] [TestCase("Pawn",0,5,0,4,false)]
        public void Basic_piece_movement_matches_Xiangqi(string kind,int x,int y,int toX,int toY,bool expected)
        {
            var board=Board();Place(board,x,y,kind,true);
            Assert.AreEqual(expected,Runtime.Call(board,"IsLegal",x,y,toX,toY,true));
        }
        [Test]
        public void Horse_leg_and_rook_path_blockers_prevent_moves()
        {
            var board=Board();Place(board,1,0,"Horse",true);Place(board,1,1,"Pawn",true);
            Assert.AreEqual(false,Runtime.Call(board,"IsLegal",1,0,2,2,true));
            Place(board,0,0,"Rook",true);Place(board,0,2,"Pawn",true);
            Assert.AreEqual(false,Runtime.Call(board,"IsLegal",0,0,0,3,true));
        }
    }
}
