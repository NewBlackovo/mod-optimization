using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;

namespace ReboundGuard
{
    // Only the setup packet's read-only save listing. The game still enumerates its
    // directories, checks permissions and evaluates compatibility on every request.
    internal static class CampaignMetadataReuse
    {
        private sealed class Entry
        {
            internal byte[] Digest;
            internal XElement Root;
            internal int Seen;
        }
        private sealed class Observation
        {
            internal byte[] Digest;
            internal int Calls;
        }

        private const int Capacity = 128;
        private static readonly Dictionary<string,Entry> entries = new Dictionary<string,Entry>(StringComparer.Ordinal);
        private static MethodInfo list, extract;
        private static Func<string,bool,XElement> original;
        private static PatchSafety.Watch watch;
        private static int owner;
        private static bool installed, failedRedirect;
        private static int generation;
        private static readonly List<string> expired = new List<string>(Capacity);
        [ThreadStatic] private static bool listing;
        [ThreadStatic] private static Observation current;
        private static long lists, reads, hits, changed, elapsed, longest, allocated;

        internal static void Install(Harmony harmony)
        {
            Reset();
            if (!Settings.Wanted(Settings.ReuseCampaignMetadata) ||
                !GameVersions.IsServer || !GameVersions.SupportsMethodAudit) return;
            var setup = AccessTools.Method(typeof(GameServer),"TrySendCampaignSetupInfo");
            var saves = typeof(SaveUtil);
            list = AccessTools.Method(saves,"GetSaveFiles");
            extract = AccessTools.Method(saves,"ExtractGameSessionRootElementFromSaveFile");
            var unpack = AccessTools.Method(saves,"DecompressFileToStream");
            var decode = AccessTools.Method(saves,"DecompressFile",
                new[] {typeof(BinaryReader),typeof(string).MakeByRefType(),typeof(byte[]).MakeByRefType()});
            var open = AccessTools.Method(typeof(Barotrauma.IO.File),"Open",
                new[] {typeof(string),typeof(FileMode),typeof(FileAccess),typeof(FileShare?),typeof(bool)});
            watch = new PatchSafety.Watch(setup,list,extract,unpack,decode,open);
            if (watch.ForeignNow()) { Plugin.Log("campaign metadata bypass: "+watch.DescribeConflict()); return; }
            if (SemanticFingerprint.Of(setup)!="S586A4679E9605C3417E59AECFADD1CDFF731A079C721BA0D22B0ED8271634E0B" ||
                (SemanticFingerprint.Of(list)!="SEA8F7273F8DB5208F47D6DB034942C916D9319ADE804B08EA531BB926117DF89" &&
                 !Linux11540.Match(list,"S27DF097F5466B033C57809E0F3CD6BB3DF3E569CFFD5C7067E164806723D246B")) ||
                // Linux Publicized 1.15.40.2 uses different local slots in error reporting.
                (SemanticFingerprint.Of(extract)!="SEC094A6F2EEC8F86FA4F312D2879D0B5DEC473205540EE0FECE70F30F7435F7B" &&
                 !(GameVersions.Current==new Version(1,15,40,0) &&
                   Linux11540.Match(extract,"S49C778E7469EB416E661EC9F7419BC025631BC418D7809F4DD0E7550D026C646"))) ||
                SemanticFingerprint.Of(unpack)!="SD2DB4A426DAECC016ADD227B1505B4F434097EFC8DE07889B2FBFCAEA591C34E" ||
                SemanticFingerprint.Of(decode)!="SB9A2DECDB2A348D736365A723FA4D0E0663F93805DED0A1B2E6DC8F8B1982555")
            {
                Plugin.Log("campaign metadata bypass: unknown server method");
                return;
            }
            original = (Func<string,bool,XElement>)extract.CreateDelegate(typeof(Func<string,bool,XElement>));
            owner = Environment.CurrentManagedThreadId;
            harmony.Patch(unpack,transpiler:new HarmonyMethod(typeof(CampaignMetadataReuse),nameof(ObserveGzip)));
            harmony.Patch(list,transpiler:new HarmonyMethod(typeof(CampaignMetadataReuse),nameof(ReadListing)));
            harmony.Patch(setup,transpiler:new HarmonyMethod(typeof(CampaignMetadataReuse),nameof(SetupListing)));
            installed = !failedRedirect;
            Plugin.Log(installed ? "campaign setup metadata reuse installed" : "campaign metadata bypass: changed call site");
        }

        private static IEnumerable<CodeInstruction> SetupListing(IEnumerable<CodeInstruction> instructions) =>
            Redirect(instructions,OpCodes.Call,list,nameof(Catalog));
        private static IEnumerable<CodeInstruction> ReadListing(IEnumerable<CodeInstruction> instructions) =>
            Redirect(instructions,OpCodes.Call,extract,nameof(ReadRoot));
        private static IEnumerable<CodeInstruction> ObserveGzip(IEnumerable<CodeInstruction> instructions) =>
            Redirect(instructions,OpCodes.Newobj,typeof(GZipStream).GetConstructor(new[] {typeof(Stream),typeof(CompressionMode)}),nameof(Gzip));

        private static IEnumerable<CodeInstruction> Redirect(IEnumerable<CodeInstruction> source, OpCode op, MethodBase target, string name)
        {
            var code = new List<CodeInstruction>(source);
            int found = -1;
            for (int i=0;i<code.Count;i++)
            {
                if (code[i].opcode!=op || !Equals(code[i].operand,target)) continue;
                if (found>=0) { failedRedirect=true; installed=false; return code; }
                found=i;
            }
            if (found<0) { failedRedirect=true; installed=false; return code; }
            code[found].opcode=OpCodes.Call;
            code[found].operand=AccessTools.Method(typeof(CampaignMetadataReuse),name);
            return code;
        }

        private static IReadOnlyList<CampaignMode.SaveInfo> Catalog(SaveUtil.SaveType type,bool incompatible,bool report)
        {
            bool previous=listing;
            listing=installed && type==SaveUtil.SaveType.Multiplayer && !incompatible && report &&
                owner==Environment.CurrentManagedThreadId && !previous && current==null &&
                Settings.ReuseCampaignMetadata && !watch.ForeignNow();
            long start=listing ? Stopwatch.GetTimestamp() : 0;
            long before=listing ? GC.GetAllocatedBytesForCurrentThread() : 0;
            try
            {
                if (listing) generation++;
                var result=SaveUtil.GetSaveFiles(type,incompatible,report);
                if (listing)
                {
                    // Drop entries that disappeared from either native save directory.
                    foreach (var pair in entries)
                        if (pair.Value.Seen!=generation) expired.Add(pair.Key);
                    foreach (string path in expired) entries.Remove(path);
                    expired.Clear();
                }
                return result;
            }
            finally
            {
                if (listing)
                {
                    long ticks=Stopwatch.GetTimestamp()-start;
                    lists++;
                    elapsed+=ticks;
                    longest=Math.Max(longest,ticks);
                    allocated+=GC.GetAllocatedBytesForCurrentThread()-before;
                }
                listing=previous;
            }
        }

        private static XElement ReadRoot(string path,bool report)
        {
            if (!listing || current!=null || string.IsNullOrEmpty(path) || !installed ||
                !Settings.ReuseCampaignMetadata || watch.ForeignNow()) return original(path,report);
            listing=false;
            try
            {
                reads++;
                if (entries.TryGetValue(path,out Entry entry))
                {
                    if (SameContent(path,entry.Digest))
                    {
                        entry.Seen=generation;
                        hits++;
                        return new XElement(entry.Root);
                    }
                    entries.Remove(path);
                    changed++;
                }
                if (entries.Count>=Capacity) return original(path,report);
                var sample=current=new Observation();
                XElement root=original(path,report);
                if (sample.Calls==1 && sample.Digest!=null && Small(root))
                    entries[path]=new Entry { Digest=sample.Digest, Root=new XElement(root), Seen=generation };
                return root;
            }
            finally { current=null; listing=true; }
        }

        private static bool Small(XElement root)
        {
            if (root==null || !root.IsEmpty) return false;
            int chars=root.Name.ToString().Length, count=0;
            foreach (var attr in root.Attributes())
            {
                chars+=attr.Name.ToString().Length+attr.Value.Length;
                if (++count>256 || chars>16384) return false;
            }
            return chars<=16384;
        }

        // No trust in mtime, file length, path casing, directory watcher or save ID.
        private static bool SameContent(string path,byte[] digest)
        {
            try
            {
                using Stream file=Barotrauma.IO.File.Open(path,FileMode.Open,FileAccess.Read,null,true);
                return file!=null && SHA256.HashData(file).AsSpan().SequenceEqual(digest);
            }
            catch (Exception) { return false; } // Let the original handle retries and error reporting.
        }

        // Observe exactly the bytes the game actually inflates. A separate cold hash
        // before or after extraction could pair a replaced file with the wrong root.
        private static GZipStream Gzip(Stream input,CompressionMode mode)
        {
            Observation sample=current;
            if (sample!=null && ++sample.Calls==1 && mode==CompressionMode.Decompress)
            {
                try { input=new Tap(input,sample); }
                catch (Exception) { } // Hashing is optional, decompression is not.
            }
            return new GZipStream(input,mode);
        }

        private sealed class Tap : Stream
        {
            private readonly Stream input;
            private readonly Observation sample;
            private readonly IncrementalHash hash;
            private long bytes;
            private bool failed;
            internal Tap(Stream input,Observation sample)
            {
                this.input=input;
                this.sample=sample;
                hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            }
            public override int Read(byte[] buffer,int offset,int count)
            {
                int n=input.Read(buffer,offset,count);
                Observe(buffer.AsSpan(offset,n));
                return n;
            }
            public override int Read(Span<byte> buffer)
            {
                int n=input.Read(buffer);
                Observe(buffer.Slice(0,n));
                return n;
            }
            private void Observe(ReadOnlySpan<byte> data)
            {
                if (failed) return;
                try { hash.AppendData(data); bytes+=data.Length; }
                catch (Exception) { failed=true; }
            }
            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    try
                    {
                        if (!failed && bytes>0 && bytes==input.Length) sample.Digest=hash.GetHashAndReset();
                    }
                    catch (Exception) { sample.Digest=null; }
                    finally { hash.Dispose(); input.Dispose(); }
                }
                base.Dispose(disposing);
            }
            public override bool CanRead => input.CanRead;
            public override bool CanWrite => false;
            public override bool CanSeek => false;
            public override long Length => input.Length;
            public override long Position { get => input.Position; set => throw new NotSupportedException(); }
            public override void Flush() => input.Flush();
            public override long Seek(long offset,SeekOrigin origin) => throw new NotSupportedException();
            public override void Write(byte[] buffer,int offset,int count) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }

        internal static void Reset()
        {
            failedRedirect=installed=false;
            Clear();
            ResetWindow();
        }
        internal static void Clear()
        {
            entries.Clear();
            expired.Clear();
            generation=0;
        }
        private static void ResetWindow() => lists=reads=hits=changed=elapsed=longest=allocated=0;
        internal static void Capture()
        {
            bool active=installed && Settings.ReuseCampaignMetadata &&
                owner==Environment.CurrentManagedThreadId && !watch.ForeignNow();
            MetricsCsv.Record("cm_active",active ? 1 : 0);
            MetricsCsv.Record("cm_lists",lists);
            MetricsCsv.Record("cm_reads",reads);
            MetricsCsv.Record("cm_hits",hits);
            MetricsCsv.Record("cm_changed",changed);
            MetricsCsv.Record("cm_entries",entries.Count);
            MetricsCsv.Record("cm_ms",elapsed*1000.0/Stopwatch.Frequency);
            MetricsCsv.Record("cm_max_ms",longest*1000.0/Stopwatch.Frequency);
            MetricsCsv.Record("cm_thread_bytes",allocated);
            ResetWindow();
        }
    }
}
