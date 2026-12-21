// All collections in this file are in the isolated checker, never the mod.
using System.Collections;
using System.Reflection;
using Barotrauma.Networking;
using System.Runtime.CompilerServices;
using Barotrauma;
using Event = Barotrauma.Networking.ServerEntityEvent;

static partial class Program
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static bool OwnsRoundCaches => T("TargetPlans").GetMethod("ReleaseRound", All) != null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference[] FillTable(string owner, string field, object[] keys)
    {
        var table = Field(owner, field);
        var add = table.GetType().GetMethod("Add");
        var type = table.GetType().GetGenericArguments()[1];
        var refs = new WeakReference[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            var value = Activator.CreateInstance(type, true);
            add.Invoke(table, new[] { keys[i], value });
            refs[i] = new WeakReference(value);
        }
        return refs;
    }

    // A mod or a transitioning campaign holds the original keys. Only the
    // corresponding RA Matches and Record values may disappear.
    static void CheckRoundCaches()
    {
        const int n = 2048;
        var items = Enumerable.Range(0, n).Select(_ => Blank<Item>()).ToArray();
        var events = items.Select((item, i) => new Event(item, (ushort)(i + 1), default)).ToArray();
        var first = items[0];
        var last = events[n - 1];
        var matches = FillTable("TargetPlans", "items", items);
        var records = FillTable("LiveWriter", "records", events);
        Call("RoundRetention", "AfterEndRound", false);
        Call("RoundRetention", "AfterUnload", false);
        Check(Survivors(matches) == n && Survivors(records) == n, "early removal on skipped boundary");
        Call("RoundRetention", "AfterEndRound", true);
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true);
        int one = records.Count(w => w.IsAlive), matchesOne = matches.Count(w => w.IsAlive);
        int kept = Survivors(records), sticky = matches.Count(w => w.IsAlive);
        if (OwnsRoundCaches)
        {
            Check(one == 0 && matchesOne == 0 && kept == 0 && sticky == 0, "round end held external-key caches");
            // The same externally held keys can be used again before unload.
            CheckFingerprints();
            matches = FillTable("TargetPlans", "items", items);
            records = FillTable("LiveWriter", "records", events);
            Call("RoundRetention", "AfterUnload", true);
            Call("RoundRetention", "AfterUnload", true);
            Check(Survivors(matches) == 0 && Survivors(records) == 0, "refilled cache retained");
        }
        Check(ReferenceEquals(items[0], first) && ReferenceEquals(events[n - 1], last), "external owner mutated");
        GC.KeepAlive(items);
        GC.KeepAlive(events);
        Console.WriteLine($"keysHeld={n} matchesAfterFirstGC={matchesOne} matchesAfterThreeGC={sticky} payloadsAfterFirstGC={one} payloadsAfterThreeGC={kept} refill={OwnsRoundCaches}");
        CheckRecipientBuffers();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference[] SeedFingerprint(IDictionary entries, string path)
    {
        var type = entries.GetType().GetGenericArguments()[1];
        var entry = Activator.CreateInstance(type, true);
        var digest = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        var root = new System.Xml.Linq.XElement("Gamesession", new System.Xml.Linq.XAttribute("version", "probe"));
        type.GetField("Digest", Instance).SetValue(entry, digest);
        type.GetField("Root", Instance).SetValue(entry, root);
        entries.Add(path, entry);
        return new[] { new WeakReference(entry), new WeakReference(digest), new WeakReference(root) };
    }

    static void CheckFingerprints()
    {
        var entries = (IDictionary)Field("CampaignMetadataReuse", "entries");
        const string path = "offline-fixture";
        var flightKey = Blank<Client>();
        object[] lookup = { flightKey, null };
        bool HasFlight()
        {
            object pending = Field("RosterPackets", "pending");
            return (bool)pending.GetType().GetMethod("TryGetValue").Invoke(pending, lookup);
        }
        foreach (var boundary in new[] { "AfterEndRound", "AfterUnload" })
        {
            var fingerprint = SeedFingerprint(entries, path);
            FillTable("RosterPackets", "pending", new object[] { flightKey });
            Call("RoundRetention", boundary, false);
            Check(entries.Contains(path) && HasFlight() && Survivors(fingerprint) == 3, "skipped boundary discarded snapshot");
            Call("RoundRetention", boundary, true);
            Check(!entries.Contains(path) && !HasFlight() && Survivors(fingerprint) == 0, "snapshot retained across " + boundary);
        }
        Console.WriteLine("campaignAndRosterSnapshots=clearedAtEndAndUnload metadataRoots=6->0");
    }

    static void CheckModes()
    {
        var type = T("RecipientIndex");
        var buckets = (Array)Field("RecipientIndex", "buckets");
        var cell = buckets.GetType().GetElementType();
        var lower = cell.GetField("Lower", Instance);
        var words = cell.GetField("Words", Instance);
        var bucket = Activator.CreateInstance(cell, true);
        buckets.SetValue(bucket, 0);
        type.GetField("groups", All).SetValue(null, 1);
        void Prepare(int size, bool live, bool wheel)
        {
            type.GetField("liveMasks", All).SetValue(null, live);
            type.GetField("scheduled", All).SetValue(null, wheel);
            type.GetField("words", All).SetValue(null, (size + 63) / 64);
            Call("RecipientIndex", "PrepareBuffers", size);
        }
        Prepare(512, true, false);
        Prepare(1024, false, true);
        Check(((float[])lower.GetValue(bucket)).Length == 0 && ((ulong[])words.GetValue(bucket)).Length == 0,
            "live or wheel allocated scalar buffers");
        Prepare(2048, false, false);
        var scalar = (float[])lower.GetValue(bucket);
        Check(scalar.Length >= 2048, "no scalar buffers");
        ((ulong[])words.GetValue(bucket))[0] = 123;
        Prepare(4096, false, true);
        Prepare(4096, true, false);
        Check(ReferenceEquals(lower.GetValue(bucket), scalar) && ((Array)Field("RecipientIndex","tiers")).Length >= 4096,
            "unused scalar buffer grew during mode change");
        Prepare(8192, false, false);
        Check(((float[])lower.GetValue(bucket)).Length >= 8192 && ((ulong[])words.GetValue(bucket))[0] == 0,
            "stale bits or insufficient scalar capacity");
        Console.WriteLine("modes=live,wheel,scalar,wheel,live,scalar");
    }

    static void CheckRecipientBuffers()
    {
        if (OwnsRoundCaches) CheckModes();
        const int size = 32768;
        var type = T("RecipientIndex");
        var buckets = (Array)Field("RecipientIndex", "buckets");
        var cell = buckets.GetType().GetElementType();
        var lower = cell.GetField("Lower", Instance);
        foreach (var field in new[] { "rows", "tiers" })
        {
            var f = type.GetField(field, All);
            f.SetValue(null, Array.CreateInstance(f.FieldType.GetElementType(), size));
        }
        for (int i = 0; i < buckets.Length; ++i)
        {
            var bucket = Activator.CreateInstance(cell, true);
            lower.SetValue(bucket, new float[i == 0 ? 4096 : size]);
            buckets.SetValue(bucket, i);
        }
        int Slots() => ((Array)Field("RecipientIndex", "rows")).Length +
            ((Array)Field("RecipientIndex", "tiers")).Length +
            buckets.Cast<object>().Sum(b => ((float[])lower.GetValue(b)).Length);
        int before = Slots();
        Call("RoundRetention", "AfterDisconnect", true);
        Call("RoundRetention", "BeforeNetworkUpdate");
        Check(Slots() == before, "disconnect shrank current-world arrays");
        Call("RecipientIndex", "Begin", new object[] { null });
        Call("RecipientIndex", "Begin", new object[] { null });
        Call("RoundRetention", "AfterUnload", true);
        Call("RecipientIndex", "End");
        Check(Slots() == before, "trimmed inside nested pass");
        Call("RecipientIndex", "End");
        int after = Slots();
        if (OwnsRoundCaches)
        {
            Check(after == 4096 && ((float[])lower.GetValue(buckets.GetValue(0))).Length == 4096,
                "oversized arrays retained or small buffer churn");
        }
        long bytes = OwnsRoundCaches ? (long)Field("RoundRetention", "RecipientBytesReleased") : 0;
        Console.WriteLine($"recipientSlots={before}->{after} releasedBytes={bytes}");
    }
}
