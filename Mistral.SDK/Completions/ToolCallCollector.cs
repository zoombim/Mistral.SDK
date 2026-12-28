using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Mistral.SDK.DTOs;

namespace Mistral.SDK.Completions
{
    /// <summary>
    /// Turns the tool calls of a reply into <see cref="FunctionCallContent"/>.
    /// Mistral's own models stream a call in one chunk, but other models hosted by Mistral split it over several chunks,
    /// so streamed calls are collected until their choice is finished.
    /// </summary>
    internal sealed class ToolCallCollector
    {
        private const int MaxArgumentsLengthInError = 2000;

        private readonly List<CollectedCall> _pending = [];

        /// <summary>
        /// Returns the tool calls of a choice that was not streamed.
        /// </summary>
        public static List<AIContent> GetToolCalls(Choice choice)
        {
            List<CollectedCall> calls = [];
            foreach (ToolCall toolCall in choice.Message.ToolCalls ?? [])
            {
                if (toolCall is null) continue;

                CollectedCall call = new(choice.Index);
                call.Append(toolCall);
                calls.Add(call);
            }

            return ToContents(calls, IsCutOff(choice));
        }

        /// <summary>
        /// Collects the tool calls in a streamed chunk of a choice.
        /// </summary>
        /// <returns>All tool calls of the choice when this chunk finishes it, otherwise nothing.</returns>
        public List<AIContent> Add(Choice choice)
        {
            foreach (ToolCall fragment in choice.Delta?.ToolCalls ?? [])
            {
                if (fragment is null) continue;

                CollectedCall call = FindPendingCall(choice.Index, fragment);
                if (call is null)
                {
                    call = new CollectedCall(choice.Index);
                    _pending.Add(call);
                }

                call.Append(fragment);
            }

            if (choice.FinishReason is null)
                return [];

            List<CollectedCall> finished = _pending.FindAll(c => c.ChoiceIndex == choice.Index);
            _pending.RemoveAll(c => c.ChoiceIndex == choice.Index);
            return ToContents(finished, IsCutOff(choice));
        }

        /// <summary>
        /// Returns the tool calls of choices that were not finished when the stream ended.
        /// </summary>
        public List<AIContent> GetUnfinished() => ToContents(_pending, isCutOff: true);

        private static bool IsCutOff(Choice choice) =>
            choice.FinishReason is Choice.FinishReasonEnum.Length or Choice.FinishReasonEnum.ModelLength;

        /// <summary>
        /// Finds the call that a fragment continues. Returns null when the fragment starts a new call.
        /// </summary>
        private CollectedCall FindPendingCall(int choiceIndex, ToolCall fragment)
        {
            List<CollectedCall> calls = _pending.FindAll(c => c.ChoiceIndex == choiceIndex);

            string id = GetId(fragment);
            if (id is not null && calls.FindLast(c => c.Id == id) is { } sameId)
                return sameId;

            CollectedCall latest = calls.FindLast(c => fragment.Index is null || c.Index == fragment.Index)
                ?? calls.FindLast(c => c.Index is null);

            bool isNewCall = latest is null ||
                (id is not null && latest.Id is not null) ||
                (GetName(fragment) is not null && latest.Name is not null);

            return isNewCall ? null : latest;
        }

        /// <exception cref="JsonException">Thrown if the reply is complete, but the arguments of a call are not valid.</exception>
        private static List<AIContent> ToContents(List<CollectedCall> calls, bool isCutOff)
        {
            List<AIContent> contents = [];
            foreach (CollectedCall call in calls)
            {
                if (call.Name is null)
                    continue;

                string json = call.Arguments.ToString();
                Dictionary<string, object> arguments = null;

                if (!string.IsNullOrWhiteSpace(json))
                {
                    try
                    {
                        arguments = JsonSerializer.Deserialize<Dictionary<string, object>>(json);
                    }
                    catch (JsonException) when (isCutOff)
                    {
                        continue;
                    }
                    catch (JsonException e)
                    {
                        string shown = json.Length <= MaxArgumentsLengthInError
                            ? json
                            : $"{json.Substring(0, MaxArgumentsLengthInError)}... ({json.Length} characters in total)";
                        throw new JsonException($"The model called tool '{call.Name}' with arguments that are not a valid JSON object: {shown}", e);
                    }
                }
                else if (isCutOff)
                {
                    // The reply can have stopped before the arguments, and the tool must not run without them.
                    continue;
                }

                // A new id gets the format that Mistral accepts in requests: nine letters or digits.
                string id = call.Id ?? Guid.NewGuid().ToString("N").Substring(0, 9);
                contents.Add(new FunctionCallContent(id, call.Name, arguments ?? []));
            }

            return contents;
        }

        /// <summary>
        /// Mistral uses the text "null" as the default id of a tool call.
        /// </summary>
        private static string GetId(ToolCall toolCall) =>
            string.IsNullOrWhiteSpace(toolCall.Id) || toolCall.Id == "null" ? null : toolCall.Id;

        private static string GetName(ToolCall toolCall) =>
            string.IsNullOrWhiteSpace(toolCall.Function?.Name) ? null : toolCall.Function.Name;

        private sealed class CollectedCall(int choiceIndex)
        {
            public int ChoiceIndex { get; } = choiceIndex;

            public int? Index { get; private set; }

            public string Id { get; private set; }

            public string Name { get; private set; }

            public StringBuilder Arguments { get; } = new();

            public void Append(ToolCall fragment)
            {
                Index ??= fragment.Index;
                Id ??= GetId(fragment);
                Name ??= GetName(fragment);

                JsonNode arguments = fragment.Function?.Arguments;
                if (arguments is JsonValue value && value.TryGetValue(out string text))
                {
                    Arguments.Append(text);
                }
                else if (arguments is not null)
                {
                    // Not a piece of text, but the arguments as a whole.
                    Arguments.Clear().Append(arguments.ToJsonString());
                }
            }
        }
    }
}
