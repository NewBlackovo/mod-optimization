namespace ReboundGuard
{
    public static class Settings
    {
        // Client-side rubberband projection: for the locally controlled character, a 0.5-2
        // sim-unit server correction keeps the movement made since the acknowledged input
        // (same hull only, otherwise vanilla). On by default since 0.4.3; it changes how a
        // correction is applied (not what the server decides). Disable to get vanilla snapping.
        // Live switches (F7 window / "rg set"): features are installed even when their switch is off, so they can
        // be turned on without restarting; each checks its switch at runtime and otherwise runs the original code.
        // profile=baseline turns this off, so a baseline A/B run has no Rebound Guard patches in the game at all.
        public static bool LiveToggles = true;
        public static bool CacheMapGeometry = true;
        public static bool CacheLightGeometry = true;
        public static bool ShareTargetPlans = true;
        public static bool IndexPowerDispatch = true;
        public static bool BatchFreeIslands = true;
        public static bool ShareCrewCandidates = true;
        public static bool IndexPathFrontier = true;
        public static bool IndexEntityIds = true;
        public static bool IndexItemAttributes = true;
        public static bool RoundLoadBroadcast = true;
        public static bool RouteLargeRosters = true;
        public static bool ReuseCampaignMetadata = true;
        public static bool SingleTransferRead = true;
        public static bool MeasureNetworkPeaks = true; // dedicated: stages within the slowest network update of each window
        public static bool ProfileNetworkUpdates = false; // dedicated, requires DetailedProfiling
        public static bool ProfileCharacterUpdates = false; // requires DetailedProfiling
        public static bool ScheduleActiveItems = true;
        public static bool IndexRemovalQueue = true;
        public static bool AccelerateItemCreation = true;
        public static bool ReuseBatchOrder = true;
        public static bool CompactShadowLights = true;
        // F3 console: false = only the load line, failures/fallbacks and switch changes (reports go to the log file).
        public static bool ConsoleVerbose = false;
        // Client frame-rate trade-offs (NOT equivalent; off by default; F7 "开关" or rg set to turn off): see FpsTradeoffs.cs.
        // Client: per-frame rendering garbage removed with identical results (see RenderAllocationFixes.cs).
        public static bool ReduceRenderAllocations = true;
        public static bool LabShadowBatches = true; // Only audited, dense client candidate lists.
        public static bool SkipProjectileTrailParticles = false;
        public static bool ProjectileLightsNoShadows = false;
        internal static bool Wanted(bool flag) => flag || LiveToggles;
        public static bool ApplyExperimentalCorrection = true;
        // Diagnostics keeps the rolling timing/GC summary. Feature reports and per-step
        // GC attribution are opt-in. DetailedProfiling also enables the full report.
        public static bool Diagnostics = true;
        public static bool DetailedDiagnostics = false;
        public static bool CaptureProfiler = false;
        public static bool OutpostDiagnostics = false;
        public static bool OutpostDetailedDiagnostics = false;
        public static bool OutpostLuaSignalDiagnostics = false;
        internal static bool FullDiagnostics => Diagnostics && (DetailedDiagnostics || DetailedProfiling);
        public static bool SaveDiagnostics = true;
        public static bool OptimizePositionQueue = true;
        public static bool SkipIrrelevantContainerSearches = true;
        public static bool UseNearbyItemIndex = true;
        public static bool AdaptiveNearbyQueries = true;
        public static bool BackgroundNearbyIndexBuild = true;
        public static bool IncrementalNearbyListMaintenance = true;
        public static int MinimumItemsForNearbyIndex = 256;
        public static bool ParallelNearbyTagAudit = true;
        public static int MinimumItemsForParallelTagAudit = 8192;
        public static bool ParallelBodyMaintenance = true;
        public static bool ParallelConstraintPreparation = true;
        public static int MinimumContactsForParallelPreparation = 1024;
        // Per-subsystem timers cost ~6% of server simulation time in a measured TSM run, so
        // they are opt-in; the metrics CSV (step percentiles, GC, counters) is always written.
        public static bool DetailedProfiling = false;
        public static bool ProfileItemLifecycle = false; // server only, requires DetailedProfiling
        // Client diagnostic only: also time every Item/Structure/Hull/Character/Limb/light draw call
        // (thousands per frame; the timing itself costs frame time, so never use it for A/B).
        public static bool ProfileClientDraws = false;
        public static bool NativeKnownModHotPaths = true;
        public static bool FixExitDisposalOrder = true;
        public static bool OptimizeLuaBridge = true;
        public static bool RecycleLuaPatchModules = true;
        public static bool FixReferenceEnumerationLifetime = true;
        // 1.15+: GameScreen.Update updates enabled character colliders twice per tick
        // (ActiveBodyList loop + character loop), squaring the network smoothing factor.
        public static bool FixDoubleColliderUpdate = true;
        // LuaCs 1.15 event plumbing: zero-allocation uncontended reader lock and skipping
        // signal/status-effect/update/gap/affliction event lookups that have no subscriber.
        public static bool OptimizeLuaEvents = true;
        // Startup only. Allow a separately audited reader when event hooks are unknown.
        public static bool LabLuaReaderFallback = true;
        public static bool LabSignalDispatch = true;
        public static bool LabWearableConditions = true;
        // O(1) PhysicsBody.ActiveBodyList membership instead of List.Contains/Remove scans.
        public static bool IndexActiveBodyList = true;
        // Powered.Voltage without LINQ iterator allocations (bit-identical result).
        public static bool AllocationFreeVoltage = true;
        // Nearby queries targeting characters AND items: native character loop + indexed items.
        public static bool IndexMixedNearbyQueries = true;
        // Ordered dependency batches for Farseer's velocity solver: constraints in one batch
        // touch disjoint bodies and batches run in the original order, so every body sees
        // the same sequence of updates (identical arithmetic). Only used for islands with
        // >= MinimumConstraintsForParallel constraints. On by default since 0.4.3.
        public static bool ParallelConstraintSolver = true;
        // Server: per-entity index for CreateEvent's duplicate check against the round-long
        // uniqueEvents list (same IsDuplicate tests, list untouched). Verify = run both, count mismatches.
        public static bool IndexUniqueEntityEvents = true;
        public static bool FixItemSpawnEventOrder = true;
        // Monster AI: allocation-free target priority lookup (same predicate and MaxBy rule; see AiTargetPriorityFastPath.cs).
        public static bool FastAiTargetPriority = true;
        // RC3 server research paths. Disable individually before startup.
        // Startup-only ablation. Both solver fast paths already require >= 4 logical CPUs.
        // Low-core lab ablation only. The combined flag takes precedence.
        public static bool LabSkipIneligiblePreparation = false;
        public static bool LabSkipIneligibleSolver = false;
        public static bool LabSkipIneligibleConstraintHooks = true;
        public static bool LabCandidateLocals = true;
        public static bool LabItemTargetRules = true;
        public static bool LabItemTagScreen = true;
        public static bool VerifyAiTargetPriority = false;
        // Server: CreateEvent's per-event cleanup (RemoveAll over the pending event list) runs again only when
        // its inputs changed, and the duplicate scan of that list uses a per-entity index. Verify = compare.
        public static bool IndexPendingEntityEvents = true;
        public static bool VerifyPendingEventIndex = false;
        public static bool LabEventIndex = true;
        public static bool LabPendingPrefix = true; // set before server startup
        public static bool LabValueBuckets = true;
        public static bool GuardLateHistory = true; // Client-only experiment, restart required.
        public static bool GuardHistoryCapacity = true; // Prevent a truncated initial sync on verified servers.
        public static bool GuardStalledJoin = true;
        public static bool LabHistoryCursor = true;
        public static bool LabLongHistory = true; // requires an audited selector and LabHistoryCursor
        public static bool LabEventCopy = true;
        public static bool StreamHistoryWrites = true; // audited dedicated server methods only
        public static bool BatchItemPositions = true;
        // Dedicated server. Startup switches. Disable independently for comparisons.
        public static bool IndexPositionRecipients = true;
        public static bool ScheduleItemPositions = true;
        public static bool DistanceDeadlineMasks = true;
        public static bool ShareEventStream = true;
        public static bool ShareVerifiedRemovals = true;
        public static bool ReuseSpawnFields = true;
        public static bool ClassifyLiveRecipients = true;
        public static bool LabLiveQueuePass = true; // Exact live scan + current FIFO subtraction, no cross-tick trust.
        public static bool AssembleEventRanges = true;
        // Opt in only after auditing additional script packages for network mutations.
        public static bool TrustNetworkWriters = false;
        public static bool UseSubmarineCells = true;
        public static bool TemplateSpawnEvents = true;
        public static bool PlanEventLengths = true;
        public static bool VerifyNetworkWrites = false;
        public static bool VerifyBatchItemPositions = false;
        public static bool NetworkIntegrity = true;
        public static bool LabEventShadow = false;
        public static bool TraceCalls = false;
        public static bool TraceItems = false;
        public static string TraceItemPrefab = "";
        // Campaign round start: reuse per-prefab results inside UpgradeManager.SanityCheckUpgrades
        // (same loops and fixes). Verify = also call the original CanBeApplied, count mismatches.
        public static bool FastUpgradeSanityCheck = true;
        public static bool VerifyUpgradeSanityFastPath = false;
        // Occurrence counts beside Item._cleanableItems (CheckCleanable/RemoveFromLists).
        public static bool IndexCleanableItems = true;
        // AutoItemPlacer container classification via a union set instead of |prefabs|^2 LINQ.
        public static bool FastAutoItemPlacerClassification = true;
        // Drop Island.Solve's diagnostics stopwatch calls (their only output, JointUpdateTime, is never read).
        public static bool SkipUnreadPhysicsTimers = true;
        // Network serializer: cache NetSerializableProperties.GetEnumRange per enum type.
        public static bool CacheEnumRanges = true;
        // Client: Limb drawing reads ActiveWearingItems through a pooled lazy view (no LINQ iterator per read).
        public static bool PoolLimbWearableViews = true;
        // Server: skip Item.GetPositionUpdateInterval in the per-client item loop when the item's base
        // interval has not elapsed (the skip decision is certain). Verify = also compute and compare.
        public static bool ShortcutPositionIntervals = true;
        public static bool LabPositionEarlyOut = true; // enable before startup to install the audited branch
        public static bool LabPositionUnrecorded = true; // requires LabPositionEarlyOut at startup
        public static bool VerifyPositionIntervalShortcut = false;
        // Per-item editable-property lists inside Item.WritePropertyChange (one write per event, per
        // recipient, per re-send). Verify = also build the original list and compare element by element.
        public static bool CachePropertyChangeLists = true;
        public static bool VerifyPropertyListCache = false;
        public static bool VerifyAutoItemPlacerFastPath = false;
        // Collect gen0 after this many MB allocated without a collection (0 = off). Only fires on
        // CPUs whose cache makes .NET pick a huge gen0 budget (see GcPacing.cs).
        public static int GcPacingMegabytes = 0;
        public static bool VerifyEntityEventIndex = false;
        public static int MinimumConstraintsForParallel = 2048;
        public static int MinimumConstraintBatchWidth = 128;
        public static int MinimumBodiesForParallel = 8192;
        public static int MaximumWorkers = 4;
        // Client: key that cycles the status window (hidden -> compact -> full). Any
        // Microsoft.Xna.Framework.Input.Keys name; F7 has no vanilla binding.
        public static string StatusWindowKey = "F7";
        // Simulation units: vanilla uses 100 display units per simulation unit.
        public const float MaximumCorrection = 2.0f;
        public const float MaximumPreservedTravel = 3.0f;
    }
}
