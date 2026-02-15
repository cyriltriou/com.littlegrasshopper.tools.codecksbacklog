using System.IO;
using CodecksBacklog.Editor.Cache;
using CodecksBacklog.Editor.Config;
using UnityEditor;
using UnityEngine;

namespace CodecksBacklog.Editor.Services
{
    public static class CodecksBacklogAssetUtility
    {
        public const string DefaultConfigPath = "Assets/BacklogTools/CodecksBacklog/Config/CodecksBacklogConfig.asset";

        public static CodecksBacklogConfigSO LoadOrCreateConfig()
        {
            var config = AssetDatabase.LoadAssetAtPath<CodecksBacklogConfigSO>(DefaultConfigPath);
            if (config != null)
                return config;

            EnsureDirectoryForAsset(DefaultConfigPath);
            config = ScriptableObject.CreateInstance<CodecksBacklogConfigSO>();
            AssetDatabase.CreateAsset(config, DefaultConfigPath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            return config;
        }

        public static CodecksBacklogCacheSO LoadOrCreateCache(CodecksBacklogConfigSO config)
        {
            if (config == null)
                return null;

            if (string.IsNullOrWhiteSpace(config.cacheAssetPath))
                config.cacheAssetPath = "Assets/BacklogTools/CodecksBacklog/Cache/CodecksBacklogCache.asset";

            var cache = AssetDatabase.LoadAssetAtPath<CodecksBacklogCacheSO>(config.cacheAssetPath);
            if (cache != null)
                return cache;

            EnsureDirectoryForAsset(config.cacheAssetPath);
            cache = ScriptableObject.CreateInstance<CodecksBacklogCacheSO>();
            AssetDatabase.CreateAsset(cache, config.cacheAssetPath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            return cache;
        }

        public static void SaveAsset(Object asset)
        {
            if (asset == null)
                return;

            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
        }

        private static void EnsureDirectoryForAsset(string assetPath)
        {
            var directory = Path.GetDirectoryName(assetPath)?.Replace("\\", "/");
            if (string.IsNullOrWhiteSpace(directory))
                return;

            if (AssetDatabase.IsValidFolder(directory))
                return;

            var parts = directory.Split('/');
            if (parts.Length == 0)
                return;

            var current = parts[0];
            for (var i = 1; i < parts.Length; i++)
            {
                var next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                    AssetDatabase.CreateFolder(current, parts[i]);
                current = next;
            }
        }
    }
}
