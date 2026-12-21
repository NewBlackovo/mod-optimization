// Compile against LuaCs publicized metadata. Load the installed client DLL at run time.
// dotnet build -c Release -p:GameDir=<game> -p:PubDir=<publicized platform>
// dotnet bin/Release/net8.0/rosterclientcheck.dll <game> [capture-dir]
// Optional lab captures are one recipient's 001.bin, 002.bin, ... in delivery order.
// Each file starts at UPDATE_LOBBY (02), includes the segment table and contains just
// ClientList. Strip the transport wrapper and decompress first. Use msg.LengthBytes.
// No game loop, UI, rendering, Steam or network. Never log names, accounts or payloads.
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;
using Path = System.IO.Path;

[assembly: IgnoresAccessChecksTo("Barotrauma")]
[assembly: IgnoresAccessChecksTo("BarotraumaCore")]

static class Program
{
    static string stage = "startup";
    static int Main(string[] args)
    {
        if (args.Length is < 1 or > 2)
        {
            Console.Error.WriteLine("Usage: rosterclientcheck <game-dir> [capture-dir]");
            return 2;
        }
        AssemblyLoadContext.Default.Resolving += (ctx, name) =>
        {
            string path = Path.GetFullPath(Path.Combine(args[0], name.Name + ".dll"));
            if (!File.Exists(path) && Environment.GetEnvironmentVariable("RA_ROUND_LUACS") is string lua)
                path = Path.GetFullPath(Path.Combine(lua, name.Name + ".dll"));
            return File.Exists(path) ? ctx.LoadFromAssemblyPath(path) : null;
        };
        try
        {
            Run(args.Length == 2 ? args[1] : null);
            Console.WriteLine("PASS");
            return 0;
        }
        catch (Exception ex)
        {
            var cause = ex.GetBaseException();
            Console.Error.WriteLine($"FAIL {stage} {cause.GetType().Name} {cause.TargetSite?.Name}");
            return 1;
        }
    }

    static void Require(bool condition, string check)
    {
        if (condition) return;
        stage += "/" + check;
        throw new InvalidDataException();
    }

    // Only stub screen controls. Header dispatch, segment decoding, client creation,
    // removal and LastClientListUpdateID all run in the unmodified game methods.
    static bool SkipUI() => false;
    static T Empty<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    static GameClient MakeClient(ushort initialId)
    {
        GameMain.NetLobbyScreen = Empty<NetLobbyScreen>();
        var client = GameMain.Client = Empty<GameClient>();
        AccessTools.Field(typeof(GameClient), "NetStats").SetValue(client, new NetStats());
        AccessTools.Field(typeof(GameClient), "otherClients").SetValue(client, new List<Client>());
        AccessTools.Field(typeof(GameClient), "previouslyConnectedClients").SetValue(client, new List<Client>());
        var voip = Empty<VoipClient>();
        AccessTools.Field(typeof(VoipClient), "queues").SetValue(voip, new List<VoipQueue>());
        AccessTools.Field(typeof(GameClient), "<VoipClient>k__BackingField").SetValue(client, voip);
        client.LastClientListUpdateID = initialId;
        return client;
    }

    static byte[] MakePacket(ushort id, byte count, byte? declared = null)
    {
        IWriteMessage msg = new WriteOnlyMessage();
        msg.WriteByte((byte)ServerPacketHeader.UPDATE_LOBBY);
        using (var table = SegmentTableWriter<ServerNetSegment>.StartWriting(msg))
        {
            table.StartNewSegment(ServerNetSegment.ClientList);
            msg.WriteUInt16(id);
            msg.WriteByte((byte)(count / 2));
            msg.WriteByte((byte)(count - count / 2));
            msg.WriteByte(declared ?? count);
            for (int i = 1; i <= count; ++i)
            {
                msg.WriteNetSerializableStruct(new TempClient
                {
                    SessionId = (byte)i, Name = $"Lab{i:D2}" + new string('x', 27),
                    AccountInfo = AccountInfo.None, InGame = true
                });
                msg.WritePadBits();
            }
        }
        return msg.Buffer.AsSpan(0, msg.LengthBytes).ToArray();
    }

    record Snapshot(ushort Id, int Team1, int Team2, Dictionary<byte, string> Members);
    static IReadMessage Message(byte[] bytes) => new ReadOnlyMessage(bytes, false, 0, bytes.Length, null);

    // Do not feed unrelated packet types or segments to the headless client.
    static Snapshot Inspect(byte[] bytes)
    {
        var msg = Message(bytes);
        Require((ServerPacketHeader)msg.ReadByte() == ServerPacketHeader.UPDATE_LOBBY, "header");
        Snapshot result = null;
        SegmentTableReader<ServerNetSegment>.Read(msg, (kind, segment) =>
        {
            Require(result == null && kind == ServerNetSegment.ClientList, "single-list");
            result = new Snapshot(segment.ReadUInt16(), segment.ReadByte(), segment.ReadByte(), new());
            int count = segment.ReadByte();
            for (int i = 0; i < count; i++)
            {
                var member = INetSerializableStruct.Read<TempClient>(segment);
                segment.ReadPadBits();
                Require(!string.IsNullOrEmpty(member.Name) && result.Members.TryAdd(member.SessionId, member.Name), "member");
            }
            Require(segment.BitPosition == segment.LengthBits, "segment-length");
            return SegmentTableReader<ServerNetSegment>.BreakSegmentReading.No;
        });
        Require(result != null, "missing-list");
        return result;
    }

    static void Verify(GameClient client, byte[] packet, Snapshot incoming, Snapshot expected)
    {
        // Choose an absent local slot so no local preference controls are needed.
        byte absent = (byte)Enumerable.Range(0, 256).First(i => !incoming.Members.ContainsKey((byte)i));
        AccessTools.Field(typeof(GameClient), "<SessionId>k__BackingField").SetValue(client, absent);
        client.ReadDataMessage(Message(packet));
        var players = client.ConnectedClients;
        var lobby = GameMain.NetLobbyScreen;
        Require(client.LastClientListUpdateID == expected.Id, "ack");
        Require(players.Count == expected.Members.Count && players.Select(p => p.SessionId).Distinct().Count() == players.Count
                && players.All(p => expected.Members.TryGetValue(p.SessionId, out var name) && p.Name == name), "membership");
        // Game 1.15.40 writes both team totals before comparing IDs, even for a stale snapshot.
        Require(lobby.Team1Count == incoming.Team1 && lobby.Team2Count == incoming.Team2, "team-counts");
        Console.WriteLine($"{stage} id={incoming.Id} bytes={packet.Length} incoming={incoming.Members.Count} " +
                          $"ack={client.LastClientListUpdateID} players={players.Count} teams={lobby.Team1Count}+{lobby.Team2Count}");
    }

    static int chatLines, subtitles;
    static string rendered;
    static bool CaptureChat(ChatMessage __0)
    {
        ++chatLines;
        return false;
    }
    static bool CaptureHud(string __0, float? __2, bool __3)
    {
        ++subtitles;
        rendered = __2 == 5f && !__3 ? __0 : null;
        return false;
    }

    static void CheckNotice(Harmony harmony, HarmonyMethod stub, GameClient client, string path)
    {
        stage = "notice";
        var mod = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(path));
        var hud = mod.GetType("ReboundGuard.RoundLoadSubtitle", true);
        var enabled = AccessTools.Field(mod.GetType("ReboundGuard.Settings", true), "RoundLoadBroadcast");
        Require((bool)enabled.GetValue(null), "default");
        AccessTools.Field(typeof(GameClient), "chatBox").SetValue(client, Empty<ChatBox>());
        harmony.Patch(AccessTools.Method(typeof(NetLobbyScreen), "NewChatMessage", new[]{typeof(ChatMessage)}), prefix:stub);
        harmony.Patch(AccessTools.Method(typeof(ChatBox), "AddMessage", new[]{typeof(ChatMessage)}),
            prefix:new HarmonyMethod(typeof(Program), nameof(CaptureChat)));
        harmony.Patch(AccessTools.Method(typeof(GUI), "AddMessage",
            new[]{typeof(string), AccessTools.Property(typeof(ChatMessage), "Color").PropertyType, typeof(float?), typeof(bool), typeof(GUIFont)}),
            prefix:new HarmonyMethod(typeof(Program), nameof(CaptureHud)));
        AccessTools.Method(hud, "Install").Invoke(null, new object[]{harmony});

        void Receive(ushort id, string text, ChatMessageType type = ChatMessageType.Server, string sender = "")
        {
            IWriteMessage b = new WriteOnlyMessage();
            b.WriteUInt16(id);
            b.WriteRangedInteger((int)type, 0, Enum.GetValues<ChatMessageType>().Length - 1);
            b.WriteByte(0);
            b.WriteString(text);
            b.WriteString(sender);
            b.WriteBoolean(false);
            b.WriteBoolean(false);
            b.WriteBoolean(false);
            b.WritePadBits();
            ChatMessage.ClientRead(Message(b.Buffer.AsSpan(0,b.LengthBytes).ToArray()));
        }

        const string sample = "CPU 单核 17%  内存 4%";
        Receive(1, sample);
        Require(chatLines == 1 && subtitles == 1 && rendered == sample, "silent-scroll");
        Receive(1, sample);
        Require(chatLines == 1 && subtitles == 1, "duplicate");
        Receive(2, sample, ChatMessageType.Default, "Test");
        Receive(3, sample, ChatMessageType.Server, "Test");
        Receive(4, "CPU 单核 101%  内存 4%");
        Receive(5, "CPU 单核 1%  内存 %");
        Receive(6, "Server message");
        Require(chatLines == 6 && subtitles == 1, "only-server-notice");
        Receive(7, "CPU 单核 0%  内存 100%");
        Require(chatLines == 7 && subtitles == 2 && rendered == "CPU 单核 0%  内存 100%", "boundaries");
        enabled.SetValue(null, false);
        Receive(8, sample);
        Require(chatLines == 8 && subtitles == 2, "disabled");
        enabled.SetValue(null, true);
        Console.WriteLine("notice ClientRead -> chat + silent HUD 5s, duplicate, sender, bounds, disabled passed");
    }

    static void Run(string captures)
    {
        Console.WriteLine($"GameClient {typeof(GameClient).Assembly.GetName().Version} headless");
        var harmony = new Harmony("ra.rosterclientcheck.ui");
        var stub = new HarmonyMethod(typeof(Program), nameof(SkipUI));
        foreach (string name in new[] { "AddPlayer", "SetPlayerNameAndJobPreference", "RemovePlayer" })
            harmony.Patch(AccessTools.Method(typeof(NetLobbyScreen), name, new[] { typeof(Client) }), prefix: stub);
        harmony.Patch(AccessTools.PropertyGetter(typeof(NetLobbyScreen), "SelectedMode"), prefix: stub);

        var client = MakeClient(65533);
        if (Environment.GetEnvironmentVariable("RA_ROUND_CLIENT_DLL") is string modPath)
            CheckNotice(harmony, stub, client, modPath);
        Snapshot expected = null;
        void Test(string label, ushort id, byte count, bool accepted)
        {
            stage = label;
            var packet = MakePacket(id, count);
            var incoming = Inspect(packet);
            Require(incoming.Id == id && incoming.Members.Count == count, "fixture");
            if (count == 32) Require(packet.Length > 1170, "size");
            if (accepted) expected = incoming;
            Verify(client, packet, incoming, expected);
        }
        Test("baseline", 65534, 16, true);
        Test("large", 65535, 32, true);
        Test("same-id", 65535, 2, false);
        Test("wrap", 0, 32, true);
        Test("late", 65535, 4, false);
        // A syntactically valid partial list replaces the whole roster. Never split on members.
        Test("partial-replaces", 1, 8, true);
        Test("recovered", 2, 32, true);

        stage = "incomplete";
        var before = client.ConnectedClients.ToArray();
        bool rejected = false;
        try { client.ReadDataMessage(Message(MakePacket(3, 16, declared: 32))); }
        catch (Exception ex) when (ex.GetBaseException() is MalformedDataException) { rejected = true; }
        Require(rejected && client.LastClientListUpdateID == 2 && client.ConnectedClients.SequenceEqual(before), "incomplete-ack");
        Console.WriteLine("incomplete declared=32 present=16 rejected ack=2 players=32");
        if (captures == null) return;

        stage = "captures";
        int n = 0;
        expected = null;
        foreach (var file in Directory.EnumerateFiles(captures, "*.bin").Order(StringComparer.Ordinal))
        {
            stage = $"capture-{++n:D3}";
            var packet = File.ReadAllBytes(file);
            var incoming = Inspect(packet);
            if (expected == null) client = MakeClient(unchecked((ushort)(incoming.Id - 1)));
            if (expected == null || NetIdUtils.IdMoreRecent(incoming.Id, expected.Id)) expected = incoming;
            Verify(client, packet, incoming, expected);
        }
        Require(n > 0, "empty");
    }
}

namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    internal sealed class IgnoresAccessChecksToAttribute(string name) : Attribute { public string AssemblyName { get; } = name; }
}
