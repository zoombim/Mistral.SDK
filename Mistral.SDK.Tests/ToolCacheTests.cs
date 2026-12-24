using System.Runtime.CompilerServices;

namespace Mistral.SDK.Tests
{
    /// <summary>
    /// Offline tests for when <see cref="Common.Tool"/> reuses a tool, and which tools it keeps in its static cache.
    /// </summary>
    [TestClass]
    public class ToolCacheTests
    {
        private const string Weather = "Cache_Weather";

        public class UserTools(string user)
        {
            public string GetWeather(string city) => $"[{user}] {city}";

            public string GetTime(string city) => $"[{user}] {city}";

            public static string GetCountry(string city) => city;
        }

        [TestInitialize]
        [TestCleanup]
        public void ClearCache() => Common.Tool.ClearRegisteredTools();

        [TestMethod]
        public void SameStaticMethodReturnsTheSameTool()
        {
            Common.Tool first = Common.Tool.GetOrCreateTool(typeof(UserTools), nameof(UserTools.GetCountry), "Returns the country");
            Common.Tool second = Common.Tool.GetOrCreateTool(typeof(UserTools), nameof(UserTools.GetCountry), "Returns the country");

            Assert.AreSame(first, second);
            Assert.AreSame(Common.Tool.FromFunc<string, string>(Weather, UserTools.GetCountry), Common.Tool.FromFunc<string, string>(Weather, UserTools.GetCountry));
        }

        [TestMethod]
        public void SameInstanceAndMethodReturnTheSameTool()
        {
            UserTools tools = new UserTools("alice");
            Func<string, string> lambda = city => tools.GetWeather(city);

            Assert.AreSame(Common.Tool.GetOrCreateTool(tools, nameof(UserTools.GetWeather)), Common.Tool.GetOrCreateTool(tools, nameof(UserTools.GetWeather)));
            Assert.AreSame(Common.Tool.FromFunc<string, string>(Weather, tools.GetWeather), Common.Tool.FromFunc<string, string>(Weather, tools.GetWeather));
            Assert.AreSame(Common.Tool.FromFunc(Weather, lambda), Common.Tool.FromFunc(Weather, lambda));
        }

        [TestMethod]
        public void DifferentInstancesGetTheirOwnTools()
        {
            Common.Tool alice = Common.Tool.GetOrCreateTool(new UserTools("alice"), nameof(UserTools.GetWeather));
            Common.Tool bob = Common.Tool.GetOrCreateTool(new UserTools("bob"), nameof(UserTools.GetWeather));

            Assert.AreEqual(alice.Function.Name, bob.Function.Name);
            Assert.AreEqual("[alice] Paris", RunOwnMethod(alice));
            Assert.AreEqual("[bob] Paris", RunOwnMethod(bob));
        }

        [TestMethod]
        public void DifferentMethodsOfOneInstanceGetTheirOwnTools()
        {
            string user = "alice";

            // Both lambdas capture the same variable, so they share one closure object.
            Common.Tool weather = Common.Tool.FromFunc(Weather, (string city) => $"weather for {user} in {city}");
            Common.Tool time = Common.Tool.FromFunc(Weather, (string city) => $"time for {user} in {city}");

            Assert.AreSame(weather.Function.Instance, time.Function.Instance);
            Assert.AreEqual("weather for alice in Paris", RunOwnMethod(weather));
            Assert.AreEqual("time for alice in Paris", RunOwnMethod(time));
        }

        [TestMethod]
        public void DifferentDescriptionsGetTheirOwnTools()
        {
            Common.Tool english = Common.Tool.GetOrCreateTool(typeof(UserTools), nameof(UserTools.GetCountry), "Returns the country");
            Common.Tool dutch = Common.Tool.GetOrCreateTool(typeof(UserTools), nameof(UserTools.GetCountry), "Geeft het land");

            Assert.AreEqual("Returns the country", english.Function.Description);
            Assert.AreEqual("Geeft het land", dutch.Function.Description);
        }

        [TestMethod]
        public void OnlyTheLastToolCreatedPerNameIsKept()
        {
            Common.Tool? closure = null;
            Common.Tool? instance = null;
            for (int i = 0; i < 100; i++)
            {
                UserTools tools = new UserTools($"user{i}");
                closure = Common.Tool.FromFunc(Weather, (string city) => tools.GetWeather(city));
                instance = Common.Tool.GetOrCreateTool(tools, nameof(UserTools.GetWeather));
            }

            CollectionAssert.AreEquivalent(new[] { closure, instance }, GetFunctionTools());
        }

        [TestMethod]
        public void InstancesOfEarlierToolsCanBeCollected()
        {
            List<WeakReference> instances = Enumerable.Range(0, 100).Select(CreateToolsOfRequest).ToList();

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            // The last instance is still used by the tools that are kept.
            Assert.IsTrue(instances.Count(instance => instance.IsAlive) <= 1, "Instances of earlier tools are still alive.");
        }

        [TestMethod]
        public void CreatedToolsAreRegisteredUntilTheCacheIsCleared()
        {
            Common.Tool weather = Common.Tool.FromFunc(Weather, (string city) => $"weather in {city}");
            Common.Tool country = Common.Tool.GetOrCreateTool(typeof(UserTools), nameof(UserTools.GetCountry));

            CollectionAssert.AreEquivalent(new[] { weather, country }, GetFunctionTools());
            Assert.IsTrue(Common.Tool.IsToolRegistered(weather));
            Assert.IsFalse(Common.Tool.TryRegisterTool(weather));

            Common.Tool.ClearRegisteredTools();

            Assert.IsFalse(Common.Tool.IsToolRegistered(weather));
            Assert.IsTrue(Common.Tool.TryRegisterTool(weather));
            CollectionAssert.AreEquivalent(new[] { weather }, GetFunctionTools());
        }

        [TestMethod]
        public void RegisteredToolIsNotReplacedByACreatedOne()
        {
            Common.Tool registered = new Common.Tool(new Common.Function(Weather, "Returns the weather"));
            Assert.IsTrue(Common.Tool.TryRegisterTool(registered));

            string user = "alice";
            Common.Tool created = Common.Tool.FromFunc(Weather, (string city) => $"weather for {user} in {city}");

            CollectionAssert.AreEquivalent(new[] { registered, created }, GetFunctionTools());
        }

        [TestMethod]
        public void ToolsCanBeCreatedInParallel()
        {
            const int count = 2000;
            Common.Tool[] sameMethod = new Common.Tool[count];
            Common.Tool[] ownNames = new Common.Tool[count];

            System.Threading.Tasks.Parallel.For(0, count, i =>
            {
                sameMethod[i] = Common.Tool.GetOrCreateTool(typeof(UserTools), nameof(UserTools.GetCountry));
                ownNames[i] = Common.Tool.FromFunc($"Cache_Parallel_{i}", (string city) => $"{i} {city}");

                // Reads the list while other threads are adding tools.
                Assert.IsTrue(Common.Tool.GetAllAvailableTools().Contains(ownNames[i]));
                Assert.IsTrue(Common.Tool.IsToolRegistered(ownNames[i]));
            });

            Assert.AreEqual(1, sameMethod.Distinct().Count());
            CollectionAssert.AreEquivalent(ownNames.Append(sameMethod[0]).ToArray(), GetFunctionTools());
        }

        [TestMethod]
        public void AllToolsAreListedWhenTheCacheIsClearedInParallel()
        {
            System.Threading.Tasks.Parallel.For(0, 20, _ =>
            {
                IReadOnlyList<Common.Tool> tools = Common.Tool.GetAllAvailableTools(includeDefaults: false, forceUpdate: true, clearCache: true);

                Assert.AreEqual(1, tools.Count(tool => tool.Function.MethodInfo?.Name == nameof(FunctionCalling.GetWeather)));
                Assert.AreEqual(1, tools.Count(tool => tool.Function.MethodInfo?.Name == nameof(FunctionCalling.GetCurrentUser)));
            });
        }

        // Not inlined, so that no local variable keeps the instance alive.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference CreateToolsOfRequest(int request)
        {
            UserTools tools = new UserTools($"user{request}");
            Common.Tool.FromFunc(Weather, (string city) => tools.GetWeather(city));
            Common.Tool.GetOrCreateTool(tools, nameof(UserTools.GetWeather));
            return new WeakReference(tools);
        }

        private static Common.Tool[] GetFunctionTools() => Common.Tool.GetAllAvailableTools(includeDefaults: false).ToArray();

        private static object? RunOwnMethod(Common.Tool tool) => tool.Function.MethodInfo.Invoke(tool.Function.Instance, new object[] { "Paris" });
    }
}
