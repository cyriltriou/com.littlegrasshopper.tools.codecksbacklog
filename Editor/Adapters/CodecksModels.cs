using System;
using System.Collections.Generic;
using CodecksBacklog.Core.Sync;

namespace CodecksBacklog.Editor.Adapters
{
    [Serializable]
    public sealed class CodecksConnectionSettings
    {
        public string accountSlug = string.Empty;
        public string queryEndpoint = "https://api.codecks.io/";
        public string dispatchEndpoint = "https://api.codecks.io/dispatch";
        public string projectScope = string.Empty;
        public string deckScope = string.Empty;
        public string targetDeckId = string.Empty;
        public string targetDeckSlug = string.Empty;
        public bool includeCardsWithoutBacklogKey;
    }

    [Serializable]
    public sealed class CodecksDeckInfo
    {
        public string id = string.Empty;
        public string slug = string.Empty;
        public string title = string.Empty;
        public string spaceId = string.Empty;
        public string projectId = string.Empty;
        public string projectName = string.Empty;
        public string projectPublicPath = string.Empty;
    }

    [Serializable]
    public sealed class CodecksProjectSnapshot
    {
        public string accountName = string.Empty;
        public string accountId = string.Empty;
        public string resolvedProjectId = string.Empty;
        public string resolvedProjectName = string.Empty;
        public string resolvedDeckId = string.Empty;
        public int cardsInScope;
        public int cardsWithBacklogKey;
        public List<CodecksDeckInfo> decks = new List<CodecksDeckInfo>();
        public List<RemoteBacklogItemSnapshot> remoteItems = new List<RemoteBacklogItemSnapshot>();
    }

    [Serializable]
    public sealed class CodecksCardMutationResult
    {
        public string cardId = string.Empty;
        public string title = string.Empty;
        public string status = string.Empty;
    }
}
