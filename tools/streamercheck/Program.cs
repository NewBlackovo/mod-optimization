// Offline. No graphics, networking or game entry point.
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;

static class Program
{
    static T Blank<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    // Only stub the GUI setter, which would otherwise require loaded fonts.
    static bool SetText(GUITextBlock __instance,RichString __0)
    {
        AccessTools.Field(typeof(GUITextBlock),"text").SetValue(__instance,__0);
        return false;
    }
    static void Main(string[] args)
    {
        AssemblyLoadContext.Default.Resolving += (ctx,n) => {
            foreach(var root in args.Skip(1))
            {
                var p=System.IO.Path.Combine(root,n.Name+".dll");
                if(File.Exists(p)) return ctx.LoadFromAssemblyPath(p);
            }
            return null;
        };
        Run(AssemblyLoadContext.Default.LoadFromAssemblyPath(args[0]));
    }
    static void Run(Assembly mod)
    {
        var t=mod.GetType("ReboundGuard.StreamerMode",true);
        object Call(string name,params object[] args)=>AccessTools.Method(t,name).Invoke(null,args);
        void Check(bool value,string reason) { if(!value) throw new Exception(reason); }
        var h=new Harmony("ra.test.streamer");
        try
        {
            Call("Install",h);
            Console.WriteLine("display hooks="+h.GetPatchedMethods().Count());
            Check(h.GetPatchedMethods().Count()==13,"install");
            var lines=(string[])AccessTools.Field(t,"lines").GetValue(null);
            Console.WriteLine("NPC lines="+lines.Length);
            Check(lines.Length>10,"vanilla Chinese XML missing");
            var gc=GameMain.Client=Blank<GameClient>();
            var roster=new List<Client>();
            AccessTools.Field(typeof(GameClient),"otherClients").SetValue(gc,roster);
            var actors=new List<Character>();
            var unique=new HashSet<string>();
            for(int i=0;i<32;i++)
            {
                var actor=Blank<Character>();
                var client=Blank<Client>();
                roster.Add(client);
                actors.Add(actor);
                AccessTools.Field(typeof(Client),"Name").SetValue(client,"test"+i);
                AccessTools.Field(typeof(Client),"character").SetValue(client,actor);
                string alias=(string)Call("Alias",client);
                Check(unique.Add(alias) && alias.Any(c=>c>='一' && c<='龥'),"duplicate or untranslated name");
                Check((string)Call("Head",client.Name,actor)==client.Name,"off");
            }
            h.Patch(AccessTools.PropertySetter(typeof(GUITextBlock),"Text"),
                prefix:new HarmonyMethod(typeof(Program),nameof(SetText)));
            var old=ChatMessage.Create("test0","visible-body",ChatMessageType.Default,actors[0],roster[0]);
            GUITextBlock Label(string value)
            {
                var block=Blank<GUITextBlock>();
                block.Text=value;
                return block;
            }
            var body=Label("visible-body");
            var name=Label("test0");
            var lobby=Label("test0: visible-body");
            Call("Chat",body,old,2);
            Call("Chat",lobby,old,0);
            Call("Player",name,roster[0]);
            Check(body.Text.SanitizedValue=="visible-body","before toggle");
            Call("Set",true);
            Call("Chat",body,old,2);
            Call("Player",name,roster[0]);
            var reused=Label("first");
            Call("Chat",reused,old,2);
            reused.Text="second";
            Call("Chat",reused,old,2);
            Check(lines.Contains(body.Text.SanitizedValue) && name.Text.SanitizedValue==(string)Call("Alias",roster[0])
                && lobby.Text.SanitizedValue==name.Text.SanitizedValue+"："+body.Text.SanitizedValue,"history");
            var popup=Label("visible-body");
            Call("Chat",popup,old,4);
            Check(popup.Text.SanitizedValue==body.Text.SanitizedValue,"popup");
            for(int i=0;i<32;i++)
            {
                var client=roster[i];
                string alias=(string)Call("Alias",client);
                Check((string)Call("Head",client.Name,actors[i])==alias,"head");
                foreach(var type in new[]{ChatMessageType.Radio,ChatMessageType.Private,ChatMessageType.Dead,
                    ChatMessageType.Default,ChatMessageType.Team,ChatMessageType.Server,ChatMessageType.Order})
                {
                    var m=ChatMessage.Create(client.Name,"test-body",type,actors[i],client);
                    var mask=Call("Mask",m);
                    if(type==ChatMessageType.Server || type==ChatMessageType.Order) Check(mask==null,"control");
                    else
                    {
                        Check(mask!=null && ReferenceEquals(mask,Call("Mask",m)),"inconsistent message");
                        Check(lines.Contains((string)AccessTools.Field(mask.GetType(),"Text").GetValue(mask)),"line");
                        Check(((string)AccessTools.Field(mask.GetType(),"Name").GetValue(mask)).EndsWith(alias),"sender");
                    }
                    Check(client.Name=="test"+i && m.Text=="test-body" && ReferenceEquals(m.SenderClient,client),"mutation");
                }
            }
            Call("Set",false);
            Check(reused.Text.SanitizedValue=="second","recycled label restore");
            Check(body.Text.SanitizedValue=="visible-body" && name.Text.SanitizedValue=="test0" &&
                lobby.Text.SanitizedValue=="test0: visible-body" && popup.Text.SanitizedValue=="visible-body","history restore");
            Console.WriteLine("stubbed text setter: lobby, roster, chat and popup toggle and restore OK");
            Check((string)Call("Head","original",actors[0])=="original","restore");
            Console.WriteLine("32 player aliases, 160 messages, 64 controls, original identities and text OK");
        }
        finally { h.UnpatchSelf(); Call("Reset"); }
        Check(!h.GetPatchedMethods().Any(),"unload");
        Console.WriteLine("unload OK");
    }
}
