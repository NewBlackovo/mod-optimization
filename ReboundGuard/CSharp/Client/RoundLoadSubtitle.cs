using System;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace ReboundGuard
{
    // The vanilla server chat line still works without the client mod.
    // Use the same HUD queue as GameSession.StartRound. No dialog or sound.
    internal static class RoundLoadSubtitle
    {
        internal static void Install(Harmony h)
        {
            if (!Settings.RoundLoadBroadcast) return;
            h.Patch(AccessTools.Method(typeof(GameClient),"AddChatMessage",new[]{typeof(ChatMessage)}),
                postfix:new HarmonyMethod(typeof(RoundLoadSubtitle),nameof(After)));
        }

        private static void After(ChatMessage __0,bool __runOriginal)
        {
            if (!__runOriginal || !Settings.RoundLoadBroadcast || __0==null ||
                __0.Type!=ChatMessageType.Server || __0.Sender!=null || __0.SenderClient!=null ||
                !string.IsNullOrEmpty(__0.SenderName) || !Matches(__0.Text)) return;
            try { GUI.AddMessage(__0.Text,new Color(175,232,228),5f,false); }
            catch (Exception ex) { Plugin.Log("round load subtitle unavailable: "+ex.GetType().Name); }
        }

        internal static bool Matches(string text)
        {
            const string prefix="CPU 单核 ", separator="%  内存 ";
            if(text==null || text.Length>prefix.Length+separator.Length+7 ||
               !text.StartsWith(prefix,StringComparison.Ordinal) || text[text.Length-1]!='%') return false;
            int split=text.IndexOf(separator,prefix.Length,StringComparison.Ordinal);
            if (split<0) return false;
            int tail=split+separator.Length;
            return Number(text.AsSpan(prefix.Length,split-prefix.Length)) &&
                Number(text.AsSpan(tail,text.Length-1-tail));
        }

        private static bool Number(ReadOnlySpan<char> value)
        {
            if (value.Length<1 || value.Length>3 || (value.Length>1 && value[0]=='0')) return false;
            int total=0;
            foreach (char c in value)
            {
                if (c<'0' || c>'9') return false;
                total=total*10+c-'0';
            }
            return total<=100;
        }
    }
}
