using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;
using Lidgren.Network;
using Microsoft.Xna.Framework;

namespace ReboundGuard
{
    // The index lives for ONE invocation of GameServer.Update. No clock, client
    // timestamp or position is carried across simulation steps. ItemList order
    // is the bit order. Each spatial group represents a mask of up to 32 peers.
    internal static class RecipientIndex
    {
        private struct Row
        {
            internal Item Item;
            internal uint Recipients;
        }
        private sealed class Cell
        {
            internal Submarine Boat;
            internal Vector2 Origin, Low, High, WorldLow, WorldHigh;
            internal uint Peers;
            internal bool Spectator;
            internal ulong[] Words = Array.Empty<ulong>();
            internal float[] Lower = Array.Empty<float>();
            internal bool Holds(Character c)
            {
                if (Spectator) return c == null || c.IsDead;
                if (c == null || c.IsDead || !ReferenceEquals(c.Submarine,Boat) ||
                    (Boat!=null && Boat.Position!=Origin)) return false;
                var p=c.Position;
                return p.X>=Low.X && p.Y>=Low.Y && p.X<=High.X && p.Y<=High.Y;
            }
            internal float Bound(Vector2 point,float basis)
            {
                if (Spectator) return Math.Max(0.5f,basis);
                // Same addition as Entity.WorldPosition. The box is closed,
                // so clamping gives a conservative lower bound even on edges.
                var near=Vector2.Clamp(point,WorldLow,WorldHigh);
                float d=Vector2.DistanceSquared(point,near);
                if(d>400000064f) return float.PositiveInfinity;
                if(d>100000016f) return basis*10f;
                if(d>1000002f) return basis*2f;
                return basis;
            }
        }

        // Hint only. Never cache a timestamp. Consecutive dictionary scans
        // usually see the same item order. Validate every hint by object
        // identity in the current pass, including after removals or ID reuse.
        private sealed class StampHints
        {
            internal int[] Rows=Array.Empty<int>();
        }
        private static readonly StampHints[] hints=new StampHints[32];
        private static readonly Client[] clients=new Client[32];
        private static readonly Cell[] buckets=new Cell[32], byPeer=new Cell[32];
        private static readonly int[] ids=new int[65536];
        private static readonly int[] generations=new int[65536];
        private static Row[] rows=Array.Empty<Row>();
        private static ulong[] bits=Array.Empty<ulong>();
        // Indexed by the current pass's row, never by a persistent entity ID.
        private static ulong[] futureRows=Array.Empty<ulong>();
        private static readonly ulong[][] due=new ulong[32][];
        private static bool scheduled, indexedPending;
        private static long expired, directAdds, late;
        private static int count, words, peers, groups, epoch, passDepth, version;
        private static GameServer server;
        private static List<Item> source;
        private static bool ready, installed, stopped, trimPending;
        private static AccessTools.FieldRef<List<Item>,int> listVersion;
        private static PatchSafety.Watch guard;
        private static long pending, builds, scans, clientsServed, considered, cold, distant, candidates, checkedRows, bad, fallbacks, stamps, groupCount;
        private static MethodInfo Method(string name) => AccessTools.Method(typeof(RecipientIndex),name);
        internal static bool Installed => installed;
        internal static void Install(Harmony h)
        {
            if (!Settings.IndexPositionRecipients || !Settings.BatchItemPositions ||
                !PositionIntervalShortcut.Installed || !NetworkQueuePatch.Installed ||
                !GameVersions.SupportsMethodAudit) return;
            var update=AccessTools.Method(typeof(GameServer),"Update",new[]{typeof(float)});
            var world=AccessTools.PropertyGetter(typeof(Entity),"WorldPosition");
            var pos=AccessTools.PropertyGetter(typeof(Item),"Position");
            var inventory=AccessTools.PropertyGetter(typeof(Item),"ParentInventory");
            var boat=AccessTools.PropertyGetter(typeof(Submarine),"Position");
            var character=AccessTools.PropertyGetter(typeof(Character),"Position");
            var body=AccessTools.PropertyGetter(typeof(PhysicsBody),"Position");
            if (!NetworkShapes.Update(NetworkHealth.Recipients, update) ||
                !NetworkHealth.Recipients.Match(world,"S976C71A2677694E8C3024D7BDEBEE2FD7666B5DC7518B00B99CBC72ADD646E67") ||
                !NetworkHealth.Recipients.Match(pos,"SAD76A2A3CEF27AFD9C97AA878EB88A7F7200ED98DC9AB27255DDAE4A8E314654") ||
                !NetworkHealth.Recipients.Match(boat,"S2EFB0C25B65788F429E6618D2E31BEB7D1D31A8A1BC7456F67C2DE303B67210F") ||
                !NetworkHealth.Recipients.Match(character,"S0332C7FC39D70986E4CD00EE13233ABC0E93CDA0B4BD151D2886440E638F3FCF") ||
                !NetworkHealth.Recipients.Match(body,"S07B4477980ADA07F31DACE910E2DA9B35BFF1F36B5FAD8207D169D3716998E10") ||
                !NetworkHealth.Recipients.Match(inventory,"S13A4C7DA89D43DFDE72A5C1E2400495BCFD498086543F278E53A10F5788542F8")) return;
            var basis=AccessTools.PropertySetter(typeof(Item),"PositionUpdateInterval");
            var delay=AccessTools.PropertySetter(typeof(Item),"DelayPositionUpdatesUntil");
            var parent=AccessTools.PropertySetter(typeof(Item),"ParentInventory");
            if (!NetworkHealth.Recipients.Match(basis,"S96C71EDF10B93674D648B47C2A2D2D6E88965A495209357FB9935BF9597C5A99") ||
                !NetworkHealth.Recipients.Match(delay,"S1D6287402755E21D043BE8D4ED6BB643F3E28A3B4E131E2A5A204142E36F5DFE") ||
                !NetworkHealth.Recipients.Match(parent,"S49EAE31754D6AA1ADEDB96E5DB6796B7D57C49B08432D6CCDBEE0F2084FB26BE")) return;
            guard=new PatchSafety.Watch(world,pos,inventory,boat,character,body,basis,delay,parent,
                AccessTools.Method(typeof(GameServer),"ClientWriteIngame"),
                AccessTools.Method(typeof(Item),"GetPositionUpdateInterval",new[]{typeof(Client)}));
            if(guard.Foreign()) { NetworkHealth.Recipients.Block(guard.DescribeConflict()); return; }
            listVersion=AccessTools.FieldRefAccess<List<Item>,int>("_version");
            h.Patch(update,prefix:new HarmonyMethod(Method(nameof(Begin))),finalizer:new HarmonyMethod(Method(nameof(End))));
            foreach(var m in new[]{basis,delay,parent}) h.Patch(m,postfix:new HarmonyMethod(Method(nameof(Invalidate))));
            installed=true;
            Plugin.Log("recipient index installed; 32-bit item masks, submarine-local bounds, per-recipient stamps");
        }
        private static void Begin(GameServer __instance)
        {
            if (++passDepth==1) { server=__instance; ready=false; }
            else Invalidate();
        }
        private static void End()
        {
            ready=false;
            if (--passDepth==0)
            {
                server=null;
                if (trimPending) ReleaseCapacity();
            }
        }
        internal static void Invalidate() => ready=false;

        private static Cell Group(Character c)
        {
            bool observer=c==null || c.IsDead;
            var p=observer?Vector2.Zero:c.Position;
            // Cluster nearby viewers on the same submarine. Tight local
            // bounds cost one expansion per viewer, never per item.
            for (int i=0;i<groups;i++)
            {
                var b=buckets[i];
                if (b.Spectator!=observer) continue;
                if (observer) return b;
                if (!ReferenceEquals(b.Boat,c.Submarine)) continue;
                var low=Vector2.Min(b.Low,p);
                var high=Vector2.Max(b.High,p);
                if (high.X-low.X>1024 || high.Y-low.Y>1024) continue;
                b.Low=low;
                b.High=high;
                return b;
            }
            var cell=buckets[groups] ?? (buckets[groups]=new Cell());
            groups++;
            cell.Peers=0;
            cell.Spectator=observer;
            cell.Boat=observer?null:c.Submarine;
            cell.Origin=cell.Boat?.Position ?? Vector2.Zero;
            cell.Low=cell.High=p;
            return cell;
        }

        // Eight viewers per vector. The original grouped cell is conservative
        // but can produce thousands of false positives around 1,000 units.
        // Capture viewer coordinates once. Drift rejects the proof for that slot.
        private static readonly float[] viewerX=new float[32], viewerY=new float[32];
        private static readonly Vector256<float>[] xs=new Vector256<float>[4], ys=new Vector256<float>[4];
        private static int lanes;
        private static uint observers;
        private static bool vectorized, liveMasks;
        // Each mixed-package peer re-reads its entire native timestamp table.
        // Share only the current pass's geometry, never an old send deadline.
        private struct Distance
        {
            internal uint Middle, Far;
            internal float Basis;
            internal float Minimum(uint bit) =>
                (Middle&bit)!=0 ? Basis*2f : (Far&bit)!=0 ? Basis*10f : Basis;
        }
        private static Distance[] tiers=Array.Empty<Distance>();
        private static ulong[] visible=Array.Empty<ulong>();
        private static long livePasses;
        // Pairs of (accepted live writes, subset with a future stamp).
        // Count once per recipient, before any mutation, never per item.
        private static readonly long[] liveDepth=new long[8];
        private static readonly string[] depthKeys={"empty","short","warm","long"};
        private static long vectorRows, allSleeping;

        private static void CaptureViewers()
        {
            observers=0;
            for(int s=0;s<peers;s++)
            {
                if(byPeer[s].Spectator) { observers|=1u<<s; continue; }
                var pos=clients[s].Character.WorldPosition;
                viewerX[s]=pos.X; viewerY[s]=pos.Y;
            }
            lanes=(peers+7)/8;
            for(int i=0;i<lanes;i++)
            {
                xs[i]=Vector256.LoadUnsafe(ref viewerX[i*8]);
                ys[i]=Vector256.LoadUnsafe(ref viewerY[i*8]);
            }
        }
        private static bool Unmoved(int slot,Character c)
        {
            if(!vectorized || byPeer[slot].Spectator) return true;
            var p=c.WorldPosition;
            return p.X==viewerX[slot] && p.Y==viewerY[slot];
        }
        private static void Classify(Vector2 point,uint all,out uint near,out uint middle,out uint far)
        {
            var x=Vector256.Create(point.X);
            var y=Vector256.Create(point.Y);
            uint outer=0, second=0, hidden=0;
            for(int i=0;i<lanes;i++)
            {
                var dx=x-xs[i];
                var dy=y-ys[i];
                var d=dx*dx+dy*dy;
                outer|=Vector256.GreaterThan(d,Vector256.Create(1000002f)).ExtractMostSignificantBits()<<(8*i);
                second|=Vector256.GreaterThan(d,Vector256.Create(100000016f)).ExtractMostSignificantBits()<<(8*i);
                hidden|=Vector256.GreaterThan(d,Vector256.Create(400000064f)).ExtractMostSignificantBits()<<(8*i);
            }
            uint alive=all&~observers;
            near=(alive&~outer)|observers;
            middle=alive&outer&~second;
            far=alive&second&~hidden;
            vectorRows++;
        }

        // Filter reads due masks on the wheel path, and visible/tiers on the
        // live path. Per-cell masks and lower bounds belong only to the scalar
        // fallback. Re-evaluate every pass so switching modes remains safe.
        private static void PrepareBuffers(int size)
        {
            if(liveMasks)
            {
                if(tiers.Length<size) Array.Resize(ref tiers,size+512);
                if(visible.Length<words) Array.Resize(ref visible,words+16);
                Array.Clear(visible,0,words);
                return;
            }
            for(int g=0;g<groups;g++)
            {
                var cell=buckets[g];
                cell.WorldLow=cell.Low+cell.Origin;
                cell.WorldHigh=cell.High+cell.Origin;
                if(scheduled) continue;
                if(cell.Lower.Length<size) Array.Resize(ref cell.Lower,size+512);
                if(cell.Words.Length<words) Array.Resize(ref cell.Words,words+16);
                Array.Clear(cell.Words,0,words);
            }
        }

        private static bool Build(IReadOnlyList<Client> connected)
        {
            ready=false;
            groups=peers=0;
            foreach (var client in connected)
            {
                if (!client.InGame || client.NeedsMidRoundSync) continue;
                if (peers>=32) return false;
                var cell=Group(client.Character);
                clients[peers]=client;
                cell.Peers|=1u<<peers;
                byPeer[peers++]=cell;
            }
            if (peers<4) return false;
            source=Item.ItemList;
            version=listVersion(source);
            int size=source.Count;
            words=(size+63)/64;
            if(rows.Length<size) Array.Resize(ref rows,size+512);
            if(bits.Length<words) Array.Resize(ref bits,words+16);
            if(++epoch==0) { Array.Clear(generations,0,generations.Length); epoch=1; }
            scheduled=Settings.ScheduleItemPositions && !guard.ForeignNow() && PositionWheel.Prepare(clients,peers);
            vectorized=(scheduled || Settings.ClassifyLiveRecipients) && Settings.DistanceDeadlineMasks &&
                Settings.UseSubmarineCells && Vector256.IsHardwareAccelerated;
            liveMasks=vectorized && !scheduled;
            PrepareBuffers(size);
            if(vectorized) CaptureViewers();
            indexedPending=scheduled && PendingRecipients.Prepare(clients,peers);
            if(!scheduled) PendingRecipients.Clear();
            if (scheduled)
            {
                for(int s=0;s<peers;s++)
                {
                    if (due[s]==null || due[s].Length<words) due[s]=new ulong[words+16];
                    else Array.Clear(due[s],0,words);
                }
            }
            int old=count;
            count=0;
            long excluded=0;
            uint all=peers==32?uint.MaxValue:(1u<<peers)-1;
            // One pass across the actual item list. Delays are checked later,
            // never frozen at the first recipient's clock.
            foreach(var item in source)
            {
                var basis=item.PositionUpdateInterval;
                if (float.IsPositiveInfinity(basis)) continue;
                int id=item.ID;
                if (generations[id]==epoch) return false;
                generations[id]=epoch;
                ids[id]=count;
                bool inactive=item.body==null || item.ParentInventory!=null;
                uint mask=0, near=0, middle=0, far=0;
                if(scheduled && (inactive || PositionWheel.AllResting(item,basis,all)))
                {
                    if(inactive) excluded+=peers;
                    else allSleeping++;
                    rows[count++]=new Row{Item=item};
                    continue;
                }
                bool spatial=Settings.UseSubmarineCells && !inactive && basis>=0 && (vectorized || groups<=8);
                var point=spatial ? item.WorldPosition : default;
                if(liveMasks)
                {
                    if(spatial)
                    {
                        Classify(point,all,out near,out middle,out far);
                        mask=near|middle|far;
                    }
                    else if(!inactive) mask=all;
                    tiers[count]=new Distance{Basis=basis,Middle=middle,Far=far};
                    // Missing dictionary entries always reach native interval
                    // evaluation. A future stamp can also wake an inactive row.
                    if(mask!=0) visible[count>>6]|=1UL<<(count&63);
                }
                else if(vectorized && spatial)
                {
                    Classify(point,all,out near,out middle,out far);
                    mask=near|middle|far;
                }
                else for(int g=0;g<groups;g++)
                {
                    var cell=buckets[g];
                    float lower=inactive?float.PositiveInfinity:spatial?cell.Bound(point,basis):basis;
                    if (!scheduled) cell.Lower[count]=lower;
                    if (!float.IsPositiveInfinity(lower))
                    {
                        mask|=cell.Peers;
                        if (!scheduled) cell.Words[count>>6]|=1UL<<(count&63);
                        else if (basis>0 && lower>=basis*10f) far|=cell.Peers;
                        else if (basis>0 && lower>=basis*2f) middle|=cell.Peers;
                        else near|=cell.Peers;
                    }
                }
                if(scheduled && mask!=0)
                {
                    uint selected=PositionWheel.Eligible(item,basis,near,middle,far);
                    if(indexedPending) selected=PendingRecipients.Exclude(item,selected);
                    while(selected!=0)
                    {
                        int s=System.Numerics.BitOperations.TrailingZeroCount(selected);
                        due[s][count>>6]|=1UL<<(count&63);
                        selected&=selected-1;
                    }
                }
                excluded+=System.Numerics.BitOperations.PopCount(all & ~mask);
                rows[count++]=new Row {Item=item,Recipients=mask};
            }
            if(count<old) Array.Clear(rows,count,old-count);
            words=(count+63)/64;
            builds++; scans+=size; distant+=excluded; groupCount+=groups;
            return ready=version==listVersion(source);
        }

        // Re-read the recipient's actual dictionary rather than mirroring it.
        // Replacements, deletes and ID reuse cannot leave stale deadlines.
        private static bool Filter(int slot,Dictionary<Entity,float> times,double now,out bool future,out double through,out ulong[] cleanup)
        {
            cleanup=null;
            if(scheduled)
            {
                through=PositionWheel.Through;
                future=false;
                if(indexedPending && !PendingRecipients.Matches(slot,clients[slot].PendingPositionUpdates)) return false;
                if(!PositionWheel.Use(slot,times,out bool timedOut))
                {
                    if(timedOut) late++;
                    return false;
                }
                Array.Copy(due[slot],bits,words);
                return ready;
            }
            Cell cell=byPeer[slot];
            Array.Copy(liveMasks?visible:cell.Words,bits,words);
            if(liveMasks) livePasses++;
            through=now+0.012;
            long skipped=0;
            future=false;
            var history=hints[slot] ?? (hints[slot]=new StampHints());
            if(history.Rows.Length<times.Count) Array.Resize(ref history.Rows,times.Count+512);
            int pos=0;
            int[] order=history.Rows;
            uint viewer=1u<<slot;
            foreach(var pair in times)
            {
                int i=order[pos++];
                if ((uint)i>=(uint)count || !ReferenceEquals(rows[i].Item,pair.Key))
                {
                    int id=pair.Key.ID;
                    if(generations[id]!=epoch) continue;
                    i=ids[id];
                    if (!ReferenceEquals(rows[i].Item,pair.Key)) continue;
                    order[pos-1]=i;
                }
                float last=pair.Value;
                if (last>now || !float.IsFinite(last))
                {
                    if(last>now)
                    {
                        if(!future && Settings.LabLiveQueuePass && clients[slot].PendingPositionUpdates.Count>0)
                        {
                            // Clear once per recipient, before any FIFO edits.
                            if(futureRows.Length<words) futureRows=new ulong[words];
                            else Array.Clear(futureRows,0,words);
                            cleanup=futureRows;
                        }
                        future=true;
                        if(cleanup!=null) cleanup[i>>6]|=1UL<<(i&63);
                    }
                    bits[i>>6]|=1UL<<(i&63);
                }
                else if (liveMasks ? (rows[i].Recipients&viewer)==0 || last>through-tiers[i].Minimum(viewer)
                                    : (rows[i].Recipients&viewer)!=0 && last>through-cell.Lower[i])
                {
                    bits[i>>6]&=~(1UL<<(i&63));
                    skipped++;
                }
            }
            cold+=skipped;
            stamps+=times.Count;
            if(NetTime.Now>=through) { late++; return false; }
            return ready;
        }

        // Pending items cannot be enqueued twice. Exclude them in one
        // sequential scan instead of testing thousands of hash lookups.
        // A future timestamp MUST still take the native removal branch.
        private static void SkipPending(Queue<Entity> queue)
        {
            foreach(var entry in queue)
            {
                if(entry==null) continue;
                int id=entry.ID;
                if (generations[id]!=epoch) continue;
                int i=ids[id];
                if (!ReferenceEquals(rows[i].Item,entry)) continue;
                ulong bit=1UL<<(i&63);
                if((bits[i>>6]&bit)!=0) pending++;
                bits[i>>6]&=~bit;
            }
        }

        private static bool Verify(Client client,Dictionary<Entity,float> times,double through,ulong[] cleanup,out bool elapsed)
        {
            elapsed=false;
            int n=0;
            var queued=new HashSet<Entity>(client.PendingPositionUpdates);
            foreach(var item in Item.ItemList)
            {
                if(float.IsPositiveInfinity(item.PositionUpdateInterval)) continue;
                if(n>=count || !ReferenceEquals(item,rows[n].Item)) return false;
                bool skipped=((bits[n>>6] | (cleanup==null ? 0 : cleanup[n>>6])) & (1UL<<(n&63)))==0;
                n++;
                if(!skipped) continue;
                checkedRows++;
                double now=NetTime.Now;
                if(item.DelayPositionUpdatesUntil>now) continue;
                times.TryGetValue(item,out var last);
                float interval=item.GetPositionUpdateInterval(client);
                if(last>now || (!(last>now-interval) && !queued.Contains(item)))
                {
                    // A timer which became due during the diagnostic pass is
                    // no longer covered. A miss inside the horizon is an error.
                    elapsed=now>=through && last<=now &&
                        last>through-interval;
                    if(!elapsed) Plugin.Log($"position proof failed scheduled={scheduled} future={last>now} interval={interval} age={now-last} remaining={through-now}");
                    return false;
                }
            }
            return n==count;
        }

        internal static bool TryWrite(Client client)
        {
            if (!installed || stopped || passDepth!=1 || server==null || Item.ItemList.Count<512) return false;
            NetworkHealth.Recipients.Attempt();
            if (guard.Foreign()) { NetworkHealth.Recipients.Conflict(guard); return false; }
            var times=client.PositionUpdateLastSent;
            var queue=client.PendingPositionUpdates;
            int slot;
            bool direct=false;
            bool future;
            ulong[] cleanup;
            int firstWord=0;
            try
            {
                // A slow packet must not send every remaining peer back through
                // the full item loop. Renew once, before any edit for this peer.
                if(ready && scheduled && NetTime.Now>=PositionWheel.Through)
                {
                    ready=false;
                    expired++;
                }
                if (!ready || !ReferenceEquals(source,Item.ItemList) || version!=listVersion(source))
                {
                    if(!Build(server.ConnectedClients)) { fallbacks++; return false; }
                }
                slot=0;
                while(slot<peers && !ReferenceEquals(clients[slot],client)) slot++;
                if(slot==peers || !byPeer[slot].Holds(client.Character) || !Unmoved(slot,client.Character) || !Filter(slot,times,NetTime.Now,out future,out double through,out cleanup))
                { fallbacks++; return false; }
                // A future stamp must reach the removal branch, even for
                // items already queued. Suppress only the subsequent append.
                direct=scheduled ? !future && queue.Count<NetworkQueuePatch.IndexFromCount
                                 : Settings.LabLiveQueuePass;
                if(direct && !scheduled)
                {
                    // No candidates means no FIFO scan and no need to change
                    // dequeue behaviour. Reuse this cursor in the commit loop.
                    while(firstWord<words && bits[firstWord]==0) firstWord++;
                    if(firstWord==words) direct=false;
                    else if(queue.Count>0) SkipPending(queue);
                }
                else if((direct && queue.Count>0) ||
                        (!indexedPending && !future && queue.Count>=NetworkQueuePatch.IndexFromCount))
                    SkipPending(queue);
                if((Settings.VerifyBatchItemPositions || Settings.VerifyPositionIntervalShortcut) && !Verify(client,times,through,cleanup,out bool elapsed))
                {
                    if(elapsed) { ready=false; late++; fallbacks++; return false; }
                    bad++; stopped=true;
                    NetworkHealth.Recipients.Fail("missed position decision slot="+slot);
                    Plugin.Log("recipient index disabled: missed position decision");
                    return false;
                }
                // Do not commit an exclusion after a pause, even if the
                // deadline held when Filter copied the candidate mask.
                if(NetTime.Now>=through)
                { ready=false; late++; fallbacks++; return false; }
            }
            catch(Exception ex)
            {
                stopped=true;
                NetworkHealth.Recipients.Fail(ex.GetType().Name);
                Plugin.Log("recipient index disabled before queue edits: "+ex.GetType().Name);
                return false;
            }
            int visits=0;
            // A partially drained FIFO may still have a warm index next tick.
            // Keep it current through native maintenance above the hysteresis
            // threshold. Enqueue does not build an absent index from the FIFO.
            bool maintain=direct && !scheduled && queue.Count>=NetworkQueuePatch.MaintainFromCount;
            if(!scheduled)
            {
                int depth=queue.Count;
                int bucket=depth==0 ? 0 : depth<NetworkQueuePatch.MaintainFromCount ? 2
                    : depth<NetworkQueuePatch.IndexFromCount ? 4 : 6;
                liveDepth[bucket]++;
                if(future) liveDepth[bucket+1]++;
            }
            if(direct && !maintain) NetworkQueuePatch.BeginUnique(queue);
            // Enumerate only set bits in native FIFO order. Never retry this
            // section after committing an edit. The normal queue budget follows.
            for(int word=firstWord;word<words;word++)
            {
                ulong left=bits[word];
                // Revisit only queued rows with a future stamp. They follow
                // normal time checks but cannot append a second copy.
                ulong present=cleanup==null ? 0 : cleanup[word] & ~left;
                left|=present;
                while(left!=0)
                {
                    int i=(word<<6)+System.Numerics.BitOperations.TrailingZeroCount(left);
                    left&=left-1;
                    var item=rows[i].Item;
                    if(item.DelayPositionUpdatesUntil>NetTime.Now) continue;
                    visits++;
                    float interval=item.GetPositionUpdateInterval(client);
                    times.TryGetValue(item,out var last);
                    if(last>NetTime.Now) times.Remove(item);
                    else if(last>NetTime.Now-interval) continue;
                    if(direct)
                    {
                        if((present & (1UL<<(i&63)))!=0) continue;
                        if(maintain) NetworkQueuePatch.Enqueue(queue,item);
                        else
                        {
                            queue.Enqueue(item);
                            PendingRecipients.Changed(queue,item,true);
                        }
                        directAdds++;
                    }
                    else if(!NetworkQueuePatch.Contains(queue,item)) NetworkQueuePatch.Enqueue(queue,item);
                }
            }
            NetworkHealth.Recipients.Hit();
            clientsServed++;
            considered+=count;
            candidates+=visits;
            return true;
        }
        internal static void Clear()
        {
            ready=false;
            source=null;
            PositionWheel.Clear(); PendingRecipients.Clear(); indexedPending=scheduled=false;
            Array.Clear(clients,0,clients.Length);
            Array.Clear(hints,0,hints.Length);
            Array.Clear(rows,0,rows.Length);
            foreach(var cell in buckets) if(cell!=null) cell.Boat=null;
            count=groups=peers=0;
        }
        private static void Trim<T>(ref T[] buffer)
        {
            // Keep normal map capacities and Build's 512-slot growth margin.
            if(buffer.Length<=RoundRetention.MaxSlots*2+512) return;
            RoundRetention.RecipientBytesReleased+=(long)buffer.Length*Unsafe.SizeOf<T>();
            buffer=Array.Empty<T>();
        }

        internal static void ReleaseCapacity()
        {
            // A callback can end the round inside GameServer.Update. Wait for
            // the outer finalizer and leave a subsequent rebuild untouched.
            trimPending=passDepth!=0;
            if(trimPending || source!=null) return;
            Trim(ref rows);
            Trim(ref tiers);
            foreach(var cell in buckets) if(cell!=null) Trim(ref cell.Lower);
        }

        internal static void Reset()
        {
            Clear(); PositionWheel.Reset();
            futureRows=Array.Empty<ulong>();
            passDepth=0; server=null; trimPending=installed=stopped=false;
            guard=null; ResetStats();
        }
        private static void ResetStats()
        {
            Array.Clear(liveDepth,0,liveDepth.Length);
            livePasses=late=directAdds=expired=vectorRows=allSleeping=pending=builds=scans=clientsServed=considered=cold=distant=candidates=checkedRows=bad=fallbacks=stamps=groupCount=0;
        }
        internal static string Report()
        {
            PendingRecipients.Report();
            for(int i=0;i<depthKeys.Length;i++)
            {
                MetricsCsv.Record("ri_fifo_"+depthKeys[i],liveDepth[2*i]);
                MetricsCsv.Record("ri_future_"+depthKeys[i],liveDepth[2*i+1]);
            }
            MetricsCsv.Record("ri_live_passes",livePasses);
            MetricsCsv.Record("ri_late",late);
            MetricsCsv.Record("ri_expired",expired); MetricsCsv.Record("ri_direct",directAdds);
            MetricsCsv.Record("ri_builds",builds); MetricsCsv.Record("ri_scans",scans);
            MetricsCsv.Record("ri_clients",clientsServed); MetricsCsv.Record("ri_possible",considered);
            MetricsCsv.Record("ri_vector",vectorRows); MetricsCsv.Record("ri_sleep",allSleeping);
            MetricsCsv.Record("ri_pending",pending);
            MetricsCsv.Record("ri_stamps",stamps); MetricsCsv.Record("ri_groups",groupCount);
            MetricsCsv.Record("ri_early",cold); MetricsCsv.Record("ri_excluded",distant);
            MetricsCsv.Record("ri_visits",candidates); MetricsCsv.Record("ri_checked",checkedRows);
            MetricsCsv.Record("ri_mismatch",bad); MetricsCsv.Record("ri_fallback",fallbacks);
            string text=$" recipients={installed && !stopped} served={clientsServed} visited={candidates}/{considered} checked={checkedRows} errors={bad}";
            ResetStats();
            return text + PositionWheel.Report();
        }
    }
}
