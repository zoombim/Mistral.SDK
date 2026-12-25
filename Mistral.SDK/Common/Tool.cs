using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Threading;

namespace Mistral.SDK.Common
{
    public sealed class Tool
    {
        public Tool() { }

        public Tool(Tool other) => CopyFrom(other);

        public Tool(Function function)
        {
            Function = function;
            Type = nameof(function);
        }

        public static implicit operator Tool(Function function) => new(function);

        public static Tool Retrieval { get; } = new() { Type = "retrieval" };

        public static Tool CodeInterpreter { get; } = new() { Type = "code_interpreter" };

        [JsonInclude]
        [JsonPropertyName("id")]
        public string Id { get; private set; }

        [JsonInclude]
        [JsonPropertyName("index")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Index { get; private set; }

        [JsonInclude]
        [JsonPropertyName("type")]
        public string Type { get; private set; } = "function";

        [JsonInclude]
        [JsonPropertyName("function")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Function Function { get; private set; }

        internal void CopyFrom(Tool other)
        {
            if (!string.IsNullOrWhiteSpace(other?.Id))
            {
                Id = other.Id;
            }

            if (other is { Index: not null })
            {
                Index = other.Index.Value;
            }

            if (!string.IsNullOrWhiteSpace(other?.Type))
            {
                Type = other.Type;
            }

            if (other?.Function != null)
            {
                if (Function == null)
                {
                    Function = new Function(other.Function);
                }
                else
                {
                    Function.CopyFrom(other.Function);
                }
            }
        }

        /// <summary>
        /// Invokes the function and returns the result as json.
        /// </summary>
        /// <returns>The result of the function as json.</returns>
        public string InvokeFunction() => Function.Invoke();

        /// <summary>
        /// Invokes the function and returns the result.
        /// </summary>
        /// <typeparam name="T">The type to deserialize the result to.</typeparam>
        /// <returns>The result of the function.</returns>
        public T InvokeFunction<T>() => Function.Invoke<T>();

        /// <summary>
        /// Invokes the function and returns the result as json.
        /// </summary>
        /// <param name="cancellationToken">Optional, A token to cancel the request.</param>
        /// <returns>The result of the function as json.</returns>
        public async Task<string> InvokeFunctionAsync(CancellationToken cancellationToken = default)
            => await Function.InvokeAsync(cancellationToken).ConfigureAwait(false);

        /// <summary>
        /// Invokes the function and returns the result.
        /// </summary>
        /// <typeparam name="T">The type to deserialize the result to.</typeparam>
        /// <param name="cancellationToken">Optional, A token to cancel the request.</param>
        /// <returns>The result of the function.</returns>
        public async Task<T> InvokeFunctionAsync<T>(CancellationToken cancellationToken = default)
            => await Function.InvokeAsync<T>(cancellationToken).ConfigureAwait(false);

        /// <summary>
        /// Guards <see cref="toolCache"/> and <see cref="createdTools"/>.
        /// </summary>
        private static readonly object toolCacheLock = new();

        private static readonly List<Tool> toolCache = new()
        {
            Retrieval,
            CodeInterpreter
        };

        /// <summary>
        /// The tools made by GetOrCreateTool and FromFunc, which are part of the tool cache too.
        /// Only the last one per name is kept: these tools are often made per request, and keeping them all would keep the state of every request alive.
        /// </summary>
        private static readonly Dictionary<string, Tool> createdTools = new();

        private static IEnumerable<Tool> KnownTools => toolCache.Concat(createdTools.Values);

        /// <summary>
        /// Clears the tool cache of all previously registered tools.
        /// </summary>
        public static void ClearRegisteredTools()
        {
            lock (toolCacheLock)
            {
                createdTools.Clear();
                toolCache.Clear();
                toolCache.Add(CodeInterpreter);
                toolCache.Add(Retrieval);
            }
        }

        /// <summary>
        /// Checks if tool exists in cache.
        /// </summary>
        /// <param name="tool">The tool to check.</param>
        /// <returns>True, if the tool is already registered in the tool cache.</returns>
        public static bool IsToolRegistered(Tool tool)
        {
            lock (toolCacheLock)
            {
                return KnownTools.Any(knownTool =>
                    knownTool.Type == "function" &&
                    knownTool.Function.Name == tool.Function.Name &&
                    ReferenceEquals(knownTool.Function.Instance, tool.Function.Instance));
            }
        }

        /// <summary>
        /// Tries to register a tool into the Tool cache.
        /// </summary>
        /// <param name="tool">The tool to register.</param>
        /// <returns>True, if the tool was added to the cache.</returns>
        public static bool TryRegisterTool(Tool tool)
        {
            lock (toolCacheLock)
            {
                if (IsToolRegistered(tool))
                {
                    return false;
                }

                if (tool.Type != "function")
                {
                    throw new InvalidOperationException("Only function tools can be registered.");
                }

                toolCache.Add(tool);
                return true;
            }
        }

        /// <summary>
        /// Returns the last tool created with this name if it is the same one, and otherwise creates a tool that takes its place in the cache.
        /// </summary>
        private static Tool GetOrAddTool(string name, string description, MethodInfo method, object instance)
        {
            lock (toolCacheLock)
            {
                // Lambdas of one scope share their instance, so the method has to be compared as well.
                if (createdTools.TryGetValue(name, out Tool tool) &&
                    tool.Function.MethodInfo == method &&
                    tool.Function.Description == description &&
                    ReferenceEquals(tool.Function.Instance, instance))
                {
                    return tool;
                }

                tool = new Tool(new Function(name, description, method, instance));
                createdTools[name] = tool;
                return tool;
            }
        }

        private static IEnumerable<Type> GetAssemblyTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                // Return the types that could be loaded
                return ex.Types.Where(t => t != null);
            }
            catch
            {
                // Return an empty sequence if any other exception occurs
                return Enumerable.Empty<Type>();
            }
        }

        /// <summary>
        /// Gets a list of all available tools.
        /// </summary>
        /// <remarks>
        /// This method will scan all assemblies for static methods decorated with the <see cref="FunctionAttribute"/>.<br/>
        /// Of the tools with the same name made by GetOrCreateTool or FromFunc, only the last one is listed.
        /// </remarks>
        /// <param name="includeDefaults">Optional, Whether to include the default tools (Retrieval and CodeInterpreter).</param>
        /// <param name="forceUpdate">Optional, Whether to force an update of the tool cache.</param>
        /// <param name="clearCache">Optional, whether to force the tool cache to be cleared before updating.</param>
        /// <returns>A list of all available tools.</returns>
        public static IReadOnlyList<Tool> GetAllAvailableTools(bool includeDefaults = true, bool forceUpdate = false, bool clearCache = false)
        {
            lock (toolCacheLock)
            {
                if (clearCache)
                {
                    ClearRegisteredTools();
                }

                if (!forceUpdate && KnownTools.Any(tool => tool.Type == "function"))
                {
                    return ListKnownTools(includeDefaults);
                }
            }

            // Scanning is slow, so it is done outside the lock.
            List<Tool> tools = new();
            tools.AddRange(
                from assembly in AppDomain.CurrentDomain.GetAssemblies()
                from type in GetAssemblyTypes(assembly)
                from method in type.GetMethods()
                where method.IsStatic
                let functionAttribute = method.GetCustomAttribute<FunctionAttribute>()
                where functionAttribute != null
                let name = $"{type.FullName}.{method.Name}".Replace('.', '_')
                let description = functionAttribute.Description
                select new Function(name, description, method)
                into function
                select new Tool(function));

            lock (toolCacheLock)
            {
                foreach (Tool newTool in tools.Where(tool =>
                             !KnownTools.Any(knownTool =>
                                 knownTool.Type == "function" && knownTool.Function.Name == tool.Function.Name && knownTool.Function.Instance == null)))
                {
                    toolCache.Add(newTool);
                }

                return ListKnownTools(includeDefaults);
            }
        }

        private static List<Tool> ListKnownTools(bool includeDefaults)
            => KnownTools.Where(tool => includeDefaults || tool.Type == "function").ToList();

        /// <summary>
        /// Get or create a tool from a static method.
        /// </summary>
        /// <remarks>
        /// If the tool already exists, it will be returned. Otherwise, a new tool will be created.<br/>
        /// Only the last tool created per name is kept in the tool cache.<br/>
        /// The method doesn't need to be decorated with the <see cref="FunctionAttribute"/>.<br/>
        /// </remarks>
        /// <param name="type">The type containing the static method.</param>
        /// <param name="methodName">The name of the method.</param>
        /// <param name="description">Optional, The description of the method.</param>
        /// <returns>The tool for the method.</returns>
        public static Tool GetOrCreateTool(Type type, string methodName, string description = null)
        {
            var method = type.GetMethod(methodName) ??
                throw new InvalidOperationException($"Failed to find a valid method for {type.FullName}.{methodName}()");

            if (!method.IsStatic)
            {
                throw new InvalidOperationException($"Method {type.FullName}.{methodName}() must be static. Use GetOrCreateTool(object instance, string methodName) instead.");
            }

            var functionName = $"{type.FullName}.{method.Name}".Replace('.', '_').Replace("+", "__");

            return GetOrAddTool(functionName, description ?? string.Empty, method, null);
        }

        /// <summary>
        /// Get or create a tool from a method of an instance of an object.
        /// </summary>
        /// <remarks>
        /// If the tool already exists, it will be returned. Otherwise, a new tool will be created.<br/>
        /// Only the last tool created per name is kept in the tool cache.<br/>
        /// The method doesn't need to be decorated with the <see cref="FunctionAttribute"/>.<br/>
        /// </remarks>
        /// <param name="instance">The instance of the object containing the method.</param>
        /// <param name="methodName">The name of the method.</param>
        /// <param name="description">Optional, The description of the method.</param>
        /// <returns>The tool for the method.</returns>
        public static Tool GetOrCreateTool(object instance, string methodName, string description = null)
        {
            var type = instance.GetType();
            var method = type.GetMethod(methodName) ??
                throw new InvalidOperationException($"Failed to find a valid method for {type.FullName}.{methodName}()");

            var functionName = $"{type.FullName}.{method.Name}".Replace('.', '_').Replace("+", "__"); ;

            return GetOrAddTool(functionName, description ?? string.Empty, method, instance);
        }

        #region Func<,> Overloads

        public static Tool FromFunc<TResult>(string name, Func<TResult> function, string description = null)
            => GetOrAddTool(name, description, function.Method, function.Target);

        public static Tool FromFunc<T1, TResult>(string name, Func<T1, TResult> function, string description = null)
            => GetOrAddTool(name, description, function.Method, function.Target);

        public static Tool FromFunc<T1, T2, TResult>(string name, Func<T1, T2, TResult> function,
            string description = null)
            => GetOrAddTool(name, description, function.Method, function.Target);

        public static Tool FromFunc<T1, T2, T3, TResult>(string name, Func<T1, T2, T3, TResult> function,
            string description = null)
            => GetOrAddTool(name, description, function.Method, function.Target);

        public static Tool FromFunc<T1, T2, T3, T4, TResult>(string name, Func<T1, T2, T3, T4, TResult> function, string description = null)
            => GetOrAddTool(name, description, function.Method, function.Target);

        public static Tool FromFunc<T1, T2, T3, T4, T5, TResult>(string name, Func<T1, T2, T3, T4, T5, TResult> function, string description = null)
            => GetOrAddTool(name, description, function.Method, function.Target);

        public static Tool FromFunc<T1, T2, T3, T4, T5, T6, TResult>(string name, Func<T1, T2, T3, T4, T5, T6, TResult> function, string description = null)
            => GetOrAddTool(name, description, function.Method, function.Target);

        public static Tool FromFunc<T1, T2, T3, T4, T5, T6, T7, TResult>(string name, Func<T1, T2, T3, T4, T5, T6, T7, TResult> function, string description = null)
            => GetOrAddTool(name, description, function.Method, function.Target);

        public static Tool FromFunc<T1, T2, T3, T4, T5, T6, T7, T8, TResult>(string name, Func<T1, T2, T3, T4, T5, T6, T7, T8, TResult> function, string description = null)
            => GetOrAddTool(name, description, function.Method, function.Target);

        public static Tool FromFunc<T1, T2, T3, T4, T5, T6, T7, T8, T9, TResult>(string name, Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, TResult> function, string description = null)
            => GetOrAddTool(name, description, function.Method, function.Target);

        public static Tool FromFunc<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, TResult>(string name, Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, TResult> function, string description = null)
            => GetOrAddTool(name, description, function.Method, function.Target);


        public static Tool FromFunc<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, TResult>(string name, Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, TResult> function, string description = null)
            => GetOrAddTool(name, description, function.Method, function.Target);

        #endregion Func<,> Overloads
    }
}
