using System.Buffers.Binary;
using System.Reflection;

// Exercise the unmodified 1.15 client reader in process. A zero entity id is
// the game's empty event. This isolates receive ordering and phase changes;
// it does not exercise world updates, ACK transport or the server's sender.
internal static class ClientEventReceive
{
    public static void Run(Assembly game, Assembly mod, Type harmonyType)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        Type Net(string name) => game.GetType("Barotrauma.Networking." + name, true)!;
        var managerType = Net("ClientEntityEventManager");
        var reader = managerType.GetMethod("Read", flags)!;
        var reset = managerType.GetMethod("Clear", flags)!;
        var ack = managerType.GetProperty("LastReceivedID", flags)!;
        var syncing = managerType.GetProperty("MidRoundSyncing", flags)!;
        var done = managerType.GetProperty("MidRoundSyncingDone", flags)!;
        var manager = Activator.CreateInstance(managerType, flags, null, new object[] { null! }, null)!;
        var history = Enum.Parse(Net("ServerNetSegment"), "EntityEventInitial");
        var live = Enum.Parse(Net("ServerNetSegment"), "EntityEvent");
        var msgType = Net("ReadOnlyMessage");
        var bitPosition = msgType.GetProperty("BitPosition", flags)!;
        int reads = 0, events = 0;
        ushort Last() => (ushort)ack.GetValue(manager)!;
        bool InHistory() => (bool)syncing.GetValue(manager)!;
        bool IsDone() => (bool)done.GetValue(manager)!;

        void Check(int expected, bool inHistory, bool complete)
        {
            if (Last() != (ushort)expected || InHistory() != inHistory || IsDone() != complete)
                throw new InvalidOperationException($"read {reads}: last/history/done expected {(ushort)expected}/{inHistory}/{complete}, got {Last()}/{InHistory()}/{IsDone()}");
        }

        void Clear()
        {
            reset.Invoke(manager, null);
            Check(0, false, false);
        }

        byte[] EmptyEvents(int start, int count, int frozen, int firstLive)
        {
            // Initial segment has two extra ushort fields. Each empty event is
            // entity id (2), plugin id (4), and varuint payload size (1).
            int offset = frozen == 0 ? 0 : 4;
            var bytes = new byte[offset + 3 + 7 * count];
            if (frozen != 0)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(bytes, checked((ushort)frozen));
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), checked((ushort)firstLive));
            }
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset), (ushort)start);
            bytes[offset + 2] = checked((byte)count);
            return bytes;
        }

        void Feed(int start, int count, int frozen = 0, int firstLive = 0)
        {
            var bytes = EmptyEvents(start, count, frozen, firstLive);
            var msg = Activator.CreateInstance(msgType, flags, null, new object[] { bytes, false, 0, bytes.Length, null! }, null)!;
            reads++;
            events += count;
            if (!(bool)reader.Invoke(manager, new[] { frozen == 0 ? live : history, msg, 0f })! ||
                (int)bitPosition.GetValue(msg)! != bytes.Length * 8)
                throw new InvalidOperationException($"read {reads}: incomplete segment");
        }

        // Cross the full half-window; switch to a live sequence that wraps
        // through zero or starts at zero. A gap must stop contiguous progress.
        foreach (var (end, first) in new[] { (32768, 65535), (32769, 0), (65535, 11) })
        {
            Clear();
            Feed(2, 1, end, first);
            Check(0, true, false);
            for (int next = 1; next <= end; next += 128)
            {
                int count = Math.Min(128, end + 1 - next);
                Feed(next, count, end, first);
                Check(next + count - 1, true, false);
            }
            Feed(end, 1, end, first);
            Check(end, true, false);
            Feed(first + 2, 1);
            Check(first - 1, false, true);
            Feed(first, 3);
            Check(first + 2, false, true);
            Feed(first + 1, 3);
            Check(first + 3, false, true);
        }
        Clear();
        for (int i = 0; i < 1025; i++)
        {
            Feed(1 + 128 * i, 128);
            Check(128 * (i + 1), false, true);
        }
        Clear();
        Console.WriteLine($"ClientEventReceive: empty entity; segments={reads} entries={events} phaseChecks=ok");

        // Go through the actual in-game update dispatcher and segment table,
        // bypassing sockets and the lobby. No game world or UI is initialized.
        var clientType = Net("GameClient");
        var client = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(clientType);
        var debugList = clientType.GetField("debugEntityList", flags)!;
        debugList.SetValue(client, Activator.CreateInstance(debugList.FieldType));
        clientType.GetField("EntityEventManager", flags)!.SetValue(client, manager);
        var dispatch = clientType.GetMethod("ReadIngameUpdate", flags)!;
        var writeType = Net("WriteOnlyMessage");
        var segmentType = Net("Segment`1").MakeGenericType(history.GetType());
        var writeSegment = Net("WriteOnlyMessageExtensions").GetMethod("WriteNetSerializableStruct",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!.MakeGenericMethod(segmentType);

        object sender = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(Net("LidgrenConnection"));
        void Deliver(float time, int start, int count, int frozen = 0, int firstLive = 0, int followingLive = -1, bool differentData = false)
        {
            byte[] eventsPayload = EmptyEvents(start, count, frozen, firstLive);
            if (differentData) eventsPayload[9] = 1; // changed plugin hash, empty entity
            var following = followingLive < 0 ? Array.Empty<byte>() : EmptyEvents(followingLive, 1, 0, 0);
            object writer = Activator.CreateInstance(writeType, true)!;
            void Write(string method, params object[] args) => writeType.GetMethod(method, flags)!.Invoke(writer, args);
            Write("WriteSingle", time);
            Write("WriteSingle", 0f);
            Write("WriteSingle", 0f);
            // Offsets in bits from the table pointer.
            Write("WriteInt32", 32 + 8 * (eventsPayload.Length + following.Length));
            Write("WriteBytes", eventsPayload, 0, eventsPayload.Length);
            if (following.Length > 0) Write("WriteBytes", following, 0, following.Length);
            Write("WriteUInt16", (ushort)(following.Length > 0 ? 2 : 1));
            var segment = Activator.CreateInstance(segmentType, flags, null, new[] { frozen == 0 ? live : history, 32 }, null)!;
            writeSegment.Invoke(null, new[] { writer, segment });
            if (following.Length > 0)
            {
                var second = Activator.CreateInstance(segmentType, flags, null, new[] { live, 32 + 8 * eventsPayload.Length }, null)!;
                writeSegment.Invoke(null, new[] { writer, second });
            }
            var bytes = (byte[])writeType.GetProperty("Buffer", flags)!.GetValue(writer)!;
            var size = (int)writeType.GetProperty("LengthBytes", flags)!.GetValue(writer)!;
            var msg = Activator.CreateInstance(msgType, flags, null, new object[] { bytes, false, 0, size, sender }, null)!;
            dispatch.Invoke(client, new[] { msg });
        }

        // Replay the observed segment order through the real client dispatcher.
        // Only the ID envelope is retained. Replace contents with empty events.
        if (Environment.GetEnvironmentVariable("RA_HISTORY_REPLAY") is string folder && folder.Length>0)
        {
            var files=Directory.GetFiles(folder,"LongPair-visit*.csv");
            Array.Sort(files,StringComparer.Ordinal);
            if (files.Length!=2) throw new InvalidDataException("Expected two concurrent observers");
            var extra=new[]{"LongEdge-visit0.csv","LongRC-visit0.csv"}.Select(f=>Path.Combine(folder,f)).Where(File.Exists);
            if (Environment.GetEnvironmentVariable("RA_NETWORK_REPLAY") is string network && network.Length>0)
            {
                var current=Directory.GetFiles(network,"Long*-visit*.csv");
                if (current.Length==0) throw new InvalidDataException("Missing network replay traces");
                extra=extra.Concat(current.Order(StringComparer.Ordinal));
            }
            foreach (string file in files.Concat(extra))
            {
                Clear();
                string header=File.ReadLines(Path.ChangeExtension(file,".txt")).Single(s=>s.StartsWith("[history] frozen="));
                int frozen=int.Parse(header.Split("frozen=")[1].Split(' ')[0]);
                int first=int.Parse(header.Split("firstLive=")[1].Split(' ')[0]);
                int segments=0, drops=0;
                foreach(string line in File.ReadLines(file).Skip(1))
                {
                    int[] row=line.Split(',').Select(int.Parse).ToArray();
                    if (row.Length!=5 || IsDone() || (row[0]!=0 && row[0]!=frozen))
                        throw new InvalidDataException("Unexpected replay phase");
                    segments++;
                    if (row[3]==0) Deliver(segments/100f,row[1],row[2],row[0],first);
                    else drops++;
                    Check(row[4],row[0]!=0,row[0]==0);
                }
                if (!IsDone() || InHistory()) throw new InvalidDataException("No live transition");
                Console.WriteLine($"ClientEventReceive: {Path.GetFileName(file)} frozen={frozen} firstLive={first} segments={segments} drops={drops} liveLast={Last()} dispatcher=ok");
            }
            Clear();
        }

        // Observation only. The delayed history update was constructed with
        // an older timestamp. Log the actual reader result, without assuming
        // that a real transport reproduces this particular delivery order.
        Deliver(1, 1, 2, 2, 100);
        Check(2, true, false);
        Deliver(2, 100, 3);
        Check(102, false, true);
        Deliver(1, 1, 2, 2, 100);
        string late = $"last={Last()} mid={InHistory()} done={IsDone()}";
        Deliver(3, 103, 1);
        Console.WriteLine($"ClientEventReceive: delayed history {late}; after live 103 last={Last()} mid={InHistory()} done={IsDone()}");
        ushort rolledBack = Last();
        if (game.GetName().Version == new Version(1,15,40,0)) Check(99, false, true);
        Clear();
        var guard = mod.GetType("ReboundGuard.LateHistoryGuard");
        if (guard == null) return;
        const BindingFlags shared = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var plugin = mod.GetType("ReboundGuard.Plugin", true)!;
        var ownId = plugin.GetField("HarmonyId", shared)!.GetRawConstantValue();
        var instance = Activator.CreateInstance(harmonyType, ownId)!;
        var enabled = mod.GetType("ReboundGuard.Settings", true)!.GetField("GuardLateHistory", shared)!;
        string Status() => (string)guard.GetMethod("Report", shared)!.Invoke(null, null)!;
        void Install() => guard.GetMethod("Install", shared)!.Invoke(null, new[] {instance});
        var serverPath = Path.Combine(Path.GetDirectoryName(game.Location)!, "DedicatedServer.dll");
        if (File.Exists(serverPath))
        {
            var server = Assembly.LoadFrom(serverPath);
            var valid = server.GetType("Barotrauma.Networking.NetIdUtils", true)!.GetMethod("IsValidId", shared)!;
            bool Accept(ushort value) => (bool)valid.Invoke(null, new object[] {value, (ushort)102, (ushort)103})!;
            Console.WriteLine($"Server ID validator {server.GetName().Version}: {rolledBack}={Accept(rolledBack)} 103={Accept(103)}");
            if (Accept(rolledBack) || !Accept(103)) throw new Exception("Review server ACK semantics");
        }

        var build = (string)plugin.GetField("BuildLabel", shared)!.GetRawConstantValue()!;
        bool expected = build == "v11541-rc-1000-3";
        if ((bool)enabled.GetValue(null)! != expected) throw new Exception("unexpected guard default for " + build);
        Console.WriteLine($"ClientEventReceive: {build} default={expected}");
        enabled.SetValue(null, false);
        Install();
        if (!Status().Contains(" off ")) throw new Exception("explicit opt-out failed");
        enabled.SetValue(null, true);
        Install();
        if (!Status().Contains(" on ")) throw new Exception("guard inactive: " + Status());

        void Join(int first, int frozen = 2)
        {
            Clear();
            if (frozen > 2) Deliver(0.5f, 1, frozen - 2, frozen, first);
            Deliver(1, frozen - 1, 2, frozen, first);
            Check(frozen, true, false);
            Deliver(2, first, 3);
            Check(first + 2, false, true);
        }

        Join(100);
        Deliver(1, 1, 2, 2, 100);
        Check(102, false, true);
        Deliver(3, 103, 1);
        Check(103, false, true);
        Console.WriteLine("ClientEventReceive: protected last=103");

        // New round, wraparound, multi-packet history. The next segment in
        // the same data message must be processed after the replay.
        foreach (int first in new[] { 100, 0, 65534, 65535 })
        {
            Join(first, 6);
            Deliver(1.5f, 5, 2, 6, first, first + 3);
            Check(first + 3, false, true);
        }
        // Negative controls. The old client re-enters history in each case.
        Join(100);
        Deliver(3, 1, 2, 2, 100);
        Check(102, true, true);
        Join(100);
        Deliver(1, 1, 2, 2, 100, differentData: true);
        Check(102, true, true);
        Join(100);
        sender = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(Net("LidgrenConnection"));
        Deliver(1, 1, 2, 2, 100);
        Check(102, true, true);
        Join(100);
        Deliver(1, 1, 2, 2, 101);
        Check(102, true, true);
        Join(100);
        Clear();
        Deliver(2, 1, 3);
        Deliver(1, 1, 2, 2, 100);
        Check(3, true, true);

        // A foreign hook attached *after* crossing over must prevent a skip;
        // it must also prevent installation in a new lifecycle.
        Join(100);
        var foreign = Activator.CreateInstance(harmonyType, "rg.test.late.foreign")!;
        var hm = harmonyType.Assembly.GetType("HarmonyLib.HarmonyMethod", true)!;
        var patch = harmonyType.GetMethods().First(m => m.Name == "Patch" &&
            m.GetParameters().Length == 5 && m.GetParameters()[1].ParameterType == hm);
        var prefix = Activator.CreateInstance(hm, typeof(ClientEventReceive).GetMethod(nameof(Foreign), shared)!)!;
        patch.Invoke(foreign, new object[] { reader, prefix, null!, null!, null! });
        Deliver(1, 1, 2, 2, 100);
        Check(102, true, true);
        if (!Status().Contains(" on ") || !Status().EndsWith("suppressed=5")) throw new Exception(Status());
        Console.WriteLine(Status());
        var unpatch = harmonyType.GetMethod("UnpatchSelf", flags)!;
        unpatch.Invoke(instance, null);
        Install();
        if (!Status().Contains("foreign patch")) throw new Exception(Status());
        unpatch.Invoke(foreign, null);
        Install();
        Join(100);
        Deliver(1, 1, 2, 2, 100);
        Check(102, false, true);
        Clear();
        unpatch.Invoke(instance, null);
        guard.GetMethod("Reset", shared)!.Invoke(null, null);
        Join(100);
        Deliver(1, 1, 2, 2, 100);
        Check(102, true, true);
        Clear();
        Console.WriteLine("ClientEventReceive: adjacent segment, wrap, negative controls, foreign patch, reload and unpatch passed");
    }

    private static void Foreign() { }
}
