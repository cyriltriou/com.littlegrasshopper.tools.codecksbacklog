using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CodecksBacklog.Core;
using CodecksBacklog.Core.Sync;
using CodecksBacklog.Editor.Adapters;
using CodecksBacklog.Editor.Cache;
using CodecksBacklog.Editor.Config;

namespace CodecksBacklog.Editor.Services
{
    public sealed class CodecksBacklogSyncService
    {
        private readonly ActionPlanBacklogSource source = new ActionPlanBacklogSource();
        private readonly BacklogSyncEngine syncEngine = new BacklogSyncEngine();
        private readonly CodecksApiClient apiClient = new CodecksApiClient();
        private readonly BacklogMarkdownFile backlogFile = new BacklogMarkdownFile();

        public sealed class ConnectSummary
        {
            public string accountName = string.Empty;
            public string projectName = string.Empty;
            public int cardsInScope;
            public int cardsWithBacklogKey;
            public int cardsIncluded;
            public int decks;
            public string resolvedDeckId = string.Empty;
        }

        public sealed class PullSummary
        {
            public int remoteItems;
            public int cacheItems;
            public int conflicts;
        }

        public sealed class PushSummary
        {
            public int created;
            public int updated;
            public int conflicts;
        }

        public int ImportFromActionPlan(CodecksBacklogConfigSO config, CodecksBacklogCacheSO cache)
        {
            if (config == null)
                throw new ArgumentNullException(nameof(config));
            if (cache == null)
                throw new ArgumentNullException(nameof(cache));

            var seeds = source.Load(config.actionPlanPath);
            var merged = syncEngine.MergeImportedSeeds(cache.items, seeds);
            var mergedItems = new List<BacklogItemRecord>(merged);
            ReconcileItemsFromSeeds(mergedItems, seeds);
            cache.items = mergedItems;
            NormalizeLocalCacheItems(cache.items);
            cache.TouchImport();
            cache.lastError = string.Empty;
            CodecksBacklogAssetUtility.SaveAsset(cache);
            return cache.items.Count;
        }

        public int WriteBacklogFile(CodecksBacklogConfigSO config, CodecksBacklogCacheSO cache)
        {
            if (config == null)
                throw new ArgumentNullException(nameof(config));
            if (cache == null)
                throw new ArgumentNullException(nameof(cache));

            backlogFile.Write(config.actionPlanPath, cache.items);
            cache.TouchWrite();
            cache.lastError = string.Empty;
            CodecksBacklogAssetUtility.SaveAsset(cache);
            return cache.items != null ? cache.items.Count : 0;
        }

        public int NormalizeBacklogFile(CodecksBacklogConfigSO config)
        {
            if (config == null)
                throw new ArgumentNullException(nameof(config));

            return backlogFile.NormalizeInPlace(config.actionPlanPath);
        }

        public async Task<ConnectSummary> ConnectAsync(
            CodecksBacklogConfigSO config,
            string token,
            CancellationToken cancellationToken)
        {
            var settings = BuildSettings(config);
            var snapshot = await apiClient.GetProjectSnapshotAsync(settings, token, cancellationToken);
            return new ConnectSummary
            {
                accountName = snapshot.accountName,
                projectName = snapshot.resolvedProjectName,
                cardsInScope = snapshot.cardsInScope,
                cardsWithBacklogKey = snapshot.cardsWithBacklogKey,
                cardsIncluded = snapshot.remoteItems.Count,
                decks = snapshot.decks.Count,
                resolvedDeckId = snapshot.resolvedDeckId
            };
        }

        public async Task<PullSummary> PullAsync(
            CodecksBacklogConfigSO config,
            CodecksBacklogCacheSO cache,
            string token,
            CancellationToken cancellationToken)
        {
            if (config == null)
                throw new ArgumentNullException(nameof(config));
            if (cache == null)
                throw new ArgumentNullException(nameof(cache));

            var settings = BuildSettings(config);
            NormalizeLocalCacheItems(cache.items);
            var snapshot = await apiClient.GetProjectSnapshotAsync(settings, token, cancellationToken);
            var seeds = source.Load(config.actionPlanPath);
            var merge = syncEngine.MergeRemoteSnapshots(cache.items, snapshot.remoteItems);

            var mergedItems = new List<BacklogItemRecord>(merge.items);
            CleanupOutOfScopeLinks(config, snapshot, mergedItems);
            ReconcileItemsFromSeeds(mergedItems, seeds);
            cache.items = mergedItems;
            NormalizeLocalCacheItems(cache.items);
            cache.TouchPull();
            cache.lastError = string.Empty;
            CodecksBacklogAssetUtility.SaveAsset(cache);

            return new PullSummary
            {
                remoteItems = snapshot.remoteItems.Count,
                cacheItems = cache.items.Count,
                conflicts = merge.conflicts.Count
            };
        }

        private static void CleanupOutOfScopeLinks(
            CodecksBacklogConfigSO config,
            CodecksProjectSnapshot snapshot,
            List<BacklogItemRecord> items)
        {
            if (config == null || snapshot == null || items == null)
                return;

            var isScoped =
                !string.IsNullOrWhiteSpace(config.projectScope) ||
                !string.IsNullOrWhiteSpace(config.deckScope);
            if (!isScoped)
                return;

            var inScopeCardIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var inScopeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (snapshot.remoteItems != null)
            {
                for (var i = 0; i < snapshot.remoteItems.Count; i++)
                {
                    var remote = snapshot.remoteItems[i];
                    if (remote == null)
                        continue;

                    if (!string.IsNullOrWhiteSpace(remote.cardId))
                        inScopeCardIds.Add(remote.cardId.Trim());

                    if (!string.IsNullOrWhiteSpace(remote.externalKey))
                        inScopeKeys.Add(NormalizeExternalKey(remote.externalKey));
                }
            }

            for (var i = items.Count - 1; i >= 0; i--)
            {
                var item = items[i];
                if (item == null)
                    continue;

                var key = NormalizeExternalKey(item.externalKey);
                var cardId = item.cardId ?? string.Empty;

                // Fallback keys are generated only for remote listing. If they're out of scope, drop them.
                if (key.StartsWith("codecks:card:", StringComparison.OrdinalIgnoreCase) &&
                    !inScopeKeys.Contains(key) &&
                    (string.IsNullOrWhiteSpace(cardId) || !inScopeCardIds.Contains(cardId)))
                {
                    items.RemoveAt(i);
                    continue;
                }

                // If we're scoped and a card id isn't in the snapshot scope, unlink it to avoid cross-project writes.
                if (!string.IsNullOrWhiteSpace(cardId) && !inScopeCardIds.Contains(cardId))
                {
                    item.cardId = string.Empty;
                    item.cardUrl = string.Empty;
                    item.remoteStatus = BacklogStatus.Unknown;
                }
            }
        }

        private static void ReconcileItemsFromSeeds(
            IReadOnlyList<BacklogItemRecord> items,
            IReadOnlyList<BacklogItemSeed> seeds)
        {
            if (items == null || seeds == null || seeds.Count == 0)
                return;

            var seedByKey = new Dictionary<string, BacklogItemSeed>(StringComparer.OrdinalIgnoreCase);
            var seedBySortIndex = new Dictionary<int, BacklogItemSeed>();
            var duplicateSortIndexes = new HashSet<int>();
            for (var i = 0; i < seeds.Count; i++)
            {
                var seed = seeds[i];
                if (seed == null || string.IsNullOrWhiteSpace(seed.externalKey))
                    continue;
                seedByKey[NormalizeExternalKey(seed.externalKey)] = seed;

                if (seed.sortIndex <= 0)
                    continue;

                if (seedBySortIndex.ContainsKey(seed.sortIndex))
                {
                    duplicateSortIndexes.Add(seed.sortIndex);
                    continue;
                }

                seedBySortIndex.Add(seed.sortIndex, seed);
            }

            if (duplicateSortIndexes.Count > 0)
            {
                foreach (var duplicate in duplicateSortIndexes)
                    seedBySortIndex.Remove(duplicate);
            }

            if (seedByKey.Count == 0)
                return;

            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item == null || string.IsNullOrWhiteSpace(item.externalKey))
                    continue;

                var normalizedItemKey = NormalizeExternalKey(item.externalKey);
                var hasDirectKeyMatch = seedByKey.TryGetValue(normalizedItemKey, out var seed) && seed != null;
                if (!hasDirectKeyMatch &&
                    NeedsKeyRepair(normalizedItemKey) &&
                    TryFindSeedByLooseKey(normalizedItemKey, seeds, out var repairedSeed))
                {
                    seed = repairedSeed;
                }

                if ((seed == null) &&
                    item.sortIndex > 0 &&
                    seedBySortIndex.TryGetValue(item.sortIndex, out var sortSeed))
                {
                    seed = sortSeed;
                }

                if (seed == null)
                    continue;

                var changed = false;
                if (!string.Equals(NormalizeExternalKey(item.externalKey), NormalizeExternalKey(seed.externalKey), StringComparison.OrdinalIgnoreCase))
                {
                    item.externalKey = seed.externalKey ?? item.externalKey;
                    changed = true;
                }

                var canonicalParentKey = NormalizeExternalKey(seed.parentExternalKey ?? string.Empty);
                if (!string.Equals(NormalizeExternalKey(item.parentExternalKey ?? string.Empty), canonicalParentKey, StringComparison.OrdinalIgnoreCase))
                {
                    item.parentExternalKey = canonicalParentKey;
                    changed = true;
                }

                var canonicalTitle = RepairUtf8Mojibake(seed.title ?? string.Empty);
                if (!string.IsNullOrWhiteSpace(canonicalTitle) &&
                    !string.Equals(item.title ?? string.Empty, canonicalTitle, StringComparison.Ordinal))
                {
                    item.title = canonicalTitle;
                    changed = true;
                }

                var canonicalBody = RepairUtf8Mojibake(seed.body ?? string.Empty);
                var hasRemoteLink = !string.IsNullOrWhiteSpace(item.cardId);
                var shouldApplyBody = !hasRemoteLink || !string.IsNullOrWhiteSpace(canonicalBody);
                if (shouldApplyBody &&
                    !string.Equals(item.body ?? string.Empty, canonicalBody, StringComparison.Ordinal))
                {
                    item.body = canonicalBody;
                    changed = true;
                }

                if (!string.Equals(item.source ?? string.Empty, seed.source ?? string.Empty, StringComparison.Ordinal))
                {
                    item.source = seed.source ?? item.source;
                    changed = true;
                }

                if (!changed)
                    continue;

                if (hasRemoteLink)
                    item.isDirty = true;

                item.updatedAtUtc = DateTime.UtcNow.ToString("O");
            }
        }

                private static bool TryFindSeedByLooseKey(
            string normalizedItemKey,
            IReadOnlyList<BacklogItemSeed> seeds,
            out BacklogItemSeed seed)
        {
            seed = null;
            if (string.IsNullOrWhiteSpace(normalizedItemKey) || seeds == null || seeds.Count == 0)
                return false;

            var matched = 0;
            for (var i = 0; i < seeds.Count; i++)
            {
                var candidate = seeds[i];
                if (candidate == null || string.IsNullOrWhiteSpace(candidate.externalKey))
                    continue;

                if (!AreKeysRoughlyEquivalent(normalizedItemKey, NormalizeExternalKey(candidate.externalKey)))
                    continue;

                seed = candidate;
                matched++;
                if (matched > 1)
                    break;
            }

            if (matched == 1)
                return true;

            seed = null;
            return false;
        }        private static bool NeedsKeyRepair(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return false;

            return key.IndexOf('?') >= 0 ||
                   key.IndexOf('\u00C3') >= 0 ||
                   key.IndexOf('\u00C2') >= 0 ||
                   key.IndexOf('\u00E2') >= 0 ||
                   key.IndexOf('\uFFFD') >= 0;
        }private static bool AreKeysRoughlyEquivalent(string left, string right)
        {
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
                return false;

            var a = NormalizeExternalKey(left);
            var b = NormalizeExternalKey(right);
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
                return true;

            if (!HasSameSegmentShape(a, b))
                return false;

            if (a.Length != b.Length)
                return false;

            for (var i = 0; i < a.Length; i++)
            {
                var ca = char.ToLowerInvariant(a[i]);
                var cb = char.ToLowerInvariant(b[i]);

                if (ca == cb)
                    continue;

                if (ca == '?' || cb == '?')
                    continue;

                if (FoldChar(ca) == FoldChar(cb))
                    continue;

                return false;
            }

            return true;
        }

        private static bool HasSameSegmentShape(string left, string right)
        {
            var leftParts = left.Split(':');
            var rightParts = right.Split(':');
            return leftParts.Length == rightParts.Length;
        }

        private static char FoldChar(char c)
        {
            if (c <= 127)
                return c;

            var normalized = c.ToString().Normalize(NormalizationForm.FormD);
            for (var i = 0; i < normalized.Length; i++)
            {
                var ch = normalized[i];
                var category = CharUnicodeInfo.GetUnicodeCategory(ch);
                if (category == UnicodeCategory.NonSpacingMark)
                    continue;
                return char.ToLowerInvariant(ch);
            }

            return c;
        }

        public async Task<PushSummary> PushAsync(
            CodecksBacklogConfigSO config,
            CodecksBacklogCacheSO cache,
            string token,
            CancellationToken cancellationToken,
            int maxCreatesGuard = int.MaxValue)
        {
            if (config == null)
                throw new ArgumentNullException(nameof(config));
            if (cache == null)
                throw new ArgumentNullException(nameof(cache));

            var settings = BuildSettings(config);
            NormalizeLocalCacheItems(cache.items);
            // Always include untracked cards when pushing to avoid accidental duplicates when the cache contains
            // cards imported without the backlog-key marker (fallback key = codecks:card:<cardId>).
            settings.includeCardsWithoutBacklogKey = true;
            var snapshot = await apiClient.GetProjectSnapshotAsync(settings, token, cancellationToken);
            var diff = syncEngine.ComputePushDiff(cache.items, snapshot.remoteItems);
            if (maxCreatesGuard > 0 && diff.toCreate.Count > maxCreatesGuard)
            {
                throw new InvalidOperationException(string.Format(
                    "Auto sync guard: {0} creations pending, limit is {1}. Reduce scope or increase autoPushMaxCreatePerRun.",
                    diff.toCreate.Count,
                    maxCreatesGuard));
            }
            var conflictsCount = diff.conflicts.Count;

            var remoteByKey = new Dictionary<string, RemoteBacklogItemSnapshot>(StringComparer.OrdinalIgnoreCase);
            var legacyToolKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < snapshot.remoteItems.Count; i++)
            {
                var remote = snapshot.remoteItems[i];
                if (remote == null || string.IsNullOrWhiteSpace(remote.externalKey))
                    continue;

                remoteByKey[NormalizeExternalKey(remote.externalKey)] = remote;

                if (remote.hasBacklogKey && IsLegacyToolContent(remote.content))
                    legacyToolKeys.Add(NormalizeExternalKey(remote.externalKey));
            }

            // Some older versions of the tool used a "### Source" header at the top of the card content.
            // We want to rewrite those cards to the human-first format even if the local item isn't marked dirty.
            if (legacyToolKeys.Count > 0)
                ForceUpdatesForLegacyCards(diff, legacyToolKeys);

            var created = 0;
            var updated = 0;

            for (var i = 0; i < diff.toCreate.Count; i++)
            {
                var local = FindByKey(cache.items, diff.toCreate[i].externalKey);
                if (local == null)
                    continue;

                var content = BuildCardContent(local);
                var remoteStatus = BacklogStatusMapper.ToCodecksStatus(local.localStatus);
                var createdCard = await apiClient.CreateCardAsync(
                    settings,
                    token,
                    local.title,
                    content,
                    remoteStatus,
                    snapshot.resolvedDeckId,
                    cancellationToken);

                local.cardId = createdCard.cardId;
                local.cardUrl = BuildCardUrl(settings.accountSlug, createdCard.cardId);
                local.remoteStatus = local.localStatus;
                local.isDirty = false;
                local.updatedAtUtc = DateTime.UtcNow.ToString("O");
                created++;
            }

            for (var i = 0; i < diff.toUpdate.Count; i++)
            {
                var local = FindByKey(cache.items, diff.toUpdate[i].externalKey);
                if (local == null)
                    continue;

                remoteByKey.TryGetValue(NormalizeExternalKey(local.externalKey), out var remote);
                if (string.IsNullOrWhiteSpace(local.cardId) && remote != null)
                    local.cardId = remote.cardId;
                if (string.IsNullOrWhiteSpace(local.cardUrl) && remote != null)
                    local.cardUrl = remote.cardUrl;

                if (string.IsNullOrWhiteSpace(local.cardId))
                    continue;

                var title = local.title;
                var content = BuildCardContent(local);

                var statusToApply = local.localStatus;
                var hasKnownRemoteStatus = local.remoteStatus != BacklogStatus.Unknown;
                var localChangedStatus = hasKnownRemoteStatus && local.localStatus != local.remoteStatus;
                var remoteChangedStatus = hasKnownRemoteStatus &&
                                          remote != null &&
                                          remote.status != BacklogStatus.Unknown &&
                                          remote.status != local.remoteStatus;
                var adoptedRemoteStatus = false;

                if (!localChangedStatus && remoteChangedStatus)
                {
                    // Remote status changed since our last pull/push, but we didn't change status locally:
                    // keep the remote status and only push local content changes.
                    statusToApply = remote.status;
                    adoptedRemoteStatus = true;
                }

                var remoteStatus = BacklogStatusMapper.ToCodecksStatus(statusToApply);
                var updatedCard = await apiClient.UpdateCardAsync(
                    settings,
                    token,
                    local.cardId,
                    title,
                    content,
                    remoteStatus,
                    cancellationToken);

                if (string.IsNullOrWhiteSpace(local.cardId))
                    local.cardId = updatedCard.cardId;
                if (string.IsNullOrWhiteSpace(local.cardUrl))
                    local.cardUrl = BuildCardUrl(settings.accountSlug, local.cardId);

                if (adoptedRemoteStatus)
                    local.localStatus = statusToApply;
                local.remoteStatus = statusToApply;
                local.isDirty = false;
                local.updatedAtUtc = DateTime.UtcNow.ToString("O");
                updated++;
            }

            cache.TouchPush();
            cache.lastError = string.Empty;
            CodecksBacklogAssetUtility.SaveAsset(cache);

            return new PushSummary
            {
                created = created,
                updated = updated,
                conflicts = conflictsCount
            };
        }

        private static bool IsLegacyToolContent(string content)
        {
            if (string.IsNullOrWhiteSpace(content))
                return false;

            var normalized = content.Replace("\r\n", "\n").Replace('\r', '\n').TrimStart();
            return normalized.StartsWith("### Source", StringComparison.OrdinalIgnoreCase);
        }

        private static void ForceUpdatesForLegacyCards(SyncDiffResult diff, IReadOnlyCollection<string> legacyKeys)
        {
            if (diff == null || legacyKeys == null || legacyKeys.Count == 0)
                return;

            var scheduled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < diff.toCreate.Count; i++)
            {
                var item = diff.toCreate[i];
                if (item != null && !string.IsNullOrWhiteSpace(item.externalKey))
                    scheduled.Add(NormalizeExternalKey(item.externalKey));
            }

            for (var i = 0; i < diff.toUpdate.Count; i++)
            {
                var item = diff.toUpdate[i];
                if (item != null && !string.IsNullOrWhiteSpace(item.externalKey))
                    scheduled.Add(NormalizeExternalKey(item.externalKey));
            }

            foreach (var key in legacyKeys)
            {
                if (string.IsNullOrWhiteSpace(key))
                    continue;

                var trimmed = NormalizeExternalKey(key);
                if (scheduled.Contains(trimmed))
                    continue;

                diff.toUpdate.Add(new BacklogItemRecord { externalKey = trimmed });
                scheduled.Add(trimmed);
            }
        }

        public void SetLocalStatus(
            CodecksBacklogCacheSO cache,
            BacklogItemRecord item,
            BacklogStatus status)
        {
            if (cache == null || item == null)
                return;

            if (item.localStatus == status)
                return;

            item.localStatus = status;
            item.isDirty = true;
            item.updatedAtUtc = DateTime.UtcNow.ToString("O");
            CodecksBacklogAssetUtility.SaveAsset(cache);
        }

        public int CountPendingLinkedStatusChanges(CodecksBacklogCacheSO cache)
        {
            if (cache == null || cache.items == null)
                return 0;

            var count = 0;
            for (var i = 0; i < cache.items.Count; i++)
            {
                var item = cache.items[i];
                if (item == null)
                    continue;
                if (string.IsNullOrWhiteSpace(item.cardId))
                    continue;
                if (!item.isDirty)
                    continue;
                if (item.localStatus == item.remoteStatus)
                    continue;
                count++;
            }

            return count;
        }

        public int CountPotentialAutoSyncChanges(CodecksBacklogCacheSO cache)
        {
            if (cache == null || cache.items == null)
                return 0;

            var count = 0;
            for (var i = 0; i < cache.items.Count; i++)
            {
                var item = cache.items[i];
                if (item == null || string.IsNullOrWhiteSpace(item.externalKey))
                    continue;

                if (item.isDirty || string.IsNullOrWhiteSpace(item.cardId))
                    count++;
            }

            return count;
        }

        public static CodecksConnectionSettings BuildSettings(CodecksBacklogConfigSO config)
        {
            if (config == null)
                throw new ArgumentNullException(nameof(config));

            return new CodecksConnectionSettings
            {
                accountSlug = config.accountSlug?.Trim() ?? string.Empty,
                queryEndpoint = string.IsNullOrWhiteSpace(config.queryEndpoint) ? "https://api.codecks.io/" : config.queryEndpoint.Trim(),
                dispatchEndpoint = string.IsNullOrWhiteSpace(config.dispatchEndpoint) ? "https://api.codecks.io/dispatch" : config.dispatchEndpoint.Trim(),
                projectScope = config.projectScope?.Trim() ?? string.Empty,
                deckScope = config.deckScope ?? string.Empty,
                targetDeckId = config.targetDeckId?.Trim() ?? string.Empty,
                targetDeckSlug = config.targetDeckSlug?.Trim() ?? string.Empty,
                includeCardsWithoutBacklogKey = config.includeCardsWithoutBacklogKey
            };
        }

        private static void NormalizeLocalCacheItems(IReadOnlyList<BacklogItemRecord> items)
        {
            if (items == null)
                return;

            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item == null)
                    continue;

                item.externalKey = NormalizeExternalKey(item.externalKey);
                item.parentExternalKey = NormalizeExternalKey(item.parentExternalKey);
                item.title = RepairUtf8Mojibake(item.title ?? string.Empty);
                item.body = RepairUtf8Mojibake(item.body ?? string.Empty);
            }
        }

        private static string NormalizeExternalKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return string.Empty;

            return RepairUtf8Mojibake(key).Trim();
        }

        private static string RepairUtf8Mojibake(string text)
        {
            if (string.IsNullOrEmpty(text))
                return text ?? string.Empty;

            var looksLikeMojibake =
                text.IndexOf('\u00C3') >= 0 ||
                text.IndexOf('\u00C2') >= 0 ||
                text.IndexOf("\u00F0\u0178", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("\u00E2\u20AC", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("\u00E2\u0153", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("\u00E2\u00AC", StringComparison.Ordinal) >= 0 ||
                text.IndexOf('\uFFFD') >= 0;

            if (!looksLikeMojibake)
                return text;

            try
            {
                var bytes = Encoding.GetEncoding(28591).GetBytes(text);
                var repaired = Encoding.UTF8.GetString(bytes);
                return string.IsNullOrEmpty(repaired) ? text : repaired;
            }
            catch
            {
                return text;
            }
        }

        private static BacklogItemRecord FindByKey(IReadOnlyList<BacklogItemRecord> items, string key)
        {
            if (items == null || string.IsNullOrWhiteSpace(key))
                return null;

            var normalizedKey = NormalizeExternalKey(key);
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item == null)
                    continue;
                if (string.Equals(NormalizeExternalKey(item.externalKey), normalizedKey, StringComparison.OrdinalIgnoreCase))
                    return item;
            }

            return null;
        }

        private static string BuildCardContent(BacklogItemRecord item)
        {
            var builder = new StringBuilder();
            var title = item != null ? RepairUtf8Mojibake((item.title ?? string.Empty).Trim()) : string.Empty;
            var body = item != null ? RepairUtf8Mojibake(item.body ?? string.Empty) : string.Empty;
            body = body.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd();

            if (!string.IsNullOrWhiteSpace(title))
                builder.AppendLine(title);

            var normalizedBody = RemoveRedundantLeadingTitle(body, title);
            if (!string.IsNullOrWhiteSpace(normalizedBody))
            {
                if (builder.Length > 0)
                    builder.AppendLine();
                builder.AppendLine(normalizedBody);
            }

            builder.AppendLine();

            if (!string.IsNullOrWhiteSpace(item.parentExternalKey))
                builder.AppendLine(string.Format("<!-- backlog-parent:{0} -->", NormalizeExternalKey(item.parentExternalKey)));

            builder.AppendLine(string.Format("<!-- codecks-backlog-key:{0} -->", NormalizeExternalKey(item.externalKey)));
            return builder.ToString().TrimEnd();
        }

        private static string RemoveRedundantLeadingTitle(string body, string title)
        {
            if (string.IsNullOrWhiteSpace(body) || string.IsNullOrWhiteSpace(title))
                return body;

            var normalizedTitle = title.Trim();
            var normalizedBody = body.Replace("\r\n", "\n").Replace('\r', '\n');
            var lines = normalizedBody.Split('\n');

            var firstNonEmpty = -1;
            for (var i = 0; i < lines.Length; i++)
            {
                if (!string.IsNullOrWhiteSpace(lines[i]))
                {
                    firstNonEmpty = i;
                    break;
                }
            }

            if (firstNonEmpty < 0)
                return string.Empty;

            if (!string.Equals(lines[firstNonEmpty].Trim(), normalizedTitle, StringComparison.OrdinalIgnoreCase))
                return body;

            var start = firstNonEmpty + 1;
            if (start < lines.Length && string.IsNullOrWhiteSpace(lines[start]))
                start++;

            var remaining = start < lines.Length ? string.Join("\n", lines, start, lines.Length - start) : string.Empty;
            return remaining.TrimEnd();
        }

        private static string BuildCardUrl(string accountSlug, string cardId)
        {
            if (string.IsNullOrWhiteSpace(accountSlug) || string.IsNullOrWhiteSpace(cardId))
                return string.Empty;

            return string.Format("https://{0}.codecks.io/card/{1}", accountSlug.Trim(), cardId.Trim());
        }
    }
}



