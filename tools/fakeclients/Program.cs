// Test-only load generator: N protocol-level Barotrauma clients connecting to a dedicated server over
// Lidgren, so the server does the per-client work it does for real players (handshake, lobby,
// round start, per-client position/event/chat writing, input reading) with no game client.
// What a client does here, per tick (server TickRate, 20/s):
//   lobby:  UPDATE_LOBBY with the ids it has seen (lobby update, chat, client list)
//   round:  REQUEST_STARTGAMEFINALIZE after STARTGAME, then UPDATE_INGAME with the same ack ids a
//           real client sends (last entity event id it received, chat id, client list id) and
//           character input (walks left/right, switching every few seconds) like a real player.
// It never parses entity data: entity events are acked with the same consecutive-id rule as the real
// client (ClientEntityEventManager), skipping each event's payload by its length prefix.
//
// Usage: fakeclients HOST PORT COUNT SECONDS [NAME_PREFIX=Bot] [WALK=1]
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Reflection;
using System.Runtime.Loader;
using Barotrauma;
using Barotrauma.Networking;
using Lidgren.Network;

static class Program
{
    static string gameDir = Environment.GetEnvironmentVariable("BARO_DIR") ?? "/opt/barotrauma-server";

    static int Main(string[] args)
    {
        AssemblyLoadContext.Default.Resolving += (ctx, name) =>
        {
            string path = Path.Combine(gameDir, name.Name + ".dll");
            return File.Exists(path) ? ctx.LoadFromAssemblyPath(path) : null;
        };
        return Run(args);
    }

    static int Run(string[] args)
    {
        string host = args[0]; int port = int.Parse(args[1]); int count = int.Parse(args[2]); double seconds = double.Parse(args[3]);
        string prefix = args.Length > 4 ? args[4] : "Bot"; bool walk = args.Length <= 5 || args[5] != "0";
        string version = typeof(GameServer).Assembly.GetName().Version!.ToString();
        var bots = new List<FakeClient>();
        var start = DateTime.UtcNow; var lastReport = start;
        int reportEvery = Environment.GetEnvironmentVariable("RA_ROUNDS") == null ? 10 : 1;
        for (int i = 0; i < count; i++) bots.Add(new FakeClient($"{prefix}{i + 1:00}", host, port, version, walk, i));
        int started = 0;
        while ((DateTime.UtcNow - start).TotalSeconds < seconds)
        {
            // stagger connections (200 ms apart) like players joining
            while (started < bots.Count && (DateTime.UtcNow - start).TotalMilliseconds > started * 200) bots[started++].Start();
            foreach (var b in bots) b.Update();
            if ((DateTime.UtcNow - lastReport).TotalSeconds >= reportEvery)
            {
                lastReport = DateTime.UtcNow;
                Console.WriteLine($"[fake] t={(lastReport - start).TotalSeconds:F0}s " +
                    $"connected={bots.Count(b => b.Connected)} lobby={bots.Count(b => b.State == "lobby")} ingame={bots.Count(b => b.State == "ingame")} " +
                    $"recv_kb={bots.Sum(b => b.BytesIn) / 1024} sent_kb={bots.Sum(b => b.BytesOut) / 1024} " +
                    $"msgs_in={bots.Sum(b => b.MessagesIn)} events={bots.Sum(b => b.EventsAccepted)} live={bots.Count(b => b.Live)} history={bots.Sum(b => b.HistoryAccepted)} roster={bots.Sum(b=>b.CompleteLists)} separate={bots.Sum(b=>b.ReliableLists)} minRoster={bots.Min(b=>b.LargestRoster)} badRoster={bots.Sum(b=>b.RosterErrors)} disconnects={bots.Sum(b => b.Disconnects)} last_error={bots.Select(b => b.LastError).LastOrDefault(e => e != null) ?? "none"}");
            }
            Thread.Sleep(5);
        }
        foreach (var b in bots) b.Stop();
        Thread.Sleep(150); // let Lidgren flush its local disconnect notification
        Console.WriteLine("[fake] done");
        return 0;
    }
}

sealed class FakeClient
{
    readonly string name, host, version; readonly int port; readonly bool walk; readonly int index;
    NetClient net; NetConnection conn;
    bool initDone;
    public string State = "idle"; public bool Connected => conn?.Status == NetConnectionStatus.Connected;
    public long BytesIn, BytesOut, MessagesIn, EventsAccepted; public int Disconnects; public string LastError;
    ushort lobbyId, chatId, clientListId, eventId, inputId;
    // FAKE_ACK_LAG_MS: report the entity event id the client had this many ms ago, like a player whose
    // acks are late (packet loss / high ping); the server then re-sends unacknowledged events.
    static readonly int AckLagMs = int.TryParse(Environment.GetEnvironmentVariable("FAKE_ACK_LAG_MS"), out int lag) ? lag : 0;
    readonly Queue<(DateTime time, ushort id)> ackHistory = new Queue<(DateTime, ushort)>();
    // FAKE_STUCK_CLIENTS=N: the first N clients never acknowledge entity events (a client stuck on an
    // event it cannot read / desynced); the server keeps re-sending every unacknowledged event to it.
    static readonly int StuckClients = int.TryParse(Environment.GetEnvironmentVariable("FAKE_STUCK_CLIENTS"), out int stuck) ? stuck : 0;
    // One initial pause for a private catch-up experiment. Only delay
    // reporting progress already received. Do not invent or advance an ID.
    static readonly int InitialPauseMs = int.TryParse(Environment.GetEnvironmentVariable("FAKE_HISTORY_PAUSE_MS"), out int pause) ? pause : 0;
    long firstHistoryAt;
    // Test-only: discard exactly the Nth initial segment on the receiver.
    static readonly int DropSegment = int.TryParse(Environment.GetEnvironmentVariable("FAKE_HISTORY_DROP"), out int drop) ? drop : 0;
    static readonly bool TraceHistory = Environment.GetEnvironmentVariable("FAKE_TRACE_HISTORY") == "1";
    int initialSegments, expectedHistory, historyMilestone;
    ushort AckedEventId()
    {
        if (index < StuckClients) return 0;
        if (InitialPauseMs > 0 && firstHistoryAt != 0 && Environment.TickCount64 - firstHistoryAt < InitialPauseMs)
            return lastAcked;
        if (AckLagMs <= 0) return eventId;
        var now = DateTime.UtcNow;
        ackHistory.Enqueue((now, eventId));
        ushort acked = 0; bool any = false;
        while (ackHistory.Count > 0 && (now - ackHistory.Peek().time).TotalMilliseconds >= AckLagMs) { acked = ackHistory.Dequeue().id; any = true; }
        if (any) lastAcked = acked;
        return lastAcked;
    }
    ushort lastAcked;
    // Only for a separate process joining an ongoing sandbox on 1.15.40/41.
    static readonly bool JoinOngoing = Environment.GetEnvironmentVariable("FAKE_JOIN_ONGOING") == "1";
    DateTime requestAt = DateTime.MaxValue;
    bool gameStarted, finalized; DateTime nextSend = DateTime.MinValue, finalizeAt = DateTime.MaxValue;
    DateTime walkFlip = DateTime.UtcNow; bool walkRight;

    public FakeClient(string name, string host, int port, string version, bool walk, int index)
    { this.name = name; this.host = host; this.port = port; this.version = version; this.walk = walk; this.index = index; walkRight = index % 2 == 0; }

    public void Start()
    {
        var config = new NetPeerConfiguration("barotrauma");
        config.DisableMessageType(NetIncomingMessageType.DebugMessage | NetIncomingMessageType.WarningMessage | NetIncomingMessageType.Receipt | NetIncomingMessageType.ErrorMessage | NetIncomingMessageType.Error);
        net = new NetClient(config); net.Start();
        conn = net.Connect(host, port);
        State = "connecting";
    }

    public void Stop() { try { net?.Shutdown("bye"); } catch { } }

    void SendRaw(IWriteMessage msg)
    {
        var outgoing = msg.ToLidgren(net);
        BytesOut += outgoing.LengthBytes;
        net.SendMessage(outgoing, NetDeliveryMethod.ReliableOrdered);
    }

    void SendPeer(PeerPacketHeaders headers, INetSerializableStruct body)
    {
        IWriteMessage msg = new WriteOnlyMessage();
        msg.WriteNetSerializableStruct(headers);
        body?.Write(msg);
        SendRaw(msg);
    }

    // Same framing as LidgrenClientPeer.Send (always sent reliably by the client peer).
    void Send(IWriteMessage payload, DeliveryMethod delivery)
    {
        byte[] buf = payload.PrepareForSending(true, out bool compressed, out _);
        SendPeer(new PeerPacketHeaders { DeliveryMethod = delivery, PacketHeader = compressed ? PacketHeader.IsCompressed : PacketHeader.None, Initialization = null },
            new PeerPacketMessage { Buffer = buf });
    }

    public void Update()
    {
        if (net == null) return;
        NetIncomingMessage inc;
        while ((inc = net.ReadMessage()) != null)
        {
            try
            {
                if (inc.MessageType == NetIncomingMessageType.StatusChanged)
                {
                    var status = (NetConnectionStatus)inc.ReadByte();
                    if (status == NetConnectionStatus.Disconnected) { Disconnects++; State = "disconnected"; LastError = name + ": " + inc.ReadString(); }
                }
                else if (inc.MessageType == NetIncomingMessageType.Data) { BytesIn += inc.LengthBytes; MessagesIn++; HandleData(inc); }
            }
            catch (Exception e) { LastError = name + ": " + e.GetType().Name + ": " + e.Message; }
            net.Recycle(inc);
        }
        if (!initDone || DateTime.UtcNow < nextSend) return;
        nextSend = DateTime.UtcNow.AddSeconds(1.0 / 20);
        if (gameStarted && !finalized && DateTime.UtcNow >= finalizeAt)
        {
            IWriteMessage req = new WriteOnlyMessage();
            req.WriteByte((byte)ClientPacketHeader.REQUEST_STARTGAMEFINALIZE);
            Send(req, DeliveryMethod.Unreliable);
            finalizeAt = DateTime.UtcNow.AddSeconds(2); // the real client re-requests every 2 s
        }
        if (finalized) SendIngame(); else SendLobby();
        if (JoinOngoing && (version is "1.15.40.0" or "1.15.41.0") && !gameStarted && DateTime.UtcNow >= requestAt)
        {
            requestAt = DateTime.MaxValue;
            IWriteMessage join = new WriteOnlyMessage();
            join.WriteByte((byte)ClientPacketHeader.RESPONSE_STARTGAME);
            join.WriteBoolean(true);  // ready
            join.WriteBoolean(false); // AFK
            join.WriteBoolean(true);  // spectator, no gameplay writes
            join.WriteBoolean(false); // no campaign character discarded
            join.WriteBoolean(false); // no character data
            join.WritePadBits();
            Send(join, DeliveryMethod.Reliable);
        }
    }

    void HandleData(NetIncomingMessage lidgrenMsg)
    {
        IReadMessage inc = lidgrenMsg.ToReadMessage();
        var headers = INetSerializableStruct.Read<PeerPacketHeaders>(inc);
        if (headers.PacketHeader.IsConnectionInitializationStep())
        {
            if (initDone) return;
            switch (headers.Initialization)
            {
                case ConnectionInitialization.AuthInfoAndVersion:
                    SendPeer(new PeerPacketHeaders { DeliveryMethod = DeliveryMethod.Reliable, PacketHeader = PacketHeader.IsConnectionInitializationStep, Initialization = ConnectionInitialization.AuthInfoAndVersion },
                        new ClientAuthTicketAndVersionPacket { Name = name, OwnerKey = Option<int>.None(), AccountId = Option<AccountId>.None(), AuthTicket = Option<AuthenticationTicket>.None(), GameVersion = version, Language = new Identifier("English") });
                    State = "auth";
                    break;
                case ConnectionInitialization.ContentPackageOrder:
                    SendPeer(new PeerPacketHeaders { DeliveryMethod = DeliveryMethod.Reliable, PacketHeader = PacketHeader.IsConnectionInitializationStep, Initialization = ConnectionInitialization.ContentPackageOrder }, null);
                    State = "packages";
                    break;
                case ConnectionInitialization.Password:
                    LastError = name + ": server asks for a password"; break;
            }
            return;
        }
        if (!initDone) { initDone = true; State = "lobby"; requestAt = DateTime.UtcNow.AddSeconds(2); }
        var packet = INetSerializableStruct.Read<PeerPacketMessage>(inc);
        IReadMessage msg = packet.GetReadMessage(headers.PacketHeader.IsCompressed(), null);
        var header = (ServerPacketHeader)msg.ReadByte();
        switch (header)
        {
            case ServerPacketHeader.PING_REQUEST:
                IWriteMessage response = new WriteOnlyMessage();
                response.WriteByte((byte)ClientPacketHeader.PING_RESPONSE);
                byte len = msg.ReadByte(); response.WriteByte(len);
                for (int i = 0; i < len; i++) response.WriteByte(msg.ReadByte());
                Send(response, DeliveryMethod.Unreliable);
                break;
            case ServerPacketHeader.UPDATE_LOBBY: ReadLobby(msg); break;
            case ServerPacketHeader.UPDATE_INGAME: ReadIngame(msg); break;
            case ServerPacketHeader.STARTGAME:
                gameStarted = true; finalized = false; State = "loading"; eventId = 0; firstHistoryAt = 0; initialSegments = expectedHistory = historyMilestone = HistoryAccepted = 0; ackHistory.Clear(); lastAcked = 0; firstNewId = null; syncDone = false; // the client clears its event state per round
                finalizeAt = DateTime.UtcNow.AddSeconds(1 + index * 0.05); // "loading" time
                break;
            case ServerPacketHeader.STARTGAMEFINALIZE:
                if (gameStarted) { finalized = true; State = "ingame"; }
                break;
            case ServerPacketHeader.ENDGAME:
                gameStarted = finalized = false; State = "lobby"; eventId = 0; inputId = 0; firstNewId = null;
                break;
        }
    }

    public int CompleteLists, ReliableLists, LargestRoster, RosterErrors;
    static readonly string AuditPath=Environment.GetEnvironmentVariable("FAKE_ROSTER_AUDIT");
    void ReadSegments(IReadMessage msg, bool ingame)
    {
        int rosterCount=-1, segments=0;
        SegmentTableReader<ServerNetSegment>.Read(msg, (segment, seg) =>
        {
            segments++;
            switch (segment)
            {
                case ServerNetSegment.SyncIds:
                    if (!ingame && seg.ReadBoolean()) { seg.ReadPadBits(); lobbyId = seg.ReadUInt16(); }
                    break;
                case ServerNetSegment.EntityEventInitial:
                case ServerNetSegment.EntityEvent:
                    ReadEvents(segment, seg);
                    break;
                case ServerNetSegment.ClientList:
                    ushort list=seg.ReadUInt16();
                    if (AuditPath!=null)
                    {
                        seg.ReadByte(); seg.ReadByte();
                        rosterCount=seg.ReadByte();
                        var ids=new HashSet<byte>();
                        for (int i=0; i<rosterCount; i++)
                        {
                            TempClient entry=INetSerializableStruct.Read<TempClient>(seg);
                            seg.ReadPadBits();
                            if (!ids.Add(entry.SessionId) || string.IsNullOrEmpty(entry.Name)) RosterErrors++;
                        }
                        CompleteLists++;
                        LargestRoster=Math.Max(rosterCount,LargestRoster);
                    }
                    if (NetIdUtils.IdMoreRecent(list,clientListId)) clientListId=list;
                    break;
                case ServerNetSegment.ChatMessage:
                    ushort id = seg.ReadUInt16();
                    if (NetIdUtils.IdMoreRecent(id, chatId))
                    {
                        if (Environment.GetEnvironmentVariable("FAKE_ROUND_LOAD")=="1")
                        {
                            var kind=(ChatMessageType)seg.ReadRangedInteger(0,Enum.GetValues<ChatMessageType>().Length-1);
                            if (kind==ChatMessageType.Server)
                            {
                                seg.ReadByte();
                                string line=seg.ReadString();
                                if(line.StartsWith("CPU 单核 ",StringComparison.Ordinal))
                                {
                                    if(seg.ReadString()!="" || seg.ReadBoolean() || seg.ReadBoolean() || seg.ReadBoolean())
                                        throw new InvalidDataException("Unexpected server notice metadata");
                                    Console.WriteLine($"[round-load] slot={index} id={id} text={line}");
                                }
                            }
                        }
                        chatId = id;
                    }
                    break;
            }
            return SegmentTableReader<ServerNetSegment>.BreakSegmentReading.No;
        });
        if (!ingame && finalized && rosterCount>=0 && segments==1 && AuditPath!=null)
        {
            ReliableLists++;
            if (index==0 && name.StartsWith("Lab") && ReliableLists<=10)
            {
                Directory.CreateDirectory(AuditPath);
                File.WriteAllBytes(Path.Combine(AuditPath,$"{ReliableLists:D3}.bin"),msg.Buffer.AsSpan(0,msg.LengthBytes).ToArray());
            }
        }
    }

    ushort? firstNewId;
    bool syncDone;
    public bool Live => syncDone && State == "ingame";
    public int HistoryAccepted { get; private set; }

    // Same id bookkeeping as ClientEntityEventManager.Read: events arrive as (first id, count, events);
    // an event is accepted only if it is the next consecutive id. Event data is skipped, not parsed.
    void ReadEvents(ServerNetSegment type, IReadMessage msg)
    {
        bool trace = TraceHistory && JoinOngoing && !syncDone;
        if (type == ServerNetSegment.EntityEventInitial)
        {
            ushort frozen = msg.ReadUInt16();
            firstNewId = msg.ReadUInt16();
            if (JoinOngoing && firstHistoryAt == 0)
            {
                firstHistoryAt = Environment.TickCount64;
                expectedHistory = frozen;
                Console.WriteLine($"[history] frozen={frozen} firstLive={firstNewId} pauseMs={InitialPauseMs}");
            }
        }
        else
        {
            if (firstNewId is ushort first)
            {
                if (JoinOngoing)
                {
                    Console.WriteLine($"[history] transition received={HistoryAccepted} expected={expectedHistory} firstLive={first} elapsedMs={Environment.TickCount64-firstHistoryAt}");
                    if (HistoryAccepted != expectedHistory || eventId != expectedHistory)
                        throw new InvalidDataException("incomplete frozen history");
                }
                eventId = (ushort)(first - 1); firstNewId = null;
            }
            syncDone = true;
        }
        msg.ReadPadBits();
        ushort firstEventId = msg.ReadUInt16();
        int count = msg.ReadByte();
        bool discard = JoinOngoing && type == ServerNetSegment.EntityEventInitial && ++initialSegments == DropSegment;
        if (discard) Console.WriteLine($"[history] dropSegment={DropSegment} start={firstEventId} count={count}");
        for (int i = 0; i < count; i++)
        {
            ushort thisId = (ushort)(firstEventId + i);
            msg.ReadUInt16(); // entity id
            msg.ReadUInt32(); // plugin content package hash
            int length = checked((int)msg.ReadVariableUInt32());
            if (length > (msg.LengthBits - msg.BitPosition) / 8) throw new InvalidDataException("truncated event");
            msg.BitPosition += length * 8;
            if (!discard && thisId == (ushort)(eventId + 1)) { eventId++; EventsAccepted++; if (!syncDone) HistoryAccepted++; }
        }
        if (trace)
            Console.WriteLine($"[segment]{(syncDone?0:expectedHistory)},{firstEventId},{count},{(discard?1:0)},{eventId}");
        if (JoinOngoing && !syncDone && HistoryAccepted > historyMilestone &&
            (HistoryAccepted == expectedHistory || historyMilestone == 0 || HistoryAccepted/4096 > historyMilestone/4096))
        {
            historyMilestone=HistoryAccepted;
            Console.WriteLine($"[history] consecutive={HistoryAccepted} segments={initialSegments} elapsedMs={Environment.TickCount64-firstHistoryAt}");
        }
    }

    void ReadLobby(IReadMessage msg) => ReadSegments(msg, false);

    void ReadIngame(IReadMessage msg)
    {
        msg.ReadSingle(); msg.ReadSingle(); // send time, end round timer
        // 1.15.40/41 write GameSession.RoundDuration before the segment table.
        if (version is "1.15.40.0" or "1.15.41.0") msg.ReadSingle();
        ReadSegments(msg, true);
    }

    void SendLobby()
    {
        IWriteMessage outmsg = new WriteOnlyMessage();
        outmsg.WriteByte((byte)ClientPacketHeader.UPDATE_LOBBY);
        using (var table = SegmentTableWriter<ClientNetSegment>.StartWriting(outmsg))
        {
            table.StartNewSegment(ClientNetSegment.SyncIds);
            outmsg.WriteUInt16(lobbyId);
            outmsg.WriteUInt16(chatId);
            outmsg.WriteUInt16(clientListId);
            outmsg.WriteBoolean(false); // not AFK
            outmsg.WriteUInt16(0);      // name id (no change)
            outmsg.WriteString(name);
            outmsg.WriteIdentifier(Identifier.Empty); // no job preference
            outmsg.WriteByte(0);        // team preference: none
            outmsg.WriteUInt16(0);      // no campaign save
        }
        Send(outmsg, DeliveryMethod.Unreliable);
    }

    void SendIngame()
    {
        IWriteMessage outmsg = new WriteOnlyMessage();
        outmsg.WriteByte((byte)ClientPacketHeader.UPDATE_INGAME);
        outmsg.WriteBoolean(syncDone); // client enters the live phase on the first non-initial event segment
        outmsg.WritePadBits();
        using (var table = SegmentTableWriter<ClientNetSegment>.StartWriting(outmsg))
        {
            table.StartNewSegment(ClientNetSegment.SyncIds);
            outmsg.WriteUInt16(chatId);
            outmsg.WriteUInt16(AckedEventId());
            outmsg.WriteUInt16(clientListId);
            outmsg.WriteUInt16(0); // no campaign save
            if (walk && syncDone)
            {
                // A 60 fps client sends its 3 newest inputs per 20 Hz update (it keeps up to 60).
                if ((DateTime.UtcNow - walkFlip).TotalSeconds > 3 + index % 3) { walkFlip = DateTime.UtcNow; walkRight = !walkRight; }
                table.StartNewSegment(ClientNetSegment.CharacterInput);
                const int Left = 0x1, Right = 0x2, FacingLeft = 0x10;
                inputId += 3;
                outmsg.WriteUInt16(inputId);
                outmsg.WriteByte(3);
                for (int i = 0; i < 3; i++)
                {
                    outmsg.WriteRangedInteger(walkRight ? Right : (Left | FacingLeft), 0, 0xFFFF);
                    outmsg.WriteUInt16((ushort)(walkRight ? 0 : 32768)); // aim angle
                }
            }
        }
        Send(outmsg, DeliveryMethod.Unreliable);
    }
}
