# Mistral.SDK

[![](https://img.shields.io/github/actions/workflow/status/zoombim/Mistral.SDK/dotnet.yml?label=build&logo=github)](https://github.com/zoombim/Mistral.SDK/actions/workflows/dotnet.yml?query=branch%3Amain+event%3Apush)
[![](https://img.shields.io/nuget/v/Wem.Mistral.SDK?logo=nuget&label=stable)](https://www.nuget.org/packages/Wem.Mistral.SDK/)
[![](https://img.shields.io/nuget/vpre/Wem.Mistral.SDK?logo=nuget&label=prerelease)](https://www.nuget.org/packages/Wem.Mistral.SDK/absoluteLatest)

Mistral.SDK is an unofficial C# client designed for interacting with the Mistral API. This powerful interface simplifies the integration of Mistral AI into your C# applications.  It targets netstandard2.0, .net8.0 and .net10.0.

## Table of Contents

- [Installation](#installation)
- [API Keys](#api-keys)
- [HttpClient](#httpclient)
- [Usage](#usage)
- [Examples](#examples)
  - [Non-Streaming Call](#non-streaming-call)
  - [Streaming Call](#streaming-call)
  - [IChatClient](#ichatclient)
  - [Prompt Caching](#prompt-caching)
  - [List Models](#list-models)
  - [Embeddings](#embeddings)
  - [Function Calling](#function-calling)
- [Contributing](#contributing)
- [License](#license)

## Installation

Install Wem.Mistral.SDK via the [NuGet](https://www.nuget.org/packages/Wem.Mistral.SDK) package manager:

```bash
PM> Install-Package Wem.Mistral.SDK
```

## API Keys

You can load the API Key from an environment variable named `MISTRAL_API_KEY` by default. Alternatively, you can supply it as a string to the `MistralClient` constructor.

## HttpClient

The `MistralClient` can optionally take a custom `HttpClient` in the `MistralClient` constructor, which allows you to control elements such as retries and timeouts. Note: If you provide your own `HttpClient`, you are responsible for disposal of that client.

The timeout of the `HttpClient` does not cover a streamed response that goes silent: when no new line arrives for `MistralClient.StreamIdleTimeout` (10 minutes by default), a `TimeoutException` is thrown, and `Timeout.InfiniteTimeSpan` switches this limit off.

## Usage

There are three ways to start using the `MistralClient`.  The first is to simply new up an instance of the `MistralClient` and start using it, the second is to use the messaging/Embedding client with the new `Microsoft.Extensions.AI.Abstractions` builder.  The third is to use the Completions client with `Microsoft.SemanticKernel`.
Brief examples of each are below.

Option 1:

```csharp
var client = new MistralClient();
```

Option 2:

```csharp
//chat client
IChatClient client = new MistralClient().Completions;

//embeddings generator
IEmbeddingGenerator<string, Embedding<float>> client = new MistralClient().Embeddings;
```

Option 3:

```csharp
using Microsoft.SemanticKernel;

var skChatService =
    new ChatClientBuilder(new MistralClient().Completions)
        .UseFunctionInvocation()
        .Build()
        .AsChatCompletionService();


var sk = Kernel.CreateBuilder();
sk.Plugins.AddFromType<SkPlugins>("Weather");
sk.Services.AddSingleton<IChatCompletionService>(skChatService);
```
See integration tests for a more complete example.

All support all the core features of the `MistralClient's` Messaging and Embedding capabilities, but the latter will be fully featured in .NET 9 and provide built in telemetry and DI and make it easier to choose which SDK you are using.

## Examples

### Non-Streaming Call

Here's an example of a non-streaming call to the mistral-medium completions endpoint (other options are available and documented, but omitted for brevity):

```csharp
var client = new MistralClient();
var request = new ChatCompletionRequest(
    //define model - required
    ModelDefinitions.MistralMedium,
    //define messages - required
    new List<ChatMessage>()
{
    new ChatMessage(ChatMessage.RoleEnum.System, 
        "You are an expert at writing sonnets."),
    new ChatMessage(ChatMessage.RoleEnum.User, 
        "Write me a sonnet about the Statue of Liberty.")
}, 
    //optional - defaults to false
    safePrompt: true, 
    //optional - defaults to null
    temperature: 0, 
    //optional - defaults to null
    maxTokens: 500, 
    //optional - defaults to null
    topP: 1, 
    //optional - defaults to null
    randomSeed: 32);
var response = await client.Completions.GetCompletionAsync(request);
Console.WriteLine(response.Choices.First().Message.Content);
```

### Streaming Call

The following is an example of a streaming call to the mistral-medium completions endpoint:

```csharp
var client = new MistralClient();
var request = new ChatCompletionRequest(
    ModelDefinitions.MistralMedium, 
    new List<ChatMessage>()
{
    new ChatMessage(ChatMessage.RoleEnum.System, 
        "You are an expert at writing sonnets."),
    new ChatMessage(ChatMessage.RoleEnum.User, 
        "Write me a sonnet about the Statue of Liberty.")
});
var results = new List<ChatCompletionResponse>();
await foreach (var res in client.Completions.StreamCompletionAsync(request))
{
    results.Add(res);
    Console.Write(res.Choices.FirstOrDefault()?.Delta?.Content);
}
```
### IChatClient

The `MistralClient` has support for the new `IChatClient` from Microsoft and offers a slightly different mechanism for using the `MistralClient`.  Below are a few examples.

```csharp
//non-streaming
IChatClient client = new MistralClient().Completions;

var response = await client.GetResponseAsync(new List<ChatMessage>()
{
    new(ChatRole.System, "You are an expert at writing sonnets."),
    new(ChatRole.User, "Write me a sonnet about the Statue of Liberty.")
}, new() { ModelId = ModelDefinitions.OpenMistral7b });

Assert.IsTrue(!string.IsNullOrEmpty(response.Message.Text));

//streaming call
IChatClient client = new MistralClient().Completions;

var sb = new StringBuilder();
await foreach (var update in client.GetStreamingResponseAsync(new List<ChatMessage>()
    {
        new(ChatRole.System, "You are an expert at writing Json."),
        new(ChatRole.User, "Write me a simple 'hello world' statement in a json object with a single 'result' key.")
    }, new() { ModelId = ModelDefinitions.MistralLarge, ResponseFormat = ChatResponseFormat.Json }))
{
    sb.Append(update);
}

//parse json
Assert.IsNotNull(JsonSerializer.Deserialize<JsonResult>(sb.ToString()));

//structured output that follows a JSON schema, can be combined with tools
JsonElement schema = JsonDocument.Parse("""
    {
        "type": "object",
        "properties": { "city": { "type": "string" }, "height": { "type": "number" } },
        "required": ["city", "height"],
        "additionalProperties": false
    }
    """).RootElement;

ChatResponse structuredResponse = await client.GetResponseAsync("Where is the Statue of Liberty and how tall is it?",
    new() { ModelId = ModelDefinitions.MistralSmall, ResponseFormat = ChatResponseFormat.ForJsonSchema(schema, "statue") });

//Embeddings call
IEmbeddingGenerator<string, Embedding<float>> = new MistralClient().Embeddings;
            var response = await client.GenerateVectorAsync("hello world", new() { ModelId = ModelDefinitions.MistralEmbed });
            Assert.IsTrue(!response.IsEmpty);

//Functions call
IChatClient client = new MistralClient().Completions
    .AsBuilder()
    .UseFunctionInvocation()
    .Build();

ChatOptions options = new()
{
    ModelId = ModelDefinitions.MistralSmall,
    MaxOutputTokens = 512,
    ToolMode = ChatToolMode.Auto,
    Tools = [AIFunctionFactory.Create((string personName) => personName switch {
        "Alice" => "25",
        _ => "40"
    }, "GetPersonAge", "Gets the age of the person whose name is specified.")]
};

var res = await client.GetResponseAsync("How old is Alice?", options);

Assert.IsTrue(
    res.Message.Text?.Contains("25") is true,
    res.Message.Text);

//Reasoning call
IChatClient client = new MistralClient().Completions;

ChatResponse response = await client.GetResponseAsync("How many prime numbers are there below 50?", new()
{
    ModelId = ModelDefinitions.MistralSmall,
    Reasoning = new() { Effort = ReasoningEffort.High }
});

//the thinking is in TextReasoningContent, the answer in Text
Console.WriteLine(string.Concat(response.Messages.SelectMany(m => m.Contents).OfType<TextReasoningContent>()));
Console.WriteLine(response.Text);
```
`Reasoning.Effort` is sent as `reasoning_effort`: `none`, `low`, `medium`, `high` or `xhigh`. Mistral also knows `minimal` and `max`, which `Reasoning.Effort` does not have. Any level of `ReasoningEffortLevels` can be set in `AdditionalProperties`, where it wins over `Reasoning.Effort`:

```csharp
ChatOptions options = new()
{
    ModelId = ModelDefinitions.MistralSmall,
    AdditionalProperties = new() { [CompletionsEndpoint.ReasoningEffortOption] = ReasoningEffortLevels.Max }
};
```

Not every model accepts every level, see the [Mistral docs](https://docs.mistral.ai/capabilities/reasoning). The SDK sends the level you ask for and does not change it to another one, so the API returns an error when the model does not accept it.

Please see the integration tests for even more examples.

### Prompt Caching

Mistral can reuse the start of a prompt that it has seen before, such as the history of a conversation. Reused tokens cost 10% of the normal input price for most models, and the response can be faster. See the [Mistral docs](https://docs.mistral.ai/inference/conversations/advanced/prompt-caching). To turn this on, send the same key with all requests that start with the same prompt:

```csharp
MistralClient client = new MistralClient();
ChatCompletionRequest request = new ChatCompletionRequest(ModelDefinitions.MistralLarge, messages)
{
    PromptCacheKey = "conversation-42"
};
ChatCompletionResponse response = await client.Completions.GetCompletionAsync(request);

//the number of reused tokens, null when Mistral does not return it
Console.WriteLine(response.Usage.PromptTokensDetails?.CachedTokens);
```

The same with `IChatClient`:

```csharp
IChatClient client = new MistralClient().Completions;
ChatResponse response = await client.GetResponseAsync(messages, new ChatOptions
{
    ModelId = ModelDefinitions.MistralLarge,
    AdditionalProperties = new() { [CompletionsEndpoint.PromptCacheKeyOption] = "conversation-42" }
});

Console.WriteLine(response.Usage?.CachedInputTokenCount);
```

Use a stable id as the key, such as the id of the conversation. Do not put secrets or sensitive user data in it. A key does not guarantee that tokens are reused, and prompts of fewer than 64 tokens never are. Without a key, the SDK does not ask for caching.

### List Models

The following is an example of a call to list the available models:

```csharp
var client = new MistralClient();

var response = await client.Models.GetModelsAsync();
```

### Embeddings

The following is an example of a call to the mistral-embed embeddings model/endpoint:

```csharp
var client = new MistralClient();
var request = new EmbeddingRequest(
    ModelDefinitions.MistralEmbed, 
    new List<string>() { "Hello world" }, 
    EmbeddingRequest.EncodingFormatEnum.Float);
var response = await client.Embeddings.GetEmbeddingsAsync(request);
```

### Function Calling

The `MistralClient` supports Function Calling through a variety of mechanisms. It's worth noting that currently some models seem to hallucinate function calling behavior more than others, and this is a known issue with Mistral.

```csharp
public enum TempType
{
    Fahrenheit,
    Celsius
}

[Function("This function returns the weather for a given location")]
public static async Task<string> GetWeather([FunctionParameter("Location of the weather", true)] string location,
    [FunctionParameter("Unit of temperature, celsius or fahrenheit", true)] TempType tempType)
{
    await Task.Yield();
    return "72 degrees and sunny";
}

//declared globally
var client = new MistralClient();
var messages = new List<ChatMessage>()
{
    new ChatMessage(ChatMessage.RoleEnum.User, "What is the weather in San Francisco, CA in Fahrenheit?")
};
var request = new ChatCompletionRequest(ModelDefinitions.MistralSmall, messages);
request.MaxTokens = 1024;
request.Temperature = 0.0m;
request.ToolChoice = ToolChoiceType.Auto;

request.Tools = Common.Tool.GetAllAvailableTools(includeDefaults: false, forceUpdate: true, clearCache: true).ToList();

var response = await client.Completions.GetCompletionAsync(request).ConfigureAwait(false);

messages.Add(response.Choices.First().Message);

foreach (var toolCall in response.ToolCalls)
{
    var resp = await toolCall.InvokeAsync<string>();
    messages.Add(new ChatMessage(toolCall, resp));
}

var finalResult = await client.Completions.GetCompletionAsync(request).ConfigureAwait(false);

Assert.IsTrue(finalResult.Choices.First().Message.Content.Contains("72"));

//from a func
var client = new MistralClient();
var messages = new List<ChatMessage>()
{
    new ChatMessage(ChatMessage.RoleEnum.User,"How many characters are in the word Christmas, multiply by 5, add 6, subtract 2, then divide by 2.1?")
};
var request = new ChatCompletionRequest(ModelDefinitions.MistralSmall, messages);

request.ToolChoice = ToolChoiceType.Auto;

request.Tools = new List<Common.Tool>
{
    Common.Tool.FromFunc("ChristmasMathFunction",
        ([FunctionParameter("word to start with", true)]string word,
            [FunctionParameter("number to multiply word count by", true)]int multiplier,
            [FunctionParameter("amount to add to word count", true)]int addition,
            [FunctionParameter("amount to subtract from word count", true)]int subtraction,
            [FunctionParameter("amount to divide word count by", true)]double divisor) =>
        {
            return ((word.Length * multiplier + addition - subtraction) / divisor).ToString(CultureInfo.InvariantCulture);
        }, "Function that can be used to determine the number of characters in a word combined with a mathematical formula")
};

var response = await client.Completions.GetCompletionAsync(request);

messages.Add(response.Choices.First().Message);

foreach (var toolCall in response.ToolCalls)
{
    var resp = toolCall.Invoke<string>();
    messages.Add(new ChatMessage(toolCall, resp));
}

var finalResult = await client.Completions.GetCompletionAsync(request);

Assert.IsTrue(finalResult.Choices.First().Message.Content.Contains("23"));

//see integration tests for examples like streaming function calls, calling a static or instance based function, and more.

```

## Contributing

Pull requests are welcome with associated integration tests. If you're planning to make a major change, please open an issue first to discuss your proposed changes.

## License

This project is licensed under the [MIT](https://choosealicense.com/licenses/mit/) License.
