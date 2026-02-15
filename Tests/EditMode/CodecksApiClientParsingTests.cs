using System;
using System.Collections;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using CodecksBacklog.Editor.Adapters;
using NUnit.Framework;

namespace CodecksBacklog.Tests
{
    public sealed class CodecksApiClientParsingTests
    {
        [Test]
        public void FindFirstAccountObject_ResolvesRootAccountAndInjectsId()
        {
            var root = ParseJson(
                "{\"account\":{\"acc-1\":{\"name\":\"LittleGrasshopper\",\"decks\":[\"deck-1\"],\"cards\":[\"card-1\"]}},\"deck\":{\"deck-1\":{\"title\":\"Main\"}},\"card\":{\"card-1\":{\"title\":\"Task\",\"status\":\"started\",\"content\":\"<!-- codecks-backlog-key:phase-1 -->\"}},\"_root\":{\"account\":\"acc-1\"}}");

            var account = InvokeClientPrivateStatic("FindFirstAccountObject", root);

            Assert.That(account, Is.Not.Null);
            Assert.That(ReadJsonProperty(account, "id"), Is.EqualTo("acc-1"));
            Assert.That(ReadJsonProperty(account, "name"), Is.EqualTo("LittleGrasshopper"));
        }

        [Test]
        public void ResolveRelatedObjects_UsesRelationIdsAndInjectsObjectIds()
        {
            var root = ParseJson(
                "{\"deck\":{\"deck-1\":{\"title\":\"Main\"},\"deck-2\":{\"title\":\"Secondary\"}}}");
            var relation = ParseJson("[\"deck-1\",\"deck-2\"]");

            var result = InvokeClientPrivateStatic("ResolveRelatedObjects", root, relation, "deck") as IList;

            Assert.That(result, Is.Not.Null);
            Assert.That(result, Has.Count.EqualTo(2));
            Assert.That(ReadJsonProperty(result[0], "id"), Is.EqualTo("deck-1"));
            Assert.That(ReadJsonProperty(result[1], "id"), Is.EqualTo("deck-2"));
            Assert.That(ReadJsonProperty(result[0], "title"), Is.EqualTo("Main"));
            Assert.That(ReadJsonProperty(result[1], "title"), Is.EqualTo("Secondary"));
        }

        [Test]
        public void ResolveRetryAfterHeaderMs_WhenRetryAfterLooksLikeMilliseconds_TreatsItAsMilliseconds()
        {
            var response = new HttpResponseMessage((HttpStatusCode)429);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(5000));

            var result = InvokeClientPrivateStatic("ResolveRetryAfterHeaderMs", response);

            Assert.That(result, Is.TypeOf<int>());
            Assert.That((int)result, Is.EqualTo(5000));
        }

        [Test]
        public void Choose429DelayMs_WhenHeaderIsHugeAndBodyHintIsSmall_PrefersBody()
        {
            var result = InvokeClientPrivateStatic("Choose429DelayMs", 5000, 3600 * 1000);

            Assert.That(result, Is.TypeOf<int>());
            Assert.That((int)result, Is.EqualTo(5000));
        }

        [Test]
        public void Choose429DelayMs_WhenBothValuesAreReasonable_UsesMaxToAvoidRetryingTooEarly()
        {
            var result = InvokeClientPrivateStatic("Choose429DelayMs", 5000, 8000);

            Assert.That(result, Is.TypeOf<int>());
            Assert.That((int)result, Is.EqualTo(8000));
        }

        private static object ParseJson(string json)
        {
            var tokenType = FindJsonType("Newtonsoft.Json.Linq.JToken");
            var parseMethod = tokenType.GetMethod(
                "Parse",
                BindingFlags.Public | BindingFlags.Static,
                null,
                new[] { typeof(string) },
                null);

            if (parseMethod == null)
                throw new InvalidOperationException("JToken.Parse(string) method not found.");

            return parseMethod.Invoke(null, new object[] { json });
        }

        private static object InvokeClientPrivateStatic(string methodName, params object[] args)
        {
            var method = typeof(CodecksApiClient).GetMethod(
                methodName,
                BindingFlags.NonPublic | BindingFlags.Static);

            if (method == null)
                throw new InvalidOperationException(string.Format("Method '{0}' not found.", methodName));

            return method.Invoke(null, args);
        }

        private static string ReadJsonProperty(object jsonObject, string propertyName)
        {
            if (jsonObject == null)
                return string.Empty;

            var type = jsonObject.GetType();
            var indexer = type.GetProperty("Item", new[] { typeof(object) }) ??
                          type.GetProperty("Item", new[] { typeof(string) });

            if (indexer == null)
                throw new InvalidOperationException("JSON token indexer not found.");

            var token = indexer.GetValue(jsonObject, new object[] { propertyName });
            return token == null ? string.Empty : token.ToString();
        }

        private static Type FindJsonType(string fullName)
        {
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (var i = 0; i < assemblies.Length; i++)
            {
                var type = assemblies[i].GetType(fullName, false);
                if (type != null)
                    return type;
            }

            throw new InvalidOperationException(string.Format("Type '{0}' was not found in loaded assemblies.", fullName));
        }
    }
}
