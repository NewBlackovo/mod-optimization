using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace ReboundGuard
{
    // Presentation only. No changes to chat packets, client identity, character
    // information, moderation targets, commands or the simulation RNG.
    internal static class StreamerMode
    {
        private static bool ready, enabled;
        private static GUIButton button;
        private static readonly Random random = new Random();
        // Chinese transliterations of entries from Human/names.xml (1.15.41).
        private static readonly string[] first = "亚历克斯 卡门 杰姬 杰斯 艾丽丝 阿丽塔 阿拉 阿尔塔 阿米 阿米拉 安妮特 阿拉雅 艾什莉 阿斯特丽德 艾薇儿 贝尔 亚伯 亚当 阿丹 艾哈迈德 艾伦 阿尔多 阿隆索 奥尔顿 阿尔瓦罗 阿尔文 安德烈斯 安东 安东尼 阿尔卡季".Split(' ');
        private static readonly string[] last = "阿吉拉尔 阿克 安格尔斯 阿什利 埃弗里 贝利 班克斯 巴斯内特 贝尔特兰 伯格曼 柏林 伯纳 布莱克韦尔 鲍曼 博纳姆 布拉德利 布雷迪 巴克利 伯克 卡拉汉 凯里 卡罗尔 凯斯 张".Split(' ');
        private static string[] lines;
        private static readonly ConditionalWeakTable<Client,string> names = new ConditionalWeakTable<Client,string>();
        private static readonly ConditionalWeakTable<Character,string> characters = new ConditionalWeakTable<Character,string>();
        private static readonly ConditionalWeakTable<ChatMessage,Replacement> messages = new ConditionalWeakTable<ChatMessage,Replacement>();
        private static readonly ConditionalWeakTable<GUITextBlock,Label> labels = new ConditionalWeakTable<GUITextBlock,Label>();
        private static readonly ConditionalWeakTable<SpeechBubble,Replacement> bubbles = new ConditionalWeakTable<SpeechBubble,Replacement>();

        private sealed class Label { internal RichString Original, Mask; }
        private sealed class Replacement
        {
            internal string Name, Text;
            internal SpeechBubble Picture;
        }

        private static string[] LoadLines()
        {
            const string file="Content/NPCConversations/SimplifiedChinese/NpcConversations_SimplifiedChinese.xml";
            try
            {
                var xml=XDocument.Load(file);
                var options=xml.Descendants("Conversation").Select(e=>(string)e.Attribute("line"))
                    .Where(s=>s!=null && s.Length>=3 && s.Length<=22 &&
                        s.Any(c=>c>='一' && c<='龥') && s.All(c=>!char.IsControl(c) && !"[]{}<>%~‖".Contains(c)))
                    .Distinct().ToArray();
                if(options.Length>0) return options;
            }
            catch(Exception e) { Plugin.Log("streamer dialogue: "+e.GetType().Name); }
            return new[]{"收到，长官！","我们出发吧！","好啊好啊"};
        }

        private static string Pick()
        {
            // A shuffled deck prevents collisions among the active crew.
            if(deck.Count==0)
                for(int i=0;i<first.Length*last.Length;i++) deck.Add(i);
            int n=random.Next(deck.Count), value=deck[n];
            deck[n]=deck[deck.Count-1];
            deck.RemoveAt(deck.Count-1);
            return first[value%first.Length]+"·"+last[value/first.Length];
        }
        private static readonly List<int> deck = new List<int>();
        private static string Alias(Client c)
        {
            if(names.TryGetValue(c,out string name)) return name;
            var actor=c.Character;
            if(actor==null || !characters.TryGetValue(actor,out name)) name=Pick();
            names.Add(c,name);
            return name;
        }
        private static Client Owner(Character actor)
        {
            var clients=GameMain.Client?.ConnectedClients;
            if(actor!=null && clients!=null)
                for(int i=0;i<clients.Count;i++)
                    if(ReferenceEquals(clients[i].Character,actor)) return clients[i];
            return null;
        }
        private static string CharacterName(Character actor)
        {
            var owner=Owner(actor);
            if(owner!=null)
            {
                var name=Alias(owner);
                if(!characters.TryGetValue(actor,out _)) characters.Add(actor,name);
                return name;
            }
            if(actor==null) return null;
            if(characters.TryGetValue(actor,out var value)) return value;
            if(!actor.IsPlayer) return null;
            characters.Add(actor,value=Pick());
            return value;
        }
        private static string Head(string original,Character actor) =>
            enabled ? CharacterName(actor) ?? original : original;

        private static string Hover(Character actor) => Head(actor.DisplayName,actor);
        private static string HoverInfo(CharacterInfo info) => Head(info.DisplayName,info.Character);
        private static GUITextBlock Crew(GUITextBlock block,Character actor)
        {
            string who=ready ? CharacterName(actor) : null;
            return who==null ? block : Track(block,who);
        }

        private static Replacement Mask(ChatMessage message)
        {
            if(!ready || message==null) return null;
            if(messages.TryGetValue(message,out var mask)) return mask;
            switch(message.Type)
            {
                case ChatMessageType.Default: case ChatMessageType.Radio:
                case ChatMessageType.Private: case ChatMessageType.Dead: case ChatMessageType.Team: break;
                default: return null;
            }
            var actor=message.SenderCharacter;
            var client=message.SenderClient ?? Owner(actor);
            string who=client!=null ? Alias(client) : CharacterName(actor);
            if(who==null && actor==null && message.Sender==null && !string.IsNullOrWhiteSpace(message.SenderName))
                who="船员";
            if(who==null) return null;
            mask=new Replacement { Name=(message.Type==ChatMessageType.Private ? "[PM] " : "")+who,
                Text=lines[random.Next(lines.Length)] };
            messages.Add(message,mask);
            return mask;
        }

        private static GUITextBlock Track(GUITextBlock block,string replacement)
        {
            // A reused control may still display our previous mask.
            if(!labels.TryGetValue(block,out var pair))
            {
                pair=new Label { Original=block.Text };
                labels.Add(block,pair);
            }
            else if(!enabled || !Equals(block.Text,pair.Mask)) pair.Original=block.Text;
            pair.Mask=replacement;
            if(enabled) block.Text=pair.Mask;
            return block;
        }
        private static GUITextBlock Player(GUITextBlock block,Client client) =>
            ready && client!=null ? Track(block,Alias(client)) : block;
        private static GUITextBlock Chat(GUITextBlock block,ChatMessage message,int part)
        {
            var mask=Mask(message);
            if(mask==null) return block;
            return Track(block,part==0 ? mask.Name+"："+mask.Text : part==3 ? mask.Name : mask.Text);
        }
        private static void Sender(GUIButton control,LocalizedString text,ChatMessage message)
        {
            control.Text=text;
            var mask=Mask(message);
            if(mask!=null) Track(control.TextBlock,mask.Name);
        }
        private static void Bubble(Character actor,Color color,string text,ChatMessage message)
        {
            var list=SpeechBubbleManager.SpeechBubbles;
            int count=list.Count;
            actor.ShowSpeechBubble(color,text);
            var mask=Mask(message);
            if(mask!=null && list.Count>count && ReferenceEquals(list[count].Entity,actor))
                bubbles.Add(list[count],mask);
        }
        private static SpeechBubble Picture(SpeechBubble original)
        {
            if(!enabled || !bubbles.TryGetValue(original,out var mask)) return original;
            return mask.Picture ??= new SpeechBubble(original.Entity,original.LifeTime,original.Color,mask.Text);
        }

        private static void Set(bool state)
        {
            enabled=state;
            foreach(var pair in labels)
                pair.Key.Text=state ? pair.Value.Mask : pair.Value.Original;
            if(button!=null) button.Text=state ? "主播模式  ·  已开启" : "主播模式  ·  已关闭";
        }
        private static void Menu()
        {
            var menu=GUI.PauseMenu;
            if(!ready || menu==null || GameMain.Client==null || button?.Parent==menu) return;
            var rect=new RectTransform(new Vector2(0.22f,0.058f),menu.RectTransform,Anchor.CenterRight);
            rect.AbsoluteOffset=new Point(24,0);
            button=new GUIButton(rect,enabled ? "主播模式  ·  已开启" : "主播模式  ·  已关闭")
            {
                ToolTip="仅本机替换玩家名和聊天内容。语音、输入框、系统提示与其他模组界面不受保护。",
                OnClicked=(b,data)=>{ Set(!enabled); return true; }
            };
        }
        internal static void Reset()
        {
            ready=false;
            if(enabled) Set(false);
            button?.Parent?.RemoveChild(button);
            button=null;
            labels.Clear(); messages.Clear(); bubbles.Clear(); names.Clear(); characters.Clear(); deck.Clear();
            lines=null;
        }
        internal static void Install(Harmony h)
        {
            if(GameVersions.Current!=new Version(1,15,41,0) && GameVersions.Current!=new Version(1,15,40,0)) return;
            void Hook(Type type,string name)
            {
                var target=AccessTools.DeclaredMethod(type,name, type==typeof(GameClient) ? new[]{typeof(ChatMessage)} :
                    name=="SelectPlayer" ? new[]{typeof(Client)} : null);
                h.Patch(target,transpiler:new HarmonyMethod(typeof(StreamerMode),nameof(Display)));
            }
            Hook(typeof(Character),"DrawFront");
            Hook(typeof(CharacterHUD),"DrawCharacterHoverTexts");
            Hook(typeof(CharacterHUD),"Draw");
            Hook(typeof(TabMenu),"CreateNameWithPermissionIcon");
            Hook(typeof(TabMenu),"CreateMultiPlayerCharacterElement");
            Hook(typeof(TabMenu),"CreateClientInfoFrame");
            Hook(typeof(NetLobbyScreen),"SelectPlayer");
            Hook(typeof(NetLobbyScreen),"AddPlayer");
            Hook(typeof(ChatBox),"AddMessage");
            Hook(typeof(NetLobbyScreen),"NewChatMessage");
            Hook(typeof(GameClient),"AddChatMessage");
            Hook(typeof(SpeechBubbleManager),"DrawSpeechBubbles");
            h.Patch(AccessTools.Method(typeof(GUI),"TogglePauseMenu",Type.EmptyTypes),
                postfix:new HarmonyMethod(typeof(StreamerMode),nameof(Menu)));
            lines=LoadLines();
            ready=true;
        }
        private static IEnumerable<CodeInstruction> Display(IEnumerable<CodeInstruction> instructions,MethodBase original)
        {
            var result=new List<CodeInstruction>();
            int blocks=0,hits=0;
            CodeInstruction Call(string name) => new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(StreamerMode),name));
            string method=original.Name;
            bool chat=method=="AddMessage", lobby=method=="NewChatMessage";
            bool detail=method=="SelectPlayer" || method=="CreateClientInfoFrame";
            bool crew=method=="CreateMultiPlayerCharacterElement";
            bool awaitingName=false;
            foreach(var op in instructions)
            {
                var member=op.operand as MemberInfo;
                var type=member?.DeclaringType;
                if(original.DeclaringType==typeof(CharacterHUD) && member?.Name=="get_DisplayName" &&
                    (type==typeof(Character) || type==typeof(CharacterInfo)))
                {
                    result.Add(Call(type==typeof(Character) ? nameof(Hover) : nameof(HoverInfo)).MoveLabelsFrom(op));
                    hits++;
                    continue;
                }
                if((detail && type==typeof(Client) || crew && type==typeof(CharacterInfo)) &&
                    op.opcode==OpCodes.Ldfld && member.Name=="Name") awaitingName=true;
                if(method=="DrawSpeechBubbles" && type==typeof(SpeechBubble) &&
                    (member.Name=="Text" || member.Name=="TextSize" || member.Name=="get_RichTextData"))
                {
                    result.Add(Call(nameof(Picture)));
                    hits++;
                }
                if((chat && type==typeof(GUIButton) && member.Name=="set_Text") ||
                    (method=="AddChatMessage" && type==typeof(Character) && member.Name=="ShowSpeechBubble"))
                {
                    result.Add(new CodeInstruction(OpCodes.Ldarg_1).MoveLabelsFrom(op));
                    result.Add(Call(chat ? nameof(Sender) : nameof(Bubble)));
                    hits++;
                    continue;
                }
                result.Add(op);
                if(method=="DrawFront" && type==typeof(CharacterInfo) &&
                    (member.Name=="get_DisplayName" || member.Name=="Name" && op.opcode==OpCodes.Ldfld))
                {
                    result.Add(new CodeInstruction(OpCodes.Ldarg_0));
                    result.Add(Call(nameof(Head)));
                    hits++;
                }
                if(awaitingName && op.opcode==OpCodes.Newobj && type==typeof(GUITextBlock))
                {
                    awaitingName=false;
                    var arg=original.GetParameters().Single(p=>p.ParameterType==(crew ? typeof(Character) : typeof(Client)));
                    result.Add(new CodeInstruction(OpCodes.Ldarg,(short)(arg.Position+(original.IsStatic ? 0 : 1))));
                    result.Add(Call(crew ? nameof(Crew) : nameof(Player)));
                    hits++;
                    continue;
                }
                if(op.opcode!=OpCodes.Newobj || type!=typeof(GUITextBlock) ||
                    !(chat || lobby || method=="AddPlayer" || method=="CreateNameWithPermissionIcon")) continue;
                blocks++;
                if(chat && blocks==1) continue; // timestamp
                result.Add(new CodeInstruction(OpCodes.Ldarg_1));
                if(chat || lobby) result.Add(new CodeInstruction(OpCodes.Ldc_I4,lobby ? 0 : blocks));
                result.Add(Call(chat || lobby ? nameof(Chat) : nameof(Player)));
                hits++;
            }
            int expected=method=="DrawFront" || original.DeclaringType==typeof(CharacterHUD) ? 2 : method=="DrawSpeechBubbles" ? 5 : chat ? 4 : 1;
            if(hits!=expected || (chat && blocks!=4))
                throw new InvalidOperationException("Unsupported streamer display path: "+method);
            return result;
        }
    }
}
