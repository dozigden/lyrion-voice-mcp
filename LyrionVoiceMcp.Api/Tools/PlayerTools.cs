using LyrionVoiceMcp.Abstractions;
using LyrionVoiceMcp.Contracts;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace LyrionVoiceMcp.Api.Tools;

[McpServerToolType]
public sealed class PlayerTools(IPlayerStatusService playerStatusService)
{
    [McpServerTool(
        Name = "get_player_status",
        Title = McpPrompts.GetPlayerStatus.Title,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true)]
    [McpPrompt(McpPrompts.GetPlayerStatus.Description)]
    public async Task<GetPlayerStatusResponse> GetPlayerStatusAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            var players = await playerStatusService.GetPlayersAsync(cancellationToken);
            return new GetPlayerStatusResponse(
                players.Select(PlayerStatusMapper.Map).ToArray());
        }
        catch (LmsRequestException exception)
        {
            throw new McpException(exception.Message);
        }
    }

}
