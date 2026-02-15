using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CodecksBacklog.Core;
using CodecksBacklog.Core.Sync;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace CodecksBacklog.Editor.Adapters
{
    public sealed class CodecksApiClient
    {
        private static readonly HttpClient HttpClient = CreateHttpClient();
        private static readonly object RateLimitLock = new object();
        private static DateTime RateLimitUntilUtc = DateTime.MinValue;
        private static readonly Regex RetryInSecondsRegex = new Regex(
            @"retry\s+in\s+(?<seconds>\d+)\s+seconds",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex BacklogKeyRegex = new Regex(
            @"<!--\s*codecks-backlog-key:(?<key>[^>]+?)\s*-->",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex BacklogParentRegex = new Regex(
            @"<!--\s*backlog-parent:(?<key>[^>]+?)\s*-->",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private const string SnapshotQueryJson =
            "{\"query\":{\"_root\":[{\"account\":[\"name\",{\"decks\":[\"title\",\"spaceId\",{\"project\":[\"name\",\"publicPath\"]}]},{\"cards\":[\"title\",\"status\",\"content\",{\"deck\":[\"title\",\"spaceId\",{\"project\":[\"name\",\"publicPath\"]}]}]}]}]}}";

        public async Task<CodecksProjectSnapshot> GetProjectSnapshotAsync(
            CodecksConnectionSettings settings,
            string token,
            CancellationToken cancellationToken)
        {
            ValidateSettings(settings);
            ValidateAuth(token);

            var queryEndpoint = NormalizeQueryEndpoint(settings.queryEndpoint);
            var json = await SendRestAsync(
                HttpMethod.Post,
                queryEndpoint,
                settings.accountSlug,
                token,
                SnapshotQueryJson,
                cancellationToken);

            var root = JToken.Parse(json);
            var accountObject = FindFirstAccountObject(root);
            if (accountObject == null)
                throw new InvalidOperationException("Codecks query response did not contain account cards.");

            var snapshot = new CodecksProjectSnapshot
            {
                accountId = GetStringProperty(accountObject, "id"),
                accountName = GetStringProperty(accountObject, "name")
            };

            var allDecks = new List<CodecksDeckInfo>();
            var deckObjects = ResolveRelatedObjects(root, accountObject["decks"], "deck");
            for (var i = 0; i < deckObjects.Count; i++)
            {
                var deckElement = deckObjects[i];
                if (deckElement == null)
                    continue;

                var (projectId, projectName, projectPublicPath) = ResolveProjectReference(root, deckElement["project"]);

                allDecks.Add(new CodecksDeckInfo
                {
                    id = GetStringProperty(deckElement, "id"),
                    slug = GetStringProperty(deckElement, "slug"),
                    title = FirstNonEmpty(
                        GetStringProperty(deckElement, "title"),
                        GetStringProperty(deckElement, "name")),
                    spaceId = GetStringProperty(deckElement, "spaceId"),
                    projectId = projectId,
                    projectName = projectName,
                    projectPublicPath = projectPublicPath
                });
            }

            var decksInScope = allDecks;
            DeckScopeFilter projectDeckFilter = null;

            if (!string.IsNullOrWhiteSpace(settings.projectScope))
            {
                var resolvedProjectId = ResolveProjectId(settings.projectScope, allDecks);
                if (string.IsNullOrWhiteSpace(resolvedProjectId))
                    throw new InvalidOperationException(BuildProjectScopeErrorMessage(settings.projectScope, allDecks));

                snapshot.resolvedProjectId = resolvedProjectId;
                snapshot.resolvedProjectName = ResolveProjectName(resolvedProjectId, allDecks, settings.projectScope);

                decksInScope = new List<CodecksDeckInfo>();
                for (var i = 0; i < allDecks.Count; i++)
                {
                    var deck = allDecks[i];
                    if (deck == null)
                        continue;
                    if (string.Equals(deck.projectId, resolvedProjectId, StringComparison.OrdinalIgnoreCase))
                        decksInScope.Add(deck);
                }

                projectDeckFilter = BuildDeckInclusionFilter(decksInScope);
            }

            snapshot.decks = decksInScope ?? new List<CodecksDeckInfo>();

            var deckScopeFilter = ResolveDeckScopeFilter(settings, snapshot.decks);

            snapshot.resolvedDeckId = ResolveDeckId(settings, snapshot.decks);
            if (string.IsNullOrWhiteSpace(snapshot.resolvedDeckId) && !string.IsNullOrWhiteSpace(deckScopeFilter.defaultDeckId))
                snapshot.resolvedDeckId = deckScopeFilter.defaultDeckId;

            var cardObjects = ResolveRelatedObjects(root, accountObject["cards"], "card");
            var cardsInScope = 0;
            var cardsWithBacklogKey = 0;
            for (var i = 0; i < cardObjects.Count; i++)
            {
                var cardElement = cardObjects[i];
                if (cardElement == null)
                    continue;

                var cardId = GetStringProperty(cardElement, "id");
                if (string.IsNullOrWhiteSpace(cardId))
                    continue;

                var (cardDeckId, cardDeckTitle) = ResolveDeckReference(root, cardElement["deck"], allDecks);
                if (projectDeckFilter != null && !IsCardInDeckScope(projectDeckFilter, cardDeckId, cardDeckTitle))
                    continue;
                if (deckScopeFilter.hasFilter && !IsCardInDeckScope(deckScopeFilter, cardDeckId, cardDeckTitle))
                    continue;

                var content = RepairUtf8Mojibake(GetStringProperty(cardElement, "content"));
                var extractedKey = ExtractBacklogKeyFromContent(content);
                var hasBacklogKey = !string.IsNullOrWhiteSpace(extractedKey);
                var parentExternalKey = ExtractParentKeyFromContent(content);
                cardsInScope++;
                if (hasBacklogKey)
                    cardsWithBacklogKey++;
                var externalKey = extractedKey;

                if (string.IsNullOrWhiteSpace(externalKey))
                {
                    if (!settings.includeCardsWithoutBacklogKey)
                        continue;

                    externalKey = BuildFallbackExternalKey(cardId);
                }

                var rawStatus = GetStringProperty(cardElement, "status");
                var mappedStatus = BacklogStatusMapper.FromCodecksStatus(rawStatus);
                if (mappedStatus == BacklogStatus.Unknown)
                    mappedStatus = BacklogStatusMapper.FromText(rawStatus);
                if (mappedStatus == BacklogStatus.Unknown)
                    mappedStatus = BacklogStatus.NotStarted;

                var cardUrl = BuildCardUrl(settings.accountSlug, cardId);
                var title = FirstNonEmpty(GetStringProperty(cardElement, "title"), GetStringProperty(cardElement, "name"));
                title = RepairUtf8Mojibake(title ?? string.Empty);
                var body = ExtractUserBodyFromContent(content, title);

                snapshot.remoteItems.Add(new RemoteBacklogItemSnapshot
                {
                    externalKey = RepairUtf8Mojibake(externalKey),
                    parentExternalKey = RepairUtf8Mojibake(parentExternalKey),
                    status = mappedStatus,
                    cardId = cardId,
                    cardUrl = cardUrl,
                    rawStatus = rawStatus,
                    title = title ?? string.Empty,
                    body = RepairUtf8Mojibake(body),
                    content = RepairUtf8Mojibake(content ?? string.Empty),
                    hasBacklogKey = hasBacklogKey
                });
            }

            snapshot.cardsInScope = cardsInScope;
            snapshot.cardsWithBacklogKey = cardsWithBacklogKey;
            return snapshot;
        }

        public async Task<CodecksCardMutationResult> CreateCardAsync(
            CodecksConnectionSettings settings,
            string token,
            string title,
            string content,
            string status,
            string deckId,
            CancellationToken cancellationToken)
        {
            ValidateSettings(settings);
            ValidateAuth(token);

            var request = new CreateCardRequest
            {
                title = title,
                content = content,
                status = status,
                deckId = string.IsNullOrWhiteSpace(deckId) ? null : deckId
            };

            var responseJson = await SendDispatchAsync(
                settings,
                token,
                "cards/create",
                JsonUtility.ToJson(request),
                cancellationToken);

            return ParseCardMutationResult(responseJson, title, status);
        }

        public async Task<CodecksCardMutationResult> UpdateCardAsync(
            CodecksConnectionSettings settings,
            string token,
            string cardId,
            string title,
            string content,
            string status,
            CancellationToken cancellationToken)
        {
            ValidateSettings(settings);
            ValidateAuth(token);
            if (string.IsNullOrWhiteSpace(cardId))
                throw new ArgumentException("cardId is required.", nameof(cardId));

            var request = new UpdateCardRequest
            {
                id = cardId,
                title = title,
                content = content,
                status = status
            };

            var responseJson = await SendDispatchAsync(
                settings,
                token,
                "cards/update",
                JsonUtility.ToJson(request),
                cancellationToken);

            return ParseCardMutationResult(responseJson, title, status, cardId);
        }

        private static CodecksCardMutationResult ParseCardMutationResult(
            string responseJson,
            string fallbackTitle,
            string fallbackStatus,
            string fallbackCardId = "")
        {
            if (string.IsNullOrWhiteSpace(responseJson))
            {
                return new CodecksCardMutationResult
                {
                    cardId = fallbackCardId ?? string.Empty,
                    title = fallbackTitle ?? string.Empty,
                    status = fallbackStatus ?? string.Empty
                };
            }

            try
            {
                var root = JToken.Parse(responseJson);
                var cardId = FindFirstStringProperty(root, "id");
                if (string.IsNullOrWhiteSpace(cardId))
                    cardId = FindFirstStringProperty(root, "cardId");
                var title = FindFirstStringProperty(root, "title");
                var status = FindFirstStringProperty(root, "status");

                return new CodecksCardMutationResult
                {
                    cardId = string.IsNullOrWhiteSpace(cardId) ? fallbackCardId ?? string.Empty : cardId,
                    title = string.IsNullOrWhiteSpace(title) ? fallbackTitle ?? string.Empty : title,
                    status = string.IsNullOrWhiteSpace(status) ? fallbackStatus ?? string.Empty : status
                };
            }
            catch
            {
                return new CodecksCardMutationResult
                {
                    cardId = fallbackCardId ?? string.Empty,
                    title = fallbackTitle ?? string.Empty,
                    status = fallbackStatus ?? string.Empty
                };
            }
        }

        private async Task<string> SendDispatchAsync(
            CodecksConnectionSettings settings,
            string token,
            string action,
            string jsonBody,
            CancellationToken cancellationToken)
        {
            var dispatchEndpoint = NormalizeDispatchEndpoint(settings.dispatchEndpoint);
            var url = dispatchEndpoint + "/" + action;
            return await SendRestAsync(HttpMethod.Post, url, settings.accountSlug, token, jsonBody, cancellationToken);
        }

        private async Task<string> SendRestAsync(
            HttpMethod method,
            string url,
            string accountSlug,
            string token,
            string jsonBody,
            CancellationToken cancellationToken)
        {
            const int maxAttempts = 8;

            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                await WaitForRateLimitAsync(cancellationToken);

                using (var request = new HttpRequestMessage(method, url))
                {
                    request.Headers.UserAgent.Add(new ProductInfoHeaderValue("UnityCodecksBacklogTool", "1.0"));
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    request.Headers.Add("X-Account", accountSlug);
                    request.Headers.Add("X-Auth-Token", token);

                    if (!string.IsNullOrWhiteSpace(jsonBody))
                        request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

                    using (var response = await HttpClient.SendAsync(request, cancellationToken))
                    {
                        var responseBody = await response.Content.ReadAsStringAsync();
                        if (response.IsSuccessStatusCode)
                            return responseBody;

                        if (ShouldRetry(response.StatusCode) && attempt < maxAttempts)
                        {
                            var delayMs = ResolveRetryDelayMs(response, responseBody, attempt);
                            if (delayMs <= 0)
                                delayMs = 400 * attempt;

                            if ((int)response.StatusCode == 429)
                            {
                                Debug.LogWarning(string.Format(
                                    "CodecksBacklog: rate limit hit (429). Retrying in {0:0.0}s (attempt {1}/{2}).",
                                    delayMs / 1000f,
                                    attempt,
                                    maxAttempts));
                            }

                            UpdateRateLimitUntil(TimeSpan.FromMilliseconds(delayMs));
                            await Task.Delay(delayMs, cancellationToken);
                            continue;
                        }

                        throw new InvalidOperationException(FormatHttpError(response.StatusCode, responseBody));
                    }
                }
            }

            throw new InvalidOperationException("Unexpected HTTP retry flow.");
        }

        private static async Task WaitForRateLimitAsync(CancellationToken cancellationToken)
        {
            DateTime untilUtc;
            lock (RateLimitLock)
            {
                untilUtc = RateLimitUntilUtc;
            }

            var nowUtc = DateTime.UtcNow;
            if (untilUtc <= nowUtc)
                return;

            var delay = untilUtc - nowUtc;
            if (delay <= TimeSpan.Zero)
                return;

            await Task.Delay(delay, cancellationToken);
        }

        private static void UpdateRateLimitUntil(TimeSpan delay)
        {
            if (delay <= TimeSpan.Zero)
                return;

            var until = DateTime.UtcNow + delay;
            lock (RateLimitLock)
            {
                if (until > RateLimitUntilUtc)
                    RateLimitUntilUtc = until;
            }
        }

        private static int ResolveRetryDelayMs(HttpResponseMessage response, string responseBody, int attempt)
        {
            if (response == null)
                return 0;

            var statusCode = response.StatusCode;
            if ((int)statusCode == 429)
            {
                var secondsFromBody = TryParseRetrySeconds(responseBody);
                var bodyDelayMs = secondsFromBody > 0 ? secondsFromBody * 1000 : 0;
                var headerDelayMs = ResolveRetryAfterHeaderMs(response);
                var chosenDelayMs = Choose429DelayMs(bodyDelayMs, headerDelayMs);
                if (chosenDelayMs > 0)
                    return AddJitter(chosenDelayMs);

                // Default to 5 seconds on unknown 429 shapes.
                return AddJitter(5000);
            }

            // Exponential backoff (capped) for other retryable errors.
            var baseMs = 500 * (int)Math.Pow(2, Math.Max(0, attempt - 1));
            return AddJitter(Math.Min(baseMs, 8000));
        }

        private static int ResolveRetryAfterHeaderMs(HttpResponseMessage response)
        {
            if (response == null)
                return 0;

            var retryAfter = response.Headers != null ? response.Headers.RetryAfter : null;
            if (retryAfter == null)
                return 0;

            if (retryAfter.Delta.HasValue)
            {
                // HTTP spec: Retry-After is expressed in seconds.
                // Some APIs/proxies mistakenly return a numeric value in milliseconds; when that happens .NET
                // interprets it as seconds and we end up waiting ~1000x too long (e.g. "5000" => 5000s instead of 5s).
                var delta = retryAfter.Delta.Value;
                var totalSeconds = delta.TotalSeconds;
                var roundedSeconds = (int)Math.Round(totalSeconds);
                if (totalSeconds >= 1000 &&
                    totalSeconds <= 60000 &&
                    Math.Abs(totalSeconds - roundedSeconds) < 0.0001 &&
                    roundedSeconds % 1000 == 0)
                {
                    // Treat the numeric value as milliseconds (5000 => 5000ms).
                    return Math.Max(0, roundedSeconds);
                }

                var deltaMs = (int)Math.Ceiling(delta.TotalMilliseconds);
                return Math.Max(0, deltaMs);
            }

            if (retryAfter.Date.HasValue)
            {
                var delay = retryAfter.Date.Value.UtcDateTime - DateTime.UtcNow;
                var deltaMs = (int)Math.Ceiling(delay.TotalMilliseconds);
                return Math.Max(0, deltaMs);
            }

            return 0;
        }

        private static int Choose429DelayMs(int bodyDelayMs, int headerDelayMs)
        {
            if (bodyDelayMs > 0 && headerDelayMs > 0)
            {
                // Prefer the explicit body hint when the header is clearly unreasonable.
                if (headerDelayMs > 60000 && bodyDelayMs <= 60000)
                    return bodyDelayMs;

                // Otherwise, respect the larger delay to avoid retrying too early.
                return Math.Max(bodyDelayMs, headerDelayMs);
            }

            if (bodyDelayMs > 0)
                return bodyDelayMs;

            if (headerDelayMs > 0)
                return headerDelayMs;

            return 0;
        }

        private static int TryParseRetrySeconds(string responseBody)
        {
            if (string.IsNullOrWhiteSpace(responseBody))
                return 0;

            var match = RetryInSecondsRegex.Match(responseBody);
            if (match.Success && int.TryParse(match.Groups["seconds"].Value, out var seconds))
                return seconds;

            return 0;
        }

        private static int AddJitter(int delayMs)
        {
            if (delayMs <= 0)
                return delayMs;

            // Add a small buffer to avoid retrying at the exact same boundary.
            return delayMs + UnityEngine.Random.Range(150, 450);
        }

        private static JObject FindFirstAccountObject(JToken token)
        {
            if (token == null)
                return null;

            var rootObject = token as JObject;
            if (rootObject != null)
            {
                var rootNode = rootObject["_root"] as JObject;
                var accountRef = rootNode != null ? rootNode["account"] : null;
                var accountMap = rootObject["account"] as JObject;
                if (accountMap != null)
                {
                    var accountId = accountRef != null ? accountRef.ToString() : string.Empty;
                    if (!string.IsNullOrWhiteSpace(accountId))
                    {
                        var accountById = accountMap[accountId] as JObject;
                        if (accountById != null)
                        {
                            EnsureObjectId(accountById, accountId);
                            return accountById;
                        }
                    }

                    var firstProperty = accountMap.Properties().FirstOrDefault();
                    if (firstProperty != null && firstProperty.Value is JObject firstObject)
                    {
                        EnsureObjectId(firstObject, firstProperty.Name);
                        return firstObject;
                    }
                }
            }

            var obj = token as JObject;
            if (obj != null)
            {
                var cards = obj["cards"] as JArray;
                if (cards != null)
                {
                    if (obj["id"] == null && obj.Parent is JProperty parentProperty)
                        EnsureObjectId(obj, parentProperty.Name);
                    return obj;
                }

                var properties = obj.Properties();
                foreach (var property in properties)
                {
                    var nested = FindFirstAccountObject(property.Value);
                    if (nested != null)
                        return nested;
                }
            }

            var array = token as JArray;
            if (array != null)
            {
                for (var i = 0; i < array.Count; i++)
                {
                    var nested = FindFirstAccountObject(array[i]);
                    if (nested != null)
                        return nested;
                }
            }

            return null;
        }

        private static List<JObject> ResolveRelatedObjects(JToken root, JToken relationToken, string modelName)
        {
            var result = new List<JObject>();
            if (relationToken == null)
                return result;

            var relationArray = relationToken as JArray;
            if (relationArray == null)
                return result;

            var modelMap = root?[modelName] as JObject;
            for (var i = 0; i < relationArray.Count; i++)
            {
                var relationEntry = relationArray[i];
                if (relationEntry is JObject directObject)
                {
                    result.Add(directObject);
                    continue;
                }

                var relationId = relationEntry?.ToString();
                if (string.IsNullOrWhiteSpace(relationId) || modelMap == null)
                    continue;

                if (modelMap[relationId] is JObject mappedObject)
                {
                    EnsureObjectId(mappedObject, relationId);
                    result.Add(mappedObject);
                }
            }

            return result;
        }

        private static void EnsureObjectId(JObject obj, string id)
        {
            if (obj == null || string.IsNullOrWhiteSpace(id))
                return;

            var current = obj["id"];
            if (current == null || string.IsNullOrWhiteSpace(current.ToString()))
                obj["id"] = id;
        }

        private static string GetStringProperty(JObject obj, string propertyName)
        {
            if (obj == null)
                return string.Empty;

            var value = obj[propertyName];
            return value == null ? string.Empty : value.ToString();
        }

        private static string FindFirstStringProperty(JToken token, string propertyName)
        {
            if (token == null)
                return string.Empty;

            var obj = token as JObject;
            if (obj != null)
            {
                var value = obj[propertyName];
                if (value != null && value.Type != JTokenType.Object && value.Type != JTokenType.Array)
                {
                    var asString = value.ToString();
                    if (!string.IsNullOrWhiteSpace(asString))
                        return asString;
                }

                var properties = obj.Properties();
                foreach (var property in properties)
                {
                    var fromChild = FindFirstStringProperty(property.Value, propertyName);
                    if (!string.IsNullOrWhiteSpace(fromChild))
                        return fromChild;
                }
            }

            var array = token as JArray;
            if (array != null)
            {
                for (var i = 0; i < array.Count; i++)
                {
                    var fromChild = FindFirstStringProperty(array[i], propertyName);
                    if (!string.IsNullOrWhiteSpace(fromChild))
                        return fromChild;
                }
            }

            return string.Empty;
        }

        private static (string projectId, string projectName, string projectPublicPath) ResolveProjectReference(
            JToken root,
            JToken projectToken)
        {
            if (projectToken == null)
                return (string.Empty, string.Empty, string.Empty);

            if (projectToken.Type == JTokenType.String)
            {
                var tokenString = projectToken.ToString();
                if (string.IsNullOrWhiteSpace(tokenString))
                    return (string.Empty, string.Empty, string.Empty);

                var projectId = tokenString.Trim();
                var projectMap = root?["project"] as JObject;
                if (projectMap != null && projectMap[projectId] is JObject projectObject)
                {
                    EnsureObjectId(projectObject, projectId);
                    return (
                        projectId,
                        GetStringProperty(projectObject, "name"),
                        GetStringProperty(projectObject, "publicPath"));
                }

                return (projectId, string.Empty, string.Empty);
            }

            if (projectToken is JObject directProject)
            {
                var projectId = GetStringProperty(directProject, "id");
                if (string.IsNullOrWhiteSpace(projectId) && directProject.Parent is JProperty parentProperty)
                    projectId = parentProperty.Name;

                if (!string.IsNullOrWhiteSpace(projectId))
                    EnsureObjectId(directProject, projectId);

                return (
                    projectId ?? string.Empty,
                    GetStringProperty(directProject, "name"),
                    GetStringProperty(directProject, "publicPath"));
            }

            return (string.Empty, string.Empty, string.Empty);
        }

        private static string ResolveProjectId(string projectScope, IReadOnlyList<CodecksDeckInfo> decks)
        {
            if (string.IsNullOrWhiteSpace(projectScope) || decks == null)
                return string.Empty;

            var probe = projectScope.Trim();
            var matches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < decks.Count; i++)
            {
                var deck = decks[i];
                if (deck == null || string.IsNullOrWhiteSpace(deck.projectId))
                    continue;

                if (string.Equals(deck.projectId, probe, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(deck.projectName, probe, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(deck.projectPublicPath, probe, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(deck.projectId.Trim());
                }
            }

            if (matches.Count == 1)
                return matches.First();

            return string.Empty;
        }

        private static string ResolveProjectName(
            string resolvedProjectId,
            IReadOnlyList<CodecksDeckInfo> decks,
            string fallback)
        {
            if (string.IsNullOrWhiteSpace(resolvedProjectId) || decks == null)
                return string.IsNullOrWhiteSpace(fallback) ? string.Empty : fallback.Trim();

            for (var i = 0; i < decks.Count; i++)
            {
                var deck = decks[i];
                if (deck == null)
                    continue;
                if (!string.Equals(deck.projectId, resolvedProjectId, StringComparison.OrdinalIgnoreCase))
                    continue;

                var name = FirstNonEmpty(deck.projectName, deck.projectPublicPath);
                if (!string.IsNullOrWhiteSpace(name))
                    return name.Trim();
            }

            return string.IsNullOrWhiteSpace(fallback) ? string.Empty : fallback.Trim();
        }

        private static string BuildProjectScopeErrorMessage(string projectScope, IReadOnlyList<CodecksDeckInfo> decks)
        {
            var builder = new StringBuilder();
            builder.AppendFormat("Codecks project scope '{0}' was not found.", projectScope?.Trim() ?? string.Empty);
            builder.AppendLine();

            if (decks == null || decks.Count == 0)
                return builder.ToString().TrimEnd();

            var seenProjectIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var available = new List<string>();
            for (var i = 0; i < decks.Count; i++)
            {
                var deck = decks[i];
                if (deck == null || string.IsNullOrWhiteSpace(deck.projectId))
                    continue;

                var projectId = deck.projectId.Trim();
                if (!seenProjectIds.Add(projectId))
                    continue;

                var name = deck.projectName != null ? deck.projectName.Trim() : string.Empty;
                var publicPath = deck.projectPublicPath != null ? deck.projectPublicPath.Trim() : string.Empty;
                var label = string.Empty;
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(publicPath) &&
                    !string.Equals(name, publicPath, StringComparison.OrdinalIgnoreCase))
                {
                    label = string.Format("{0} ({1})", name, publicPath);
                }
                else
                {
                    label = FirstNonEmpty(name, publicPath);
                }

                if (string.IsNullOrWhiteSpace(label))
                    label = projectId;

                available.Add(label.Trim());
            }

            if (available.Count == 0)
                return builder.ToString().TrimEnd();

            available.Sort(StringComparer.OrdinalIgnoreCase);
            builder.Append("Available projects (from decks): ");
            builder.Append(string.Join(", ", available.Take(10)));
            if (available.Count > 10)
                builder.Append(" ...");
            return builder.ToString().TrimEnd();
        }

        private static DeckScopeFilter BuildDeckInclusionFilter(IReadOnlyList<CodecksDeckInfo> decks)
        {
            var filter = new DeckScopeFilter { hasFilter = true };
            if (decks == null)
                return filter;

            for (var i = 0; i < decks.Count; i++)
            {
                var deck = decks[i];
                if (deck == null)
                    continue;

                if (!string.IsNullOrWhiteSpace(deck.id))
                    filter.deckIds.Add(deck.id.Trim());

                if (!string.IsNullOrWhiteSpace(deck.spaceId))
                    filter.deckNames.Add(deck.spaceId.Trim());
            }

            return filter;
        }

        private static string ResolveDeckId(CodecksConnectionSettings settings, IReadOnlyList<CodecksDeckInfo> decks)
        {
            if (!string.IsNullOrWhiteSpace(settings.targetDeckId))
            {
                var token = settings.targetDeckId.Trim();
                var resolved = FindDeckByAny(decks, token);
                if (resolved != null && !string.IsNullOrWhiteSpace(resolved.id))
                    return resolved.id.Trim();
                return token;
            }

            if (!string.IsNullOrWhiteSpace(settings.targetDeckSlug))
            {
                var token = settings.targetDeckSlug.Trim();
                var resolved = FindDeckByAny(decks, token);
                if (resolved != null && !string.IsNullOrWhiteSpace(resolved.id))
                    return resolved.id.Trim();
            }

            return string.Empty;
        }

        private sealed class DeckScopeFilter
        {
            public bool hasFilter;
            public readonly HashSet<string> deckIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> deckNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public string defaultDeckId = string.Empty;
        }

        private static DeckScopeFilter ResolveDeckScopeFilter(CodecksConnectionSettings settings, IReadOnlyList<CodecksDeckInfo> decks)
        {
            var filter = new DeckScopeFilter();
            if (settings == null)
                return filter;

            var tokens = ParseScopeTokens(settings.deckScope);
            if (tokens.Count == 0)
                return filter;

            filter.hasFilter = true;

            for (var i = 0; i < tokens.Count; i++)
            {
                var token = tokens[i];
                if (string.IsNullOrWhiteSpace(token))
                    continue;

                var probe = token.Trim();
                filter.deckNames.Add(probe);

                var resolved = FindDeckByAny(decks, probe);
                if (resolved == null)
                    continue;

                if (!string.IsNullOrWhiteSpace(resolved.id))
                {
                    var deckId = resolved.id.Trim();
                    filter.deckIds.Add(deckId);
                    if (string.IsNullOrWhiteSpace(filter.defaultDeckId))
                        filter.defaultDeckId = deckId;
                }

                var canonicalName = FirstNonEmpty(resolved.title, resolved.slug);
                if (!string.IsNullOrWhiteSpace(canonicalName))
                    filter.deckNames.Add(canonicalName.Trim());
            }

            return filter;
        }

        private static bool IsCardInDeckScope(DeckScopeFilter filter, string deckId, string deckTitle)
        {
            if (filter == null || !filter.hasFilter)
                return true;

            if (!string.IsNullOrWhiteSpace(deckId))
            {
                var trimmed = deckId.Trim();
                if (filter.deckIds.Contains(trimmed) || filter.deckNames.Contains(trimmed))
                    return true;
            }

            if (!string.IsNullOrWhiteSpace(deckTitle))
            {
                var trimmed = deckTitle.Trim();
                if (filter.deckNames.Contains(trimmed))
                    return true;
            }

            return false;
        }

        private static List<string> ParseScopeTokens(string raw)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(raw))
                return result;

            var tokens = raw.Split(new[] { '\n', '\r', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (string.IsNullOrWhiteSpace(token))
                    continue;
                result.Add(token.Trim());
            }

            return result;
        }

        private static CodecksDeckInfo FindDeckByAny(IReadOnlyList<CodecksDeckInfo> decks, string probe)
        {
            if (decks == null || string.IsNullOrWhiteSpace(probe))
                return null;

            var trimmedProbe = probe.Trim();
            var numericPrefix = string.Empty;
            var prefixLength = 0;
            while (prefixLength < trimmedProbe.Length && char.IsDigit(trimmedProbe[prefixLength]))
                prefixLength++;
            if (prefixLength > 0 && (prefixLength == trimmedProbe.Length ||
                                     trimmedProbe[prefixLength] == '-' ||
                                     trimmedProbe[prefixLength] == '_' ||
                                     trimmedProbe[prefixLength] == ' '))
            {
                numericPrefix = trimmedProbe.Substring(0, prefixLength);
            }

            for (var i = 0; i < decks.Count; i++)
            {
                var deck = decks[i];
                if (deck == null)
                    continue;

                if (string.Equals(deck.id, trimmedProbe, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(deck.slug, trimmedProbe, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(deck.title, trimmedProbe, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(deck.spaceId, trimmedProbe, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrWhiteSpace(numericPrefix) && string.Equals(deck.spaceId, numericPrefix, StringComparison.OrdinalIgnoreCase)))
                {
                    return deck;
                }
            }

            return null;
        }

        private static string BuildFallbackExternalKey(string cardId)
        {
            if (string.IsNullOrWhiteSpace(cardId))
                return string.Empty;

            return "codecks:card:" + cardId.Trim();
        }

        private static (string deckId, string deckTitle) ResolveDeckReference(
            JToken root,
            JToken deckToken,
            IReadOnlyList<CodecksDeckInfo> knownDecks)
        {
            if (deckToken == null)
                return (string.Empty, string.Empty);

            if (deckToken.Type == JTokenType.String)
            {
                var tokenString = deckToken.ToString();
                if (string.IsNullOrWhiteSpace(tokenString))
                    return (string.Empty, string.Empty);

                var deckMap = root?["deck"] as JObject;
                var matchesDeckId = (deckMap != null && deckMap[tokenString] is JObject);

                if (!matchesDeckId && knownDecks != null)
                {
                    for (var i = 0; i < knownDecks.Count; i++)
                    {
                        var deck = knownDecks[i];
                        if (deck == null)
                            continue;
                        if (string.Equals(deck.id, tokenString, StringComparison.OrdinalIgnoreCase))
                        {
                            matchesDeckId = true;
                            break;
                        }
                    }
                }

                if (matchesDeckId)
                {
                    var deckId = tokenString.Trim();
                    var title = ResolveDeckTitleFromMap(root, deckId);
                    if (string.IsNullOrWhiteSpace(title) && knownDecks != null)
                    {
                        for (var i = 0; i < knownDecks.Count; i++)
                        {
                            var deck = knownDecks[i];
                            if (deck == null)
                                continue;
                            if (string.Equals(deck.id, deckId, StringComparison.OrdinalIgnoreCase))
                            {
                                title = FirstNonEmpty(deck.title, deck.slug);
                                break;
                            }
                        }
                    }

                    return (deckId, title ?? string.Empty);
                }

                // Some API shapes may inline the deck title as a string. Treat it as a title and try to resolve id.
                var deckTitle = tokenString.Trim();
                var resolved = FindDeckByAny(knownDecks, deckTitle);
                var resolvedByTitle = resolved != null ? (resolved.id ?? string.Empty) : string.Empty;

                return (resolvedByTitle, deckTitle);
            }

            if (deckToken is JObject directDeck)
            {
                var deckId = GetStringProperty(directDeck, "id");
                var spaceId = GetStringProperty(directDeck, "spaceId");
                var title = FirstNonEmpty(GetStringProperty(directDeck, "title"), GetStringProperty(directDeck, "name"));

                if (string.IsNullOrWhiteSpace(deckId) && knownDecks != null)
                {
                    var probe = FirstNonEmpty(spaceId, title);
                    var resolved = FindDeckByAny(knownDecks, probe);
                    if (resolved != null)
                    {
                        deckId = resolved.id;
                        if (string.IsNullOrWhiteSpace(title))
                            title = FirstNonEmpty(resolved.title, resolved.slug);
                    }
                }

                if (string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(deckId))
                    title = ResolveDeckTitleFromMap(root, deckId);

                return (deckId ?? string.Empty, title ?? string.Empty);
            }

            return (string.Empty, string.Empty);
        }

        private static string ResolveDeckTitleFromMap(JToken root, string deckId)
        {
            if (string.IsNullOrWhiteSpace(deckId))
                return string.Empty;

            var map = root?["deck"] as JObject;
            if (map == null)
                return string.Empty;

            if (!(map[deckId] is JObject deck))
                return string.Empty;

            EnsureObjectId(deck, deckId);
            return FirstNonEmpty(GetStringProperty(deck, "title"), GetStringProperty(deck, "name"));
        }

        private static string ExtractBacklogKeyFromContent(string content)
        {
            if (string.IsNullOrWhiteSpace(content))
                return string.Empty;

            var match = BacklogKeyRegex.Match(content);
            if (!match.Success)
                return string.Empty;

            return RepairUtf8Mojibake(match.Groups["key"].Value.Trim());
        }

        private static string ExtractParentKeyFromContent(string content)
        {
            if (string.IsNullOrWhiteSpace(content))
                return string.Empty;

            var match = BacklogParentRegex.Match(content);
            if (!match.Success)
                return string.Empty;

            return RepairUtf8Mojibake(match.Groups["key"].Value.Trim());
        }

        private static string ExtractUserBodyFromContent(string content, string cardTitle)
        {
            if (string.IsNullOrWhiteSpace(content))
                return string.Empty;

            var normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
            normalized = BacklogKeyRegex.Replace(normalized, string.Empty);
            normalized = BacklogParentRegex.Replace(normalized, string.Empty);
            var lines = normalized.Split('\n');

            var startIndex = 0;
            if (lines.Length > 0 && string.Equals(lines[0].Trim(), "### Source", StringComparison.OrdinalIgnoreCase))
            {
                for (var i = 1; i < lines.Length; i++)
                {
                    if (!string.IsNullOrWhiteSpace(lines[i]))
                        continue;

                    while (i < lines.Length && string.IsNullOrWhiteSpace(lines[i]))
                        i++;

                    startIndex = i;
                    break;
                }
            }

            var builder = new StringBuilder();
            for (var i = startIndex; i < lines.Length; i++)
            {
                builder.AppendLine(lines[i]);
            }

            var userContent = builder.ToString().Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd();
            userContent = TrimBlankLines(userContent);
            userContent = RemoveRedundantLeadingTitle(userContent, cardTitle);
            return RepairUtf8Mojibake(userContent.TrimEnd());
        }

        private static string TrimBlankLines(string content)
        {
            if (string.IsNullOrWhiteSpace(content))
                return string.Empty;

            var normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
            var lines = normalized.Split('\n');

            var start = 0;
            while (start < lines.Length && string.IsNullOrWhiteSpace(lines[start]))
                start++;

            var end = lines.Length - 1;
            while (end >= start && string.IsNullOrWhiteSpace(lines[end]))
                end--;

            if (end < start)
                return string.Empty;

            return string.Join("\n", lines, start, end - start + 1).TrimEnd();
        }

        private static string RemoveRedundantLeadingTitle(string content, string cardTitle)
        {
            if (string.IsNullOrWhiteSpace(content) || string.IsNullOrWhiteSpace(cardTitle))
                return content;

            var normalizedTitle = cardTitle.Trim();
            var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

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
                return content;

            var start = firstNonEmpty + 1;
            if (start < lines.Length && string.IsNullOrWhiteSpace(lines[start]))
                start++;

            if (start >= lines.Length)
                return string.Empty;

            return string.Join("\n", lines, start, lines.Length - start).TrimEnd();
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

        private static string BuildCardUrl(string accountSlug, string cardId)
        {
            if (string.IsNullOrWhiteSpace(accountSlug) || string.IsNullOrWhiteSpace(cardId))
                return string.Empty;

            return string.Format("https://{0}.codecks.io/card/{1}", accountSlug.Trim(), cardId.Trim());
        }

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(40);
            return client;
        }

        private static bool ShouldRetry(HttpStatusCode statusCode)
        {
            return statusCode == HttpStatusCode.Forbidden ||
                   (int)statusCode == 429 ||
                   (int)statusCode >= 500;
        }

        private static string FormatHttpError(HttpStatusCode statusCode, string responseBody)
        {
            if ((int)statusCode == 500)
            {
                return string.Format(
                    "Codecks API internal error (500). Verify account slug, token from 'at' cookie, and query fields (avoid nested id/slug). Response: {0}",
                    TrimBody(responseBody));
            }

            if (statusCode == HttpStatusCode.Forbidden || (int)statusCode == 429)
            {
                return string.Format(
                    "Codecks API rate limit/permissions error ({0}). Response: {1}",
                    (int)statusCode,
                    TrimBody(responseBody));
            }

            return string.Format(
                "Codecks API error ({0}). Response: {1}",
                (int)statusCode,
                TrimBody(responseBody));
        }

        private static string TrimBody(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
                return "<empty>";

            const int max = 400;
            return body.Length <= max ? body : body.Substring(0, max) + "...";
        }

        private static string NormalizeQueryEndpoint(string endpoint)
        {
            var normalized = string.IsNullOrWhiteSpace(endpoint) ? "https://api.codecks.io/" : endpoint.Trim();
            if (!normalized.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                normalized = "https://" + normalized;
            return normalized.TrimEnd('/');
        }

        private static string NormalizeDispatchEndpoint(string endpoint)
        {
            var normalized = string.IsNullOrWhiteSpace(endpoint) ? "https://api.codecks.io/dispatch" : endpoint.Trim();
            if (!normalized.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                normalized = "https://" + normalized;
            return normalized.TrimEnd('/');
        }

        private static string FirstNonEmpty(string first, string second)
        {
            return string.IsNullOrWhiteSpace(first) ? (second ?? string.Empty) : first;
        }

        private static void ValidateSettings(CodecksConnectionSettings settings)
        {
            if (settings == null)
                throw new ArgumentNullException(nameof(settings));
            if (string.IsNullOrWhiteSpace(settings.accountSlug))
                throw new InvalidOperationException("Codecks account slug is required.");
        }

        private static void ValidateAuth(string token)
        {
            if (string.IsNullOrWhiteSpace(token))
                throw new InvalidOperationException("Codecks API token is missing. Fill the token field in the tool.");
        }

        [Serializable]
        private sealed class CreateCardRequest
        {
            public string title;
            public string content;
            public string deckId;
            public string status;
        }

        [Serializable]
        private sealed class UpdateCardRequest
        {
            public string id;
            public string title;
            public string content;
            public string status;
        }
    }
}



