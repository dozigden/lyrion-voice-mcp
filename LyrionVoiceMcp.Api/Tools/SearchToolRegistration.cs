using System.Text.Json;
using System.Text.Json.Nodes;
using LyrionVoiceMcp.Abstractions;
using LyrionVoiceMcp.Contracts;
using LyrionVoiceMcp.Services.Providers;
using ModelContextProtocol.Protocol;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace LyrionVoiceMcp.Api.Tools;

public static class SearchToolRegistration
{
    public static McpServerTool Create()
    {
        var method = typeof(SearchTools)
            .GetMethod(nameof(SearchTools.SearchAsync))
            ?? throw new InvalidOperationException(
                "The search MCP tool method could not be found.");
        var tool = McpServerTool.Create(
            method,
            request =>
            {
                var services = request.Services
                    ?? throw new InvalidOperationException(
                        "The search MCP request did not provide application services.");
                return new SearchTools(services.GetRequiredService<ISearchService>());
            },
            new McpServerToolCreateOptions
            {
                SerializerOptions = McpToolJson.Options
            });

        RestoreRatingSchema(tool);
        return tool;
    }

    public static McpRequestFilter<ListToolsRequestParams, ListToolsResult> AdvertiseConfiguredProviders() => next =>
        async (context, cancellationToken) =>
        {
            var result = await next(context, cancellationToken);
            var tools = result.Tools.ToList();
            var index = tools.FindIndex(tool => tool.Name == "search");
            if (index < 0) return result;
            var services = context.Services ?? throw new InvalidOperationException("MCP request services are unavailable.");
            var configured = services.GetRequiredService<OnlineProviderDirectory>().GetConfiguredSearchSources();
            // ProtocolTool is shared across requests. Describe this request's choices on a separate copy.
            var search = JsonSerializer.SerializeToNode(tools[index], McpJsonUtilities.DefaultOptions)!;
            var provider = search["inputSchema"]!["properties"]!["provider"]!;
            var choices = new JsonArray("local");
            foreach (var source in configured) choices.Add(source.Id);
            choices.Add((JsonNode?)null);
            provider["enum"] = choices;
            if (configured.Length > 0)
            {
                var names = configured.Select(source => $"{source.DisplayName} ({source.Id})");
                provider["description"] = McpPrompts.Search.ConfiguredProviderHelp(string.Join(", ", names));
            }
            tools[index] = search.Deserialize<Tool>(McpJsonUtilities.DefaultOptions)!;
            return new ListToolsResult { Tools = tools, NextCursor = result.NextCursor, Meta = result.Meta };
        };

    private static void RestoreRatingSchema(McpServerTool tool)
    {
        var inputSchema = JsonNode.Parse(tool.ProtocolTool.InputSchema.GetRawText())
            ?.AsObject()
            ?? throw new InvalidOperationException(
                "The search MCP tool input schema was not an object.");
        var properties = inputSchema["properties"]?.AsObject()
            ?? throw new InvalidOperationException(
                "The search MCP tool input schema did not contain properties.");
        var rating = properties["rating"]?.AsObject()
            ?? throw new InvalidOperationException(
                "The search MCP tool input schema did not contain rating.");
        var ratingMatch = properties["ratingMatch"]?.AsObject()
            ?? throw new InvalidOperationException(
                "The search MCP tool input schema did not contain ratingMatch.");

        rating["minimum"] = 0;
        rating["maximum"] = 5;
        ratingMatch["enum"] = new JsonArray("exact", "at_least");
        tool.ProtocolTool.InputSchema = JsonSerializer.SerializeToElement(
            inputSchema,
            McpJsonUtilities.DefaultOptions);
    }
}
